using Nopds.Domain.Entities;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Reading;
using Nopds.Web.Auth;
using Nopds.Web.Infrastructure;

namespace Nopds.Web.Endpoints;

/// <summary>
/// Reading statuses and named shelves of the signed-in user. Their books come from GET /books?status= and ?onShelf=.
/// The history of opened books is /shelf, see <see cref="ReadingEndpoints"/>.
/// </summary>
public static class ShelfEndpoints
{
    /// <param name="Status">none, wantToRead, reading or finished.</param>
    public sealed record StatusInput(string? Status);

    /// <param name="Book">Put on the new shelf at once.</param>
    public sealed record ShelfInput(string? Name, long? Book);

    public sealed record IdList(long[]? Ids);

    public static void MapShelfEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapPut("/books/{id:long}/status", async (long id, StatusInput req, CurrentUser user, ScopeFactory scopes, CatalogService catalog, UserShelves shelves,
            CancellationToken ct) =>
        {
            if (!await catalog.CanSeeBookAsync(scopes.Create(), id, ct))
            {
                return Results.NotFound();
            }

            if (EnumParam.Parse<ReadingStatus>(req.Status) is not { } status)
            {
                return Results.BadRequest(new { error = "Unknown status." });
            }

            await shelves.SetStatusAsync(user.Id!.Value, id, status, ct);
            return Results.NoContent();
        }).RequireAuthorization(Policies.User);

        var g = api.MapGroup("/shelves").RequireAuthorization(Policies.User);

        // With a book: which shelves it is on.
        g.MapGet("", async (long? book, bool? covers, ScopeFactory scopes, CatalogService catalog, CancellationToken ct) =>
        {
            var scope = scopes.Create();
            return book is { } id && !await catalog.CanSeeBookAsync(scope, id, ct)
                ? Results.NotFound()
                : Results.Ok(await catalog.ShelvesAsync(scope, book, covers == true, ct));
        });

        g.MapGet("/{id:long}", async (long id, ScopeFactory scopes, CatalogService catalog, CancellationToken ct) =>
            await catalog.ShelfNameAsync(scopes.Create(), id, ct) is { } name ? Results.Ok(new { id, name }) : Results.NotFound());

        g.MapPost("", async (ShelfInput req, CurrentUser user, ScopeFactory scopes, CatalogService catalog, UserShelves shelves, CancellationToken ct) =>
        {
            if (req.Book is { } book && !await catalog.CanSeeBookAsync(scopes.Create(), book, ct))
            {
                return Results.NotFound();
            }

            var (result, id) = await shelves.CreateAsync(user.Id!.Value, req.Name, req.Book, ct);
            return result == ShelfResult.Ok ? Results.Ok(new { id }) : Answer(result);
        });

        g.MapPut("/order", async (IdList req, CurrentUser user, UserShelves shelves, CancellationToken ct) =>
            Answer(await shelves.OrderAsync(user.Id!.Value, req.Ids ?? [], ct)));

        g.MapPut("/{id:long}", async (long id, ShelfInput req, CurrentUser user, UserShelves shelves, CancellationToken ct) =>
            Answer(await shelves.RenameAsync(user.Id!.Value, id, req.Name, ct)));

        g.MapDelete("/{id:long}", async (long id, CurrentUser user, UserShelves shelves, CancellationToken ct) =>
            Answer(await shelves.DeleteAsync(user.Id!.Value, id, ct)));

        g.MapPut("/{id:long}/books/{bookId:long}", async (long id, long bookId, CurrentUser user, ScopeFactory scopes, CatalogService catalog, UserShelves shelves,
            CancellationToken ct) =>
            await catalog.CanSeeBookAsync(scopes.Create(), bookId, ct) ? Answer(await shelves.AddAsync(user.Id!.Value, id, bookId, ct)) : Results.NotFound());

        g.MapDelete("/{id:long}/books/{bookId:long}", async (long id, long bookId, CurrentUser user, UserShelves shelves, CancellationToken ct) =>
            Answer(await shelves.RemoveAsync(user.Id!.Value, id, [bookId], ct)));

        g.MapPost("/{id:long}/books/remove", async (long id, IdList req, CurrentUser user, UserShelves shelves, CancellationToken ct) =>
            Answer(await shelves.RemoveAsync(user.Id!.Value, id, req.Ids ?? [], ct)));
    }

    /// <summary>Refusals carry a code the web app translates.</summary>
    private static IResult Answer(ShelfResult result) => result switch
    {
        ShelfResult.Ok => Results.NoContent(),
        ShelfResult.NotFound => Results.NotFound(),
        ShelfResult.NameInvalid => Results.BadRequest(new { error = $"A shelf needs a name of up to {Shelf.MaxName} characters.", code = "nameInvalid" }),
        ShelfResult.NameTaken => Results.Conflict(new { error = "There is already a shelf with this name.", code = "nameTaken" }),
        ShelfResult.TooManyShelves => Results.Conflict(new { error = $"There can be up to {Shelf.MaxPerUser} shelves.", code = "tooManyShelves" }),
        _ => Results.Conflict(new { error = $"A shelf holds up to {Shelf.MaxBooks} books.", code = "shelfFull" }),
    };
}
