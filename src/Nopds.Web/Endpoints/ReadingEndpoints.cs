using Microsoft.EntityFrameworkCore;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Reading;
using Nopds.Web.Auth;
using Nopds.Web.Infrastructure;

namespace Nopds.Web.Endpoints;

/// <summary>Bookshelf and reading progress of the signed-in user.</summary>
public static class ReadingEndpoints
{
    /// <param name="KoreaderPosition">Set instead of <paramref name="Location"/> when the position came from KOReader.</param>
    public sealed record ProgressDto(long BookId, string? Location, string? KoreaderPosition, double Progress, bool Finished, DateTimeOffset? UpdatedAt);

    /// <summary>See <see cref="ReadingProgress.WebUpdate"/>; without a session the save is unconditional.</summary>
    /// <param name="Age">Milliseconds since the page was turned.</param>
    public sealed record ProgressUpdate(string? Location, double? Progress, bool? Finished, string? Session = null, DateTimeOffset? Base = null, string? KoreaderPosition = null, double? Age = null);

    /// <param name="Finished">The book's status is "finished".</param>
    public sealed record ShelfItem(BookSummary Book, double Progress, bool Finished, DateTimeOffset LastOpenedAt);

    /// <summary>30 days in milliseconds.</summary>
    private const double MaxAge = 30 * 86_400_000d;

    public static void MapReadingEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/shelf").RequireAuthorization(Policies.User);

        g.MapGet("", async (CurrentUser user, ScopeFactory scopes, CatalogService catalog, NopdsDbContext db, int? page, bool? unfinished, CancellationToken ct) =>
        {
            var p = Math.Max(1, page ?? 1);
            const int size = 30;
            var q = db.ReadingStates.AsNoTracking().Where(r => r.UserId == user.Id);
            if (unfinished == true)
            {
                q = q.Where(r => db.BookStatuses.Any(s => s.UserId == r.UserId && s.BookId == r.BookId && s.Status == ReadingStatus.Reading));
            }

            var states = await q.OrderByDescending(r => r.LastOpenedAt).Skip((p - 1) * size).Take(size + 1).ToListAsync(ct);
            var hasNext = states.Count > size;
            var scope = scopes.Create(hideDuplicates: false);
            var items = new List<ShelfItem>();
            foreach (var s in states.Take(size))
            {
                if (await catalog.BookAsync(scope, s.BookId, ct) is { } book)
                {
                    items.Add(new ShelfItem(book, s.Progress, book.Reading?.Status == ReadingStatus.Finished, s.LastOpenedAt));
                }
            }

            return new Page<ShelfItem>(items, p, size, hasNext, null);
        });

        g.MapPut("/{bookId:long}", async (long bookId, CurrentUser user, ScopeFactory scopes, CatalogService catalog, BookFiles files, CancellationToken ct) =>
        {
            if (!await catalog.CanSeeBookAsync(scopes.Create(), bookId, ct))
            {
                return Results.NotFound();
            }

            await files.TouchShelfAsync(user.Id!.Value, bookId, ct);
            return Results.NoContent();
        });

        g.MapDelete("/{bookId:long}", async (long bookId, CurrentUser user, UserShelves shelves, CancellationToken ct) =>
        {
            await shelves.ForgetHistoryAsync(user.Id!.Value, bookId, ct);
            return Results.NoContent();
        });

        g.MapDelete("", async (CurrentUser user, UserShelves shelves, CancellationToken ct) =>
        {
            await shelves.ForgetHistoryAsync(user.Id!.Value, null, ct);
            return Results.NoContent();
        });

        var progress = api.MapGroup("/progress").RequireAuthorization(Policies.User);

        progress.MapGet("/{bookId:long}", async (long bookId, CurrentUser user, ScopeFactory scopes, CatalogService catalog, ReadingProgress reading, CancellationToken ct) =>
        {
            if (!await catalog.CanSeeBookAsync(scopes.Create(), bookId, ct))
            {
                return Results.NotFound();
            }

            return await reading.GetAsync(user.Id!.Value, bookId, ct) is { } p ? Results.Ok(ToDto(bookId, p)) : Results.NoContent();
        });

        // 409 with the current position: another reader has moved on since the position this one is based on.
        progress.MapPut("/{bookId:long}", async (long bookId, ProgressUpdate req, CurrentUser user, ScopeFactory scopes, CatalogService catalog,
            ReadingProgress reading, CancellationToken ct) =>
        {
            if (!await catalog.CanSeeBookAsync(scopes.Create(), bookId, ct))
            {
                return Results.NotFound();
            }

            if (req.Session is { Length: 0 or > 64 })
            {
                return Results.BadRequest();
            }

            var (saved, current) = await reading.SaveWebAsync(user.Id!.Value, bookId,
                new ReadingProgress.WebUpdate(req.Location, req.Progress, req.Finished, req.Session, req.Base, req.KoreaderPosition,
                    TimeSpan.FromMilliseconds(req.Age is >= 0 and <= MaxAge ? req.Age.Value : 0)), ct);
            return Results.Json(ToDto(bookId, current), statusCode: saved ? StatusCodes.Status200OK : StatusCodes.Status409Conflict);
        });
    }

    private static ProgressDto ToDto(long bookId, ReadingProgress.Position p) =>
        new(bookId, p.Location, p.KoreaderPosition, p.Progress, p.Finished, p.UpdatedAt);
}
