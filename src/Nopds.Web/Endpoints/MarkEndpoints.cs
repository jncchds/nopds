using Nopds.Domain.Entities;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Reading;
using Nopds.Web.Auth;
using Nopds.Web.Infrastructure;

namespace Nopds.Web.Endpoints;

/// <summary>Bookmarks and highlights of the signed-in user in one book. Without access to the book they are 404, and return with it.</summary>
public static class MarkEndpoints
{
    public sealed record MarkDto(long Id, MarkKind Kind, string Location, double Progress, string? Chapter, string? Quote, string? Before, string? After,
        MarkColor Color, string? Note, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

    /// <param name="Kind">bookmark or highlight.</param>
    /// <param name="Color">yellow (default), green, blue or pink.</param>
    public sealed record MarkInput(string? Kind, string? Location, double? Progress, string? Chapter, string? Quote, string? Before, string? After, string? Color, string? Note);

    /// <summary>What is left out stays; an empty note removes it.</summary>
    public sealed record MarkEdit(string? Color, string? Note);

    public static void MapMarkEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/books/{bookId:long}/marks").RequireAuthorization(Policies.User);
        g.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var services = http.RequestServices;
            var bookId = ctx.GetArgument<long>(0);
            return await services.GetRequiredService<CatalogService>().CanSeeBookAsync(services.GetRequiredService<ScopeFactory>().Create(), bookId, http.RequestAborted)
                ? await next(ctx)
                : Results.NotFound();
        });

        // The filter above reads the book from the first argument.
        g.MapGet("", async (long bookId, CurrentUser user, UserMarks marks, CancellationToken ct) =>
            (await marks.ListAsync(user.Id!.Value, bookId, ct)).Select(ToDto));

        g.MapPost("", async (long bookId, MarkInput req, CurrentUser user, UserMarks marks, CancellationToken ct) =>
        {
            if (EnumParam.Parse<MarkKind>(req.Kind) is not { } kind || !TryColor(req.Color, out var color))
            {
                return Answer(MarkResult.Invalid, null);
            }

            var (result, mark) = await marks.AddAsync(user.Id!.Value, bookId, new BookMark
            {
                Kind = kind,
                Location = req.Location ?? "",
                Progress = req.Progress ?? 0,
                Chapter = req.Chapter,
                Quote = req.Quote,
                Before = req.Before,
                After = req.After,
                Color = color ?? MarkColor.Yellow,
                Note = req.Note,
            }, ct);
            return Answer(result, mark);
        });

        g.MapPut("/{id:long}", async (long bookId, long id, MarkEdit req, CurrentUser user, UserMarks marks, CancellationToken ct) =>
        {
            if (!TryColor(req.Color, out var color))
            {
                return Answer(MarkResult.Invalid, null);
            }

            var (result, mark) = await marks.EditAsync(user.Id!.Value, bookId, id, color, req.Note, ct);
            return Answer(result, mark);
        });

        g.MapDelete("/{id:long}", async (long bookId, long id, CurrentUser user, UserMarks marks, CancellationToken ct) =>
            await marks.DeleteAsync(user.Id!.Value, bookId, id, ct) == MarkResult.Ok ? Results.NoContent() : Results.NotFound());
    }

    private static bool TryColor(string? value, out MarkColor? color)
    {
        color = value is null ? null : EnumParam.Parse<MarkColor>(value);
        return value is null || color is not null;
    }

    /// <summary>Refusals carry a code the web app translates.</summary>
    private static IResult Answer(MarkResult result, BookMark? mark) => result switch
    {
        MarkResult.Ok => Results.Ok(ToDto(mark!)),
        MarkResult.NotFound => Results.NotFound(),
        MarkResult.TooLong => Results.BadRequest(new { error = "The text is too long.", code = "tooLong" }),
        MarkResult.TooMany => Results.Conflict(new { error = $"A book holds up to {BookMark.MaxPerBook} marks.", code = "tooManyMarks" }),
        _ => Results.BadRequest(new { error = "This is not a valid mark.", code = "invalid" }),
    };

    private static MarkDto ToDto(BookMark m) =>
        new(m.Id, m.Kind, m.Location, m.Progress, m.Chapter, m.Quote, m.Before, m.After, m.Color, m.Note, m.CreatedAt, m.UpdatedAt);
}
