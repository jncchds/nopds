using Nopds.Domain.Entities;

namespace Nopds.Infrastructure.Browse;

/// <summary>Visibility of the catalog for the current caller.</summary>
/// <param name="IsAdmin">Admins also see other users' private uploads.</param>
public sealed record Scope(int[]? AllowedLibraries, int? LibraryId, bool HideDuplicates, string[] PreferredFormats, string Lang, Guid? UserId = null, bool IsAdmin = false)
{
    public Scope WithLibrary(int? libraryId) => this with { LibraryId = libraryId };
}

public enum TextMatch
{
    /// <summary>Every word of the text, in any order: in a book's title, authors or series, or in the name.</summary>
    Contains,
    Begins,
    Exact,
}

public enum BookSort
{
    Title,
    Added,
    SeriesNumber,

    /// <summary>For the history, a status, a shelf or the new books of follows: last opened, changed, added or found first.</summary>
    Shelf,
}

public sealed record BookQuery
{
    public string? Text { get; init; }
    public TextMatch Match { get; init; } = TextMatch.Contains;
    public LangCode? Lang { get; init; }
    public long? AuthorId { get; init; }
    public long? SeriesId { get; init; }

    /// <summary>Only books that belong to no series (used with <see cref="AuthorId"/>).</summary>
    public bool WithoutSeries { get; init; }

    public int? GenreId { get; init; }
    public string? GenreSection { get; init; }
    public long? CatalogId { get; init; }

    /// <summary>List all editions (duplicate group) of this book.</summary>
    public long? EditionsOf { get; init; }

    /// <summary>Books on this user's shelf (opened or downloaded).</summary>
    public Guid? ShelfOf { get; init; }

    /// <summary>Books with this status for the scope's user.</summary>
    public ReadingStatus? Status { get; init; }

    /// <summary>Books on this shelf of the scope's user; nothing for anybody else's shelf.</summary>
    public long? OnShelf { get; init; }

    /// <summary>New books of the authors and series the scope's user follows.</summary>
    public bool News { get; init; }

    /// <summary>A user's own list shows exactly the editions put there, also when duplicates are hidden.</summary>
    public bool IsPersonal => ShelfOf is not null || Status is not null || OnShelf is not null || News;

    /// <summary>Filter by the book's declared language (e.g. "uk").</summary>
    public string? BookLanguage { get; init; }

    public string? Format { get; init; }

    /// <summary>Null: by relevance for a word search (<see cref="TextMatch.Contains"/>), by title otherwise.</summary>
    public BookSort? Sort { get; init; }

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 60;
    public bool CountTotal { get; init; }
}

public sealed record NameQuery
{
    public string? Text { get; init; }
    public TextMatch Match { get; init; } = TextMatch.Begins;
    public LangCode? Lang { get; init; }

    /// <summary>For series: only series that contain books by this author.</summary>
    public long? AuthorId { get; init; }

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 60;
    public bool CountTotal { get; init; }
}

/// <param name="Similar">Nothing has the searched words; these come close (typos).</param>
public sealed record Page<T>(IReadOnlyList<T> Items, int PageNumber, int PageSize, bool HasNext, long? Total, bool Similar = false);

public sealed record AuthorRef(long Id, string Name);

public sealed record SeriesInfo(long Id, string Name, int Number);

public sealed record GenreRef(int Id, string Code, string Name, string Section, string SectionName);

public sealed record BookSummary(
    long Id,
    int LibraryId,
    string Title,
    string FileName,
    string Format,
    long FileSize,
    string? Lang,
    string? DocDate,
    DateTimeOffset RegisteredAt,
    string? Annotation,
    CoverState Cover,
    IReadOnlyList<AuthorRef> Authors,
    IReadOnlyList<SeriesInfo> Series,
    IReadOnlyList<GenreRef> Genres,
    int Editions,
    UploadInfo? Upload = null,
    int CoverVersion = 0,
    ReadingInfo? Reading = null);

/// <summary>The caller's status and progress, on books where they have either.</summary>
/// <param name="Progress">0..1 fraction read.</param>
public sealed record ReadingInfo(ReadingStatus Status, double Progress);

/// <summary>What it takes to show a small cover.</summary>
public sealed record CoverRef(long Id, string Title, string Format, CoverState Cover, int CoverVersion);

/// <param name="Books">Only books the user can see now.</param>
/// <param name="Covers">The last few books.</param>
public sealed record BookListInfo(int Books, IReadOnlyList<CoverRef> Covers);

/// <param name="Contains">Whether the book asked about is on the shelf.</param>
public sealed record ShelfInfo(long Id, string Name, int Books, IReadOnlyList<CoverRef> Covers, bool Contains = false);

/// <summary>A user's lists: every status (also empty ones), the history and the shelves in the user's order.</summary>
public sealed record ShelfOverview(IReadOnlyDictionary<ReadingStatus, BookListInfo> Statuses, BookListInfo History, IReadOnlyList<ShelfInfo> Shelves);

/// <summary>Set for books that came from a user upload.</summary>
/// <param name="Mine">The caller uploaded it (and may change its privacy).</param>
public sealed record UploadInfo(long Id, bool IsPrivate, bool Mine, string? UploadedBy, DateTimeOffset UploadedAt);

public sealed record NamedCount(long Id, string Name, int Books);

public sealed record AlphabetGroup(string Prefix, int Count);

public sealed record GenreSectionInfo(string Key, string Name, int Books);

public sealed record GenreInfo(int Id, string Code, string Name, string Section, int Books);

public sealed record LibraryInfo(int Id, string Name, int Books, DateTimeOffset? LastScanFinishedAt, bool IsUploads = false);

public sealed record CatalogNode(long Id, string Name, string Path, CatalogType Type, int? LibraryId);

public sealed record CatalogListing(CatalogNode? Current, IReadOnlyList<CatalogNode> Breadcrumbs, IReadOnlyList<CatalogNode> Children, Page<BookSummary> Books);

/// <summary>Values worth offering as filters: languages without region, and file formats.</summary>
public sealed record FilterValues(IReadOnlyList<string> Languages, IReadOnlyList<string> Formats);

public sealed record Stats(long Books, long Authors, long Series, long Genres, long Libraries, DateTimeOffset? LastScan);
