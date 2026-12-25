using System.IO.Compression;
using Microsoft.Net.Http.Headers;
using Nopds.Conversion;
using Nopds.Domain.Entities;
using Nopds.Domain.Text;
using Nopds.Formats;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Reading;
using Nopds.Infrastructure.Settings;

namespace Nopds.Web.Infrastructure;

/// <summary>Serves book files (original, zipped or converted) and records downloads on the user's shelf.</summary>
public sealed class BookFiles(ConversionService conversion, SettingsStore settings, NopdsDbContext db, ILogger<BookFiles> log)
{
    public async Task<IResult> ServeAsync(HttpContext http, Book book, string? format, bool zip, bool inline, Guid? userId, CancellationToken ct)
    {
        var library = book.Library!;
        var target = string.IsNullOrWhiteSpace(format) ? book.Format : format.ToLowerInvariant();
        var name = DownloadNames.For(book, target, settings.Current.TitleAsFilename);

        // A PDF is read in many small parts; only the first one opens the book.
        if (userId is { } uid && !IsContinuation(http.Request))
        {
            await TouchShelfAsync(uid, book.Id, ct);
        }

        Stream? stream;
        string contentType;
        string? physicalPath = null;
        if (target == book.Format)
        {
            contentType = MediaTypes.ForFormat(target);
            if (book.Container == BookContainer.File && !zip)
            {
                physicalPath = BookStorage.FullPath(library.RootPath, book.RelPath);
                if (!BookStorage.IsInside(library.RootPath, physicalPath) || !File.Exists(physicalPath))
                {
                    return Results.NotFound();
                }

                stream = null;
            }
            else
            {
                stream = BookStorage.Open(library, book);
                if (stream is null)
                {
                    return Results.NotFound();
                }
            }
        }
        else
        {
            var converted = await conversion.ConvertAsync(library, book, target, ct);
            if (converted is null)
            {
                log.LogInformation("Conversion of book {Book} to {Format} not available", book.Id, target);
                return Results.Problem($"Conversion to {target} is not available.", statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            contentType = converted.MediaType;
            physicalPath = zip ? null : converted.Path;
            stream = zip ? File.OpenRead(converted.Path) : null;
        }

        if (zip)
        {
            var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry(Translit.ToAscii(name), CompressionLevel.Optimal);
                await using var es = entry.Open();
                await using (stream)
                {
                    await stream!.CopyToAsync(es, ct);
                }
            }

            ms.Position = 0;
            name += ".zip";
            contentType = target == "fb2" ? MediaTypes.Fb2Zip : MediaTypes.Zip;
            stream = ms;
        }

        SetDisposition(http, name, inline);
        return physicalPath is not null
            ? Results.File(physicalPath, contentType, enableRangeProcessing: true, lastModified: File.GetLastWriteTimeUtc(physicalPath))
            // A part of a book in an archive costs as much as the whole, so the reader gets it whole.
            : Results.Stream(stream!, contentType, enableRangeProcessing: stream!.CanSeek && !inline);
    }

    private static bool IsContinuation(HttpRequest request) =>
        request.GetTypedHeaders().Range?.Ranges is { Count: > 0 } ranges && ranges.All(r => r.From is not 0);

    /// <summary>RFC 6266: ASCII fallback (transliterated) plus the real UTF-8 name.</summary>
    private static void SetDisposition(HttpContext http, string name, bool inline)
    {
        var cd = new ContentDispositionHeaderValue(inline ? "inline" : "attachment")
        {
            FileName = Translit.ToAscii(name).Replace("\"", ""),
            FileNameStar = name,
        };
        http.Response.Headers.ContentDisposition = cd.ToString();
    }

    public Task TouchShelfAsync(Guid userId, long bookId, CancellationToken ct) => History.TouchAsync(db, userId, bookId, ct);
}
