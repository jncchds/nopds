using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;
using MimeKit.Utils;
using Nopds.Infrastructure.Settings;

namespace Nopds.Mail;

/// <summary>Why a mail or a book was not sent. The web app and the bot translate these.</summary>
public enum MailFailure
{
    /// <summary>Mail is not set up or switched off.</summary>
    Off,
    Connect,

    /// <summary>The server doesn't offer the chosen encryption, or its port wants another one.</summary>
    Tls,
    Certificate,
    SignIn,
    Sender,
    Recipient,

    /// <summary>The server took sender and recipient, but not the mail.</summary>
    Refused,
    TooLarge,
    Timeout,

    // Only for books:
    NoAddress,

    /// <summary>The user can't see the book any more, or its file is gone.</summary>
    Missing,
    Unsupported,
    Conversion,

    /// <summary>The user sent too many books in a short time.</summary>
    TooMany,

    /// <summary>Too many books of all users are waiting.</summary>
    Busy,

    /// <summary>Anything else; the log has details.</summary>
    Error,
}

/// <param name="Detail">For admins only: what the server or the system said. Never contains the password.</param>
/// <param name="Size">With <see cref="MailFailure.TooLarge"/>: size of the attachment, and the largest one that fits.</param>
public sealed record MailResult(MailFailure? Failure = null, string? Detail = null, long? Size = null, long? Limit = null)
{
    public bool Sent => Failure is null;
}

/// <summary>An attachment; the content is read while sending, so large files are not kept in memory. The caller closes the stream.</summary>
public sealed record MailFile(string Name, string MediaType, Stream Content);

public sealed record OutgoingMail(string To, string Subject, string Text, MailFile? File = null)
{
    /// <summary>For mail that comes again and again: the address that ends it with a POST, without asking.</summary>
    public string? Unsubscribe { get; init; }
}

/// <summary>How long to wait for a mail server.</summary>
public sealed record MailTimeouts
{
    /// <summary>Until the connection is made and signed in.</summary>
    public TimeSpan SignIn { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Without any progress while sending; also for the answer after the last byte.</summary>
    public TimeSpan Stall { get; init; } = TimeSpan.FromMinutes(2);

    public TimeSpan Total { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>For the whole test mail, which an admin waits for.</summary>
    public TimeSpan Test { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Sends one mail and says what became of it. It talks to the server right away, so call it from background work,
/// not from a request; <see cref="BookMailer"/> has the queue for books.
/// </summary>
public sealed class Mailer(MailStore store, SettingsStore settings, GoogleMail google, MailTimeouts timeouts, ILogger<Mailer> log)
{
    /// <summary>True while mail is set up and switched on.</summary>
    public bool Available => store.Current.Configured;

    public Task<MailResult> SendAsync(OutgoingMail mail, CancellationToken ct = default)
    {
        var current = store.Current;
        return current.Configured ? SendAsync(current, mail, timeouts.Total, ct) : Task.FromResult(new MailResult(MailFailure.Off));
    }

    /// <summary>Sends with settings that need not be saved.</summary>
    public Task<MailResult> TestAsync(MailSettings current, OutgoingMail mail, CancellationToken ct = default) => SendAsync(current, mail, timeouts.Test, ct);

    private async Task<MailResult> SendAsync(MailSettings current, OutgoingMail mail, TimeSpan total, CancellationToken ct)
    {
        if (!MailAddresses.IsValid(mail.To))
        {
            return new MailResult(MailFailure.Recipient);
        }

        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(total);
        using var step = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
        step.CancelAfter(timeouts.SignIn);

        try
        {
            using var message = Compose(current, mail);
            void Moved() => step.CancelAfter(timeouts.Stall);
            var result = current.Provider == MailProvider.Google
                ? await google.SendAsync(current, message, Moved, step.Token)
                : await SmtpAsync(current, mail, message, Moved, step);
            if (!result.Sent)
            {
                result = result with { Detail = Clean(result.Detail, current) };
                log.LogWarning("Mail not sent: {Failure} {Detail}", result.Failure, result.Detail);
            }

            return result;
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (Exception ex)
        {
            // Not the exception itself: its text may come from the server.
            var failure = step.IsCancellationRequested ? MailFailure.Timeout : MailFailure.Error;
            log.LogWarning("Mail not sent: {Failure} ({Error})", failure, ex.GetType().Name);
            return new MailResult(failure);
        }
    }

    private async Task<MailResult> SmtpAsync(MailSettings current, OutgoingMail mail, MimeMessage message, Action moved, CancellationTokenSource step)
    {
        string? certificate = null;
        var stage = MailFailure.Connect;
        try
        {
            using var client = new SmtpClient
            {
                // Name, dates and issuer are always checked. Lists of revoked certificates are not asked for, as in .NET's own web client:
                // many issuers no longer publish them for short-lived certificates, and those would fail.
                CheckCertificateRevocation = false,
                ServerCertificateValidationCallback = (_, cert, chain, errors) =>
                {
                    certificate = errors == SslPolicyErrors.None ? null : Describe(cert, chain, errors);
                    return errors == SslPolicyErrors.None;
                },
            };
            await client.ConnectAsync(current.Host, current.Port, current.Security switch
            {
                MailSecurity.Tls => SecureSocketOptions.SslOnConnect,
                MailSecurity.None => SecureSocketOptions.None,
                // Fails when the server doesn't offer it, instead of going on in the clear.
                _ => SecureSocketOptions.StartTls,
            }, step.Token);

            if (current.UserName.Length > 0)
            {
                stage = MailFailure.SignIn;
                await client.AuthenticateAsync(Encoding.UTF8, current.UserName, current.Password ?? "", step.Token);
            }

            stage = MailFailure.Refused;
            if (mail.File is { } file && client.Capabilities.Contains(SmtpCapability.Size) && client.MaxSize > 0)
            {
                var limit = FileSizeFor(client.MaxSize);
                if (file.Content.Length > limit)
                {
                    return new MailResult(MailFailure.TooLarge, Size: file.Content.Length, Limit: limit);
                }
            }

            moved();
            var answer = await client.SendAsync(new SendRequest(message) { TransferProgress = new Progress(moved) }, step.Token);
            if (answer.AcceptedRecipients.Count == 0)
            {
                return new MailResult(MailFailure.Recipient, answer.ResponseText);
            }

            try
            {
                step.CancelAfter(TimeSpan.FromSeconds(5));
                await client.DisconnectAsync(true, step.Token);
            }
            catch (Exception ex)
            {
                // The server has the mail; how it says goodbye doesn't matter.
                log.LogDebug("Mail server did not close the connection properly: {Error}", ex.GetType().Name);
            }

            return new MailResult();
        }
        catch (Exception ex) when (!step.IsCancellationRequested)
        {
            return Explain(ex, stage, certificate);
        }
    }

    private MimeMessage Compose(MailSettings current, OutgoingMail mail)
    {
        var name = current.SenderName.Length > 0 ? current.SenderName : MailAddresses.HeaderText(settings.Current.Title, 100);
        var text = new TextPart("plain") { Text = mail.Text };
        MimeEntity body = text;
        if (mail.File is { } file)
        {
            body = new Multipart("mixed")
            {
                text,
                new MimePart(ContentType.Parse(file.MediaType))
                {
                    Content = new MimeContent(file.Content),
                    ContentDisposition = new ContentDisposition(ContentDisposition.Attachment) { FileName = file.Name },
                    ContentType = { Name = file.Name },
                    ContentTransferEncoding = ContentEncoding.Base64,
                },
            };
        }

        var message = new MimeMessage
        {
            // The default would show the name of this machine.
            MessageId = MimeUtils.GenerateMessageId(current.SenderAddress[(current.SenderAddress.IndexOf('@') + 1)..]),
            From = { new MailboxAddress(name, current.SenderAddress) },
            To = { new MailboxAddress("", mail.To) },
            Subject = MailAddresses.HeaderText(mail.Subject, 200),
            Body = body,
        };
        if (mail.Unsubscribe is { } unsubscribe)
        {
            // RFC 8058; and no answers from machines, please (RFC 3834).
            message.Headers.Add(HeaderId.ListUnsubscribe, $"<{unsubscribe}>");
            message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
            message.Headers.Add("Auto-Submitted", "auto-generated");
        }

        return message;
    }

    /// <summary>The largest file for a mail of <paramref name="mailSize"/> bytes: 57 bytes become a line of 78, and headers and text need room.</summary>
    internal static long FileSizeFor(long mailSize) => Math.Max(0, (mailSize - 4096) / 78 * 57);

    private static MailResult Explain(Exception ex, MailFailure stage, string? certificate) => ex switch
    {
        SslHandshakeException => certificate is null ? new MailResult(MailFailure.Tls) : new MailResult(MailFailure.Certificate, certificate),
        AuthenticationException => new MailResult(MailFailure.SignIn, (ex.InnerException as SmtpCommandException)?.Message ?? ex.Message),
        ServiceNotAuthenticatedException => new MailResult(MailFailure.SignIn, ex.Message),
        SmtpCommandException { StatusCode: SmtpStatusCode.AuthenticationRequired } => new MailResult(MailFailure.SignIn, ex.Message),
        SmtpCommandException { ErrorCode: SmtpErrorCode.SenderNotAccepted } c => new MailResult(MailFailure.Sender, Answer(c)),
        SmtpCommandException { ErrorCode: SmtpErrorCode.RecipientNotAccepted } c => new MailResult(MailFailure.Recipient, Answer(c)),
        SmtpCommandException c => new MailResult(stage, Answer(c)),
        // No STARTTLS when connecting, or no way to sign in with a password.
        NotSupportedException => new MailResult(stage == MailFailure.Connect ? MailFailure.Tls : stage),
        SocketException or IOException => new MailResult(MailFailure.Connect, ex.Message),
        ProtocolException => new MailResult(stage, ex.Message),
        _ => new MailResult(MailFailure.Error),
    };

    private static string Answer(SmtpCommandException ex) => $"{(int)ex.StatusCode} {ex.Message}";

    private static string Describe(X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        var parts = new List<string>();
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            parts.Add($"name mismatch: {certificate?.Subject}");
        }

        parts.AddRange((chain?.ChainStatus ?? []).Select(s => s.Status.ToString()).Distinct());
        return parts.Count > 0 ? string.Join(", ", parts) : errors.ToString();
    }

    /// <summary>One short line. A server could answer with what it was sent, so an answer with a secret in it is dropped.</summary>
    internal static string? Clean(string? detail, MailSettings current)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return null;
        }

        var secrets = new List<string?> { current.GoogleClientSecret, current.GoogleRefreshToken };
        if (current.Password is { Length: > 0 } password)
        {
            secrets.AddRange([password, Base64(password), Base64($"\0{current.UserName}\0{password}")]);
        }

        if (secrets.Any(s => !string.IsNullOrEmpty(s) && detail.Contains(s, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return MailAddresses.HeaderText(detail, 300);
    }

    private static string Base64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    private sealed class Progress(Action moved) : ITransferProgress
    {
        public void Report(long bytesTransferred, long totalSize) => moved();

        public void Report(long bytesTransferred) => moved();
    }
}
