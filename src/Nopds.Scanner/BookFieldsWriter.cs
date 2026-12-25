using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Nopds.Domain.Entities;
using Nopds.Domain.Text;
using Nopds.Formats;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Genres;

namespace Nopds.Scanner;

/// <summary>
/// The one place that turns <see cref="BookFields"/> into a book row and everything derived from it: search keys, letter
/// group, duplicate group, and the links to authors, series and genres. Scans and edits both go through it.
/// Creates missing authors, series and genres with INSERT … ON CONFLICT and remembers their ids.
/// </summary>
/// <remarks>
/// Callers work in a transaction, call <see cref="EnsureAsync"/> once in it, and <see cref="Forget"/> what they learned if it
/// fails: ids may belong to rows that were rolled back or, in the meantime, cleaned up as unused.
/// </remarks>
internal sealed class BookFieldsWriter(GenreCatalog genreCatalog)
{
    private readonly Dictionary<string, long> _authors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _series = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _genres = new(StringComparer.Ordinal);

    public static string NameKey(string name) => TextNormalizer.Truncate(TextNormalizer.SearchKey(name), 256);

    public static string NormalizeGenre(string g) => TextNormalizer.Truncate(g.Trim().ToLowerInvariant(), 64);

    /// <summary>Makes <see cref="IsKnownGenre"/> answer for all genres in the database.</summary>
    public async Task LoadGenresAsync(NopdsDbContext db, CancellationToken ct)
    {
        if (_genres.Count == 0)
        {
            foreach (var g in await db.Genres.AsNoTracking().Select(g => new { g.Code, g.Id }).ToListAsync(ct))
            {
                _genres[g.Code] = g.Id;
            }
        }
    }

    public bool IsKnownGenre(string code) => _genres.ContainsKey(code);

    public void Forget()
    {
        _authors.Clear();
        _series.Clear();
        _genres.Clear();
    }

    /// <summary>Creates the authors, series and genres the books need. Sorted, so concurrent writers wait for each other instead of deadlocking.</summary>
    public async Task EnsureAsync(NopdsDbContext db, IReadOnlyCollection<BookFields> books, CancellationToken ct)
    {
        await EnsureAuthorsAsync(db, books.SelectMany(b => b.Authors), ct);
        await EnsureSeriesAsync(db, books.SelectMany(b => b.Series.Select(s => s.Name)), ct);
        await EnsureGenresAsync(db, books.SelectMany(b => b.Genres), ct);
    }

    /// <summary>Fills the book. Its old links must be deleted already, and <see cref="EnsureAsync"/> must have seen the fields.</summary>
    public void Apply(Book book, BookFields f)
    {
        book.Title = f.Title;
        book.SearchTitle = TextNormalizer.Truncate(TextNormalizer.SearchKey(f.Title), 512);
        book.Annotation = f.Annotation;
        book.DocDate = f.DocDate;
        book.Lang = f.Lang;
        book.LangCode = LangCodes.Detect(f.Title);
        book.DupGroupKey = DocumentHashes.DuplicateKey(f.Title, f.Authors);

        // Search looks at the stored names, so only authors and series that are linked count.
        var searchable = new List<string> { book.SearchTitle };
        short pos = 0;
        foreach (var key in f.Authors.Select(NameKey))
        {
            if (_authors.TryGetValue(key, out var authorId) && book.Authors.All(x => x.AuthorId != authorId))
            {
                searchable.Add(key);
                book.Authors.Add(new BookAuthor { AuthorId = authorId, Position = pos++ });
            }
        }

        foreach (var s in f.Series)
        {
            var key = NameKey(s.Name);
            if (_series.TryGetValue(key, out var seriesId) && book.Series.All(x => x.SeriesId != seriesId))
            {
                searchable.Add(key);
                book.Series.Add(new BookSeries { SeriesId = seriesId, SerNo = s.Number });
            }
        }

        book.SearchText = SearchWords.TextOf(searchable);

        foreach (var g in f.Genres)
        {
            if (_genres.TryGetValue(g, out var genreId) && book.Genres.All(x => x.GenreId != genreId))
            {
                book.Genres.Add(new BookGenre { GenreId = genreId });
            }
        }
    }

    /// <summary>
    /// The catalog keeps one spelling per name ("robin cook" and "Robin Cook" are one author). Changes it to the one in
    /// <paramref name="names"/> when no other book uses the author, or always with <paramref name="shared"/>; returns the
    /// spellings that hold now. Call after <see cref="EnsureAsync"/>.
    /// </summary>
    public async Task<List<string>> SpellAuthorsAsync(NopdsDbContext db, long bookId, IReadOnlyList<string> names, bool shared, CancellationToken ct)
    {
        var result = new List<string>();
        foreach (var name in names)
        {
            var id = _authors[NameKey(name)];
            await db.Authors.Where(a => a.Id == id && a.FullName != name && (shared || !a.Books.Any(b => b.BookId != bookId)))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.FullName, name), ct);
            result.Add(await db.Authors.Where(a => a.Id == id).Select(a => a.FullName).FirstOrDefaultAsync(ct) ?? name);
        }

        return result;
    }

    /// <summary>The same for series.</summary>
    public async Task<List<SeriesEntry>> SpellSeriesAsync(NopdsDbContext db, long bookId, IReadOnlyList<SeriesEntry> series, bool shared, CancellationToken ct)
    {
        var result = new List<SeriesEntry>();
        foreach (var entry in series)
        {
            var id = _series[NameKey(entry.Name)];
            await db.Series.Where(s => s.Id == id && s.Name != entry.Name && (shared || !s.Books.Any(b => b.BookId != bookId)))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, entry.Name), ct);
            result.Add(entry with { Name = await db.Series.Where(s => s.Id == id).Select(s => s.Name).FirstOrDefaultAsync(ct) ?? entry.Name });
        }

        return result;
    }

    /// <summary>
    /// Removes authors and series without books: the given ones, or all with null. Rows somebody is linking to a book right
    /// now are left alone; the second look after locking matters, because deleting an author takes its links along.
    /// </summary>
    public static async Task RemoveUnusedNamesAsync(NopdsDbContext db, long[]? authors, long[]? series, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (authors is not { Length: 0 })
        {
            var ids = await db.Database.SqlQuery<long>($"""
                SELECT n.id AS "Value" FROM authors n
                WHERE ({authors}::bigint[] IS NULL OR n.id = ANY({authors}::bigint[])) AND NOT EXISTS (SELECT 1 FROM book_authors x WHERE x.author_id = n.id)
                FOR UPDATE SKIP LOCKED
                """).ToListAsync(ct);
            await db.Authors.Where(a => ids.Contains(a.Id) && !a.Books.Any()).ExecuteDeleteAsync(ct);
        }

        if (series is not { Length: 0 })
        {
            var ids = await db.Database.SqlQuery<long>($"""
                SELECT n.id AS "Value" FROM series n
                WHERE ({series}::bigint[] IS NULL OR n.id = ANY({series}::bigint[])) AND NOT EXISTS (SELECT 1 FROM book_series x WHERE x.series_id = n.id)
                FOR UPDATE SKIP LOCKED
                """).ToListAsync(ct);
            await db.Series.Where(s => ids.Contains(s.Id) && !s.Books.Any()).ExecuteDeleteAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// The write collided with somebody else's and is worth another try: an author was cleaned up between its creation and
    /// the link to it, or two writers waited for each other.
    /// </summary>
    public static bool IsCollision(Exception ex) =>
        (ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState
            is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.DeadlockDetected;

    private async Task EnsureAuthorsAsync(NopdsDbContext db, IEnumerable<string> names, CancellationToken ct)
    {
        // A name found by the insert can be cleaned up before it is read; then it has to be created after all.
        var wanted = names.ToList();
        for (var missing = Missing(wanted, _authors); missing.Count > 0; missing = Missing(missing.Select(m => m.Name), _authors))
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO authors (full_name, search_name, lang_code) SELECT * FROM unnest(@n, @k, @c) ON CONFLICT (search_name) DO NOTHING",
                [TextArray("n", missing.Select(m => m.Name)), TextArray("k", missing.Select(m => m.Key)), IntArray("c", missing.Select(m => (int)LangCodes.Detect(m.Name)))],
                ct);
            var keys = missing.Select(m => m.Key).ToList();
            foreach (var a in await db.Authors.Where(a => keys.Contains(a.SearchName)).Select(a => new { a.Id, a.SearchName }).ToListAsync(ct))
            {
                _authors[a.SearchName] = a.Id;
            }
        }
    }

    private async Task EnsureSeriesAsync(NopdsDbContext db, IEnumerable<string> names, CancellationToken ct)
    {
        // A name found by the insert can be cleaned up before it is read; then it has to be created after all.
        var wanted = names.ToList();
        for (var missing = Missing(wanted, _series); missing.Count > 0; missing = Missing(missing.Select(m => m.Name), _series))
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO series (name, search_name, lang_code) SELECT * FROM unnest(@n, @k, @c) ON CONFLICT (search_name) DO NOTHING",
                [TextArray("n", missing.Select(m => m.Name)), TextArray("k", missing.Select(m => m.Key)), IntArray("c", missing.Select(m => (int)LangCodes.Detect(m.Name)))],
                ct);
            var keys = missing.Select(m => m.Key).ToList();
            foreach (var s in await db.Series.Where(s => keys.Contains(s.SearchName)).Select(s => new { s.Id, s.SearchName }).ToListAsync(ct))
            {
                _series[s.SearchName] = s.Id;
            }
        }
    }

    private static List<(string Name, string Key)> Missing(IEnumerable<string> names, Dictionary<string, long> known) =>
        names.Select(n => (Name: n, Key: NameKey(n)))
            .Where(x => x.Key.Length > 0 && !known.ContainsKey(x.Key))
            .DistinctBy(x => x.Key).OrderBy(x => x.Key, StringComparer.Ordinal).ToList();

    private async Task EnsureGenresAsync(NopdsDbContext db, IEnumerable<string> codes, CancellationToken ct)
    {
        var missing = codes.Where(c => c.Length > 0 && !_genres.ContainsKey(c)).Distinct().Order(StringComparer.Ordinal).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO genres (code, section) SELECT * FROM unnest(@k, @s) ON CONFLICT (code) DO NOTHING",
            [TextArray("k", missing), TextArray("s", missing.Select(c => genreCatalog.SectionOf(c) ?? GenreCatalog.UnknownSection))],
            ct);
        foreach (var g in await db.Genres.Where(g => missing.Contains(g.Code)).Select(g => new { g.Id, g.Code }).ToListAsync(ct))
        {
            _genres[g.Code] = g.Id;
        }
    }

    private static NpgsqlParameter TextArray(string name, IEnumerable<string> values) =>
        new(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values.ToArray() };

    private static NpgsqlParameter IntArray(string name, IEnumerable<int> values) =>
        new(name, NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = values.ToArray() };
}
