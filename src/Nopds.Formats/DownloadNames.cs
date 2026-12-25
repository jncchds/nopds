using Nopds.Domain.Entities;

namespace Nopds.Formats;

/// <summary>File names books are given when they leave the library.</summary>
public static class DownloadNames
{
    /// <param name="byTitle">"Author - Title" instead of the name the file has in the library.</param>
    public static string For(Book book, string format, bool byTitle)
    {
        var baseName = byTitle ? book.Title : Path.GetFileNameWithoutExtension(book.FileName);
        var authors = book.Authors.Count > 0 && byTitle && book.Authors[0].Author is { } a
            ? a.FullName.Split(' ')[0] + " - "
            : string.Empty;
        var name = (authors + baseName).Trim();
        if (name.Length > 120)
        {
            name = name[..120];
        }

        return name + "." + format;
    }
}
