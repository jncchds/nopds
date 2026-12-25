namespace Nopds.Domain.Entities;

public enum FollowKind : short
{
    Author = 1,
    Series = 2,
}

/// <summary>
/// A user wants to hear about new books of an author or in a series; nobody else sees it. It holds the normalized name, not the
/// row of the author: scans and edits remove rows without books and make them again, and the follow must outlive that.
/// </summary>
public class Follow
{
    public const int MaxPerUser = 500;

    public long Id { get; set; }
    public Guid UserId { get; set; }
    public FollowKind Kind { get; set; }

    /// <summary><see cref="Author.SearchName"/> or <see cref="Series.SearchName"/>.</summary>
    public required string Key { get; set; }

    /// <summary>For display while no book has the name.</summary>
    public required string Name { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Books added to the catalog before this were not new when the user was last informed.</summary>
    public DateTimeOffset CheckedAt { get; set; }
}

public enum KnownState : short
{
    /// <summary>The user has heard of the book, or it was there before the follow.</summary>
    Heard = 0,

    /// <summary>New, but the user can't see it; it is news if that changes soon.</summary>
    HiddenNew = 1,

    /// <summary>Not new, and the user can't see it.</summary>
    HiddenOld = 2,
}

/// <summary>
/// A book of a followed author or series that needs no more attention. Rows stay when the book goes, without a foreign key: a
/// missing file that comes back, or a moved one, gets a new book row, and <see cref="Work"/> or <see cref="ContentKey"/> tell it is known.
/// </summary>
public class FollowKnown
{
    public long FollowId { get; set; }
    public long BookId { get; set; }

    /// <summary><see cref="Book.DupGroupKey"/>: other formats and copies are the same work.</summary>
    public long Work { get; set; }

    /// <summary><see cref="Book.KoreaderHash"/>: the same file, also when an edit of its title or authors got lost on the way.</summary>
    public string? ContentKey { get; set; }

    public KnownState State { get; set; }
}

/// <summary>A new book for a user. The ids of one user grow with time, so "seen up to" is one number.</summary>
public class FollowNews
{
    public long Id { get; set; }
    public Guid UserId { get; set; }

    /// <summary>No foreign key: the row is given the new book when the file moved.</summary>
    public long BookId { get; set; }

    public long Work { get; set; }
    public DateTimeOffset FoundAt { get; set; }

    /// <summary>Still to be sent; only set for ways of sending that the user had switched on.</summary>
    public bool TelegramPending { get; set; }

    public bool MailPending { get; set; }
}

/// <summary>How a user wants to be told about new books, and what was sent.</summary>
public class NoticeSettings
{
    public Guid UserId { get; set; }

    /// <summary>The highest <see cref="FollowNews.Id"/> the user has seen on the web.</summary>
    public long SeenUpTo { get; set; }

    /// <summary>The language of the web app when the user chose; for users who follow the browser's language.</summary>
    public string? Lang { get; set; }

    public bool Telegram { get; set; }

    /// <summary>Switched off because the user blocked the bot.</summary>
    public bool TelegramBlocked { get; set; }

    public DateTimeOffset? TelegramSentAt { get; set; }

    /// <summary>After a failure: not before this.</summary>
    public DateTimeOffset? TelegramRetryAt { get; set; }

    public int TelegramFailures { get; set; }

    public bool Mail { get; set; }

    /// <summary>The user's own address, confirmed with a code. Never the one of the e-reader.</summary>
    public string? MailAddress { get; set; }

    public DateTimeOffset? MailSentAt { get; set; }
    public DateTimeOffset? MailRetryAt { get; set; }
    public int MailFailures { get; set; }

    /// <summary>Not confirmed yet.</summary>
    public string? NewAddress { get; set; }

    /// <summary>SHA-256 of the code that was sent to <see cref="NewAddress"/>.</summary>
    public string? CodeHash { get; set; }

    public DateTimeOffset? CodeExpiresAt { get; set; }
    public int CodeTries { get; set; }

    /// <summary>In the links of the mails; can switch off the mails and nothing else.</summary>
    public string? UnsubscribeToken { get; set; }
}
