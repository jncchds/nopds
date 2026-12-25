using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Nopds.Domain.Entities;
using Nopds.Domain.Text;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Identity;
using Nopds.Infrastructure.Settings;
using Nopds.Infrastructure.Uploads;

namespace Nopds.Infrastructure.Follows;

public enum FollowResult
{
    Ok,

    /// <summary>No such author or series among the books the user may see.</summary>
    NotFound,
    TooMany,
}

/// <param name="Target">Id of the author or series; null while the user sees no book of it.</param>
/// <param name="Books">Books the user sees; duplicates count once when the user hides them.</param>
public sealed record FollowInfo(long Id, FollowKind Kind, string Name, long? Target, int Books);

/// <param name="UpTo">Send it back when the user has seen the books, so that books found meanwhile stay unseen.</param>
/// <param name="Books">Ids of the books, the newest first; at most <see cref="FollowService.MaxUnseenIds"/>.</param>
public sealed record UnseenNews(int Count, long UpTo, IReadOnlyList<long> Books);

/// <summary>
/// What users follow, and which books are new for them. <see cref="FindNewsAsync"/> compares the catalog with what a user already
/// knows, so it can run at any time, any number of times: scans know nothing about it, and a crash loses nothing.
/// <para>
/// New is a book that came into the catalog after the follow started, that the user may see, and that is no other copy of a book
/// the user has heard of. A book that gets the followed name later is no news when that comes from its file (changed or read
/// again); when somebody corrected it by hand it is, for <see cref="RecentDays"/> days after the book was added. The same number
/// of days counts for a book that was hidden from the user at first, e.g. a private upload that was made public.
/// </para>
/// </summary>
public sealed class FollowService(NopdsDbContext db, CatalogService catalog, SettingsStore settings, UploadLibrary uploads)
{
    public const int RecentDays = 7;
    public const int MaxUnseenIds = 500;

    /// <summary>How long new books stay on the list.</summary>
    public const int NewsDays = 90;

    /// <summary>Notices that could not be sent for so long, e.g. because the bot is off, are no news any more.</summary>
    public const int PendingDays = 30;

    /// <summary>Books are written some time after they were read; long enough for a batch of slow files.</summary>
    private static readonly TimeSpan CheckMargin = TimeSpan.FromHours(1);

    private static readonly TimeSpan FollowMargin = TimeSpan.FromMinutes(10);

    private const int Batch = 2000;

    /// <summary>One change per user at a time to follows, news and notices.</summary>
    public static async Task<IDbContextTransaction> LockAsync(NopdsDbContext db, Guid userId, CancellationToken ct)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"follow:" + userId}, 0))", ct);
        return tx;
    }

    /// <summary>
    /// What a user is told about without asking. Admins may open private uploads of others, but are not sent them: a private book
    /// is announced to its owner only.
    /// </summary>
    public Scope NoticeScope(AppUser user, string? lang = null) => new(user.IsAdmin ? null : uploads.Extend(user.AllowedLibraryIds), null, false,
        settings.Current.PreferredFormats, UiLanguages.Match(user.UiLanguage) ?? UiLanguages.Match(lang) ?? UiLanguages.Default, user.Id);

    // ------------------------------------------------------------------ follows

    /// <summary>Follows an author or a series; following twice is fine.</summary>
    public async Task<(FollowResult Result, long Id)> FollowAsync(Scope scope, FollowKind kind, long target, CancellationToken ct = default)
    {
        if (scope.UserId is not { } userId || await TargetAsync(scope, kind, target, ct) is not { } name)
        {
            return (FollowResult.NotFound, 0);
        }

        await using var tx = await LockAsync(db, userId, ct);
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
        {
            return (FollowResult.NotFound, 0);
        }

        if (await FindAsync(userId, kind, target, ct) is { } existing)
        {
            return (FollowResult.Ok, existing);
        }

        if (await db.Follows.CountAsync(f => f.UserId == userId, ct) >= Follow.MaxPerUser)
        {
            return (FollowResult.TooMany, 0);
        }

        var now = DateTimeOffset.UtcNow;
        var follow = new Follow { UserId = userId, Kind = kind, Key = name.Key, Name = name.Name, CreatedAt = now, CheckedAt = now };
        db.Follows.Add(follow);
        await db.SaveChangesAsync(ct);

        // All that is there now is known.
        while (await CompareAsync(user, follow.Id, now, ct))
        {
        }

        await tx.CommitAsync(ct);
        return (FollowResult.Ok, follow.Id);
    }

    private sealed record NameOf(string Key, string Name);

    private async Task<NameOf?> TargetAsync(Scope scope, FollowKind kind, long id, CancellationToken ct)
    {
        if (kind == FollowKind.Author)
        {
            return await catalog.AuthorAsync(scope, id, ct) is null ? null
                : await db.Authors.Where(a => a.Id == id).Select(a => new NameOf(a.SearchName, a.FullName)).FirstOrDefaultAsync(ct);
        }

        return await catalog.SeriesNameAsync(scope, id, ct) is null ? null
            : await db.Series.Where(s => s.Id == id).Select(s => new NameOf(s.SearchName, s.Name)).FirstOrDefaultAsync(ct);
    }

    /// <summary>The user's follow of this author or series, if any.</summary>
    public Task<long?> FindAsync(Guid userId, FollowKind kind, long target, CancellationToken ct = default) =>
        db.Follows.Where(f => f.UserId == userId && f.Kind == kind
                              && (kind == FollowKind.Author ? db.Authors.Any(a => a.Id == target && a.SearchName == f.Key) : db.Series.Any(s => s.Id == target && s.SearchName == f.Key)))
            .Select(f => (long?)f.Id).FirstOrDefaultAsync(ct);

    /// <summary>Ends a follow; its new books leave the list, unless another follow has them too. False when there is no such follow of the user.</summary>
    public async Task<bool> UnfollowAsync(Guid userId, long id, CancellationToken ct = default)
    {
        await using var tx = await LockAsync(db, userId, ct);
        if (!await db.Follows.AnyAsync(f => f.Id == id && f.UserId == userId, ct))
        {
            return false;
        }

        var others = db.Follows.Where(f => f.UserId == userId && f.Id != id).Select(f => f.Id);
        await db.FollowNews.Where(n => n.UserId == userId && db.FollowKnown.Any(k => k.FollowId == id && k.BookId == n.BookId)
                                       && !db.FollowKnown.Any(k => others.Contains(k.FollowId) && k.BookId == n.BookId)).ExecuteDeleteAsync(ct);
        await db.Follows.Where(f => f.Id == id).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<FollowInfo>> ListAsync(Scope scope, CancellationToken ct = default)
    {
        if (scope.UserId is not { } userId)
        {
            return [];
        }

        var follows = await db.Follows.AsNoTracking().Where(f => f.UserId == userId).ToListAsync(ct);
        var linked = from l in Links(userId)
                     join b in catalog.Visible(scope) on l.BookId equals b.Id
                     select new { l.FollowId, Counted = scope.HideDuplicates ? b.DupGroupKey : b.Id };
        var counts = await linked.GroupBy(x => x.FollowId).Select(g => new { g.Key, Count = g.Select(x => x.Counted).Distinct().Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var authors = await (from f in db.Follows
                             join a in db.Authors on f.Key equals a.SearchName
                             where f.UserId == userId && f.Kind == FollowKind.Author
                             select new { Follow = f.Id, a.Id, Name = a.FullName }).ToDictionaryAsync(x => x.Follow, ct);
        var series = await (from f in db.Follows
                            join s in db.Series on f.Key equals s.SearchName
                            where f.UserId == userId && f.Kind == FollowKind.Series
                            select new { Follow = f.Id, s.Id, s.Name }).ToDictionaryAsync(x => x.Follow, ct);
        return follows.OrderBy(f => f.Key, StringComparer.Ordinal).ThenBy(f => f.Id).Select(f =>
        {
            // The name as spelled now may come from books the user can't see.
            var row = counts.ContainsKey(f.Id) ? (f.Kind == FollowKind.Author ? authors : series).GetValueOrDefault(f.Id) : null;
            return new FollowInfo(f.Id, f.Kind, row?.Name ?? f.Name, row?.Id, counts.GetValueOrDefault(f.Id));
        }).ToList();
    }

    /// <summary>
    /// An edit replaced one name by another, and no book has the old one any more: probably the author or series was renamed, so
    /// its followers follow the new name too. They keep the old one, as the book may just have had the wrong author. Only those who
    /// can see the edited book, as others must not learn its new name.
    /// </summary>
    public async Task RenamedAsync(FollowKind kind, string from, string to, long bookId, CancellationToken ct = default)
    {
        var name = kind == FollowKind.Author
            ? await db.Authors.Where(a => a.SearchName == to).Select(a => a.FullName).FirstOrDefaultAsync(ct)
            : await db.Series.Where(s => s.SearchName == to).Select(s => s.Name).FirstOrDefaultAsync(ct);
        var used = kind == FollowKind.Author
            ? await db.BookAuthors.AnyAsync(x => x.Author!.SearchName == from && x.Book!.DeletedAt == null, ct)
            : await db.BookSeries.AnyAsync(x => x.Series!.SearchName == from && x.Book!.DeletedAt == null, ct);
        if (name is null || used)
        {
            return;
        }

        foreach (var user in await db.Users.AsNoTracking().Where(u => db.Follows.Any(f => f.UserId == u.Id && f.Kind == kind && f.Key == from)).ToListAsync(ct))
        {
            if (!await catalog.CanSeeBookAsync(NoticeScope(user), bookId, ct))
            {
                continue;
            }

            await using var tx = await LockAsync(db, user.Id, ct);
            var follows = await db.Follows.AsNoTracking().Where(f => f.UserId == user.Id && f.Kind == kind && (f.Key == from || f.Key == to)).ToListAsync(ct);
            if (follows.FirstOrDefault(f => f.Key == from) is not { } old)
            {
                continue;
            }

            var other = follows.FirstOrDefault(f => f.Key == to);
            if (other is null)
            {
                other = new Follow { UserId = user.Id, Kind = kind, Key = to, Name = name, CreatedAt = old.CreatedAt, CheckedAt = old.CheckedAt };
                db.Follows.Add(other);
                await db.SaveChangesAsync(ct);
            }

            // The books are the same ones, so they are no news under the new name.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO follow_known (follow_id, book_id, work, content_key, state)
                SELECT {other.Id}, book_id, work, content_key, state FROM follow_known WHERE follow_id = {old.Id}
                ON CONFLICT DO NOTHING
                """, ct);
            await tx.CommitAsync(ct);
        }
    }

    // ------------------------------------------------------------------ news

    public Task<List<Guid>> FollowersAsync(CancellationToken ct = default) => db.Follows.Select(f => f.UserId).Distinct().ToListAsync(ct);

    /// <summary>Finds the user's new books since the last time and marks them to be sent.</summary>
    public async Task FindNewsAsync(Guid userId, CancellationToken ct = default)
    {
        var started = DateTimeOffset.UtcNow;
        for (var more = true; more;)
        {
            db.ChangeTracker.Clear();
            await using var tx = await LockAsync(db, userId, ct);
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user is null)
            {
                return;
            }

            more = await CompareAsync(user, null, started, ct);
            if (!more)
            {
                await db.Follows.Where(f => f.UserId == userId && f.CheckedAt < started).ExecuteUpdateAsync(x => x.SetProperty(f => f.CheckedAt, started), ct);
            }

            await tx.CommitAsync(ct);
        }
    }

    private sealed class Link
    {
        public long FollowId { get; init; }
        public long BookId { get; init; }
    }

    private sealed class Candidate
    {
        public long FollowId { get; init; }
        public long BookId { get; init; }
        public long Work { get; init; }
        public string? ContentKey { get; init; }
        public required string Format { get; init; }
        public DateTimeOffset RegisteredAt { get; init; }
        public DateTimeOffset FollowedAt { get; init; }
        public DateTimeOffset CheckedAt { get; init; }

        /// <summary>Somebody corrected the authors or the series by hand.</summary>
        public bool Edited { get; init; }
    }

    /// <summary>The books, also missing ones, that have a name the user follows.</summary>
    private IQueryable<Link> Links(Guid userId) =>
        (from f in db.Follows
         join a in db.Authors on f.Key equals a.SearchName
         join x in db.BookAuthors on a.Id equals x.AuthorId
         where f.UserId == userId && f.Kind == FollowKind.Author
         select new Link { FollowId = f.Id, BookId = x.BookId })
        .Concat(from f in db.Follows
                join s in db.Series on f.Key equals s.SearchName
                join x in db.BookSeries on s.Id equals x.SeriesId
                where f.UserId == userId && f.Kind == FollowKind.Series
                select new Link { FollowId = f.Id, BookId = x.BookId });

    /// <summary>Looks at some books that are not known yet, or were hidden and are visible now. Returns whether there may be more.</summary>
    /// <param name="first">A follow that has just started: all its books are known.</param>
    private async Task<bool> CompareAsync(AppUser user, long? first, DateTimeOffset now, CancellationToken ct)
    {
        const EditedFields names = EditedFields.Authors | EditedFields.Series;
        var visible = catalog.Visible(NoticeScope(user));
        var userId = user.Id;
        var follows = db.Follows.Where(f => f.UserId == userId).Select(f => f.Id);
        var candidates = await (
            from l in Links(userId)
            join b in db.Books on l.BookId equals b.Id
            join f in db.Follows on l.FollowId equals f.Id
            where b.DeletedAt == null && (first == null || f.Id == first)
                  && (!db.FollowKnown.Any(k => k.FollowId == f.Id && k.BookId == b.Id && k.Work == b.DupGroupKey)
                      || (first == null && db.FollowKnown.Any(k => k.FollowId == f.Id && k.BookId == b.Id && k.Work == b.DupGroupKey && k.State != KnownState.Heard)
                          && visible.Any(v => v.Id == b.Id)))
            orderby b.Id, f.Id
            select new Candidate
            {
                FollowId = f.Id, BookId = b.Id, Work = b.DupGroupKey, ContentKey = b.KoreaderHash, Format = b.Format, RegisteredAt = b.RegisteredAt,
                FollowedAt = f.CreatedAt, CheckedAt = f.CheckedAt,
                Edited = db.BookEdits.Any(e => e.LibraryId == b.LibraryId && e.RelPath == b.RelPath && e.EntryName == b.EntryName && (e.Fields & names) != 0),
            }).Take(Batch).ToListAsync(ct);
        if (candidates.Count == 0)
        {
            return false;
        }

        var ids = candidates.Select(c => c.BookId).Distinct().ToList();
        var works = candidates.Select(c => c.Work).Distinct().ToList();
        var contents = candidates.Where(c => c.ContentKey is not null).Select(c => c.ContentKey!).Distinct().ToList();
        var seen = (await visible.Where(b => ids.Contains(b.Id)).Select(b => b.Id).ToListAsync(ct)).ToHashSet();
        var known = await db.FollowKnown.Where(k => follows.Contains(k.FollowId)
                                                    && (ids.Contains(k.BookId) || works.Contains(k.Work) || (k.ContentKey != null && contents.Contains(k.ContentKey)))).ToListAsync(ct);
        var knownIds = known.Select(k => k.BookId).Distinct().ToList();
        var news = await db.FollowNews.Where(n => n.UserId == userId && (works.Contains(n.Work) || knownIds.Contains(n.BookId))).ToListAsync(ct);
        var newsIds = news.Select(n => n.BookId).ToList();
        var newsSeen = (await visible.Where(b => newsIds.Contains(b.Id)).Select(b => b.Id).ToListAsync(ct)).ToHashSet();

        var heard = known.Where(k => k.State == KnownState.Heard).ToList();
        var heardBooks = heard.Select(k => k.BookId).ToHashSet();
        var heardWorks = heard.Select(k => k.Work).Concat(news.Select(n => n.Work)).ToHashSet();
        var heardContents = heard.Where(k => k.ContentKey is not null).Select(k => k.ContentKey!).ToHashSet();
        var hidden = known.Where(k => k.State != KnownState.Heard).ToLookup(k => k.BookId);

        var channels = await db.NoticeSettings.AsNoTracking().FirstOrDefaultAsync(n => n.UserId == userId, ct);
        var recent = now.AddDays(-RecentDays);
        var formats = settings.Current.PreferredFormats;
        foreach (var c in candidates.OrderBy(c => Array.IndexOf(formats, c.Format) is var i and >= 0 ? i : int.MaxValue).ThenBy(c => c.BookId).ThenBy(c => c.FollowId))
        {
            var before = hidden[c.BookId].ToList();
            var isNew = first is null && (before.Count > 0
                ? before.Any(k => k.State == KnownState.HiddenNew) && (!seen.Contains(c.BookId) || c.RegisteredAt > recent)
                : c.RegisteredAt > c.FollowedAt - FollowMargin && (c.RegisteredAt > c.CheckedAt - CheckMargin || (c.Edited && c.RegisteredAt > recent)));

            var state = KnownState.Heard;
            if (heardBooks.Contains(c.BookId))
            {
                // Renamed, changed or read again, or found through another follow.
            }
            else if (!seen.Contains(c.BookId))
            {
                state = isNew ? KnownState.HiddenNew : KnownState.HiddenOld;
            }
            else
            {
                if (heardWorks.Contains(c.Work) || (c.ContentKey is not null && heardContents.Contains(c.ContentKey)))
                {
                    // Another copy. If the file has moved, the list shows the book at its new place.
                    var olds = heard.Where(k => k.Work == c.Work || (k.ContentKey is not null && k.ContentKey == c.ContentKey)).Select(k => k.BookId).ToHashSet();
                    foreach (var n in news.Where(n => (n.Work == c.Work || olds.Contains(n.BookId)) && !newsSeen.Contains(n.BookId)))
                    {
                        n.BookId = c.BookId;
                        newsSeen.Add(c.BookId);
                    }
                }
                else if (isNew)
                {
                    db.FollowNews.Add(new FollowNews
                    {
                        UserId = userId, BookId = c.BookId, Work = c.Work, FoundAt = now,
                        TelegramPending = channels?.Telegram == true && user.TelegramUserId is not null,
                        MailPending = channels is { Mail: true, MailAddress: not null },
                    });
                }

                heardBooks.Add(c.BookId);
                heardWorks.Add(c.Work);
                if (c.ContentKey is not null)
                {
                    heardContents.Add(c.ContentKey);
                }
            }

            Remember(c, state, known);
        }

        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return candidates.Count == Batch;
    }

    private void Remember(Candidate c, KnownState state, List<FollowKnown> known)
    {
        var rows = known.Where(k => k.FollowId == c.FollowId && k.BookId == c.BookId).ToList();
        db.FollowKnown.RemoveRange(rows.Where(k => k.Work != c.Work && k.State != KnownState.Heard));
        if (rows.FirstOrDefault(k => k.Work == c.Work) is { } row)
        {
            row.State = state;
            row.ContentKey = c.ContentKey;
        }
        else
        {
            db.FollowKnown.Add(new FollowKnown { FollowId = c.FollowId, BookId = c.BookId, Work = c.Work, ContentKey = c.ContentKey, State = state });
        }
    }

    public async Task<UnseenNews> UnseenAsync(Scope scope, CancellationToken ct = default)
    {
        if (scope.UserId is not { } userId)
        {
            return new UnseenNews(0, 0, []);
        }

        var seen = await db.NoticeSettings.Where(s => s.UserId == userId).Select(s => s.SeenUpTo).FirstOrDefaultAsync(ct);
        var unseen = from n in db.FollowNews
                     join b in catalog.Visible(scope) on n.BookId equals b.Id
                     where n.UserId == userId && n.Id > seen
                     select new { n.Id, n.BookId };
        var newest = await unseen.OrderByDescending(n => n.Id).Take(MaxUnseenIds).ToListAsync(ct);
        return newest.Count == 0
            ? new UnseenNews(0, seen, [])
            : new UnseenNews(newest.Count < MaxUnseenIds ? newest.Count : await unseen.CountAsync(ct), newest[0].Id, newest.Select(n => n.BookId).ToList());
    }

    public async Task SeenAsync(Guid userId, long upTo, CancellationToken ct = default)
    {
        await using var tx = await LockAsync(db, userId, ct);

        // Not further than there are books, or future ones would count as seen.
        upTo = Math.Min(upTo, await db.FollowNews.Where(n => n.UserId == userId).MaxAsync(n => (long?)n.Id, ct) ?? 0);
        var row = await SettingsOfAsync(db, userId, ct);
        if (upTo > row.SeenUpTo)
        {
            row.SeenUpTo = upTo;
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    /// <summary>The user's row, to be changed under <see cref="LockAsync"/>; a new one when there is none yet.</summary>
    public static async Task<NoticeSettings> SettingsOfAsync(NopdsDbContext db, Guid userId, CancellationToken ct)
    {
        var row = await db.NoticeSettings.FirstOrDefaultAsync(s => s.UserId == userId, ct);
        if (row is null)
        {
            row = new NoticeSettings { UserId = userId };
            db.NoticeSettings.Add(row);
        }

        return row;
    }

    /// <summary>Forgets old news, and notices that could not be sent for a long time.</summary>
    public async Task CleanUpAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        await db.FollowNews.Where(n => n.FoundAt < now.AddDays(-NewsDays)).ExecuteDeleteAsync(ct);
        await db.FollowNews.Where(n => n.FoundAt < now.AddDays(-PendingDays) && (n.TelegramPending || n.MailPending))
            .ExecuteUpdateAsync(x => x.SetProperty(n => n.TelegramPending, false).SetProperty(n => n.MailPending, false), ct);
    }
}
