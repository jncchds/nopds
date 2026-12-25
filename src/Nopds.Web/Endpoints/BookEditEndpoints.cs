using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Nopds.Domain.Entities;
using Nopds.Formats.Covers;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Genres;
using Nopds.Scanner;
using Nopds.Web.Auth;
using Nopds.Web.Infrastructure;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Nopds.Web.Endpoints;

/// <summary>Correcting a book's metadata and cover in the catalog.</summary>
public static class BookEditEndpoints
{
    public sealed record GenreValue(string Code, string Name);

    public sealed record EditValues(string Title, IReadOnlyList<string> Authors, IReadOnlyList<SeriesEntry> Series, IReadOnlyList<GenreValue> Genres,
        string? Lang, string? DocDate, string? Annotation);

    /// <param name="Original">What the book file says.</param>
    /// <param name="Edited">Names of the edited fields: title, authors, series, genres, lang, docDate, annotation, cover.</param>
    /// <param name="Cover">"own", "none" or "custom".</param>
    public sealed record EditForm(Guid? Version, EditValues Values, EditValues Original, IReadOnlyList<string> Edited, string Cover, int CoverVersion);

    public sealed record InputValues(string? Title, string?[]? Authors, SeriesEntry?[]? Series, string?[]? Genres, string? Lang, string? DocDate, string? Annotation);

    /// <param name="Edited">Fields to take from <paramref name="Values"/>; the others go back to the file's values.</param>
    /// <param name="Cover">"keep" (default), "own", "none" or "upload" (the image comes as the form file "cover").</param>
    public sealed record EditInput(Guid? Version, string?[]? Edited, InputValues? Values, string? Cover);

    public sealed record GenreSection(string Key, string Name, IReadOnlyList<GenreValue> Genres);

    private static readonly EditedFields[] TextFields =
        Enum.GetValues<EditedFields>().Where(f => f is not (EditedFields.None or EditedFields.Text or EditedFields.Cover)).ToArray();

    /// <summary>Admins correct every book they see, uploaders their own uploads.</summary>
    public static bool CanEdit(BookSummary book, CurrentUser user) => user.IsAdmin || book.Upload?.Mine == true;

    public static void MapBookEditEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("").RequireAuthorization(Policies.User);

        // The whole genre list, not only genres with books: it comes with the app, so it tells nothing about anybody's uploads.
        g.MapGet("/genre-list", (GenreCatalog genres, ScopeFactory scopes) => genres.SectionOrder.Select(section => new GenreSection(section,
                genres.SectionName(section, scopes.Language),
                genres.Genres.Where(e => e.Section == section).Select(e => new GenreValue(e.Code, genres.GenreName(e.Code, scopes.Language)))
                    .OrderBy(e => e.Name, StringComparer.CurrentCulture).ToList()))
            .Where(s => s.Genres.Count > 0));

        g.MapGet("/books/{id:long}/edit", async (long id, ScopeFactory scopes, CatalogService catalog, BookEditor editor, GenreCatalog genres,
            CurrentUser user, CancellationToken ct) =>
            await RefuseAsync(id, scopes, catalog, user, ct) ?? Answer(await editor.ReadAsync(id, ct), genres, scopes.Language));

        // Multipart, so the fields and the cover are saved together or not at all: "edit" is an EditInput as JSON, "cover" the image.
        g.MapPut("/books/{id:long}/edit", async (long id, [FromForm] string? edit, IFormFile? cover, ScopeFactory scopes, CatalogService catalog, BookEditor editor,
            GenreCatalog genres, CurrentUser user, IOptions<JsonOptions> json, CancellationToken ct) =>
        {
            if (await RefuseAsync(id, scopes, catalog, user, ct) is { } refusal)
            {
                return refusal;
            }

            if (await ReadInputAsync(edit, cover, json.Value.SerializerOptions, ct) is not { } request)
            {
                return Results.BadRequest(new { error = "Malformed edit.", code = "malformed" });
            }

            return await SaveAsync(() => editor.SaveAsync(id, request, shared: user.IsAdmin, ct), genres, scopes.Language);
        })
        .DisableAntiforgery()
        .WithMetadata(new RequestSizeLimitAttribute(CustomCovers.MaxBytes + (1024 * 1024)))
        .WithFormOptions(multipartBodyLengthLimit: CustomCovers.MaxBytes + (1024 * 1024));

        // Everything back to what the file says, the cover too.
        g.MapDelete("/books/{id:long}/edit", async (long id, Guid? version, ScopeFactory scopes, CatalogService catalog, BookEditor editor, GenreCatalog genres,
            CurrentUser user, CancellationToken ct) =>
            await RefuseAsync(id, scopes, catalog, user, ct) ?? await SaveAsync(() => editor.ResetAsync(id, version, ct), genres, scopes.Language));
    }

    /// <summary>Books the caller can't see don't exist; those they only may read are forbidden.</summary>
    private static async Task<IResult?> RefuseAsync(long id, ScopeFactory scopes, CatalogService catalog, CurrentUser user, CancellationToken ct) =>
        await catalog.BookAsync(scopes.Create(), id, ct) is not { } book ? Results.NotFound()
        : CanEdit(book, user) ? null
        : Results.Json(new { error = "Only administrators and the uploader may edit this book." }, statusCode: StatusCodes.Status403Forbidden);

    private static async Task<IResult> SaveAsync(Func<Task<BookEditState?>> save, GenreCatalog genres, string lang)
    {
        try
        {
            return Answer(await save(), genres, lang);
        }
        catch (EditRejectedException ex)
        {
            return Results.BadRequest(new { error = ex.Message, code = ex.Code });
        }
        catch (EditConflictException ex)
        {
            return Results.Conflict(new { error = ex.Message, code = "conflict" });
        }
    }

    private static async Task<BookEditRequest?> ReadInputAsync(string? edit, IFormFile? image, JsonSerializerOptions json, CancellationToken ct)
    {
        EditInput? input;
        try
        {
            input = JsonSerializer.Deserialize<EditInput>(edit ?? "", json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (input is null || EnumParam.Parse<CoverChange>(input.Cover ?? "keep") is not { } cover || (cover == CoverChange.Upload) != (image is not null))
        {
            return null;
        }

        var edited = EditedFields.None;
        foreach (var name in input.Edited ?? [])
        {
            var field = TextFields.FirstOrDefault(f => NameOf(f) == name);
            if (field == EditedFields.None)
            {
                return null;
            }

            edited |= field;
        }

        byte[]? bytes = null;
        if (image is not null)
        {
            using var ms = new MemoryStream();
            await image.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }

        var v = input.Values;
        return new BookEditRequest(input.Version, edited, new BookFields(v?.Title ?? "", v?.Authors?.OfType<string>().ToList() ?? [],
            v?.Series?.OfType<SeriesEntry>().ToList() ?? [], v?.Genres?.OfType<string>().ToList() ?? [], v?.Lang, v?.DocDate, v?.Annotation), cover, bytes);
    }

    private static IResult Answer(BookEditState? s, GenreCatalog genres, string lang)
    {
        if (s is null)
        {
            return Results.NotFound();
        }

        EditValues Values(BookFields f) => new(f.Title, f.Authors, f.Series, f.Genres.Select(c => new GenreValue(c, genres.GenreName(c, lang))).ToList(),
            f.Lang, f.DocDate, f.Annotation);
        var cover = !s.Edited.HasFlag(EditedFields.Cover) ? "own" : s.HasCustomCover ? "custom" : "none";
        return Results.Ok(new EditForm(s.Version, Values(s.Values), Values(s.Original),
            TextFields.Append(EditedFields.Cover).Where(f => s.Edited.HasFlag(f)).Select(NameOf).ToList(), cover, s.CoverVersion));
    }

    private static string NameOf(EditedFields field) => JsonNamingPolicy.CamelCase.ConvertName(field.ToString());
}
