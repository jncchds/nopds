using Nopds.Domain.Entities;
using Nopds.Formats;

namespace Nopds.Conversion;

internal static class MetadataMerge
{
    /// <summary>
    /// Copies fields that <paramref name="target"/> lacks from <paramref name="source"/>. A field somebody edited
    /// (<see cref="BookMetadata.Edited"/>) is final on either side, even when it is empty.
    /// </summary>
    public static BookMetadata FillGaps(BookMetadata target, BookMetadata source)
    {
        bool Take(EditedFields field, bool missing) => source.Edited.HasFlag(field) || (missing && !target.Edited.HasFlag(field));

        if (Take(EditedFields.Title, string.IsNullOrWhiteSpace(target.Title)))
        {
            target.Title = source.Title;
        }

        if (Take(EditedFields.Lang, string.IsNullOrWhiteSpace(target.Lang)))
        {
            target.Lang = source.Lang;
        }

        if (Take(EditedFields.Annotation, string.IsNullOrWhiteSpace(target.Annotation)))
        {
            target.Annotation = source.Annotation;
        }

        if (Take(EditedFields.DocDate, string.IsNullOrWhiteSpace(target.DocDate)))
        {
            target.DocDate = source.DocDate;
        }

        if (Take(EditedFields.Authors, target.Authors.Count == 0))
        {
            Replace(target.Authors, source.Authors);
        }

        if (Take(EditedFields.Genres, target.Genres.Count == 0))
        {
            Replace(target.Genres, source.Genres);
        }

        if (Take(EditedFields.Series, target.Series.Count == 0))
        {
            Replace(target.Series, source.Series);
        }

        if (source.Edited.HasFlag(EditedFields.Cover))
        {
            target.Cover = source.Cover;
        }

        target.Edited |= source.Edited;
        return target;
    }

    /// <summary>Catalog metadata wins; the file's own metadata fills what the catalog lacks.</summary>
    public static BookMetadata Combine(BookMetadata catalog, BookMetadata? embedded)
    {
        var result = FillGaps(FillGaps(new BookMetadata(), catalog), embedded ?? new BookMetadata());
        result.Cover = catalog.Edited.HasFlag(EditedFields.Cover) ? catalog.Cover : catalog.Cover ?? embedded?.Cover;
        return result;
    }

    private static void Replace<T>(List<T> target, List<T> source)
    {
        target.Clear();
        target.AddRange(source);
    }
}
