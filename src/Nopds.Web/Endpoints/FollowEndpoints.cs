using Microsoft.EntityFrameworkCore;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Follows;
using Nopds.Infrastructure.Settings;
using Nopds.Mail;
using Nopds.Web.Auth;
using Nopds.Web.Infrastructure;

namespace Nopds.Web.Endpoints;

/// <summary>
/// Followed authors and series of the signed-in user, and how to be told about their new books. The new books themselves come
/// from GET /books?news=true.
/// </summary>
public static class FollowEndpoints
{
    /// <param name="Kind">author or series.</param>
    /// <param name="Id">The author's or series' id.</param>
    public sealed record FollowInput(string? Kind, long Id);

    public sealed record SeenInput(long UpTo);

    /// <param name="Linked">There is a Telegram account to write to.</param>
    /// <param name="Blocked">Switched off because the user blocked the bot.</param>
    public sealed record TelegramNoticeDto(bool On, bool Linked, bool Blocked, string? Name);

    /// <param name="Address">Confirmed.</param>
    /// <param name="NewAddress">Waits for its code.</param>
    /// <param name="Suggested">What single sign-on says; it has to be confirmed like any other.</param>
    public sealed record MailNoticeDto(bool On, string? Address, string? NewAddress, string? Suggested);

    /// <summary>A way that this server doesn't offer is left out.</summary>
    public sealed record NoticesDto(TelegramNoticeDto? Telegram, MailNoticeDto? Mail);

    /// <summary>What is left out stays as it is.</summary>
    public sealed record NoticesInput(bool? Telegram, bool? Mail);

    public sealed record AddressInput(string? Address);

    public sealed record CodeInput(string? Code);

    public static void MapFollowEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/follows").RequireAuthorization(Policies.User);

        g.MapGet("", (ScopeFactory scopes, FollowService follows, CancellationToken ct) => follows.ListAsync(scopes.Create(), ct));

        g.MapPost("", async (FollowInput req, ScopeFactory scopes, FollowService follows, CancellationToken ct) =>
        {
            if (EnumParam.Parse<FollowKind>(req.Kind) is not { } kind)
            {
                return Results.BadRequest(new { error = "Unknown kind." });
            }

            var (result, id) = await follows.FollowAsync(scopes.Create(), kind, req.Id, ct);
            return result switch
            {
                FollowResult.Ok => Results.Ok(new { id }),
                FollowResult.TooMany => Results.Conflict(new { error = $"You can follow up to {Follow.MaxPerUser} authors and series.", code = "tooManyFollows" }),
                _ => Results.NotFound(),
            };
        });

        g.MapDelete("/{id:long}", async (long id, CurrentUser user, FollowService follows, CancellationToken ct) =>
            await follows.UnfollowAsync(user.Id!.Value, id, ct) ? Results.NoContent() : Results.NotFound());

        g.MapGet("/unseen", (ScopeFactory scopes, FollowService follows, CancellationToken ct) => follows.UnseenAsync(scopes.Create(), ct));

        g.MapPost("/seen", async (SeenInput req, CurrentUser user, FollowService follows, CancellationToken ct) =>
        {
            await follows.SeenAsync(user.Id!.Value, req.UpTo, ct);
            return Results.NoContent();
        });

        var me = api.MapGroup("/me/notices").RequireAuthorization(Policies.User);

        me.MapGet("", (CurrentUser user, NopdsDbContext db, SettingsStore settings, Mailer mailer, MailStore store, CancellationToken ct) =>
            NoticesAsync(user, db, settings, mailer, store, ct));

        me.MapPut("", async (NoticesInput input, CurrentUser user, NopdsDbContext db, SettingsStore settings, Mailer mailer, MailStore store, ScopeFactory scopes, CancellationToken ct) =>
        {
            var userId = user.Id!.Value;
            await using (var tx = await FollowService.LockAsync(db, userId, ct))
            {
                var row = await FollowService.SettingsOfAsync(db, userId, ct);
                row.Lang = scopes.Language;
                if (input.Telegram is { } telegram)
                {
                    if (telegram && !await db.Users.AnyAsync(u => u.Id == userId && u.TelegramUserId != null, ct))
                    {
                        return Results.Conflict(new { error = "Link your Telegram account first.", code = "notLinked" });
                    }

                    (row.Telegram, row.TelegramBlocked, row.TelegramRetryAt, row.TelegramFailures) = (telegram, false, null, 0);
                    if (!telegram)
                    {
                        await NoticeSender.DropPendingAsync(db, NoticeKind.Telegram, userId, ct);
                    }
                }

                if (input.Mail is { } mail)
                {
                    if (mail && row.MailAddress is null)
                    {
                        return Results.Conflict(new { error = "Confirm your mail address first.", code = "noAddress" });
                    }

                    (row.Mail, row.MailRetryAt, row.MailFailures) = (mail, null, 0);
                    if (!mail)
                    {
                        await NoticeSender.DropPendingAsync(db, NoticeKind.Mail, userId, ct);
                    }
                }

                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }

            return Results.Ok(await NoticesAsync(user, db, settings, mailer, store, ct));
        });

        var address = me.MapGroup("/address").AddEndpointFilter(async (ctx, next) => MailOffered(ctx.HttpContext.RequestServices.GetRequiredService<Mailer>(),
            ctx.HttpContext.RequestServices.GetRequiredService<MailStore>()) ? await next(ctx) : Results.NotFound(new { error = "Mail is not set up on this server.", code = "off" }));

        address.MapPost("", async (AddressInput input, CurrentUser user, ScopeFactory scopes, NoticeAddresses addresses, CancellationToken ct) =>
            Answer(await addresses.RequestAsync(user.Id!.Value, input.Address, scopes.Language, ct))).RequireRateLimiting(AuthEndpoints.RateLimitPolicy);

        address.MapPost("/confirm", async (CodeInput input, CurrentUser user, NoticeAddresses addresses, CancellationToken ct) =>
            Answer(await addresses.ConfirmAsync(user.Id!.Value, input.Code, ct))).RequireRateLimiting(AuthEndpoints.RateLimitPolicy);

        me.MapDelete("/address", async (CurrentUser user, NoticeAddresses addresses, CancellationToken ct) =>
        {
            await addresses.RemoveAsync(user.Id!.Value, ct);
            return Results.NoContent();
        });

        // From a mail, without signing in. Only a POST switches anything off: mail scanners open every link.
        api.MapPost("/unsubscribe/{token}", async (string token, NoticeAddresses addresses, CancellationToken ct) =>
            await addresses.UnsubscribeAsync(token, ct) ? Results.NoContent() : Results.NotFound())
            .AllowAnonymous().DisableAntiforgery().RequireRateLimiting(AuthEndpoints.RateLimitPolicy);

        api.MapGet("/unsubscribe/{token}", (string token) => Results.LocalRedirect(MailNotices.UnsubscribePage + Uri.EscapeDataString(token))).AllowAnonymous();
    }

    private static bool MailOffered(Mailer mailer, MailStore store) => mailer.Available && store.Current.PublicUrl.Length > 0;

    private static async Task<NoticesDto> NoticesAsync(CurrentUser user, NopdsDbContext db, SettingsStore settings, Mailer mailer, MailStore store, CancellationToken ct)
    {
        var account = await db.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id, ct);
        var row = await db.NoticeSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == user.Id, ct);
        var tg = settings.Current.Telegram;
        var linked = account.TelegramUserId is not null;
        return new NoticesDto(
            tg.Enabled && !string.IsNullOrWhiteSpace(tg.BotToken) ? new TelegramNoticeDto(row?.Telegram == true && linked, linked, row?.TelegramBlocked == true, account.TelegramUsername) : null,
            MailOffered(mailer, store)
                ? new MailNoticeDto(row?.Mail == true, row?.MailAddress, row?.CodeExpiresAt > DateTimeOffset.UtcNow ? row.NewAddress : null, MailAddresses.Parse(account.Email))
                : null);
    }

    /// <summary>Refusals carry a code the web app translates.</summary>
    private static IResult Answer(AddressResult result) => result switch
    {
        AddressResult.Ok => Results.NoContent(),
        AddressResult.Invalid => Results.BadRequest(new { error = "This is not a mail address.", code = "address" }),
        AddressResult.EReader => Results.BadRequest(new { error = "This is the address of an e-reader.", code = "eReader" }),
        AddressResult.TooMany => Results.Json(new { error = "Too many codes were sent. Try again in an hour.", code = "tooManyCodes" }, statusCode: StatusCodes.Status429TooManyRequests),
        AddressResult.NotSent => Results.Json(new { error = "The mail was not sent.", code = "notSent" }, statusCode: StatusCodes.Status502BadGateway),
        AddressResult.WrongCode => Results.BadRequest(new { error = "The code is wrong.", code = "wrongCode" }),
        _ => Results.BadRequest(new { error = "The code is not valid any more.", code = "codeExpired" }),
    };
}
