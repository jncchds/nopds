using Microsoft.EntityFrameworkCore;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Data;

namespace Nopds.Infrastructure.Reading;

public enum MarkResult
{
    Ok,

    /// <summary>No such mark in this book, or somebody else's.</summary>
    NotFound,
    Invalid,
    TooLong,
    TooMany,
}

/// <summary>A user's bookmarks and highlights. Callers check that the user may see the book.</summary>
public sealed class UserMarks(NopdsDbContext db)
{
    public Task<List<BookMark>> ListAsync(Guid userId, long bookId, CancellationToken ct = default) =>
        db.BookMarks.AsNoTracking().Where(m => m.UserId == userId && m.BookId == bookId)
            .OrderBy(m => m.Progress).ThenBy(m => m.Id).ToListAsync(ct);

    /// <summary>Adds a mark. A bookmark that is there already is returned as it is, so repeating a request is harmless.</summary>
    public async Task<(MarkResult Result, BookMark? Mark)> AddAsync(Guid userId, long bookId, BookMark mark, CancellationToken ct = default)
    {
        mark.Location = Clean(mark.Location)?.Trim() ?? "";
        (mark.Chapter, mark.Quote, mark.Before, mark.After, mark.Note) =
            (Clean(mark.Chapter), Clean(mark.Quote), Clean(mark.Before), Clean(mark.After), CleanNote(mark.Note));
        if (mark.Location.Length == 0 || !double.IsFinite(mark.Progress) || (mark.Kind == MarkKind.Highlight && string.IsNullOrWhiteSpace(mark.Quote)))
        {
            return (MarkResult.Invalid, null);
        }

        if (mark.Location.Length > BookMark.MaxLocation || mark.Chapter?.Length > BookMark.MaxChapter || mark.Quote?.Length > BookMark.MaxQuote
            || mark.Before?.Length > BookMark.MaxContext || mark.After?.Length > BookMark.MaxContext || mark.Note?.Length > BookMark.MaxNote)
        {
            return (MarkResult.TooLong, null);
        }

        await using var tx = await UserShelves.LockAsync(db, userId, ct);
        var own = db.BookMarks.Where(m => m.UserId == userId && m.BookId == bookId);
        if (mark.Kind == MarkKind.Bookmark
            && await own.AsNoTracking().FirstOrDefaultAsync(m => m.Kind == MarkKind.Bookmark && m.Location == mark.Location, ct) is { } existing)
        {
            return (MarkResult.Ok, existing);
        }

        if (await own.CountAsync(ct) >= BookMark.MaxPerBook)
        {
            return (MarkResult.TooMany, null);
        }

        (mark.UserId, mark.BookId) = (userId, bookId);
        mark.Progress = Math.Clamp(mark.Progress, 0, 1);
        mark.CreatedAt = mark.UpdatedAt = Now();
        db.BookMarks.Add(mark);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (MarkResult.Ok, mark);
    }

    /// <summary>Changes the color, the note, or both; null leaves it, an empty note removes it.</summary>
    public async Task<(MarkResult Result, BookMark? Mark)> EditAsync(Guid userId, long bookId, long id, MarkColor? color, string? note, CancellationToken ct = default)
    {
        if (await db.BookMarks.FirstOrDefaultAsync(m => m.Id == id && m.UserId == userId && m.BookId == bookId, ct) is not { } mark)
        {
            return (MarkResult.NotFound, null);
        }

        var clean = CleanNote(note);
        if (clean?.Length > BookMark.MaxNote)
        {
            return (MarkResult.TooLong, null);
        }

        mark.Color = color ?? mark.Color;
        mark.Note = note is null ? mark.Note : clean;
        mark.UpdatedAt = Now();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Deleted from another device meanwhile.
            return (MarkResult.NotFound, null);
        }

        return (MarkResult.Ok, mark);
    }

    public async Task<MarkResult> DeleteAsync(Guid userId, long bookId, long id, CancellationToken ct = default) =>
        await db.BookMarks.Where(m => m.Id == id && m.UserId == userId && m.BookId == bookId).ExecuteDeleteAsync(ct) > 0 ? MarkResult.Ok : MarkResult.NotFound;

    /// <summary>PostgreSQL cannot store NUL; other control characters only disturb. Line breaks and tabs stay.</summary>
    private static string? Clean(string? text)
    {
        if (text is null)
        {
            return null;
        }

        return text.Any(IsJunk) ? new string([.. text.Where(c => !IsJunk(c))]) : text;
        static bool IsJunk(char c) => char.IsControl(c) && c is not ('\n' or '\r' or '\t');
    }

    private static string? CleanNote(string? note) => Clean(note)?.ReplaceLineEndings("\n").Trim() is { Length: > 0 } clean ? clean : null;

    /// <summary>With the precision PostgreSQL keeps.</summary>
    private static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
