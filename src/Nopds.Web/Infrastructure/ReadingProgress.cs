using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Reading;

namespace Nopds.Web.Infrastructure;

/// <summary>
/// Reading positions from the web reader and KOReader. The newest position wins, whichever side it came from:
/// <list type="bullet">
/// <item>KOReader decides on the device whether to push, so its position is always taken.</item>
/// <item>The web reader names the position it started from; if another reader has moved on since, the save is
/// refused and the caller gets the newer position instead.</item>
/// </list>
/// Saved positions also move the book's status along (<see cref="ReadingStatusRules"/>).
/// Callers check that the user may see the book.
/// </summary>
public sealed partial class ReadingProgress(NopdsDbContext db, CatalogService catalog)
{
    public const string WebDevice = ".NET OPDS";
    private const string WebDeviceId = "nopds-web";
    private const int MaxLocation = 2048;

    /// <summary>Fraction that counts as the end of the book.</summary>
    private const double End = 0.999;

    /// <param name="Location">Web reader location (EPUB CFI, or the page of a PDF), when the position came from the web.</param>
    /// <param name="KoreaderPosition">KOReader's own position string, when the position came from KOReader.</param>
    /// <param name="UpdatedAt">When the position was saved; null when the book was only opened or downloaded.</param>
    public sealed record Position(string? Location, string? KoreaderPosition, double Progress, bool Finished, DateTimeOffset? UpdatedAt);

    /// <param name="Session">Identifies one open web reader: its own saves never conflict with each other.</param>
    /// <param name="Base"><see cref="Position.UpdatedAt"/> of the position that reader last knew.</param>
    /// <param name="KoreaderPosition">The same position for KOReader; null when it cannot be expressed.</param>
    /// <param name="Age">How long ago the page was turned; a save may arrive late, after a failed attempt.</param>
    public sealed record WebUpdate(string? Location, double? Progress, bool? Finished, string? Session, DateTimeOffset? Base, string? KoreaderPosition, TimeSpan Age = default);

    public async Task<Position?> GetAsync(Guid userId, long bookId, CancellationToken ct)
    {
        var state = await db.ReadingStates.AsNoTracking().FirstOrDefaultAsync(r => r.UserId == userId && r.BookId == bookId, ct);
        return Newest(state, await KoreaderAsync(userId, await HashAsync(bookId, ct), ct));
    }

    /// <summary>Saves a position from the web reader. <c>Saved</c> is false when a newer one from elsewhere was kept.</summary>
    public async Task<(bool Saved, Position Current)> SaveWebAsync(Guid userId, long bookId, WebUpdate update, CancellationToken ct)
    {
        await using var tx = await UserShelves.LockAsync(db, userId, ct);
        var book = await db.Books.Where(b => b.Id == bookId).Select(b => new { b.Format, b.KoreaderHash }).FirstAsync(ct);
        var state = await db.ReadingStates.FirstOrDefaultAsync(r => r.UserId == userId && r.BookId == bookId, ct);
        var koreader = await KoreaderAsync(userId, book.KoreaderHash, ct);

        if (update.Session is { } session && Newest(state, koreader) is { UpdatedAt: { } latest } newest
            && latest > (update.Base ?? DateTimeOffset.MinValue)
            && !(state?.ProgressUpdatedAt == latest && state.ProgressSession == session))
        {
            return (false, newest);
        }

        var now = Now();
        var known = Newest(state, koreader);
        var hasPosition = update.Location is not null || update.Progress is not null;
        var atEnd = update.Finished == true || (hasPosition && update.Progress >= End);
        if (hasPosition || atEnd)
        {
            var status = await db.BookStatuses.FirstOrDefaultAsync(s => s.UserId == userId && s.BookId == bookId, ct);
            ApplyStatus(status, userId, bookId, now, new ReadingMove(
                known is { UpdatedAt: not null } ? known.Progress : null,
                known?.Finished == true,
                Math.Clamp(update.Progress ?? known?.Progress ?? 0, 0, 1),
                atEnd,
                SamePlace: !atEnd && update.Location is not null && update.Location == known?.Location,
                SameReader: update.Session is not null && known?.UpdatedAt == state?.ProgressUpdatedAt && state?.ProgressSession == update.Session,
                BeforeStatus: status is not null && now - update.Age < status.ChangedAt));
        }

        if (state is null)
        {
            state = new ReadingState { UserId = userId, BookId = bookId, AddedAt = now };
            db.ReadingStates.Add(state);
        }

        if (hasPosition)
        {
            state.Location = update.Location is { Length: <= MaxLocation } ? update.Location : null;
            state.Progress = Math.Clamp(update.Progress ?? state.Progress, 0, 1);
            state.ProgressUpdatedAt = now;
            state.ProgressSession = update.Session;

            // KOReader jumps to the string, not to the percentage, so a position without a usable string stays here.
            if (book.KoreaderHash is not null && IsKoreaderPosition(book.Format, update.KoreaderPosition))
            {
                SetKoreader(koreader, userId, book.KoreaderHash!, update.KoreaderPosition!, state.Progress, WebDevice, WebDeviceId, now);
            }
        }

        state.Finished = atEnd || (!hasPosition && update.Finished != false && state.Finished);
        state.LastOpenedAt = now;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (true, new Position(state.Location, null, state.Progress, state.Finished, state.ProgressUpdatedAt));
    }

    /// <summary>Saves a position KOReader pushed and mirrors it to the matching books the user can see.</summary>
    public async Task<DateTimeOffset> SaveKoreaderAsync(
        Scope scope, Guid userId, string document, string position, double percentage, string? device, string? deviceId, CancellationToken ct)
    {
        await using var tx = await UserShelves.LockAsync(db, userId, ct);
        var now = Now();
        percentage = Math.Clamp(percentage, 0, 1);
        var koreader = await KoreaderAsync(userId, document, ct);
        var samePlace = koreader is not null && (koreader.Progress == position || ReadingStatusRules.SameProgress(koreader.Percentage, percentage));

        // Copies of one file share the hash. Update every copy the user has a history or status for; with none, add one.
        var visible = await catalog.BooksByKoreaderHashAsync(scope, document, ct);
        var states = await db.ReadingStates.Where(r => r.UserId == userId && visible.Contains(r.BookId)).ToListAsync(ct);
        var statuses = await db.BookStatuses.Where(s => s.UserId == userId && visible.Contains(s.BookId)).ToListAsync(ct);
        var targets = states.Select(r => r.BookId).Union(statuses.Where(s => s.Status != ReadingStatus.None).Select(s => s.BookId)).ToList();
        foreach (var bookId in targets.Count > 0 ? targets : [.. visible.Take(1)])
        {
            var state = states.FirstOrDefault(r => r.BookId == bookId);
            var known = Newest(state, koreader);
            ApplyStatus(statuses.FirstOrDefault(s => s.BookId == bookId), userId, bookId, now, new ReadingMove(
                known is { UpdatedAt: not null } ? known.Progress : null, known?.Finished == true, percentage, percentage >= End, samePlace, FromKoreader: true));

            if (state is null)
            {
                state = new ReadingState { UserId = userId, BookId = bookId, AddedAt = now };
                db.ReadingStates.Add(state);
            }

            state.Location = null;
            state.Progress = percentage;
            state.ProgressUpdatedAt = now;
            state.ProgressSession = null;
            state.LastOpenedAt = now;
            state.Finished = percentage >= End;
        }

        // After the loop, which compares with the position KOReader had before.
        SetKoreader(koreader, userId, document, position, percentage, device, deviceId, now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return now;
    }

    /// <summary>
    /// A position as KOReader writes it. EPUB: /body/DocFragment[n]/body/…, ending in an element or a text offset.
    /// PDF: the page number. False for formats whose positions the web reader cannot express.
    /// </summary>
    public static bool IsKoreaderPosition(string format, string? position) => position is { Length: <= MaxLocation } && format switch
    {
        "epub" or "kepub" => KoreaderPositionRegex().IsMatch(position),
        "pdf" => PageNumberRegex().IsMatch(position),
        _ => false,
    };

    [GeneratedRegex(@"\A[1-9][0-9]{0,5}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PageNumberRegex();

    [GeneratedRegex(@"\A/body/DocFragment\[[1-9][0-9]{0,5}\]/body(/[a-z][a-z0-9_-]*\[[1-9][0-9]{0,5}\])*(/text\(\)\[[1-9][0-9]{0,5}\]\.[0-9]{1,6})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex KoreaderPositionRegex();

    private static Position? Newest(ReadingState? state, KoreaderProgress? koreader)
    {
        // Equal times: one save written to both sides. It came from KOReader when it left no web location.
        var useKoreader = koreader is not null
                          && (state?.ProgressUpdatedAt is not { } at || koreader.UpdatedAt > at || (koreader.UpdatedAt == at && state.Location is null));
        if (useKoreader)
        {
            return new Position(null, koreader!.Progress, koreader.Percentage, koreader.Percentage >= End, koreader.UpdatedAt);
        }

        return state is null ? null : new Position(state.Location, null, state.Progress, state.Finished, state.ProgressUpdatedAt);
    }

    /// <summary>Moves the status along with the reading; <paramref name="row"/> is null when the user has none for the book.</summary>
    private void ApplyStatus(BookStatus? row, Guid userId, long bookId, DateTimeOffset now, ReadingMove move)
    {
        var (status, byHand) = ReadingStatusRules.After(row?.Status ?? ReadingStatus.None, row?.ByHand ?? false, move);
        if (row is null)
        {
            if (status == ReadingStatus.None)
            {
                return;
            }

            row = new BookStatus { UserId = userId, BookId = bookId };
            db.BookStatuses.Add(row);
        }

        if (row.Status != status)
        {
            row.Status = status;
            row.ChangedAt = now;
        }

        row.ByHand = byHand;
    }

    private Task<string?> HashAsync(long bookId, CancellationToken ct) =>
        db.Books.Where(b => b.Id == bookId).Select(b => b.KoreaderHash).FirstOrDefaultAsync(ct);

    private async Task<KoreaderProgress?> KoreaderAsync(Guid userId, string? document, CancellationToken ct) =>
        document is null ? null : await db.KoreaderProgress.FirstOrDefaultAsync(k => k.UserId == userId && k.Document == document, ct);

    private void SetKoreader(KoreaderProgress? row, Guid userId, string document, string position, double percentage, string? device, string? deviceId, DateTimeOffset now)
    {
        if (row is null)
        {
            row = new KoreaderProgress { UserId = userId, Document = document, Progress = position };
            db.KoreaderProgress.Add(row);
        }

        row.Progress = Cut(position, 2048)!;
        row.Percentage = percentage;
        row.Device = Cut(device, 128);
        row.DeviceId = Cut(deviceId, 128);
        row.UpdatedAt = now;
    }

    private static string? Cut(string? value, int max) => value?.Length > max ? value[..max] : value;

    /// <summary>The current time at PostgreSQL's precision, so times compare equal after a round trip.</summary>
    private static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
