using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace Nopds.Mail;

/// <summary>Google's addresses; other ones only in tests and development.</summary>
public sealed record GoogleEndpoints
{
    public string Authorize { get; init; } = "https://accounts.google.com/o/oauth2/v2/auth";
    public string Token { get; init; } = "https://oauth2.googleapis.com/token";
    public string Revoke { get; init; } = "https://oauth2.googleapis.com/revoke";
    public string Send { get; init; } = "https://gmail.googleapis.com/upload/gmail/v1/users/me/messages/send?uploadType=media";
}

public enum GoogleConnectResult
{
    Connected,

    /// <summary>The admin said no at Google.</summary>
    Denied,

    /// <summary>Signed in, but without allowing to send mail (Google lets people untick that).</summary>
    NoPermission,

    /// <summary>Unknown, used or old state, another browser, or other settings than when it started.</summary>
    Expired,
    Failed,
}

/// <summary>
/// Sends through a Google account with OAuth, as an alternative to SMTP. The Gmail API is used and not SMTP, because its permission
/// "gmail.send" can only send; SMTP needs "https://mail.google.com/", which can also read and delete everything
/// (https://developers.google.com/workspace/gmail/api/auth/scopes, read on 2026-12-25).
/// </summary>
public sealed class GoogleMail(IHttpClientFactory clients, MailStore store, GoogleEndpoints endpoints, TimeProvider clock, ILogger<GoogleMail> log)
{
    public const string ClientName = "google-mail";
    public const string CallbackPath = "/api/v1/admin/mail/google/callback";
    private const string SendScope = "https://www.googleapis.com/auth/gmail.send";
    private static readonly TimeSpan ConnectTime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CallTime = TimeSpan.FromSeconds(30);

    private sealed record Attempt(Guid UserId, string Browser, string ClientId, string RedirectUri, string Verifier, DateTimeOffset Until);

    private sealed record Access(string RefreshToken, string Token, DateTimeOffset Until);

    private readonly ConcurrentDictionary<string, Attempt> _attempts = new();
    private volatile Access? _access;

    /// <summary>
    /// Where to send the admin's browser. <paramref name="browser"/> is a secret in a cookie of that browser, so nobody else can finish the attempt.
    /// Null when client or public address are missing.
    /// </summary>
    public string? Start(Guid userId, string browser)
    {
        var s = store.Current;
        if (s.GoogleClientId.Length == 0 || string.IsNullOrEmpty(s.GoogleClientSecret) || s.PublicUrl.Length == 0)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        foreach (var (key, old) in _attempts)
        {
            // One attempt per admin; this also keeps the list short.
            if (old.Until < now || old.UserId == userId)
            {
                _attempts.TryRemove(key, out _);
            }
        }

        var state = NewSecret();
        var attempt = new Attempt(userId, browser, s.GoogleClientId, s.PublicUrl + CallbackPath, NewSecret(), now + ConnectTime);
        _attempts[state] = attempt;
        return endpoints.Authorize + "?" + Query(
            ("client_id", attempt.ClientId), ("redirect_uri", attempt.RedirectUri), ("response_type", "code"), ("scope", "openid email " + SendScope),
            // A refresh token, also when this account was connected before.
            ("access_type", "offline"), ("prompt", "consent"), ("state", state),
            ("code_challenge", Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(attempt.Verifier)))), ("code_challenge_method", "S256"));
    }

    /// <summary>The browser is back from Google. The state works once, in the browser that started, and only while the user is an admin.</summary>
    public async Task<GoogleConnectResult> FinishAsync(string? state, string? browser, string? code, string? error, Func<Guid, Task<bool>> mayFinish, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(state) || !_attempts.TryRemove(state, out var attempt) || attempt.Until < clock.GetUtcNow()
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(browser ?? ""), Encoding.UTF8.GetBytes(attempt.Browser))
            || !await mayFinish(attempt.UserId))
        {
            return GoogleConnectResult.Expired;
        }

        if (error is not null || string.IsNullOrEmpty(code))
        {
            log.LogWarning("Google account not connected: {Error}", error == "access_denied" ? error : "no code");
            return error == "access_denied" ? GoogleConnectResult.Denied : GoogleConnectResult.Failed;
        }

        var s = store.Current;
        if (s.GoogleClientId != attempt.ClientId || string.IsNullOrEmpty(s.GoogleClientSecret))
        {
            return GoogleConnectResult.Expired;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(CallTime);
            var (status, answer) = await PostAsync(endpoints.Token, timeout.Token,
                ("grant_type", "authorization_code"), ("code", code), ("client_id", attempt.ClientId), ("client_secret", s.GoogleClientSecret),
                ("redirect_uri", attempt.RedirectUri), ("code_verifier", attempt.Verifier));
            if (status != HttpStatusCode.OK)
            {
                log.LogWarning("Google account not connected: {Status} {Error}", (int)status, Mailer.Clean(Text(answer, "error"), s));
                return GoogleConnectResult.Failed;
            }

            var refresh = Text(answer, "refresh_token");
            var account = AccountOf(Text(answer, "id_token"));
            // Taking a token back ends every permission the account gave this client, so never for the account in use.
            var before = store.Current;
            if (!(Text(answer, "scope") ?? "").Split(' ').Contains(SendScope))
            {
                if (refresh is not null && account != before.GoogleAccount)
                {
                    await RevokeAsync(refresh, timeout.Token);
                }

                return GoogleConnectResult.NoPermission;
            }

            if (refresh is null || account is null || !await store.ConnectGoogleAsync(attempt.ClientId, refresh, account, ct))
            {
                log.LogWarning("Google account not connected: the answer has no refresh token or no usable address");
                return GoogleConnectResult.Failed;
            }

            if (before.GoogleRefreshToken is { } replaced && before.GoogleAccount != account)
            {
                await RevokeAsync(replaced, timeout.Token);
            }

            log.LogInformation("Mail is sent through a Google account now");
            return GoogleConnectResult.Connected;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning("Google account not connected: {Error}", ex.GetType().Name);
            return GoogleConnectResult.Failed;
        }
    }

    /// <summary>Saves the settings; a connection that ends with them (it belongs to one client) is taken back at Google, too.</summary>
    public async Task<MailInputError?> SaveAsync(MailInput input, CancellationToken ct)
    {
        var token = store.Current.GoogleRefreshToken;
        var error = await store.SaveAsync(input, ct);
        if (error is null && token is not null && store.Current.GoogleRefreshToken is null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(CallTime);
            await RevokeAsync(token, timeout.Token);
        }

        return error;
    }

    /// <summary>Forgets the account, and takes the permission back at Google.</summary>
    /// <returns>False when Google could not be told; the token is gone here all the same.</returns>
    public async Task<bool> DisconnectAsync(CancellationToken ct)
    {
        var token = await store.DisconnectGoogleAsync(null, expired: false, ct);
        _access = null;
        if (token is null)
        {
            return true;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CallTime);
        return await RevokeAsync(token, timeout.Token);
    }

    /// <param name="moved">Called whenever a part of the mail went out.</param>
    internal async Task<MailResult> SendAsync(MailSettings current, MimeMessage message, Action moved, CancellationToken ct)
    {
        try
        {
            for (var again = false; ; again = true)
            {
                var (token, failure) = await AccessAsync(current, ct);
                if (token is null)
                {
                    return failure!;
                }

                using var request = new HttpRequestMessage(HttpMethod.Post, endpoints.Send) { Content = new MessageContent(message, moved) };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await Client().SendAsync(request, ct);
                moved();
                if (response.IsSuccessStatusCode)
                {
                    return new MailResult();
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized && !again)
                {
                    // Taken back before its time. The mail was not taken either, so this can't send it twice.
                    _access = null;
                    continue;
                }

                var answer = await ReadAsync(response, ct);
                var detail = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("error", out var e) ? Text(e, "message") : null;
                return new MailResult(response.StatusCode == HttpStatusCode.Unauthorized ? MailFailure.SignIn : MailFailure.Refused, $"{(int)response.StatusCode} {detail}");
            }
        }
        catch (HttpRequestException ex)
        {
            return ex.InnerException is AuthenticationException ? new MailResult(MailFailure.Certificate) : new MailResult(MailFailure.Connect, ex.Message);
        }
    }

    private async Task<(string? Token, MailResult? Failure)> AccessAsync(MailSettings current, CancellationToken ct)
    {
        var refresh = current.GoogleRefreshToken!;
        if (_access is { } known && known.RefreshToken == refresh && known.Until > clock.GetUtcNow())
        {
            return (known.Token, null);
        }

        var (status, answer) = await PostAsync(endpoints.Token, ct,
            ("grant_type", "refresh_token"), ("refresh_token", refresh), ("client_id", current.GoogleClientId), ("client_secret", current.GoogleClientSecret!));
        if (status == HttpStatusCode.OK && Text(answer, "access_token") is { } token)
        {
            var seconds = answer.TryGetProperty("expires_in", out var v) && v.TryGetInt32(out var n) ? n : 300;
            _access = new Access(refresh, token, clock.GetUtcNow().AddSeconds(seconds - 60));
            return (token, null);
        }

        var error = Text(answer, "error");
        if (error == "invalid_grant")
        {
            // Revoked or expired for good: from now on mail counts as not set up, and the admin page says why.
            log.LogWarning("Google ended the connection of the mail account. Mail is off until an admin connects it again.");
            await store.DisconnectGoogleAsync(refresh, expired: true, ct);
        }

        return (null, new MailResult(MailFailure.SignIn, $"{(int)status} {error}"));
    }

    private async Task<bool> RevokeAsync(string token, CancellationToken ct)
    {
        try
        {
            var (status, answer) = await PostAsync(endpoints.Revoke, ct, ("token", token));
            // invalid_token: it was not valid any more.
            return status == HttpStatusCode.OK || Text(answer, "error") == "invalid_token";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            log.LogWarning("Google could not be told to take back the mail permission: {Error}", ex.GetType().Name);
            return false;
        }
    }

    private HttpClient Client() => clients.CreateClient(ClientName);

    private async Task<(HttpStatusCode Status, JsonElement Answer)> PostAsync(string url, CancellationToken ct, params (string Key, string Value)[] form)
    {
        using var content = new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Key, f.Value)));
        using var response = await Client().PostAsync(url, content, ct);
        return (response.StatusCode, await ReadAsync(response, ct));
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(ct));
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// The address of the account. The token comes straight from Google over TLS in exchange for the client secret, so its signature need not be checked
    /// (https://developers.google.com/identity/openid-connect/openid-connect).
    /// </summary>
    private static string? AccountOf(string? idToken)
    {
        try
        {
            var claims = JsonSerializer.Deserialize<JsonElement>(Base64Url.DecodeFromChars(idToken?.Split('.') is { Length: 3 } parts ? parts[1] : ""));
            return MailAddresses.Parse(Text(claims, "email"));
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    /// <summary>For states, verifiers and the browser's cookie.</summary>
    public static string NewSecret() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static string Query(params (string Key, string Value)[] values) => string.Join('&', values.Select(v => $"{v.Key}={Uri.EscapeDataString(v.Value)}"));

    /// <summary>Writes the mail straight to the connection, so a large book is not kept in memory.</summary>
    private sealed class MessageContent : HttpContent
    {
        private static readonly FormatOptions Format = NewFormat();
        private readonly MimeMessage _message;
        private readonly Action _moved;
        private readonly long _length;

        public MessageContent(MimeMessage message, Action moved)
        {
            _message = message;
            _moved = moved;
            Headers.ContentType = new MediaTypeHeaderValue("message/rfc822");
            using var count = new Counter(Stream.Null, () => { });
            message.WriteTo(Format, count);
            _length = count.Count;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            // Not disposed: the stream belongs to the connection.
            var counter = new Counter(stream, _moved);
            await _message.WriteToAsync(Format, counter, ct);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }

        private static FormatOptions NewFormat()
        {
            var format = FormatOptions.Default.Clone();
            format.NewLineFormat = NewLineFormat.Dos;
            return format;
        }
    }

    private sealed class Counter(Stream inner, Action moved) : Stream
    {
        public long Count { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Count; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            Count += count;
            moved();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken);
            Count += buffer.Length;
            moved();
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
