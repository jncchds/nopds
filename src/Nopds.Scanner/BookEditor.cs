using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nopds.Domain.Entities;
using Nopds.Formats.Covers;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Follows;
using Nopds.Infrastructure.Genres;

namespace Nopds.Scanner;

/// <summary>A book's fields as they are, as the file has them, and which of them somebody edited.</summary>
/// <param name="Version">Send it back with the next save; null while nothing is edited.</param>
public sealed record BookEditState(Guid? Version, BookFields Values, BookFields Original, EditedFields Edited, bool HasCustomCover, int CoverVersion);

public enum CoverChange
{
    /// <summary>Leave the cover as it is now.</summary>
    Keep,

    /// <summary>The book's own cover.</summary>
    Own,

    /// <summary>No cover at all.</summary>
    None,

    /// <summary>The uploaded image.</summary>
    Upload,
}

/// <param name="Version">The <see cref="BookEditState.Version"/> the changes are based on.</param>
/// <param name="Edited">Fields to take from <paramref name="Values"/>; all others go back to the file's values.</param>
public sealed record BookEditRequest(Guid? Version, EditedFields Edited, BookFields Values, CoverChange Cover, byte[]? Image);

/// <summary>The edit is not acceptable; <paramref name="code"/> names the field and the problem, e.g. "title.empty".</summary>
public sealed class EditRejectedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Somebody else saved the book since the caller read it.</summary>
public sealed class EditConflictException() : Exception("Somebody else changed this book in the meantime.");

/// <summary>
/// Corrects a book's metadata and cover in the catalog; the book file is never touched. Edits are kept per file
/// (<see cref="BookEdit"/>) and put over the file's values here and in every scan, both under a lock on the book's row, so
/// neither loses the other's work. Callers check who may edit.
/// </summary>
public sealed partial class BookEditor(IDbContextFactory<NopdsDbContext> dbFactory, GenreCatalog genres, CustomCovers covers, FollowService follows, ILogger<BookEditor> log)
{
    public const int MaxAuthors = 50;
    public const int MaxSeries = 10;
    public const int MaxGenres = 30;
    private const int MaxSeriesNumber = 1_000_000;

    /// <summary>Null when there is no such book.</summary>
    public async Task<BookEditState?> ReadAsync(long bookId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Several queries, one moment.
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        return await StateAsync(db, bookId, ct);
    }

    /// <summary>Stores the edit and applies it; returns the new state, or null when there is no such book.</summary>
    /// <param name="shared">The caller may correct the spelling of a name that other books use too (admins).</param>
    public async Task<BookEditState?> SaveAsync(long bookId, BookEditRequest request, bool shared, CancellationToken ct = default)
    {
        var edited = request.Edited & EditedFields.Text;
        var values = Clean(request.Values, edited);
        string? image = null;
        if (request.Cover == CoverChange.Upload)
        {
            try
            {
                image = await covers.SaveAsync(request.Image ?? [], ct);
            }
            catch (CoverRejectedException ex)
            {
                throw ex.Reason == CoverRejection.TooLarge
                    ? new EditRejectedException("cover.tooLarge", "The image is too large.")
                    : new EditRejectedException("cover.type", "The cover must be a JPEG, PNG or WebP image.");
            }
        }

        Stored? stored = null;
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    stored = await StoreAsync(bookId, request, edited, values, image, shared, ct);
                    break;
                }
                catch (Exception ex) when (attempt < 3 && BookFieldsWriter.IsCollision(ex))
                {
                    log.LogDebug(ex, "Edit of book {Book} collided with another writer; trying again", bookId);
                }
            }
        }
        finally
        {
            if (image is not null && stored is null)
            {
                covers.Delete(image);
            }
        }

        if (stored is null)
        {
            return null;
        }

        if (stored.OldCover is { } old)
        {
            covers.Delete(old);
        }

        await using (var db = await dbFactory.CreateDbContextAsync(CancellationToken.None))
        {
            await BookFieldsWriter.RemoveUnusedNamesAsync(db, stored.LeftAuthors, stored.LeftSeries, CancellationToken.None);
        }

        foreach (var (kind, from, to) in stored.Renames)
        {
            try
            {
                await follows.RenamedAsync(kind, from, to, bookId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                // The edit itself is saved.
                log.LogError(ex, "Follows were not taken along to a new name");
            }
        }

        StatsInvalidation.Invalidate();
        return stored.State;
    }

    /// <summary>Takes all edits back, the cover's too.</summary>
    public Task<BookEditState?> ResetAsync(long bookId, Guid? version, CancellationToken ct = default) =>
        SaveAsync(bookId, new BookEditRequest(version, EditedFields.None, new BookFields("", [], [], [], null, null, null), CoverChange.Own, null), shared: false, ct);

    private sealed record Stored(BookEditState State, string? OldCover, long[] LeftAuthors, long[] LeftSeries, (FollowKind Kind, string From, string To)[] Renames);

    private async Task<Stored?> StoreAsync(long bookId, BookEditRequest request, EditedFields edited, BookFields values, string? image, bool shared, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM books WHERE id = {bookId} FOR UPDATE", ct);
        var book = await db.Books.FirstOrDefaultAsync(b => b.Id == bookId && b.DeletedAt == null, ct);
        if (book is null)
        {
            return null;
        }

        var edit = await EditOfAsync(db, book, ct);
        if (edit?.Version != request.Version)
        {
            throw new EditConflictException();
        }

        var current = await CurrentAsync(db, book, ct);
        var original = edit?.Original ?? current;
        foreach (var code in edited.HasFlag(EditedFields.Genres) ? values.Genres : [])
        {
            if (genres.SectionOf(code) is null && !original.Genres.Contains(code) && !current.Genres.Contains(code))
            {
                throw new EditRejectedException("genres.unknown", $"Unknown genre: {code}");
            }
        }

        var merged = original.With(values, edited);
        var oldAuthors = await db.BookAuthors.Where(x => x.BookId == bookId).Select(x => x.AuthorId).ToArrayAsync(ct);
        var oldSeries = await db.BookSeries.Where(x => x.BookId == bookId).Select(x => x.SeriesId).ToArrayAsync(ct);
        var writer = new BookFieldsWriter(genres);
        await writer.EnsureAsync(db, [merged], ct);

        var changed = merged.DifferentFrom(current);
        if ((changed & edited).HasFlag(EditedFields.Authors))
        {
            merged = merged with { Authors = await writer.SpellAuthorsAsync(db, bookId, merged.Authors, shared, ct) };
        }

        if ((changed & edited).HasFlag(EditedFields.Series))
        {
            merged = merged with { Series = await writer.SpellSeriesAsync(db, bookId, merged.Series, shared, ct) };
        }

        // Typing the file's own value again is no edit.
        edited &= merged.DifferentFrom(original);
        await db.BookAuthors.Where(x => x.BookId == bookId).ExecuteDeleteAsync(ct);
        await db.BookGenres.Where(x => x.BookId == bookId).ExecuteDeleteAsync(ct);
        await db.BookSeries.Where(x => x.BookId == bookId).ExecuteDeleteAsync(ct);
        writer.Apply(book, merged);

        var oldCover = edit?.CoverFile;
        var hadCoverEdit = edit?.Fields.HasFlag(EditedFields.Cover) == true;
        var (coverEdited, coverFile) = request.Cover switch
        {
            CoverChange.Keep => (hadCoverEdit, oldCover),
            CoverChange.Upload => (true, image),
            CoverChange.None => (true, null),
            _ => (false, null),
        };
        edited |= coverEdited ? EditedFields.Cover : 0;

        if (edited == EditedFields.None)
        {
            if (edit is not null)
            {
                db.BookEdits.Remove(edit);
                edit = null;
            }
        }
        else
        {
            if (edit is null)
            {
                edit = new BookEdit { LibraryId = book.LibraryId, RelPath = book.RelPath, EntryName = book.EntryName, Values = merged, Original = original };
                db.BookEdits.Add(edit);
            }

            edit.Version = Guid.NewGuid();
            edit.Fields = edited;
            edit.Values = merged;
            edit.CoverFile = coverFile;
        }

        if (coverEdited != hadCoverEdit || coverFile != oldCover)
        {
            book.CoverVersion++;
            book.Cover = ScanWriter.CoverStateOf(edit);
        }

        await db.SaveChangesAsync(ct);
        var state = await StateAsync(db, bookId, ct);
        var newAuthors = book.Authors.Select(a => a.AuthorId).ToArray();
        var newSeries = book.Series.Select(s => s.SeriesId).ToArray();
        long[] leftAuthors = [.. oldAuthors.Except(newAuthors)], leftSeries = [.. oldSeries.Except(newSeries)];
        var renames = new List<(FollowKind, string, string)>();
        if (leftAuthors is [var oldAuthor] && newAuthors.Except(oldAuthors).ToArray() is [var newAuthor])
        {
            renames.Add((FollowKind.Author, await db.Authors.Where(a => a.Id == oldAuthor).Select(a => a.SearchName).SingleAsync(ct),
                await db.Authors.Where(a => a.Id == newAuthor).Select(a => a.SearchName).SingleAsync(ct)));
        }

        if (leftSeries is [var oldOne] && newSeries.Except(oldSeries).ToArray() is [var newOne])
        {
            renames.Add((FollowKind.Series, await db.Series.Where(s => s.Id == oldOne).Select(s => s.SearchName).SingleAsync(ct),
                await db.Series.Where(s => s.Id == newOne).Select(s => s.SearchName).SingleAsync(ct)));
        }

        await tx.CommitAsync(ct);
        return new Stored(state!, oldCover == coverFile ? null : oldCover, leftAuthors, leftSeries, [.. renames]);
    }

    private static Task<BookEdit?> EditOfAsync(NopdsDbContext db, Book book, CancellationToken ct) =>
        db.BookEdits.FirstOrDefaultAsync(e => e.LibraryId == book.LibraryId && e.RelPath == book.RelPath && e.EntryName == book.EntryName, ct);

    private static async Task<BookEditState?> StateAsync(NopdsDbContext db, long bookId, CancellationToken ct)
    {
        var book = await db.Books.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bookId && b.DeletedAt == null, ct);
        if (book is null)
        {
            return null;
        }

        var edit = await EditOfAsync(db, book, ct);
        var current = await CurrentAsync(db, book, ct);
        return new BookEditState(edit?.Version, current, edit?.Original ?? current, edit?.Fields ?? EditedFields.None, edit?.CoverFile is not null, book.CoverVersion);
    }

    /// <summary>What the catalog says now; without an edit these are the file's values.</summary>
    private static async Task<BookFields> CurrentAsync(NopdsDbContext db, Book book, CancellationToken ct)
    {
        var authors = await db.BookAuthors.Where(x => x.BookId == book.Id).OrderBy(x => x.Position).Select(x => x.Author!.FullName).ToListAsync(ct);
        var series = await db.BookSeries.Where(x => x.BookId == book.Id).OrderBy(x => x.SeriesId).Select(x => new { x.Series!.Name, x.SerNo }).ToListAsync(ct);
        var codes = await db.BookGenres.Where(x => x.BookId == book.Id).OrderBy(x => x.GenreId).Select(x => x.Genre!.Code).ToListAsync(ct);
        return new BookFields(book.Title, authors, series.Select(s => new SeriesEntry(s.Name, s.SerNo)).ToList(), codes, book.Lang, book.DocDate, book.Annotation);
    }

    // ------------------------------------------------------------------ checks

    /// <summary>Tidies up what was typed; throws for what the catalog can't hold. Fields that aren't edited are not looked at.</summary>
    internal static BookFields Clean(BookFields v, EditedFields edited)
    {
        var title = "";
        List<string> authors = [], codes = [];
        List<SeriesEntry> series = [];
        string? lang = null, date = null, annotation = null;
        if (edited.HasFlag(EditedFields.Title))
        {
            title = Line(v.Title, "title", 512);
            if (title.Length == 0)
            {
                throw new EditRejectedException("title.empty", "A book needs a title.");
            }
        }

        if (edited.HasFlag(EditedFields.Authors))
        {
            authors = v.Authors.Select(a => Line(a, "authors", 256)).Where(a => a.Length > 0).DistinctBy(BookFieldsWriter.NameKey).ToList();
            Limit(authors.Count, MaxAuthors, "authors");
        }

        if (edited.HasFlag(EditedFields.Series))
        {
            series = v.Series.Select(s => s with { Name = Line(s.Name, "series", 256) }).Where(s => s.Name.Length > 0)
                .DistinctBy(s => BookFieldsWriter.NameKey(s.Name)).ToList();
            Limit(series.Count, MaxSeries, "series");
            if (series.Any(s => s.Number is < 0 or > MaxSeriesNumber))
            {
                throw new EditRejectedException("series.number", "The number in the series is out of range.");
            }
        }

        if (edited.HasFlag(EditedFields.Genres))
        {
            codes = v.Genres.Select(BookFieldsWriter.NormalizeGenre).Where(g => g.Length > 0).Distinct().ToList();
            Limit(codes.Count, MaxGenres, "genres");
        }

        if (edited.HasFlag(EditedFields.Lang))
        {
            lang = NullIfEmpty(Line(v.Lang, "lang", 16).ToLowerInvariant());
            if (lang is not null && !LanguageTag().IsMatch(lang))
            {
                throw new EditRejectedException("lang.invalid", "The language must be a code such as \"en\" or \"pt-br\".");
            }
        }

        if (edited.HasFlag(EditedFields.DocDate))
        {
            date = NullIfEmpty(Line(v.DocDate, "docDate", 32));
        }

        if (edited.HasFlag(EditedFields.Annotation))
        {
            var lines = (v.Annotation ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => Printable(l).TrimEnd());
            annotation = NullIfEmpty(string.Join('\n', lines).Trim());
            Limit(annotation?.Length ?? 0, 10000, "annotation");
        }

        return new BookFields(title, authors, series, codes, lang, date, annotation);
    }

    private static string Line(string? s, string field, int max)
    {
        var line = string.Join(' ', Printable(s).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Limit(line.Length, max, field);
        return line;
    }

    /// <summary>Control characters are typed by nobody, and PostgreSQL refuses some of them.</summary>
    private static string Printable(string? s)
    {
        var sb = new StringBuilder();
        foreach (var c in s ?? "")
        {
            sb.Append(char.IsControl(c) ? ' ' : c);
        }

        return sb.ToString();
    }

    private static void Limit(int length, int max, string field)
    {
        if (length > max)
        {
            throw new EditRejectedException(field + ".tooLong", $"Too long: {field} (at most {max}).");
        }
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    [GeneratedRegex(@"^[a-z]{2,8}([-_][a-z0-9]{1,8})*\z")]
    private static partial Regex LanguageTag();
}
