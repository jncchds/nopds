using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nopds.Domain.Text;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Identity;
using Nopds.Telegram;
using Nopds.Web.Auth;
using Nopds.Web.Infrastructure;

namespace Nopds.Web.Endpoints;

public static class AuthEndpoints
{
    public const string RefreshCookie = "nopds_rt";
    public const string RateLimitPolicy = "auth";
    public const string RefreshLimitPolicy = "refresh";

    public sealed record LoginRequest(string UserName, string Password);

    public sealed record UserDto(Guid Id, string UserName, bool IsAdmin, string? UiLanguage, bool HideDuplicates, int[]? AllowedLibraryIds, bool TelegramLinked, string? TelegramUsername, bool KosyncConfigured,
        bool HasPassword, string? PreferredFormat);

    public sealed record AuthResponse(string AccessToken, DateTimeOffset ExpiresAt, UserDto User);

    /// <summary>Null fields stay unchanged; an empty PreferredFormat means "the book's own format".</summary>
    public sealed record ProfileUpdate(string? UiLanguage, bool? HideDuplicates, string? PreferredFormat);

    public sealed record TelegramLink(string Url, string Token, DateTimeOffset ExpiresAt);

    /// <summary>CurrentPassword may be empty for single sign-on accounts that have no password yet.</summary>
    public sealed record PasswordChange(string? CurrentPassword, string NewPassword);

    public sealed record KosyncKey(string Password);

    public static UserDto ToDto(this AppUser u) =>
        new(u.Id, u.UserName ?? "", u.IsAdmin, u.UiLanguage, u.HideDuplicates, u.AllowedLibraryIds, u.TelegramLinked, u.TelegramUsername, u.KosyncKeyHash is not null,
            u.PasswordHash is not null, u.PreferredFormat);

    public static void MapAuthEndpoints(this IEndpointRouteBuilder api)
    {
        var auth = api.MapGroup("/auth").RequireRateLimiting(RateLimitPolicy);

        auth.MapPost("/login", async (LoginRequest req, UserManager<AppUser> users, TokenService tokens, HttpContext http, CancellationToken ct) =>
        {
            var user = await users.FindByNameAsync(req.UserName);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            if (await users.IsLockedOutAsync(user))
            {
                return Results.Problem("Account is temporarily locked.", statusCode: StatusCodes.Status423Locked);
            }

            if (!await users.CheckPasswordAsync(user, req.Password))
            {
                await users.AccessFailedAsync(user);
                return Results.Unauthorized();
            }

            if (!user.IsApproved)
            {
                return Results.Problem("Account is awaiting approval.", statusCode: StatusCodes.Status403Forbidden);
            }

            await users.ResetAccessFailedCountAsync(user);
            var issued = await tokens.IssueAsync(user, http.Request.Headers.UserAgent, ct);
            SetRefreshCookie(http, issued);
            return Results.Ok(new AuthResponse(issued.AccessToken, issued.AccessExpires, user.ToDto()));
        });

        auth.MapGet("/sso", (string? returnUrl, IOptions<NopdsOptions> options) => Sso.Challenge(returnUrl, options));

        auth.MapPost("/refresh", async (TokenService tokens, HttpContext http, CancellationToken ct) =>
        {
            if (!http.Request.Cookies.TryGetValue(RefreshCookie, out var rt) || string.IsNullOrEmpty(rt))
            {
                return Results.Unauthorized();
            }

            var result = await tokens.RefreshAsync(rt, http.Request.Headers.UserAgent, ct);
            if (result is null)
            {
                ClearRefreshCookie(http);
                return Results.Unauthorized();
            }

            SetRefreshCookie(http, result.Value.Tokens);
            return Results.Ok(new AuthResponse(result.Value.Tokens.AccessToken, result.Value.Tokens.AccessExpires, result.Value.User.ToDto()));
        }).RequireRateLimiting(RefreshLimitPolicy);

        auth.MapPost("/logout", async (TokenService tokens, HttpContext http, CancellationToken ct) =>
        {
            if (http.Request.Cookies.TryGetValue(RefreshCookie, out var rt) && !string.IsNullOrEmpty(rt))
            {
                await tokens.RevokeAsync(rt, ct);
            }

            ClearRefreshCookie(http);
            return Results.NoContent();
        });

        var me = api.MapGroup("/me").RequireAuthorization(Policies.User);

        me.MapGet("", async (CurrentUser cu, NopdsDbContext db, CancellationToken ct) =>
            await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == cu.Id, ct) is { } u ? Results.Ok(u.ToDto()) : Results.Unauthorized());

        me.MapPut("", async (ProfileUpdate req, CurrentUser cu, NopdsDbContext db, CancellationToken ct) =>
        {
            var u = await db.Users.FirstAsync(x => x.Id == cu.Id, ct);
            if (req.UiLanguage is not null)
            {
                u.UiLanguage = req.UiLanguage.Length == 0 ? null : UiLanguages.Match(req.UiLanguage);
            }

            if (req.HideDuplicates is { } hide)
            {
                u.HideDuplicates = hide;
            }

            if (req.PreferredFormat is not null)
            {
                var format = req.PreferredFormat.Trim().TrimStart('.').ToLowerInvariant();
                if (format.Length > 16 || !format.All(char.IsAsciiLetterOrDigit))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["preferredFormat"] = ["Invalid format."] });
                }

                u.PreferredFormat = format.Length == 0 ? null : format;
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(u.ToDto());
        });

        me.MapPost("/password", async (PasswordChange req, CurrentUser cu, UserManager<AppUser> users, TokenService tokens, CancellationToken ct) =>
        {
            var u = await users.FindByIdAsync(cu.Id!.Value.ToString());
            if (u is null)
            {
                return Results.Unauthorized();
            }

            var r = u.PasswordHash is null
                ? await users.AddPasswordAsync(u, req.NewPassword)
                : await users.ChangePasswordAsync(u, req.CurrentPassword ?? string.Empty, req.NewPassword);
            if (!r.Succeeded)
            {
                return Results.ValidationProblem(r.Errors.GroupBy(e => e.Code).ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray()));
            }

            await tokens.RevokeAllAsync(u.Id, ct);
            return Results.NoContent();
        });

        me.MapGet("/feed-token", async (CurrentUser cu, NopdsDbContext db, CancellationToken ct) =>
            Results.Ok(new { token = await db.Users.Where(u => u.Id == cu.Id).Select(u => u.FeedToken).FirstAsync(ct) }));

        me.MapPost("/feed-token", async (CurrentUser cu, NopdsDbContext db, CancellationToken ct) =>
        {
            var u = await db.Users.FirstAsync(x => x.Id == cu.Id, ct);
            u.FeedToken = AppUser.NewToken();
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { token = u.FeedToken });
        });

        me.MapPost("/telegram", (CurrentUser cu, TelegramLinks links) =>
        {
            if (links.BotUsername is not { } bot)
            {
                return Results.Problem("The Telegram bot is not running.", statusCode: StatusCodes.Status409Conflict);
            }

            var token = links.Create(cu.Id!.Value);
            return Results.Ok(new TelegramLink($"https://t.me/{bot}?start={token}", token, DateTimeOffset.UtcNow + TelegramLinks.Lifetime));
        });

        me.MapGet("/telegram/{token}", (string token, CurrentUser cu, TelegramLinks links) => Results.Ok(new { Linked = links.IsUsed(token, cu.Id!.Value) }));

        me.MapDelete("/telegram", async (CurrentUser cu, NopdsDbContext db, CancellationToken ct) =>
        {
            await db.Users.Where(u => u.Id == cu.Id).ExecuteUpdateAsync(x => x.SetProperty(u => u.TelegramUserId, (long?)null).SetProperty(u => u.TelegramUsername, (string?)null), ct);
            return Results.NoContent();
        });

        me.MapPut("/kosync", async (KosyncKey req, CurrentUser cu, NopdsDbContext db, CancellationToken ct) =>
        {
            var u = await db.Users.FirstAsync(x => x.Id == cu.Id, ct);
            u.KosyncKeyHash = string.IsNullOrEmpty(req.Password) ? null : KosyncKeys.HashPassword(req.Password);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    internal static void SetRefreshCookie(HttpContext http, IssuedTokens t) =>
        http.Response.Cookies.Append(RefreshCookie, t.RefreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/api/v1/auth",
            Expires = t.RefreshExpires,
            IsEssential = true,
        });

    private static void ClearRefreshCookie(HttpContext http) =>
        http.Response.Cookies.Delete(RefreshCookie, new CookieOptions { Path = "/api/v1/auth" });
}

/// <summary>KOReader sends md5(password) as its key; we store sha256 of that.</summary>
public static class KosyncKeys
{
    public static string HashPassword(string password) =>
        HashKey(Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(password))));

    public static string HashKey(string md5Key) => TokenService.Hash(md5Key.ToLowerInvariant());
}
