using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Identity;

namespace Nopds.Infrastructure.Follows;

public enum NoticeKind
{
    Telegram,
    Mail,
}

/// <param name="Books">The newest ones, at most <see cref="NoticeSender.MaxListed"/>.</param>
/// <param name="Total">How many new books there are.</param>
public sealed record Notice(AppUser User, NoticeSettings Settings, string Lang, IReadOnlyList<BookSummary> Books, int Total);

public enum NoticeOutcome
{
    Sent,

    /// <summary>Not sent, and trying again later may help.</summary>
    Failed,

    /// <summary>The user doesn't want messages this way any more.</summary>
    Blocked,

    /// <summary>It will never be accepted.</summary>
    Refused,
}

/// <param name="Pause">The way of sending as a whole doesn't work or is told to slow down: nobody gets anything that long.</param>
public sealed record NoticeResult(NoticeOutcome Outcome, TimeSpan? Pause = null);

/// <summary>A way to tell a user about new books outside of the web app.</summary>
public interface INoticeChannel
{
    NoticeKind Kind { get; }

    /// <summary>False while it is not set up; notices wait.</summary>
    bool Available { get; }

    /// <summary>Sends one message. Throws only when cancelled.</summary>
    Task<NoticeResult> SendAsync(Notice notice, CancellationToken ct);
}

/// <summary>How often users are written to.</summary>
public sealed record NoticeTimes
{
    /// <summary>At most one message per user in this time; what is found meanwhile comes together.</summary>
    public TimeSpan TelegramEvery { get; init; } = TimeSpan.FromMinutes(15);

    public TimeSpan MailEvery { get; init; } = TimeSpan.FromHours(24);

    /// <summary>After the first failure; doubles with each one, up to <see cref="MaxRetry"/>.</summary>
    public TimeSpan Retry { get; init; } = TimeSpan.FromMinutes(15);

    public TimeSpan MaxRetry { get; init; } = TimeSpan.FromHours(24);

    /// <summary>Between two messages; Telegram allows about 30 a second.</summary>
    public TimeSpan Between { get; init; } = TimeSpan.FromMilliseconds(50);
}

/// <summary>
/// Sends the news that wait, one message per user. A message is taken off the list before it goes out and put back when
/// that failed, so nothing is sent twice. Only when the app dies in the moment of sending the message may be lost; the books are
/// still on the web.
/// </summary>
public sealed class NoticeSender(IServiceScopeFactory scopes, IEnumerable<INoticeChannel> channels, NoticeTimes times, ILogger<NoticeSender> log)
{
    public const int MaxListed = 20;

    private readonly INoticeChannel[] _channels = [.. channels];
    private readonly Dictionary<NoticeKind, DateTimeOffset> _pausedUntil = [];

    /// <summary>One caller at a time.</summary>
    /// <param name="stop">No further message is started.</param>
    /// <param name="abort">Gives up on the one that is being sent.</param>
    public async Task SendAsync(CancellationToken stop, CancellationToken abort)
    {
        foreach (var channel in _channels)
        {
            if (!channel.Available || _pausedUntil.GetValueOrDefault(channel.Kind) > DateTimeOffset.UtcNow)
            {
                continue;
            }

            foreach (var user in await DueAsync(channel.Kind, stop))
            {
                if (stop.IsCancellationRequested || !channel.Available)
                {
                    break;
                }

                try
                {
                    var result = await SendAsync(channel, user, abort);
                    if (result?.Pause is { } pause)
                    {
                        log.LogWarning("Notices by {Channel} pause for {Pause}", channel.Kind, pause);
                        _pausedUntil[channel.Kind] = DateTimeOffset.UtcNow + pause;
                        break;
                    }

                    if (result is not null)
                    {
                        await Task.Delay(times.Between, stop);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogError(ex, "Notice by {Channel} for user {User} failed", channel.Kind, user);
                }
            }
        }
    }

    /// <summary>Who has something waiting, longest wait first, so that one user's failures don't keep others waiting.</summary>
    private async Task<List<Guid>> DueAsync(NoticeKind kind, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        var now = DateTimeOffset.UtcNow;
        var telegram = kind == NoticeKind.Telegram;
        var before = now - (telegram ? times.TelegramEvery : times.MailEvery);
        var users = db.Users.Where(u => u.IsApproved && (u.LockoutEnd == null || u.LockoutEnd <= now));
        return telegram
            ? await db.NoticeSettings.Where(s => s.Telegram && (s.TelegramSentAt == null || s.TelegramSentAt <= before) && (s.TelegramRetryAt == null || s.TelegramRetryAt <= now)
                                                 && db.FollowNews.Any(n => n.UserId == s.UserId && n.TelegramPending) && users.Any(u => u.Id == s.UserId))
                .OrderBy(s => s.TelegramRetryAt ?? s.TelegramSentAt ?? DateTimeOffset.MinValue).Select(s => s.UserId).ToListAsync(ct)
            : await db.NoticeSettings.Where(s => s.Mail && (s.MailSentAt == null || s.MailSentAt <= before) && (s.MailRetryAt == null || s.MailRetryAt <= now)
                                                 && db.FollowNews.Any(n => n.UserId == s.UserId && n.MailPending) && users.Any(u => u.Id == s.UserId))
                .OrderBy(s => s.MailRetryAt ?? s.MailSentAt ?? DateTimeOffset.MinValue).Select(s => s.UserId).ToListAsync(ct);
    }

    /// <summary>Null when there was nothing to send after all.</summary>
    private async Task<NoticeResult?> SendAsync(INoticeChannel channel, Guid userId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<NopdsDbContext>();
        var telegram = channel.Kind == NoticeKind.Telegram;
        Notice notice;
        List<long> taken;
        DateTimeOffset? sentBefore;

        await using (var tx = await FollowService.LockAsync(db, userId, ct))
        {
            var settings = await db.NoticeSettings.FirstOrDefaultAsync(s => s.UserId == userId, ct);
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (settings is null || user is null || !user.CanSignIn(DateTimeOffset.UtcNow) || !(telegram ? settings.Telegram : settings.Mail))
            {
                return null;
            }

            var pending = db.FollowNews.Where(n => n.UserId == userId && (telegram ? n.TelegramPending : n.MailPending));
            var rows = await pending.OrderByDescending(n => n.Id).Select(n => new { n.Id, n.BookId }).ToListAsync(ct);
            await (telegram
                ? pending.ExecuteUpdateAsync(x => x.SetProperty(n => n.TelegramPending, false), ct)
                : pending.ExecuteUpdateAsync(x => x.SetProperty(n => n.MailPending, false), ct));
            taken = rows.Select(r => r.Id).ToList();
            var reachable = telegram
                ? user.TelegramUserId is not null
                : settings.MailAddress is { } address && !string.Equals(address, user.EReaderAddress, StringComparison.OrdinalIgnoreCase);

            // What the user may see now, not when the book was found.
            var catalog = sp.GetRequiredService<CatalogService>();
            var visibility = sp.GetRequiredService<FollowService>().NoticeScope(user, settings.Lang);
            var ids = rows.Select(r => r.BookId).ToList();
            var visible = reachable ? (await catalog.Visible(visibility).Where(b => ids.Contains(b.Id)).Select(b => b.Id).ToListAsync(ct)).ToHashSet() : [];
            var books = new List<BookSummary>();
            foreach (var id in ids.Where(visible.Contains).Take(MaxListed))
            {
                if (await catalog.BookAsync(visibility, id, ct) is { } book)
                {
                    books.Add(book);
                }
            }

            if (books.Count == 0)
            {
                await tx.CommitAsync(ct);
                return null;
            }

            sentBefore = telegram ? settings.TelegramSentAt : settings.MailSentAt;
            if (telegram)
            {
                settings.TelegramSentAt = DateTimeOffset.UtcNow;
            }
            else
            {
                settings.MailSentAt = DateTimeOffset.UtcNow;
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            notice = new Notice(user, settings, visibility.Lang, books, visible.Count);
        }

        NoticeResult result;
        try
        {
            result = await channel.SendAsync(notice, ct);
        }
        catch (Exception ex)
        {
            // Nobody knows whether it went out: not again.
            log.LogWarning(ex, "Notice by {Channel} for user {User} was interrupted", channel.Kind, userId);
            return new NoticeResult(NoticeOutcome.Refused);
        }

        await AfterAsync(db, telegram, userId, result, taken, sentBefore);
        return result;
    }

    private async Task AfterAsync(NopdsDbContext db, bool telegram, Guid userId, NoticeResult result, List<long> taken, DateTimeOffset? sentBefore)
    {
        // Not cancelled: this has to be written.
        var ct = CancellationToken.None;
        db.ChangeTracker.Clear();
        await using var tx = await FollowService.LockAsync(db, userId, ct);
        var settings = await db.NoticeSettings.FirstOrDefaultAsync(s => s.UserId == userId, ct);
        if (settings is null)
        {
            return;
        }

        var failures = telegram ? settings.TelegramFailures : settings.MailFailures;
        DateTimeOffset? retry = null;
        if (result.Outcome == NoticeOutcome.Failed)
        {
            var wait = TimeSpan.FromTicks(Math.Min(times.MaxRetry.Ticks, times.Retry.Ticks << Math.Min(failures, 10)));
            retry = DateTimeOffset.UtcNow + (result.Pause > wait ? result.Pause.Value : wait);
            failures++;
        }
        else
        {
            failures = 0;
        }

        if (telegram)
        {
            (settings.TelegramFailures, settings.TelegramRetryAt) = (failures, retry);
            if (result.Outcome == NoticeOutcome.Blocked)
            {
                (settings.Telegram, settings.TelegramBlocked) = (false, true);
            }
        }
        else
        {
            (settings.MailFailures, settings.MailRetryAt) = (failures, retry);
            if (result.Outcome == NoticeOutcome.Blocked)
            {
                settings.Mail = false;
            }
        }

        if (result.Outcome == NoticeOutcome.Failed)
        {
            // Unless the user switched it off meanwhile.
            var back = db.FollowNews.Where(n => n.UserId == userId && taken.Contains(n.Id));
            if (telegram)
            {
                settings.TelegramSentAt = sentBefore;
                await back.Where(_ => settings.Telegram).ExecuteUpdateAsync(x => x.SetProperty(n => n.TelegramPending, true), ct);
            }
            else
            {
                settings.MailSentAt = sentBefore;
                await back.Where(_ => settings.Mail).ExecuteUpdateAsync(x => x.SetProperty(n => n.MailPending, true), ct);
            }
        }
        else if (result.Outcome == NoticeOutcome.Blocked)
        {
            await DropPendingAsync(db, telegram ? NoticeKind.Telegram : NoticeKind.Mail, userId, ct);
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Nothing waits any more to be sent this way.</summary>
    public static Task DropPendingAsync(NopdsDbContext db, NoticeKind kind, Guid userId, CancellationToken ct) => kind == NoticeKind.Telegram
        ? db.FollowNews.Where(n => n.UserId == userId && n.TelegramPending).ExecuteUpdateAsync(x => x.SetProperty(n => n.TelegramPending, false), ct)
        : db.FollowNews.Where(n => n.UserId == userId && n.MailPending).ExecuteUpdateAsync(x => x.SetProperty(n => n.MailPending, false), ct);
}
