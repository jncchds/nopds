namespace Nopds.Domain.Entities;

/// <summary>Fields of a book people can correct.</summary>
[Flags]
public enum EditedFields
{
    None = 0,
    Title = 1,
    Authors = 2,
    Series = 4,
    Genres = 8,
    Lang = 16,
    DocDate = 32,
    Annotation = 64,
    Cover = 128,

    /// <summary>Everything in <see cref="BookFields"/>.</summary>
    Text = Title | Authors | Series | Genres | Lang | DocDate | Annotation,
}

public sealed record SeriesEntry(string Name, int Number);

/// <summary>What the catalog says about a book, apart from its cover.</summary>
/// <param name="Authors">"Last First Middle", main author first.</param>
/// <param name="Genres">Genre codes.</param>
public sealed record BookFields(
    string Title,
    IReadOnlyList<string> Authors,
    IReadOnlyList<SeriesEntry> Series,
    IReadOnlyList<string> Genres,
    string? Lang,
    string? DocDate,
    string? Annotation)
{
    /// <summary>These fields with those named in <paramref name="edited"/> taken from <paramref name="edits"/>, even when empty there.</summary>
    public BookFields With(BookFields edits, EditedFields edited) => new(
        edited.HasFlag(EditedFields.Title) ? edits.Title : Title,
        edited.HasFlag(EditedFields.Authors) ? edits.Authors : Authors,
        edited.HasFlag(EditedFields.Series) ? edits.Series : Series,
        edited.HasFlag(EditedFields.Genres) ? edits.Genres : Genres,
        edited.HasFlag(EditedFields.Lang) ? edits.Lang : Lang,
        edited.HasFlag(EditedFields.DocDate) ? edits.DocDate : DocDate,
        edited.HasFlag(EditedFields.Annotation) ? edits.Annotation : Annotation);

    /// <summary>Fields whose values differ. Only authors have an order that matters.</summary>
    public EditedFields DifferentFrom(BookFields other) =>
        (Title == other.Title ? 0 : EditedFields.Title)
        | (Authors.SequenceEqual(other.Authors) ? 0 : EditedFields.Authors)
        | (Series.ToHashSet().SetEquals(other.Series) ? 0 : EditedFields.Series)
        | (Genres.ToHashSet().SetEquals(other.Genres) ? 0 : EditedFields.Genres)
        | (Lang == other.Lang ? 0 : EditedFields.Lang)
        | (DocDate == other.DocDate ? 0 : EditedFields.DocDate)
        | (Annotation == other.Annotation ? 0 : EditedFields.Annotation);
}

/// <summary>
/// Corrections people made to a book. Keyed by the file, not by the book row, so they outlive a removed and re-added book.
/// Whoever writes a book's fields holds the lock on its row, reads this, and applies it over the file's values.
/// </summary>
public class BookEdit
{
    public long Id { get; set; }
    public int LibraryId { get; set; }
    public Library? Library { get; set; }

    /// <summary>Matches <see cref="Book.RelPath"/>.</summary>
    public required string RelPath { get; set; }

    /// <summary>Matches <see cref="Book.EntryName"/>.</summary>
    public string? EntryName { get; set; }

    /// <summary>New on every save, so a save based on an older state can be refused.</summary>
    public Guid Version { get; set; }

    /// <summary>Only these fields count in <see cref="Values"/>; an edited field may be empty.</summary>
    public EditedFields Fields { get; set; }

    public required BookFields Values { get; set; }

    /// <summary>What the file (or the INPX index) says; refreshed whenever a scan reads the book again.</summary>
    public required BookFields Original { get; set; }

    /// <summary>Uploaded image in the data directory; null with <see cref="EditedFields.Cover"/> set means "no cover".</summary>
    public string? CoverFile { get; set; }

    /// <summary>The file's values with the edits on top.</summary>
    public BookFields Merged => Original.With(Values, Fields);
}
