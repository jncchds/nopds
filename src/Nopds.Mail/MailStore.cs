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
        if (_current.PasswordState == PasswordState.Unreadable)
        {
            log.LogWarning("The stored mail password can't be read: its Data Protection key is missing. Mail stays off until an admin enters the password again.");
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

            var json = JsonSerializer.Serialize(merged, Json);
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
            _current = Open(merged);
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Settings to try out without saving them; the same rules protect the stored password.</summary>
    public async Task<(MailSettings? Settings, MailInputError? Error)> PreviewAsync(MailInput input, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (merged, error) = Merge(await ReadAsync(scope.ServiceProvider.GetRequiredService<NopdsDbContext>(), ct), input, complete: true);
        return (merged is null ? null : Open(merged), error);
    }

    private (StoredMailSettings? Settings, MailInputError? Error) Merge(StoredMailSettings old, MailInput input, bool complete)
    {
        var host = (input.Host ?? "").Trim();
        var sender = (input.SenderAddress ?? "").Trim(' ');
        if (host.Length > 0 ? host.Length > 253 || Uri.CheckHostName(host) == UriHostNameType.Unknown : complete)
        {
            return (null, MailInputError.Host);
        }

        if (input.Port is < 1 or > 65535)
        {
            return (null, MailInputError.Port);
        }

        if (!Enum.IsDefined(input.Security))
        {
            return (null, MailInputError.Security);
        }

        if (sender.Length > 0 ? !MailAddresses.IsValid(sender) : complete)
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
        };
        return complete && !Open(merged).Complete ? (null, MailInputError.Password) : (merged, null);
    }

    private static async Task<StoredMailSettings> ReadAsync(NopdsDbContext db, CancellationToken ct)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return (json is null ? null : JsonSerializer.Deserialize<StoredMailSettings>(json, Json)) ?? new StoredMailSettings();
    }

    private MailSettings Open(StoredMailSettings s)
    {
        string? password = null;
        var state = PasswordState.None;
        if (s.ProtectedPassword is not null)
        {
            try
            {
                password = _protector.Unprotect(s.ProtectedPassword);
                state = PasswordState.Stored;
            }
            catch (CryptographicException)
            {
                state = PasswordState.Unreadable;
            }
        }

        return new MailSettings
        {
            Enabled = s.Enabled, Host = s.Host, Port = s.Port, Security = s.Security, UserName = s.UserName, Password = password, PasswordState = state,
            SenderAddress = s.SenderAddress, SenderName = s.SenderName, MaxAttachmentMb = s.MaxAttachmentMb,
        };
    }
}
