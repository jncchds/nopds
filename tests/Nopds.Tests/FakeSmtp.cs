using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MimeKit;

namespace Nopds.Tests;

/// <summary>A mail server inside the test process: takes mails, or fails in the ways real ones do. Nothing leaves the machine.</summary>
internal sealed class FakeSmtp : IAsyncDisposable
{
    public sealed record Mail(string From, string To, MimeMessage Message)
    {
        public MimePart Attachment => (MimePart)Assert.Single(Message.Attachments);

        public byte[] Content()
        {
            using var ms = new MemoryStream();
            Attachment.Content!.DecodeTo(ms);
            return ms.ToArray();
        }
    }

    public const string User = "library";
    public const string Password = "pa55-Wört \"x\"";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentBag<Task> _sessions = [];
    private readonly Task _accept;

    public FakeSmtp()
    {
        _listener.Start();
        _accept = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public ConcurrentQueue<Mail> Mails { get; } = new();
    public ConcurrentQueue<string> Commands { get; } = new();

    /// <summary>Answers instead of the good ones, by command: AUTH, MAIL, RCPT, DATA, or END for the mail itself.</summary>
    public ConcurrentDictionary<string, string> Answers { get; } = new();

    /// <summary>Says nothing more from this command on; HELLO for the greeting.</summary>
    public volatile string? HangAt;

    public bool NeedsSignIn { get; set; } = true;
    public long MaxSize { get; set; }

    /// <summary>Offers STARTTLS with a certificate nobody trusts.</summary>
    public bool StartTls { get; set; }

    public void Reset()
    {
        Mails.Clear();
        Commands.Clear();
        Answers.Clear();
        HangAt = null;
        NeedsSignIn = true;
        MaxSize = 0;
        StartTls = false;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accept;
        await Task.WhenAll(_sessions);
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _sessions.Add(ServeAsync(client));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            await SessionAsync(client.GetStream(), _stop.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException or SocketException)
        {
            // The client went away, or the test ended.
        }
    }

    private async Task SessionAsync(Stream stream, CancellationToken ct)
    {
        string from = "", to = "";
        var buffer = new byte[64 * 1024];
        int at = 0, read = 0;
        async Task Say(string text) => await stream.WriteAsync(Encoding.UTF8.GetBytes(text + "\r\n"), ct);
        async Task<string> Line()
        {
            var bytes = new List<byte>();
            while (true)
            {
                if (at == read)
                {
                    (at, read) = (0, await stream.ReadAsync(buffer, ct));
                    if (read == 0)
                    {
                        throw new IOException("closed");
                    }
                }

                var one = buffer[at++];
                if (one == '\n')
                {
                    return Encoding.UTF8.GetString([.. bytes]).TrimEnd('\r');
                }

                bytes.Add(one);
            }
        }

        async Task HangIf(string command)
        {
            if (HangAt == command)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
        }

        await HangIf("HELLO");
        await Say("220 fake");
        while (true)
        {
            var line = await Line();
            Commands.Enqueue(line);
            var command = line.Split(' ', ':')[0].ToUpperInvariant();
            await HangIf(command);
            if (command is "AUTH" or "MAIL" or "RCPT" or "DATA" && Answers.TryGetValue(command, out var answer))
            {
                await Say(answer);
                continue;
            }

            switch (command)
            {
                case "EHLO":
                    await Say("250-fake");
                    if (StartTls)
                    {
                        await Say("250-STARTTLS");
                    }

                    if (MaxSize > 0)
                    {
                        await Say($"250-SIZE {MaxSize}");
                    }

                    await Say(NeedsSignIn ? "250 AUTH PLAIN" : "250 8BITMIME");
                    break;
                case "STARTTLS":
                    await Say("220 go");
                    using (var key = RSA.Create(2048))
                    {
                        using var made = new CertificateRequest("CN=somebody-else", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
                        var tls = new SslStream(stream);
                        await tls.AuthenticateAsServerAsync(X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null));
                        stream = tls;
                    }

                    break;
                case "AUTH":
                    var good = Convert.ToBase64String(Encoding.UTF8.GetBytes($"\0{User}\0{Password}"));
                    await Say(line == "AUTH PLAIN " + good ? "235 ok" : "535 5.7.8 Username and Password not accepted");
                    break;
                case "MAIL":
                    from = line;
                    await Say("250 ok");
                    break;
                case "RCPT":
                    to = line;
                    await Say("250 ok");
                    break;
                case "DATA":
                    await Say("354 go");
                    var data = new StringBuilder();
                    while (await Line() is var text && text != ".")
                    {
                        data.Append(text.StartsWith('.') ? text[1..] : text).Append("\r\n");
                    }

                    await HangIf("END");
                    if (Answers.TryGetValue("END", out var refusal))
                    {
                        await Say(refusal);
                        break;
                    }

                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(data.ToString())))
                    {
                        Mails.Enqueue(new Mail(Address(from), Address(to), await MimeMessage.LoadAsync(ms, ct)));
                    }

                    await Say("250 taken");
                    break;
                case "QUIT":
                    await Say("221 bye");
                    return;
                default:
                    await Say("250 ok");
                    break;
            }
        }
    }

    private static string Address(string command) => command[(command.IndexOf('<') + 1)..command.IndexOf('>')];
}
