using Nopds.Formats.Pdf;

namespace Nopds.Formats.Parsers;

/// <summary>
/// PDF: metadata from XMP and the document information, cover rendered from page 1. A file that cannot be read
/// (broken, encrypted, over the limits) is still a book, titled by its file name.
/// </summary>
public sealed class PdfParser : IBookParser
{
    private const int CoverWidth = 800;
    private const int CoverHeight = 1200;
    private const long MetadataBytes = 64L * 1024 * 1024;
    private const long CoverBytes = 256L * 1024 * 1024;
    private static readonly TimeSpan MetadataTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CoverTime = TimeSpan.FromSeconds(20);

    public IReadOnlyCollection<string> Formats { get; } = ["pdf"];

    /// <summary>1: metadata and covers; before that only the file name was used.</summary>
    public short Version => 1;

    public BookMetadata Parse(Stream stream, string fileName, bool includeCover)
    {
        if (includeCover)
        {
            // The caller wants the picture only; the metadata is in the database.
            var jpeg = Pdfium.RenderFirstPage(stream, CoverWidth, CoverHeight, CoverBytes, CoverTime);
            return new BookMetadata
            {
                Title = DocumentMeta.TitleFromFileName(fileName),
                Cover = jpeg is null ? null : new CoverImage(jpeg, "image/jpeg"),
            };
        }

        var info = Pdfium.ReadInfo(stream, MetadataBytes, MetadataTime, "Title", "Author", "Subject", "CreationDate") ?? [];
        var (xmp, language) = ReadCatalog(stream);
        var title = PdfText.Title(xmp?.Title) ?? PdfText.Title(info.GetValueOrDefault("Title"));
        var meta = new BookMetadata
        {
            Title = title ?? DocumentMeta.TitleFromFileName(fileName),
            Annotation = PdfText.Title(xmp?.Description) ?? PdfText.Title(info.GetValueOrDefault("Subject")),
            DocDate = PdfText.Year(xmp?.Date) ?? PdfText.Year(info.GetValueOrDefault("CreationDate")),
        };
        meta.Lang = PdfText.Language(xmp?.Language, meta.Title) ?? PdfText.Language(language, meta.Title);

        var authors = PdfText.Authors(xmp?.Creators ?? []).ToList();
        foreach (var author in authors.Count > 0 ? authors : PdfText.Authors([info.GetValueOrDefault("Author")]))
        {
            DocumentMeta.AddAuthors(meta, author);
        }

        foreach (var subject in xmp?.Subjects ?? [])
        {
            if (PdfText.Clean(subject)?.ToLowerInvariant() is { Length: <= 64 } genre && !meta.Genres.Contains(genre))
            {
                meta.Genres.Add(genre);
            }
        }

        return meta;
    }

    private static (XmpPacket? Xmp, string? Language) ReadCatalog(Stream stream)
    {
        var source = new PdfSource(stream, MetadataBytes, MetadataTime);
        try
        {
            var (xmp, language) = PdfCatalog.Read(source);
            return (xmp is null ? null : XmpPacket.Parse(xmp), language);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or EndOfStreamException or OverflowException)
        {
            return source.Error is null ? (null, null) : throw new IOException(source.Error.Message, source.Error);
        }
    }
}
