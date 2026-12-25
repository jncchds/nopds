using System.Globalization;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Nopds.Domain.Entities;
using Nopds.Domain.Text;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Genres;

namespace Nopds.Infrastructure.Browse;

/// <summary>Read-side queries shared by the REST API, OPDS feeds and the Telegram bot.</summary>
public sealed class CatalogService(NopdsDbContext db, GenreCatalog genreCatalog, IMemoryCache cache)
{
    // ------------------------------------------------------------------ scoping

    internal IQueryable<Book> Visible(Scope scope)
    {
        var q = db.Books.AsNoTracking().Where(b => b.DeletedAt == null);
        if (scope.AllowedLibraries is { } allowed)
        {
            q = q.Where(b => allowed.Contains(b.LibraryId));
        }

        if (scope.LibraryId is { } lib)
        {
            q = q.Where(b => b.LibraryId == lib);
        }

        if (!scope.IsAdmin)
        {
            // Private uploads: only the uploader sees them (anonymous callers never do).
            var uid = scope.UserId;
            q = q.Where(b => !db.Uploads.Any(u => u.LibraryId == b.LibraryId && u.RelPath == b.RelPath && u.IsPrivate
                                                  && (uid == null || u.UserId == null || u.UserId != uid)));
        }

        return q;
    }

    public bool CanAccessLibrary(Scope scope, int libraryId) =>
        scope.AllowedLibraries is null || scope.AllowedLibraries.Contains(libraryId);

    /// <summary>b => format == p[0] ? 0 : format == p[1] ? 1 : … : 99</summary>
    private static Expression<Func<Book, int>> FormatRank(string[] preferred)
    {
        var p = Expression.Parameter(typeof(Book), "b");
        var format = Expression.Property(p, nameof(Book.Format));
        Expression body = Expression.Constant(99);
        for (var i = preferred.Length - 1; i >= 0; i--)
        {
            body = Expression.Condition(Expression.Equal(format, Expression.Constant(preferred[i])), Expression.Constant(i), body);
        }

        return Expression.Lambda<Func<Book, int>>(body, p);
    }

    /// <summary>
    /// Keeps only the preferred edition of every duplicate group (format preference, then newest). The choice is made among
    /// the books of <paramref name="q"/>, so a filter that leaves out the usual edition shows the next best one.
    /// </summary>
    private static IQueryable<Book> PrimaryEditions(IQueryable<Book> q, Scope scope)
    {
        // Build: q.Where(b => !q.Any(x => x.DupGroupKey == b.DupGroupKey && (rank(x) < rank(b) || rank(x) == rank(b) && newer(x, b))))
        var b = Expression.Parameter(typeof(Book), "b");
        var x = Expression.Parameter(typeof(Book), "x");
        var rank = FormatRank(scope.PreferredFormats);
        Expression rankX = Replace(rank, x), rankB = Replace(rank, b);
        var sameGroup = Replace((Expression<Func<Book, Book, bool>>)((m, n) => m.DupGroupKey == n.DupGroupKey), x, b);
        var newer = Replace((Expression<Func<Book, Book, bool>>)((m, n) =>
            m.RegisteredAt > n.RegisteredAt || (m.RegisteredAt == n.RegisteredAt && m.Id < n.Id)), x, b);
        var better = Expression.AndAlso(sameGroup,
            Expression.OrElse(Expression.LessThan(rankX, rankB), Expression.AndAlso(Expression.Equal(rankX, rankB), newer)));
        var any = Expression.Call(typeof(Queryable), nameof(Queryable.Any), [typeof(Book)], q.Expression,
            Expression.Quote(Expression.Lambda<Func<Book, bool>>(better, x)));
        return q.Where(Expression.Lambda<Func<Book, bool>>(Expression.Not(any), b));
    }

    /// <summary>The body of a lambda with its parameters replaced.</summary>
    private static Expression Replace(LambdaExpression lambda, params Expression[] arguments) =>
        new ParameterReplacer(lambda.Parameters, arguments).Visit(lambda.Body);

    private sealed class ParameterReplacer(IReadOnlyList<ParameterExpression> parameters, Expression[] arguments) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
        {
            for (var i = 0; i < parameters.Count; i++)
            {
                if (parameters[i] == node)
                {
                    return arguments[i];
                }
            }

            return node;
        }
    }

    private static string Key(string? text) => TextNormalizer.SearchKey(text);

    private static string Like(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    // ------------------------------------------------------------------ search

    /// <summary>What a text search reads of a book, author or series.</summary>
    private sealed class SearchRow
    {
        public long Id { get; init; }
        public required string Name { get; init; }

        /// <summary>Normalized name; for books also the authors and series.</summary>
        public required string Text { get; init; }

        public LangCode LangCode { get; init; }
    }

    /// <summary>Similarity steps of the typo fallback: the first one that finds something wins, so close matches are not diluted.</summary>
    private static readonly double[] SimilaritySteps = [0.7, 0.55, 0.4, 0.3];

    /// <summary>Whole words must be this similar too; without it "волшебник" is close to "Волин … печник".</summary>
    private const double MinWordSimilarity = 0.3;

    /// <summary>Similar results are a short list of suggestions, and scoring is bounded when a misspelt word is close to very many books.</summary>
    private const int MaxSimilar = 200;

    private const int MaxSimilarCandidates = 1000;

    /// <summary>Books with every word in the title, an author or a series.</summary>
    private static IQueryable<Book> WithWords(IQueryable<Book> q, string key)
    {
        var words = SearchWords.Split(key);
        if (words.Length == 0)
        {
            // Nothing but punctuation: look for exactly that.
            return q.Where(b => EF.Functions.Like(b.SearchTitle, "%" + Like(key) + "%"));
        }

        foreach (var word in words)
        {
            // Every word of SearchText follows a space, see SearchWords.TextOf.
            var pattern = SearchWords.IsShort(word) ? $"% {word}%" : $"%{word}%";
            q = q.Where(b => EF.Functions.Like(b.SearchText, pattern));
        }

        return q;
    }

    /// <summary>Authors or series with every word in the name.</summary>
    private static IQueryable<SearchRow> WithWords(IQueryable<SearchRow> q, string key)
    {
        var words = SearchWords.Split(key);
        if (words.Length == 0)
        {
            return q.Where(r => EF.Functions.Like(r.Text, "%" + Like(key) + "%"));
        }

        foreach (var word in words)
        {
            if (SearchWords.IsShort(word))
            {
                var pattern = "(^|[^[:alnum:]])" + word;
                q = q.Where(r => Regex.IsMatch(r.Text, pattern));
            }
            else
            {
                var pattern = $"%{word}%";
                q = q.Where(r => EF.Functions.Like(r.Text, pattern));
            }
        }

        return q;
    }

    /// <summary>Ids of the rows whose text has words close to all the typed ones, best first; words of one or two letters are ignored.</summary>
    private async Task<long[]> SimilarAsync(IQueryable<SearchRow> q, string key, CancellationToken ct)
    {
        var words = SearchWords.Split(key).Where(w => w.Length > 2).ToArray();
        if (words.Length == 0)
        {
            return [];
        }

        var row = Expression.Parameter(typeof(SearchRow), "r");
        Expression? sum = null;
        foreach (var word in words)
        {
            q = q.Where(r => EF.Functions.TrigramsAreWordSimilar(word, r.Text) && EF.Functions.TrigramsStrictWordSimilarity(word, r.Text) >= MinWordSimilarity);
            var similarity = Replace((Expression<Func<SearchRow, double>>)(r => EF.Functions.TrigramsStrictWordSimilarity(word, r.Text)), row);
            sum = sum is null ? similarity : Expression.Add(sum, similarity);
        }

        var best = q.Take(MaxSimilarCandidates).OrderByDescending(Expression.Lambda<Func<SearchRow, double>>(sum!, row))
            .ThenBy(r => r.Text).ThenBy(r => r.Id).Select(r => r.Id).Take(MaxSimilar);

        // The threshold is a server setting, changed for this transaction only. Without parallel workers the
        // candidates come in the same order every time, which keeps paging stable.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var step in SimilaritySteps)
        {
            var threshold = step.ToString(CultureInfo.InvariantCulture);
            await db.Database.ExecuteSqlAsync(
                $"SELECT set_config('pg_trgm.word_similarity_threshold', {threshold}, true), set_config('max_parallel_workers_per_gather', '0', true)", ct);
            var ids = await best.ToArrayAsync(ct);
            if (ids.Length > 0)
            {
                return ids;
            }
        }

        return [];
    }

    // ------------------------------------------------------------------ books

    public async Task<Page<BookSummary>> BooksAsync(Scope scope, BookQuery query, CancellationToken ct = default)
    {
        var q = Visible(scope);
        if (query.Lang is { } lang and not LangCode.All)
        {
            q = q.Where(b => b.LangCode == lang);
        }

        if (query.AuthorId is { } authorId)
        {
            q = q.Where(b => b.Authors.Any(a => a.AuthorId == authorId));
        }

        if (query.SeriesId is { } seriesId)
        {
            q = q.Where(b => b.Series.Any(s => s.SeriesId == seriesId));
        }

        if (query.WithoutSeries)
        {
            q = q.Where(b => !b.Series.Any());
        }

        if (query.GenreId is { } genreId)
        {
            q = q.Where(b => b.Genres.Any(g => g.GenreId == genreId));
        }

        if (query.GenreSection is { } section)
        {
            q = q.Where(b => b.Genres.Any(g => g.Genre!.Section == section));
        }

        if (query.CatalogId is { } catalogId)
        {
            q = q.Where(b => b.CatalogId == catalogId);
        }

        q = WithFilters(q, query.BookLanguage, query.Format);
        if (query.EditionsOf is { } editionsOf)
        {
            var dup = await db.Books.Where(b => b.Id == editionsOf).Select(b => (long?)b.DupGroupKey).FirstOrDefaultAsync(ct);
            q = dup is null ? q.Where(_ => false) : q.Where(b => b.DupGroupKey == dup.Value);
        }

        if (query.ShelfOf is { } shelfUser)
        {
            q = q.Where(b => db.ReadingStates.Any(r => r.UserId == shelfUser && r.BookId == b.Id));
        }

        var reader = scope.UserId;
        if (query.Status is { } status)
        {
            q = q.Where(b => db.BookStatuses.Any(s => s.UserId == reader && s.BookId == b.Id && s.Status == status));
        }

        if (query.OnShelf is { } shelfId)
        {
            q = q.Where(b => db.ShelfBooks.Any(x => x.ShelfId == shelfId && x.BookId == b.Id && x.Shelf!.UserId == reader));
        }

        if (query.News)
        {
            q = q.Where(b => db.FollowNews.Any(n => n.UserId == reader && n.BookId == b.Id));
        }

        var key = Key(query.Text);
        if (key.Length == 0)
        {
            return await SortedAsync(scope, q, query, null, ct);
        }

        if (query.Match != TextMatch.Contains)
        {
            q = query.Match == TextMatch.Exact
                ? q.Where(b => b.SearchTitle == key)
                : q.Where(b => EF.Functions.Like(b.SearchTitle, Like(key) + "%"));
            return await SortedAsync(scope, q, query, null, ct);
        }

        // Exact title first, then titles that start with the query, then the rest.
        var found = await SortedAsync(scope, WithWords(q, key), query,
            m => m.OrderBy(b => b.SearchTitle == key ? 0 : EF.Functions.Like(b.SearchTitle, Like(key) + "%") ? 1 : 2).ThenBy(b => b.SearchTitle), ct);

        // Similar books are offered only when nothing at all has these words: not past the last page, and not
        // because of the other filters.
        if (found.Items.Count > 0 || await WithWords(Visible(scope), key).AnyAsync(ct))
        {
            return found;
        }

        var similar = await SimilarAsync(q.Select(b => new SearchRow { Id = b.Id, Name = b.Title, Text = b.SearchText, LangCode = b.LangCode }), key, ct);
        return similar.Length == 0
            ? found
            : await SortedAsync(scope, q.Where(b => similar.Contains(b.Id)), query, m => m.OrderBy(b => Array.IndexOf(similar, b.Id)), ct) with { Similar = true };
    }

    /// <summary>The language and format filters of the web app.</summary>
    private static IQueryable<Book> WithFilters(IQueryable<Book> q, string? language, string? format)
    {
        if (!string.IsNullOrEmpty(language))
        {
            // "en" also finds "en-US" and "en_GB".
            var l = language.ToLowerInvariant();
            q = q.Where(b => b.Lang == l || EF.Functions.Like(b.Lang!, Like(l) + "-%") || EF.Functions.Like(b.Lang!, Like(l) + "\\_%"));
        }

        if (!string.IsNullOrEmpty(format))
        {
            var f = format.ToLowerInvariant();
            q = q.Where(b => b.Format == f);
        }

        return q;
    }

    /// <summary>Hides duplicates, sorts and cuts out the page. An explicit sort wins over <paramref name="relevance"/>.</summary>
    private Task<Page<BookSummary>> SortedAsync(Scope scope, IQueryable<Book> q, BookQuery query, Func<IQueryable<Book>, IOrderedQueryable<Book>>? relevance, CancellationToken ct)
    {
        // Counting groups is much cheaper than picking an edition of each.
        var count = q.Select(b => b.Id);
        if (scope.HideDuplicates && query.EditionsOf is null && !query.IsPersonal)
        {
            count = q.Select(b => b.DupGroupKey).Distinct();
            q = PrimaryEditions(q, scope);
        }

        IOrderedQueryable<Book> ordered;
        if (query.ShelfOf is { } userId)
        {
            ordered = q.OrderByDescending(b => db.ReadingStates.Where(r => r.UserId == userId && r.BookId == b.Id).Select(r => r.LastOpenedAt).First());
        }
        else if (query.Sort == BookSort.Shelf && query.News)
        {
            var reader = scope.UserId;
            ordered = q.OrderByDescending(b => db.FollowNews.Where(n => n.UserId == reader && n.BookId == b.Id).Max(n => n.Id));
        }
        else if (query.Sort == BookSort.Shelf && query.OnShelf is { } shelfId)
        {
            ordered = q.OrderByDescending(b => db.ShelfBooks.Where(x => x.ShelfId == shelfId && x.BookId == b.Id).Select(x => x.AddedAt).First());
        }
        else if (query.Sort == BookSort.Shelf && query.Status == ReadingStatus.Reading)
        {
            // Opening a book brings it to the front, like in the history.
            var reader = scope.UserId;
            ordered = q.OrderByDescending(b => db.BookStatuses.Where(s => s.UserId == reader && s.BookId == b.Id)
                .Select(s => db.ReadingStates.Where(r => r.UserId == reader && r.BookId == b.Id && r.LastOpenedAt > s.ChangedAt)
                    .Select(r => (DateTimeOffset?)r.LastOpenedAt).FirstOrDefault() ?? s.ChangedAt).First());
        }
        else if (query.Sort == BookSort.Shelf && query.Status is not null)
        {
            var reader = scope.UserId;
            ordered = q.OrderByDescending(b => db.BookStatuses.Where(s => s.UserId == reader && s.BookId == b.Id).Select(s => s.ChangedAt).First());
        }
        else if (query.Sort == BookSort.SeriesNumber && query.SeriesId is { } sid)
        {
            ordered = q.OrderBy(b => b.Series.Where(s => s.SeriesId == sid).Select(s => s.SerNo).First()).ThenBy(b => b.SearchTitle);
        }
        else if (query.Sort == BookSort.Added)
        {
            ordered = q.OrderByDescending(b => b.RegisteredAt);
        }
        else
        {
            ordered = (query.Sort is null && relevance is not null ? relevance(q) : q.OrderBy(b => b.SearchTitle)).ThenByDescending(b => b.DocDate);
        }

        return PageAsync(scope, ordered.ThenBy(b => b.Id), query.Page, query.PageSize, query.CountTotal ? count : null, ct);
    }

    private async Task<Page<BookSummary>> PageAsync(Scope scope, IQueryable<Book> ordered, int page, int pageSize, IQueryable<long>? countQuery, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var rows = await ordered.Skip((page - 1) * pageSize).Take(pageSize + 1)
            .Select(b => new
            {
                b.Id, b.LibraryId, b.RelPath, b.Title, b.FileName, b.Format, b.FileSize, b.Lang, b.DocDate, b.RegisteredAt, b.Annotation, b.Cover, b.CoverVersion, b.DupGroupKey,
            })
            .ToListAsync(ct);
        var hasNext = rows.Count > pageSize;
        if (hasNext)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        var total = countQuery is null ? (long?)null : page == 1 && !hasNext ? rows.Count : await countQuery.LongCountAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var related = await RelatedAsync(ids, scope.Lang, ct);

        var editions = new Dictionary<long, int>();
        if (rows.Count > 0)
        {
            var keys = rows.Select(r => r.DupGroupKey).Distinct().ToList();
            editions = await Visible(scope).Where(b => keys.Contains(b.DupGroupKey))
                .GroupBy(b => b.DupGroupKey).Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        }

        var uploads = new Dictionary<(int, string), UploadInfo>();
        if (rows.Count > 0)
        {
            var libs = rows.Select(r => r.LibraryId).Distinct().ToList();
            var paths = rows.Select(r => r.RelPath).Distinct().ToList();
            var found = await db.Uploads.AsNoTracking().Where(u => libs.Contains(u.LibraryId) && paths.Contains(u.RelPath))
                .Select(u => new
                {
                    u.Id, u.LibraryId, u.RelPath, u.IsPrivate, u.UserId, u.UploadedAt,
                    UserName = db.Users.Where(x => x.Id == u.UserId).Select(x => x.UserName).FirstOrDefault(),
                })
                .ToListAsync(ct);
            uploads = found.ToDictionary(u => (u.LibraryId, u.RelPath),
                u => new UploadInfo(u.Id, u.IsPrivate, u.UserId != null && u.UserId == scope.UserId, u.UserName, u.UploadedAt));
        }

        var reading = await ReadingAsync(scope.UserId, ids, ct);
        var items = rows.Select(r => new BookSummary(
            r.Id, r.LibraryId, r.Title, r.FileName, r.Format, r.FileSize, r.Lang, r.DocDate, r.RegisteredAt, r.Annotation, r.Cover,
            related.Authors.GetValueOrDefault(r.Id) ?? [],
            related.Series.GetValueOrDefault(r.Id) ?? [],
            related.Genres.GetValueOrDefault(r.Id) ?? [],
            editions.GetValueOrDefault(r.DupGroupKey, 1),
            uploads.GetValueOrDefault((r.LibraryId, r.RelPath)),
            r.CoverVersion,
            reading.GetValueOrDefault(r.Id))).ToList();
        return new Page<BookSummary>(items, page, pageSize, hasNext, total);
    }

    private async Task<Dictionary<long, ReadingInfo>> ReadingAsync(Guid? userId, List<long> ids, CancellationToken ct)
    {
        if (userId is null || ids.Count == 0)
        {
            return [];
        }

        var statuses = await db.BookStatuses.Where(s => s.UserId == userId && ids.Contains(s.BookId) && s.Status != ReadingStatus.None)
            .ToDictionaryAsync(s => s.BookId, s => s.Status, ct);
        var progress = await db.ReadingStates.Where(r => r.UserId == userId && ids.Contains(r.BookId) && r.Progress > 0)
            .ToDictionaryAsync(r => r.BookId, r => r.Progress, ct);
        return statuses.Keys.Union(progress.Keys)
            .ToDictionary(id => id, id => new ReadingInfo(statuses.GetValueOrDefault(id), progress.GetValueOrDefault(id)));
    }

    private sealed record Related(
        Dictionary<long, List<AuthorRef>> Authors,
        Dictionary<long, List<SeriesInfo>> Series,
        Dictionary<long, List<GenreRef>> Genres);

    private async Task<Related> RelatedAsync(List<long> ids, string lang, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return new Related([], [], []);
        }

        var authors = (await db.BookAuthors.AsNoTracking().Where(x => ids.Contains(x.BookId))
                .OrderBy(x => x.Position)
                .Select(x => new { x.BookId, x.AuthorId, x.Author!.FullName }).ToListAsync(ct))
            .GroupBy(x => x.BookId).ToDictionary(g => g.Key, g => g.Select(x => new AuthorRef(x.AuthorId, x.FullName)).ToList());
        var series = (await db.BookSeries.AsNoTracking().Where(x => ids.Contains(x.BookId))
                .Select(x => new { x.BookId, x.SeriesId, x.Series!.Name, x.SerNo }).ToListAsync(ct))
            .GroupBy(x => x.BookId).ToDictionary(g => g.Key, g => g.Select(x => new SeriesInfo(x.SeriesId, x.Name, x.SerNo)).ToList());
        var genres = (await db.BookGenres.AsNoTracking().Where(x => ids.Contains(x.BookId))
                .Select(x => new { x.BookId, x.GenreId, x.Genre!.Code, x.Genre.Section }).ToListAsync(ct))
            .GroupBy(x => x.BookId).ToDictionary(g => g.Key, g => g.Select(x => ToGenreRef(x.GenreId, x.Code, x.Section, lang)).ToList());
        return new Related(authors, series, genres);
    }

    private GenreRef ToGenreRef(int id, string code, string section, string lang) =>
        new(id, code, genreCatalog.GenreName(code, lang), section, genreCatalog.SectionName(section, lang));

    public async Task<BookSummary?> BookAsync(Scope scope, long id, CancellationToken ct = default)
    {
        var page = await PageAsync(scope with { HideDuplicates = false }, Visible(scope).Where(b => b.Id == id).OrderBy(b => b.Id), 1, 1, null, ct);
        return page.Items.FirstOrDefault();
    }

    public Task<bool> CanSeeBookAsync(Scope scope, long id, CancellationToken ct = default) => Visible(scope).AnyAsync(b => b.Id == id, ct);

    /// <summary>Visible books whose file has this KOReader document hash (copies of one file share it), oldest first.</summary>
    public Task<long[]> BooksByKoreaderHashAsync(Scope scope, string hash, CancellationToken ct = default) =>
        Visible(scope).Where(b => b.KoreaderHash == hash).OrderBy(b => b.Id).Select(b => b.Id).ToArrayAsync(ct);

    /// <summary>Loads the entity with its library and corrections for file access, honoring the scope.</summary>
    public async Task<Book?> BookEntityAsync(Scope scope, long id, CancellationToken ct = default)
    {
        var book = await Visible(scope).Include(b => b.Library).Include(b => b.Authors.OrderBy(a => a.Position)).ThenInclude(a => a.Author)
            .Include(b => b.Series).ThenInclude(s => s.Series).Include(b => b.Genres).ThenInclude(g => g.Genre)
            .AsSplitQuery()
            .FirstOrDefaultAsync(b => b.Id == id, ct);
        if (book is not null)
        {
            book.Edit = await db.BookEdits.AsNoTracking()
                .FirstOrDefaultAsync(e => e.LibraryId == book.LibraryId && e.RelPath == book.RelPath && e.EntryName == book.EntryName, ct);
        }

        return book;
    }

    public async Task<BookSummary?> RandomBookAsync(Scope scope, CancellationToken ct = default)
    {
        var q = Visible(scope);
        var max = await q.MaxAsync(b => (long?)b.Id, ct);
        if (max is null)
        {
            return null;
        }

        var pivot = Random.Shared.NextInt64(1, max.Value + 1);
        var id = await q.Where(b => b.Id >= pivot).OrderBy(b => b.Id).Select(b => (long?)b.Id).FirstOrDefaultAsync(ct)
                 ?? await q.OrderBy(b => b.Id).Select(b => (long?)b.Id).FirstOrDefaultAsync(ct);
        return id is null ? null : await BookAsync(scope, id.Value, ct);
    }

    // ------------------------------------------------------------------ authors & series

    public Task<Page<NamedCount>> AuthorsAsync(Scope scope, NameQuery query, CancellationToken ct = default)
    {
        var visible = Visible(scope);
        var q = db.Authors.AsNoTracking().Where(a => a.Books.Any(ba => visible.Any(b => b.Id == ba.BookId)))
            .Select(a => new SearchRow { Id = a.Id, Name = a.FullName, Text = a.SearchName, LangCode = a.LangCode });
        return NamesAsync(q, query, ids => db.BookAuthors.Where(x => ids.Contains(x.AuthorId) && visible.Any(b => b.Id == x.BookId)).Select(x => x.AuthorId), ct);
    }

    public Task<Page<NamedCount>> SeriesAsync(Scope scope, NameQuery query, CancellationToken ct = default)
    {
        var visible = Visible(scope);
        if (query.AuthorId is { } authorId)
        {
            visible = visible.Where(b => b.Authors.Any(a => a.AuthorId == authorId));
        }

        var q = db.Series.AsNoTracking().Where(s => s.Books.Any(bs => visible.Any(b => b.Id == bs.BookId)))
            .Select(s => new SearchRow { Id = s.Id, Name = s.Name, Text = s.SearchName, LangCode = s.LangCode });
        return NamesAsync(q, query, ids => db.BookSeries.Where(x => ids.Contains(x.SeriesId) && visible.Any(b => b.Id == x.BookId)).Select(x => x.SeriesId), ct);
    }

    /// <param name="all">Every author or series the caller may see.</param>
    /// <param name="books">For the given ids: the id once per visible book.</param>
    private async Task<Page<NamedCount>> NamesAsync(IQueryable<SearchRow> all, NameQuery query, Func<long[], IQueryable<long>> books, CancellationToken ct)
    {
        var q = query.Lang is { } lang and not LangCode.All ? all.Where(r => r.LangCode == lang) : all;
        var key = Key(query.Text);
        if (key.Length == 0)
        {
            return await NamePageAsync(q.OrderBy(r => r.Text), query, books, ct);
        }

        if (query.Match != TextMatch.Contains)
        {
            q = query.Match == TextMatch.Exact ? q.Where(r => r.Text == key) : q.Where(r => EF.Functions.Like(r.Text, Like(key) + "%"));
            return await NamePageAsync(q.OrderBy(r => r.Text), query, books, ct);
        }

        var ordered = WithWords(q, key).OrderBy(r => r.Text == key ? 0 : EF.Functions.Like(r.Text, Like(key) + "%") ? 1 : 2).ThenBy(r => r.Text);
        var found = await NamePageAsync(ordered, query, books, ct);
        if (found.Items.Count > 0 || await WithWords(all, key).AnyAsync(ct))
        {
            return found;
        }

        var similar = await SimilarAsync(q, key, ct);
        return similar.Length == 0
            ? found
            : await NamePageAsync(q.Where(r => similar.Contains(r.Id)).OrderBy(r => Array.IndexOf(similar, r.Id)), query, books, ct) with { Similar = true };
    }

    private static async Task<Page<NamedCount>> NamePageAsync(IOrderedQueryable<SearchRow> ordered, NameQuery query, Func<long[], IQueryable<long>> books, CancellationToken ct)
    {
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 500);
        var rows = await ordered.ThenBy(r => r.Id).Skip((page - 1) * size).Take(size + 1).Select(r => new { r.Id, r.Name }).ToListAsync(ct);
        var hasNext = rows.Count > size;
        if (hasNext)
        {
            rows.RemoveAt(size);
        }

        var ids = rows.Select(r => r.Id).ToArray();
        var counts = await books(ids).GroupBy(id => id).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var total = query.CountTotal ? await ordered.LongCountAsync(ct) : (long?)null;
        return new Page<NamedCount>(rows.Select(r => new NamedCount(r.Id, r.Name, counts.GetValueOrDefault(r.Id))).ToList(), page, size, hasNext, total);
    }

    /// <summary>Null when the caller can see none of the author's books: the name alone may come from a private upload.</summary>
    public Task<AuthorRef?> AuthorAsync(Scope scope, long id, CancellationToken ct = default)
    {
        var visible = Visible(scope);
        return db.Authors.AsNoTracking().Where(a => a.Id == id && a.Books.Any(ba => visible.Any(b => b.Id == ba.BookId)))
            .Select(a => new AuthorRef(a.Id, a.FullName)).FirstOrDefaultAsync(ct);
    }

    /// <summary>Null when the caller can see none of the books in the series.</summary>
    public Task<AuthorRef?> SeriesNameAsync(Scope scope, long id, CancellationToken ct = default)
    {
        var visible = Visible(scope);
        return db.Series.AsNoTracking().Where(s => s.Id == id && s.Books.Any(bs => visible.Any(b => b.Id == bs.BookId)))
            .Select(s => new AuthorRef(s.Id, s.Name)).FirstOrDefaultAsync(ct);
    }

    // ------------------------------------------------------------------ alphabet

    public enum AlphabetKind
    {
        Books,
        Authors,
        Series,
    }

    /// <summary>Groups names by the next character after <paramref name="prefix"/> (SimpleOPDS alphabet navigation).</summary>
    public async Task<IReadOnlyList<AlphabetGroup>> AlphabetAsync(Scope scope, AlphabetKind kind, LangCode lang, string? prefix, CancellationToken ct = default,
        string? bookLanguage = null, string? format = null)
    {
        var p = Key(prefix);
        var len = p.Length + 1;
        var like = Like(p) + "%";
        var visible = WithFilters(Visible(scope), bookLanguage, format);
        IQueryable<string> names = kind switch
        {
            AlphabetKind.Books => (scope.HideDuplicates ? PrimaryEditions(visible, scope) : visible)
                .Where(b => lang == LangCode.All || b.LangCode == lang).Select(b => b.SearchTitle),
            AlphabetKind.Authors => db.Authors.Where(a => (lang == LangCode.All || a.LangCode == lang) && a.Books.Any(ba => visible.Any(b => b.Id == ba.BookId)))
                .Select(a => a.SearchName),
            _ => db.Series.Where(s => (lang == LangCode.All || s.LangCode == lang) && s.Books.Any(bs => visible.Any(b => b.Id == bs.BookId)))
                .Select(s => s.SearchName),
        };

        var groups = await names.Where(n => EF.Functions.Like(n, like) && n.Length >= len)
            .GroupBy(n => n.Substring(0, len))
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return groups.Select(g => new AlphabetGroup(g.Key, g.Count)).OrderBy(g => g.Prefix, StringComparer.Ordinal).ToList();
    }

    // ------------------------------------------------------------------ genres

    public async Task<IReadOnlyList<GenreSectionInfo>> GenreSectionsAsync(Scope scope, CancellationToken ct = default)
    {
        var visible = Visible(scope);
        var counts = await db.BookGenres.Where(x => visible.Any(b => b.Id == x.BookId))
            .GroupBy(x => x.Genre!.Section).Select(g => new { g.Key, Count = g.Select(x => x.BookId).Distinct().Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var order = genreCatalog.SectionOrder.Select((s, i) => (s, i)).ToDictionary(t => t.s, t => t.i);
        return counts.Select(kv => new GenreSectionInfo(kv.Key, genreCatalog.SectionName(kv.Key, scope.Lang), kv.Value))
            .OrderBy(s => order.GetValueOrDefault(s.Key, int.MaxValue)).ThenBy(s => s.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    public async Task<IReadOnlyList<GenreInfo>> GenresAsync(Scope scope, string section, CancellationToken ct = default)
    {
        var visible = Visible(scope);
        var rows = await db.BookGenres.Where(x => x.Genre!.Section == section && visible.Any(b => b.Id == x.BookId))
            .GroupBy(x => new { x.GenreId, x.Genre!.Code, x.Genre.Section }).Select(g => new { g.Key.GenreId, g.Key.Code, g.Key.Section, Count = g.Count() })
            .ToListAsync(ct);
        return rows.Select(r => new GenreInfo(r.GenreId, r.Code, genreCatalog.GenreName(r.Code, scope.Lang), r.Section, r.Count))
            .OrderBy(g => g.Name, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>Null when the caller can see no book of the genre: books bring their own genre names.</summary>
    public async Task<GenreRef?> GenreAsync(Scope scope, int id, CancellationToken ct = default)
    {
        var visible = Visible(scope);
        var g = await db.Genres.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Books.Any(bg => visible.Any(b => b.Id == bg.BookId)), ct);
        return g is null ? null : ToGenreRef(g.Id, g.Code, g.Section, scope.Lang);
    }

    public string SectionName(string section, string lang) => genreCatalog.SectionName(section, lang);

    // ------------------------------------------------------------------ the user's own lists

    private const int ListCovers = 3;

    /// <summary>The caller's statuses, history and shelves, counting only books they can see now. Null for anonymous callers.</summary>
    /// <param name="bookId">Fills <see cref="ShelfInfo.Contains"/>.</param>
    /// <param name="covers">Also load the last few covers of every list.</param>
    public async Task<ShelfOverview?> ShelvesAsync(Scope scope, long? bookId = null, bool covers = true, CancellationToken ct = default)
    {
        if (scope.UserId is not { } userId)
        {
            return null;
        }

        var visible = Visible(scope);
        var statuses = await ListInfosAsync(from s in db.BookStatuses
                                            join b in visible on s.BookId equals b.Id
                                            where s.UserId == userId && s.Status != ReadingStatus.None
                                            select new ListedBook { List = (long)s.Status, At = s.ChangedAt, Book = b }, covers, ct);
        var history = await ListInfosAsync(from r in db.ReadingStates
                                           join b in visible on r.BookId equals b.Id
                                           where r.UserId == userId
                                           select new ListedBook { List = 0, At = r.LastOpenedAt, Book = b }, covers, ct);
        var onShelves = await ListInfosAsync(from x in db.ShelfBooks
                                             join b in visible on x.BookId equals b.Id
                                             where x.Shelf!.UserId == userId
                                             select new ListedBook { List = x.ShelfId, At = x.AddedAt, Book = b }, covers, ct);
        var shelves = await db.Shelves.Where(s => s.UserId == userId).OrderBy(s => s.Position).ThenBy(s => s.Id)
            .Select(s => new { s.Id, s.Name, Contains = bookId != null && s.Books.Any(x => x.BookId == bookId) }).ToListAsync(ct);

        var none = new BookListInfo(0, []);
        return new ShelfOverview(
            new[] { ReadingStatus.WantToRead, ReadingStatus.Reading, ReadingStatus.Finished }.ToDictionary(s => s, s => statuses.GetValueOrDefault((long)s, none)),
            history.GetValueOrDefault(0, none),
            shelves.Select(s =>
            {
                var list = onShelves.GetValueOrDefault(s.Id, none);
                return new ShelfInfo(s.Id, s.Name, list.Books, list.Covers, s.Contains);
            }).ToList());
    }

    private sealed class ListedBook
    {
        public long List { get; init; }
        public DateTimeOffset At { get; init; }
        public required Book Book { get; init; }
    }

    private static async Task<Dictionary<long, BookListInfo>> ListInfosAsync(IQueryable<ListedBook> books, bool withCovers, CancellationToken ct)
    {
        var counts = await books.GroupBy(x => x.List).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var lists = new Dictionary<long, BookListInfo>();
        foreach (var (list, count) in counts)
        {
            lists[list] = new BookListInfo(count, !withCovers ? [] : await books.Where(x => x.List == list).OrderByDescending(x => x.At).ThenBy(x => x.Book.Id).Take(ListCovers)
                .Select(x => new CoverRef(x.Book.Id, x.Book.Title, x.Book.Format, x.Book.Cover, x.Book.CoverVersion)).ToListAsync(ct));
        }

        return lists;
    }

    /// <summary>Name of the caller's own shelf; null for anybody else's.</summary>
    public Task<bool> FollowsAnythingAsync(Scope scope, CancellationToken ct = default) => db.Follows.AnyAsync(f => f.UserId == scope.UserId, ct);

    public Task<string?> ShelfNameAsync(Scope scope, long id, CancellationToken ct = default) =>
        db.Shelves.Where(s => s.Id == id && s.UserId == scope.UserId).Select(s => s.Name).FirstOrDefaultAsync(ct);

    // ------------------------------------------------------------------ libraries & folders

    public async Task<IReadOnlyList<LibraryInfo>> LibrariesAsync(Scope scope, CancellationToken ct = default)
    {
        var q = db.Libraries.AsNoTracking().Where(l => l.Enabled);
        if (scope.AllowedLibraries is { } allowed)
        {
            q = q.Where(l => allowed.Contains(l.Id));
        }

        var libs = await q.OrderBy(l => l.Name).Select(l => new { l.Id, l.Name, l.LastScanFinishedAt, l.IsUploads }).ToListAsync(ct);
        var counts = await Visible(scope with { LibraryId = null }).GroupBy(b => b.LibraryId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return libs.Select(l => new LibraryInfo(l.Id, l.Name, counts.GetValueOrDefault(l.Id), l.LastScanFinishedAt, l.IsUploads)).ToList();
    }

    public async Task<CatalogListing?> CatalogAsync(Scope scope, int libraryId, long? catalogId, int page, int pageSize, CancellationToken ct = default)
    {
        if (!CanAccessLibrary(scope, libraryId))
        {
            return null;
        }

        var current = catalogId is null
            ? await db.Catalogs.AsNoTracking().FirstOrDefaultAsync(c => c.LibraryId == libraryId && c.ParentId == null, ct)
            : await db.Catalogs.AsNoTracking().FirstOrDefaultAsync(c => c.LibraryId == libraryId && c.Id == catalogId, ct);
        if (current is null)
        {
            return catalogId is null
                ? new CatalogListing(null, [], [], new Page<BookSummary>([], 1, pageSize, false, 0))
                : null;
        }

        var breadcrumbs = new List<CatalogNode>();
        var cursor = current;
        while (cursor.ParentId is { } parentId)
        {
            cursor = await db.Catalogs.AsNoTracking().FirstAsync(c => c.Id == parentId, ct);
            breadcrumbs.Insert(0, Node(cursor));
        }

        // Archives holding only other users' private uploads are not listed.
        var visible = Visible(scope with { LibraryId = libraryId });
        var children = await db.Catalogs.AsNoTracking().Where(c => c.ParentId == current.Id)
            .Where(c => c.Type == CatalogType.Directory || visible.Any(b => b.CatalogId == c.Id))
            .OrderBy(c => c.Type == CatalogType.Directory ? 0 : 1).ThenBy(c => c.Name)
            .Select(c => new CatalogNode(c.Id, c.Name, c.Path, c.Type, c.LibraryId)).ToListAsync(ct);
        var books = await BooksAsync(scope with { HideDuplicates = false, LibraryId = libraryId },
            new BookQuery { CatalogId = current.Id, Page = page, PageSize = pageSize }, ct);
        return new CatalogListing(Node(current), breadcrumbs, children, books);
    }

    private static CatalogNode Node(Catalog c) => new(c.Id, c.Name, c.Path, c.Type, c.LibraryId);

    // ------------------------------------------------------------------ stats

    public Task<Stats> StatsAsync(Scope scope, CancellationToken ct = default) => CachedAsync("stats", scope, async () =>
    {
        var visible = Visible(scope);
        return new Stats(
            await visible.LongCountAsync(ct),
            await db.BookAuthors.Where(x => visible.Any(b => b.Id == x.BookId)).Select(x => x.AuthorId).Distinct().LongCountAsync(ct),
            await db.BookSeries.Where(x => visible.Any(b => b.Id == x.BookId)).Select(x => x.SeriesId).Distinct().LongCountAsync(ct),
            await db.BookGenres.Where(x => visible.Any(b => b.Id == x.BookId)).Select(x => x.GenreId).Distinct().LongCountAsync(ct),
            await db.Libraries.LongCountAsync(l => l.Enabled && (scope.AllowedLibraries == null || scope.AllowedLibraries.Contains(l.Id)), ct),
            await db.Libraries.MaxAsync(l => l.LastScanFinishedAt, ct));
    });

    /// <summary>Languages and formats of the visible books, most frequent first. Regional variants count as their language ("en-us" → "en").</summary>
    public Task<FilterValues> FilterValuesAsync(Scope scope, CancellationToken ct = default) => CachedAsync("filters", scope, async () =>
    {
        var visible = Visible(scope);
        var languages = await visible.Where(b => b.Lang != null).GroupBy(b => b.Lang!).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var formats = await visible.GroupBy(b => b.Format).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        return new FilterValues(
            languages.GroupBy(l => l.Key.Split('-', '_')[0], l => l.Count).Where(g => g.Key.Length > 0)
                .OrderByDescending(g => g.Sum()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).Take(MaxFilterValues).ToList(),
            formats.OrderByDescending(f => f.Count).ThenBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key).Take(MaxFilterValues).ToList());
    });

    /// <summary>Badly tagged collections have hundreds of made-up languages.</summary>
    private const int MaxFilterValues = 100;

    /// <summary>Keeps a value per viewer, libraries and selected library for 10 minutes or until the catalog changes.</summary>
    private async Task<T> CachedAsync<T>(string what, Scope scope, Func<Task<T>> load)
        where T : class
    {
        var viewer = scope.IsAdmin ? "admin" : scope.UserId?.ToString("N") ?? "anon";
        var key = $"catalog:{what}:{viewer}:{(scope.AllowedLibraries is null ? "all" : string.Join(',', scope.AllowedLibraries))}:{scope.LibraryId}";
        if (cache.TryGetValue(key, out T? cached) && cached is not null)
        {
            return cached;
        }

        // Taken before loading: a change during the queries must not leave old values behind.
        var changed = StatsInvalidation.Token;
        var value = await load();
        using (var entry = cache.CreateEntry(key))
        {
            entry.Value = value;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            entry.AddExpirationToken(changed);
        }

        return value;
    }
}

/// <summary>Cancels cached statistics and filter values after a scan changes the catalog.</summary>
public static class StatsInvalidation
{
    private static CancellationTokenSource _cts = new();

    public static Microsoft.Extensions.Primitives.IChangeToken Token => new Microsoft.Extensions.Primitives.CancellationChangeToken(_cts.Token);

    public static void Invalidate()
    {
        var old = Interlocked.Exchange(ref _cts, new CancellationTokenSource());
        old.Cancel();
        old.Dispose();
    }
}
