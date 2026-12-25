using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;

namespace Nopds.Web.Infrastructure;

/// <summary>
/// Reading positions from the web reader and KOReader. The newest position wins, whichever side it came from:
/// <list type="bullet">
/// <item>KOReader decides on the device whether to push, so its position is always taken.</item>
/// <item>The web reader names the position it started from; if another reader has moved on since, the save is
/// refused and the caller gets the newer position instead.</item>
/// </list>
/// Callers check that the user may see the book.
/// </summary>
public sealed partial class ReadingProgress(NopdsDbContext db, CatalogService catalog)
{
    public const string WebDevice = ".NET OPDS";
    private const string WebDeviceId = "nopds-web";
    private const int MaxLocation = 2048;

    /// <param name="Location">Web reader location (EPUB CFI, or the page of a PDF), when the position came from the web.</param>
    /// <param name="KoreaderPosition">KOReader's own position string, when the position came from KOReader.</param>
    /// <param name="UpdatedAt">When the position was saved; null when the book was only opened or downloaded.</param>
    public sealed record Position(string? Location, string? KoreaderPosition, double Progress, bool Finished, DateTimeOffset? UpdatedAt);

    /// <param name="Session">Identifies one open web reader: its own saves never conflict with each other.</param>
    /// <param name="Base"><see cref="Position.UpdatedAt"/> of the position that reader last knew.</param>
    /// <param name="KoreaderPosition">The same position for KOReader; null when it cannot be expressed.</param>
    public sealed record WebUpdate(string? Location, double? Progress, bool? Finished, string? Session, DateTimeOffset? Base, string? KoreaderPosition);

    public async Task<Position?> GetAsync(Guid userId, long bookId, CancellationToken ct)
    {
        var state = await db.ReadingStates.AsNoTracking().FirstOrDefaultAsync(r => r.UserId == userId && r.BookId == bookId, ct);
        return Newest(state, await KoreaderAsync(userId, await HashAsync(bookId, ct), ct));
    }

    /// <summary>Saves a position from the web reader. <c>Saved</c> is false when a newer one from elsewhere was kept.</summary>
    public async Task<(bool Saved, Position Current)> SaveWebAsync(Guid userId, long bookId, WebUpdate update, CancellationToken ct)
    {
        await using var tx = await LockAsync(userId, ct);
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
        if (state is null)
        {
            state = new ReadingState { UserId = userId, BookId = bookId, AddedAt = now };
            db.ReadingStates.Add(state);
        }

        if (update.Location is not null || update.Progress is not null)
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

        state.Finished = update.Finished ?? state.Finished;
        state.LastOpenedAt = now;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (true, new Position(state.Location, null, state.Progress, state.Finished, state.ProgressUpdatedAt));
    }

    /// <summary>Saves a position KOReader pushed and mirrors it to the matching books the user can see.</summary>
    public async Task<DateTimeOffset> SaveKoreaderAsync(
        Scope scope, Guid userId, string document, string position, double percentage, string? device, string? deviceId, CancellationToken ct)
    {
        await using var tx = await LockAsync(userId, ct);
        var now = Now();
        percentage = Math.Clamp(percentage, 0, 1);
        SetKoreader(await KoreaderAsync(userId, document, ct), userId, document, position, percentage, device, deviceId, now);

        // Copies of one file share the hash. Update every copy already on the user's shelf; with none there, add one.
        var visible = await catalog.BooksByKoreaderHashAsync(scope, document, ct);
        var states = await db.ReadingStates.Where(r => r.UserId == userId && visible.Contains(r.BookId)).ToListAsync(ct);
        if (states.Count == 0 && visible.Length > 0)
        {
            var added = new ReadingState { UserId = userId, BookId = visible[0], AddedAt = now };
            db.ReadingStates.Add(added);
            states.Add(added);
        }

        foreach (var state in states)
        {
            state.Location = null;
            state.Progress = percentage;
            state.ProgressUpdatedAt = now;
            state.ProgressSession = null;
            state.LastOpenedAt = now;
            state.Finished = state.Finished || percentage >= 0.999;
        }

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
            return new Position(null, koreader!.Progress, koreader.Percentage, koreader.Percentage >= 0.999 || state?.Finished == true, koreader.UpdatedAt);
        }

        return state is null ? null : new Position(state.Location, null, state.Progress, state.Finished, state.ProgressUpdatedAt);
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

    /// <summary>One save per user at a time, so the check for a newer position and the write belong together.</summary>
    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> LockAsync(Guid userId, CancellationToken ct)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"progress:" + userId}, 0))", ct);
        return tx;
    }

    /// <summary>The current time at PostgreSQL's precision, so times compare equal after a round trip.</summary>
    private static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
