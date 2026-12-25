using Microsoft.EntityFrameworkCore;
using Nopds.Domain.Entities;
using Nopds.Formats.Covers;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;

namespace Nopds.Web.Infrastructure;

/// <summary>Serves covers/thumbnails and remembers whether a book has a cover, so feeds stop advertising missing ones.</summary>
public sealed class Covers(CoverService covers, CustomCovers customCovers, CatalogService catalog, ScopeFactory scopes, NopdsDbContext db)
{
    public async Task<IResult> ServeAsync(HttpContext http, long id, bool thumb, CancellationToken ct)
    {
        var book = await catalog.BookEntityAsync(scopes.Create(), id, ct);
        if (book?.Library is null)
        {
            return Results.NotFound();
        }

        // The edit form shows the book's own cover next to the one that replaced it.
        var own = http.Request.Query.ContainsKey("own");
        var edited = !own && book.Edit?.Fields.HasFlag(EditedFields.Cover) == true;
        var custom = edited && book.Edit!.CoverFile is { } name ? customCovers.PathOf(name) : null;
        CoverFile? file;
        if (custom is not null)
        {
            file = thumb ? await covers.GetThumbnailAsync(custom, ct) : new CoverFile(custom, "image/jpeg");
        }
        else if (edited && book.Edit!.CoverFile is null)
        {
            file = null;
        }
        else
        {
            file = thumb ? await covers.GetThumbnailAsync(book.Library, book, ct) : await covers.GetCoverAsync(book.Library, book, ct);
        }

        var state = file is null ? CoverState.None : CoverState.Present;
        if (!own && book.Cover != state)
        {
            // Not when the cover was changed while this one was being read.
            await db.Books.Where(b => b.Id == id && b.CoverVersion == book.CoverVersion).ExecuteUpdateAsync(s => s.SetProperty(b => b.Cover, state), ct);
        }

        if (file is null)
        {
            http.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.NotFound();
        }

        // Clients ask with Book.CoverVersion in the URL, which grows when the cover changes.
        http.Response.Headers.CacheControl = "private, max-age=604800";
        return Results.File(file.Path, file.MediaType, lastModified: File.GetLastWriteTimeUtc(file.Path),
            entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{Path.GetFileNameWithoutExtension(file.Path)}\""));
    }
}
