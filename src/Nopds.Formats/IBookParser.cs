namespace Nopds.Formats;

public interface IBookParser
{
    /// <summary>Lowercase extensions (without dot) this parser handles.</summary>
    IReadOnlyCollection<string> Formats { get; }

    /// <summary>
    /// Raised when the parser learns to read more than before: books stored by an older version are read again on the
    /// next scan, once. Formats that never changed are at 0.
    /// </summary>
    short Version => 0;

    /// <summary>Reads metadata from a seekable stream. Throws on unreadable files.</summary>
    BookMetadata Parse(Stream stream, string fileName, bool includeCover);
}
