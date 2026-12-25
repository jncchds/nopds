namespace Nopds.Domain.Entities;

public enum MarkKind : short
{
    Bookmark = 0,

    /// <summary>A passage with a color and perhaps a note.</summary>
    Highlight = 1,
}

public enum MarkColor : short
{
    Yellow = 0,
    Green = 1,
    Blue = 2,
    Pink = 3,
}

/// <summary>
/// A place or passage a user marked in the web reader; nobody else sees it. The location alone breaks when a converted
/// book is generated anew, so the text around it is kept too and the reader looks for that.
/// </summary>
public class BookMark
{
    public const int MaxPerBook = 1000;
    public const int MaxLocation = 2048;
    public const int MaxChapter = 300;
    public const int MaxQuote = 10_000;
    public const int MaxContext = 200;
    public const int MaxNote = 5000;

    public long Id { get; set; }
    public Guid UserId { get; set; }
    public long BookId { get; set; }
    public Book? Book { get; set; }
    public MarkKind Kind { get; set; }

    /// <summary>EPUB CFI, or the page of a PDF.</summary>
    public required string Location { get; set; }

    /// <summary>0..1 through the book, for the list and its order.</summary>
    public double Progress { get; set; }

    public string? Chapter { get; set; }

    /// <summary>The marked text; for a bookmark the text the page starts with. Null where there is none (pictures, PDFs).</summary>
    public string? Quote { get; set; }

    /// <summary>The text right before and after <see cref="Quote"/>.</summary>
    public string? Before { get; set; }

    public string? After { get; set; }
    public MarkColor Color { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
