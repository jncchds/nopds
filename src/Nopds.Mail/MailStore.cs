using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Data;

namespace Nopds.Mail;

/// <summary>Loads, checks and saves the mail settings, and keeps the current ones at hand.</summary>
public sealed class MailStore(IServiceScopeFactory scopes, IDataProtectionProvider protection, ILogger<MailStore> log)
{
    private const string Key = "mail";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    private readonly IDataProtector _protector = protection.CreateProtector("Nopds.Mail.Password");
    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile MailSettings _current = new();

    public MailSettings Current => _current;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        _current = Open(await ReadAsync(scope.ServiceProvider.GetRequiredService<NopdsDbContext>(), ct));
        if (_current.PasswordState == PasswordState.Unreadable || _current.GoogleSecretState == PasswordState.Unreadable)
        {
            log.LogWarning("The stored mail password or Google connection can't be read: its Data Protection key is missing. An admin has to enter it again.");
        }
    }

    /// <summary>Saves what the admin entered; null when it was accepted.</summary>
    public async Task<MailInputError?> SaveAsync(MailInput input, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
            var old = await ReadAsync(db, ct);
            var (merged, error) = Merge(old, input, input.Enabled);
            if (merged is null)
            {
                return error;
            }

            await WriteAsync(db, merged, ct);
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Stores a connected account; false when the client was changed meanwhile.</summary>
    internal async Task<bool> ConnectGoogleAsync(string clientId, string refreshToken, string account, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
            var old = await ReadAsync(db, ct);
            if (old.GoogleClientId != clientId)
            {
                return false;
            }

            await WriteAsync(db, old with { ProtectedGoogleToken = _protector.Protect(refreshToken), GoogleAccount = account, GoogleExpired = false }, ct);
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Removes the connection and returns its token.</summary>
    /// <param name="onlyIf">Leaves it alone when another account was connected meanwhile.</param>
    internal async Task<string?> DisconnectGoogleAsync(string? onlyIf, bool expired, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
            var old = await ReadAsync(db, ct);
            var token = Unprotect(old.ProtectedGoogleToken).Value;
            if (onlyIf is not null && token != onlyIf)
            {
                return null;
            }

            await WriteAsync(db, old with { ProtectedGoogleToken = null, GoogleAccount = expired ? old.GoogleAccount : "", GoogleExpired = expired }, ct);
            return token;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task WriteAsync(NopdsDbContext db, StoredMailSettings settings, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(settings, Json);
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null)
        {
            db.Settings.Add(new Setting { Key = Key, Value = json });
        }
        else
        {
            row.Value = json;
            row.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        _current = Open(settings);
    }

    /// <summary>
    /// What Google accepts to return to: https and a name, or this machine
    /// (https://developers.google.com/identity/protocols/oauth2/web-server, redirect URI validation rules).
    /// </summary>
    internal static bool IsPublicUrl(string url) =>
        IsOrigin(url) && new Uri(url) is var uri && (uri.IsLoopback ? uri.Scheme is "http" or "https" : uri.Scheme == "https" && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.'));

    /// <summary>For the links in mails any address will do that browsers open, also one in the home network.</summary>
    internal static bool IsOrigin(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0
        && uri.GetLeftPart(UriPartial.Authority).Equals(url, StringComparison.OrdinalIgnoreCase);

    /// <summary>Settings to try out without saving them; the same rules protect the stored password.</summary>
    public async Task<(MailSettings? Settings, MailInputError? Error)> PreviewAsync(MailInput input, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (merged, error) = Merge(await ReadAsync(scope.ServiceProvider.GetRequiredService<NopdsDbContext>(), ct), input, complete: true);
        var settings = merged is null ? null : Open(merged);
        return settings is { Complete: false } ? (null, MailInputError.GoogleConnection) : (settings, error);
    }

    private (StoredMailSettings? Settings, MailInputError? Error) Merge(StoredMailSettings old, MailInput input, bool complete)
    {
        var host = (input.Host ?? "").Trim();
        var sender = (input.SenderAddress ?? "").Trim(' ');
        var smtp = complete && input.Provider == MailProvider.Smtp;
        if (host.Length > 0 ? host.Length > 253 || Uri.CheckHostName(host) == UriHostNameType.Unknown : smtp)
        {
            return (null, MailInputError.Host);
        }

        if (input.Port is < 1 or > 65535)
        {
            return (null, MailInputError.Port);
        }

        if (!Enum.IsDefined(input.Security) || !Enum.IsDefined(input.Provider))
        {
            return (null, MailInputError.Security);
        }

        if (sender.Length > 0 ? !MailAddresses.IsValid(sender) : smtp)
        {
            return (null, MailInputError.Sender);
        }

        var size = input.MaxAttachmentMb ?? old.MaxAttachmentMb;
        if (size is < 1 or > MailSettings.MaxAttachmentMbLimit)
        {
            return (null, MailInputError.AttachmentSize);
        }

        var password = input.RemovePassword ? null : old.ProtectedPassword;
        if (!string.IsNullOrEmpty(input.Password))
        {
            password = _protector.Protect(input.Password);
        }
        else if (password is not null && (!host.Equals(old.Host, StringComparison.OrdinalIgnoreCase) || input.Port != old.Port || input.Security != old.Security))
        {
            return (null, MailInputError.PasswordAgain);
        }

        var client = (input.GoogleClientId ?? "").Trim();
        var publicUrl = (input.PublicUrl ?? "").Trim().TrimEnd('/');
        var google = complete && input.Provider == MailProvider.Google;
        if (client.Length > 0 ? client.Length > 200 || client.Any(c => c is <= ' ' or > '~') : google)
        {
            return (null, MailInputError.GoogleClient);
        }

        if (publicUrl.Length > 0 ? !(input.Provider == MailProvider.Google ? IsPublicUrl(publicUrl) : IsOrigin(publicUrl)) : google)
        {
            return (null, MailInputError.PublicUrl);
        }

        // Secret and connection belong to one client; a new secret for the same client keeps the connection.
        var sameClient = client == old.GoogleClientId;
        var secret = !string.IsNullOrEmpty(input.GoogleClientSecret) ? _protector.Protect(input.GoogleClientSecret.Trim()) : sameClient ? old.ProtectedGoogleSecret : null;
        if (google && Unprotect(secret).Value is null)
        {
            return (null, MailInputError.GoogleSecret);
        }

        var merged = new StoredMailSettings
        {
            Enabled = input.Enabled,
            Host = host,
            Port = input.Port,
            Security = input.Security,
            UserName = (input.UserName ?? "").Trim(),
            ProtectedPassword = password,
            SenderAddress = sender,
            SenderName = MailAddresses.HeaderText(input.SenderName, 100),
            MaxAttachmentMb = size,
            Provider = input.Provider,
            GoogleClientId = client,
            ProtectedGoogleSecret = secret,
            ProtectedGoogleToken = sameClient ? old.ProtectedGoogleToken : null,
            GoogleAccount = sameClient ? old.GoogleAccount : "",
            GoogleExpired = sameClient && old.GoogleExpired,
            PublicUrl = publicUrl,
        };
        return smtp && !Open(merged).Complete ? (null, MailInputError.Password) : (merged, null);
    }

    private static async Task<StoredMailSettings> ReadAsync(NopdsDbContext db, CancellationToken ct)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return (json is null ? null : JsonSerializer.Deserialize<StoredMailSettings>(json, Json)) ?? new StoredMailSettings();
    }

    private (string? Value, PasswordState State) Unprotect(string? secret)
    {
        if (secret is null)
        {
            return (null, PasswordState.None);
        }

        try
        {
            return (_protector.Unprotect(secret), PasswordState.Stored);
        }
        catch (CryptographicException)
        {
            return (null, PasswordState.Unreadable);
        }
    }

    private MailSettings Open(StoredMailSettings s)
    {
        var password = Unprotect(s.ProtectedPassword);
        var secret = Unprotect(s.ProtectedGoogleSecret);
        var token = Unprotect(s.ProtectedGoogleToken);
        return new MailSettings
        {
            Enabled = s.Enabled, Host = s.Host, Port = s.Port, Security = s.Security, UserName = s.UserName, Password = password.Value, PasswordState = password.State,
            SmtpSender = s.SenderAddress, SenderName = s.SenderName, MaxAttachmentMb = s.MaxAttachmentMb,
            Provider = s.Provider, GoogleClientId = s.GoogleClientId, GoogleClientSecret = secret.Value, GoogleSecretState = secret.State, GoogleRefreshToken = token.Value,
            GoogleState = s.GoogleExpired ? GoogleState.Expired : token.State switch
            {
                PasswordState.Stored => GoogleState.Connected,
                PasswordState.Unreadable => GoogleState.Unreadable,
                _ => GoogleState.NotConnected,
            },
            GoogleAccount = s.GoogleAccount, PublicUrl = s.PublicUrl,
        };
    }
}
