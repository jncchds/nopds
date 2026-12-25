using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Follows;
using Nopds.Infrastructure.Settings;
using L = Nopds.Infrastructure.Localization.ServerStrings;

namespace Nopds.Mail;

/// <summary>Mails users about new books. The links need the library's public address, so without one there are no such mails.</summary>
public sealed class MailNotices(Mailer mailer, MailStore store, SettingsStore settings) : INoticeChannel
{
    /// <summary>Without the server part: the page that asks before it unsubscribes.</summary>
    public const string UnsubscribePage = "/unsubscribe/";

    /// <summary>For the button mail apps show; they send a POST.</summary>
    public const string UnsubscribeApi = "/api/v1/unsubscribe/";

    public NoticeKind Kind => NoticeKind.Mail;

    public bool Available => mailer.Available && store.Current.PublicUrl.Length > 0;

    public async Task<NoticeResult> SendAsync(Notice notice, CancellationToken ct)
    {
        if (!Available)
        {
            return new NoticeResult(NoticeOutcome.Failed, TimeSpan.FromMinutes(1));
        }

        var result = await mailer.SendAsync(Compose(notice, store.Current.PublicUrl), ct);
        return result.Failure switch
        {
            null => new NoticeResult(NoticeOutcome.Sent),
            // About this mail; the next one may go through.
            MailFailure.Recipient or MailFailure.Refused or MailFailure.TooLarge or MailFailure.Error => new NoticeResult(NoticeOutcome.Failed),
            _ => new NoticeResult(NoticeOutcome.Failed, TimeSpan.FromMinutes(5)),
        };
    }

    internal OutgoingMail Compose(Notice notice, string publicUrl)
    {
        var lang = notice.Lang;
        var title = Line(settings.Current.Title, 100);
        var text = new StringBuilder(L.Format(lang, "news.mail.intro", title)).Append("\n\n");
        foreach (var b in notice.Books)
        {
            text.Append("- ").Append(Line(b.Title, 200)).Append('\n');
            var about = string.Join(" · ", new[] { string.Join(", ", b.Authors.Take(3).Select(a => a.Name)) }
                .Concat(b.Series.Take(2).Select(s => s.Number > 0 ? $"{s.Name} #{s.Number}" : s.Name)).Where(s => s.Length > 0));
            if (about.Length > 0)
            {
                text.Append("  ").Append(Line(about, 300)).Append('\n');
            }

            text.Append("  ").Append(publicUrl).Append("/book/").Append(b.Id).Append("\n\n");
        }

        if (notice.Total > notice.Books.Count)
        {
            text.Append(L.Format(lang, "news.more", notice.Total - notice.Books.Count)).Append("\n\n");
        }

        var token = notice.Settings.UnsubscribeToken;
        text.Append(L.Get(lang, "news.mail.all")).Append(' ').Append(publicUrl).Append("/following\n\n")
            .Append(L.Format(lang, "news.mail.why", title)).Append('\n')
            .Append(L.Get(lang, "news.mail.stop")).Append(' ').Append(publicUrl).Append(UnsubscribePage).Append(token).Append('\n');
        return new OutgoingMail(notice.Settings.MailAddress!, L.Format(lang, "news.title", notice.Total), text.ToString())
        {
            Unsubscribe = publicUrl + UnsubscribeApi + token,
        };
    }

    /// <summary>Names come from book files: one line each, so none can look like a part of the mail.</summary>
    private static string Line(string s, int max) => MailAddresses.HeaderText(s, max);
}

public enum AddressResult
{
    Ok,

    /// <summary>Not a mail address.</summary>
    Invalid,

    /// <summary>The address of an e-reader.</summary>
    EReader,
    TooMany,

    /// <summary>The mail with the code did not go out.</summary>
    NotSent,
    WrongCode,

    /// <summary>Too old, tried too often, or there is none.</summary>
    Expired,
}

/// <summary>The address a user wants notices at: nothing is sent there before the user typed the code from a first mail.</summary>
public sealed class NoticeAddresses(NopdsDbContext db, Mailer mailer, SettingsStore settings, NoticeAddressLimits limits)
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(30);
    public const int MaxTries = 5;

    /// <summary>The user waits for the answer.</summary>
    private static readonly TimeSpan SendTime = TimeSpan.FromSeconds(30);

    /// <summary>Sends a code to the address. A confirmed address stays in use until the new one is confirmed.</summary>
    public async Task<AddressResult> RequestAsync(Guid userId, string? address, string lang, CancellationToken ct = default)
    {
        if (MailAddresses.Parse(address) is not { } to)
        {
            return AddressResult.Invalid;
        }

        var reader = await db.Users.Where(u => u.Id == userId).Select(u => u.EReaderAddress).FirstOrDefaultAsync(ct);
        if (string.Equals(reader, to, StringComparison.OrdinalIgnoreCase) || IsKindle(to))
        {
            return AddressResult.EReader;
        }

        if (!limits.Take(userId, to))
        {
            return AddressResult.TooMany;
        }

        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        await using (var tx = await FollowService.LockAsync(db, userId, ct))
        {
            var row = await FollowService.SettingsOfAsync(db, userId, ct);
            (row.NewAddress, row.CodeHash, row.CodeExpiresAt, row.CodeTries) = (to, Hash(userId, to, code), DateTimeOffset.UtcNow + CodeLifetime, 0);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        // Nothing from the user is in it, so it can't be used to write to strangers.
        var title = settings.Current.Title;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(SendTime);
        try
        {
            var mail = new OutgoingMail(to, L.Format(lang, "news.code.subject", title), L.Format(lang, "news.code", title, $"{code[..3]} {code[3..]}", (int)CodeLifetime.TotalMinutes));
            return (await mailer.SendAsync(mail, time.Token)).Sent ? AddressResult.Ok : AddressResult.NotSent;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return AddressResult.NotSent;
        }
    }

    /// <summary>With the right code the address is confirmed, and notices by mail are switched on.</summary>
    public async Task<AddressResult> ConfirmAsync(Guid userId, string? code, CancellationToken ct = default)
    {
        await using var tx = await FollowService.LockAsync(db, userId, ct);
        var row = await db.NoticeSettings.FirstOrDefaultAsync(s => s.UserId == userId, ct);
        if (row is not { NewAddress: { } address, CodeHash: { } hash } || row.CodeExpiresAt <= DateTimeOffset.UtcNow || row.CodeTries >= MaxTries)
        {
            return AddressResult.Expired;
        }

        var typed = string.Concat((code ?? "").Where(char.IsAsciiDigit));
        var right = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(Hash(userId, address, typed)));
        if (right)
        {
            (row.MailAddress, row.Mail, row.UnsubscribeToken) = (address, true, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(20)));
            (row.MailRetryAt, row.MailFailures) = (null, 0);
            (row.NewAddress, row.CodeHash, row.CodeExpiresAt, row.CodeTries) = (null, null, null, 0);
        }
        else
        {
            row.CodeTries++;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return right ? AddressResult.Ok : row.CodeTries >= MaxTries ? AddressResult.Expired : AddressResult.WrongCode;
    }

    /// <summary>Forgets the address, also one that is not confirmed.</summary>
    public async Task RemoveAsync(Guid userId, CancellationToken ct = default)
    {
        await using var tx = await FollowService.LockAsync(db, userId, ct);
        var row = await FollowService.SettingsOfAsync(db, userId, ct);
        (row.MailAddress, row.Mail, row.UnsubscribeToken) = (null, false, null);
        (row.NewAddress, row.CodeHash, row.CodeExpiresAt, row.CodeTries) = (null, null, null, 0);
        await db.SaveChangesAsync(ct);
        await NoticeSender.DropPendingAsync(db, NoticeKind.Mail, userId, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Switches off the mails of the account the link belongs to, and nothing else. False for an unknown link; twice is fine.</summary>
    public async Task<bool> UnsubscribeAsync(string token, CancellationToken ct = default)
    {
        var userId = token.Length == 0 ? null
            : await db.NoticeSettings.Where(s => s.UnsubscribeToken == token).Select(s => (Guid?)s.UserId).FirstOrDefaultAsync(ct);
        if (userId is not { } id)
        {
            return false;
        }

        await using var tx = await FollowService.LockAsync(db, id, ct);
        await db.NoticeSettings.Where(s => s.UserId == id && s.UnsubscribeToken == token).ExecuteUpdateAsync(x => x.SetProperty(s => s.Mail, false), ct);
        await NoticeSender.DropPendingAsync(db, NoticeKind.Mail, id, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private static bool IsKindle(string address) =>
        address.EndsWith("@kindle.com", StringComparison.OrdinalIgnoreCase) || address.EndsWith(".kindle.com", StringComparison.OrdinalIgnoreCase);

    private static string Hash(Guid userId, string address, string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}|{address}|{code}")));
}

/// <summary>Keeps the mails with codes from being used to flood somebody.</summary>
public sealed class NoticeAddressLimits
{
    public const int PerUser = 5;
    public const int PerAddress = 3;
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly MemoryCache _counts = new(new MemoryCacheOptions { SizeLimit = 10_000 });

    public bool Take(Guid userId, string address)
    {
        lock (_counts)
        {
            return Take("u:" + userId, PerUser) && Take("a:" + address.ToLowerInvariant(), PerAddress);
        }
    }

    private bool Take(string key, int limit)
    {
        var count = _counts.GetOrCreate(key, e =>
        {
            e.Size = 1;
            e.AbsoluteExpirationRelativeToNow = Window;
            return new System.Runtime.CompilerServices.StrongBox<int>();
        })!;
        return ++count.Value <= limit;
    }
}
