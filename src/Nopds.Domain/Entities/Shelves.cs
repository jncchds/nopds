namespace Nopds.Domain.Entities;

public enum ReadingStatus : short
{
    None = 0,
    WantToRead = 1,
    Reading = 2,
    Finished = 3,
}

/// <summary>
/// What a user means to do with a book, or did. Separate from <see cref="ReadingState"/>, the history of opened and
/// downloaded books: a book can be planned without ever being opened. Changed by <see cref="ReadingStatusRules"/> and by hand.
/// </summary>
public class BookStatus
{
    public Guid UserId { get; set; }
    public long BookId { get; set; }
    public Book? Book { get; set; }

    /// <summary><see cref="ReadingStatus.None"/> is stored when chosen by hand, so an old position doesn't bring a status back.</summary>
    public ReadingStatus Status { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    /// <summary>Chosen by the user, and no reading has been noticed since.</summary>
    public bool ByHand { get; set; }
}

/// <summary>A user's own named list of books; nobody else sees it.</summary>
public class Shelf
{
    public const int MaxName = 100;
    public const int MaxPerUser = 100;
    public const int MaxBooks = 5000;

    public long Id { get; set; }
    public Guid UserId { get; set; }
    public required string Name { get; set; }

    /// <summary>The name without case, unique per user.</summary>
    public required string NameKey { get; set; }

    /// <summary>Place among the user's shelves.</summary>
    public int Position { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public List<ShelfBook> Books { get; set; } = [];
}

public class ShelfBook
{
    public long ShelfId { get; set; }
    public Shelf? Shelf { get; set; }
    public long BookId { get; set; }
    public Book? Book { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}
