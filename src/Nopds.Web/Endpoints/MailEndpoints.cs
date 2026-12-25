using Microsoft.EntityFrameworkCore;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Localization;
using Nopds.Infrastructure.Settings;
using Nopds.Mail;
using Nopds.Web.Auth;
using Nopds.Web.Infrastructure;

namespace Nopds.Web.Endpoints;

/// <summary>Mail settings for admins, the user's e-reader address, and sending books there. While mail is off, the user's part is 404.</summary>
public static class MailEndpoints
{
    /// <param name="Configured">Everything needed is there and mail is switched on.</param>
    public sealed record MailDto(bool Enabled, string Host, int Port, MailSecurity Security, string UserName, PasswordState PasswordState, string SenderAddress, string SenderName,
        int MaxAttachmentMb, bool Configured, MailProvider Provider, string GoogleClientId, PasswordState GoogleSecretState, GoogleState GoogleState, string GoogleAccount,
        string PublicUrl, string GoogleCallbackPath);

    public sealed record MailTest(string? To, MailInput? Mail);

    /// <param name="Address">Where the user's books go.</param>
    /// <param name="Sender">Whom Amazon must let through.</param>
    public sealed record EReaderDto(string? Address, string Sender);

    public sealed record EReaderInput(string? Address);

    /// <param name="Size">Size of the attachment; unknown while the book is not converted yet.</param>
    /// <param name="Mail">The last time the user sent this book.</param>
    public sealed record SendDto(string Format, long? Size, long Limit, string? Address, BookMail? Mail);

    private const string GoogleCookie = "nopds_google";

    public static void MapMailEndpoints(this IEndpointRouteBuilder api)
    {
        var admin = api.MapGroup("/admin/mail").RequireAuthorization(Policies.Admin);

        admin.MapGet("", (MailStore store) => ToDto(store.Current));

        admin.MapPut("", async (MailInput input, MailStore store, GoogleMail google, CancellationToken ct) =>
            await google.SaveAsync(input, ct) is { } error ? Refuse(error) : Results.Ok(ToDto(store.Current)));

        // Not queued: the admin waits for the answer, for a limited time.
        admin.MapPost("/test", async (MailTest test, MailStore store, Mailer mailer, SettingsStore settings, ScopeFactory scopes, CancellationToken ct) =>
        {
            if (MailAddresses.Parse(test.To) is not { } to)
            {
                return InvalidAddress();
            }

            var current = store.Current;
            if (test.Mail is not null)
            {
                var (preview, error) = await store.PreviewAsync(test.Mail, ct);
                if (preview is null)
                {
                    return Refuse(error!.Value);
                }

                current = preview;
            }
            else if (!current.Configured)
            {
                return Off();
            }

            var title = settings.Current.Title;
            var result = await mailer.TestAsync(current,
                new OutgoingMail(to, ServerStrings.Format(scopes.Language, "mail.test.subject", title), ServerStrings.Format(scopes.Language, "mail.test", title)), ct);
            return Results.Ok(new { result.Sent, result.Failure, result.Detail });
        });

        admin.MapPost("/google", (GoogleMail google, MailStore store, CurrentUser user, HttpContext http) =>
        {
            var browser = GoogleMail.NewSecret();
            if (google.Start(user.Id!.Value, browser) is not { } url)
            {
                var s = store.Current;
                return Refuse(s.GoogleClientId.Length == 0 ? MailInputError.GoogleClient
                    : s.GoogleSecretState != PasswordState.Stored ? MailInputError.GoogleSecret : MailInputError.PublicUrl);
            }

            http.Response.Cookies.Append(GoogleCookie, browser, new CookieOptions
            {
                HttpOnly = true,
                Secure = http.Request.IsHttps,
                // Lax: the browser comes back from Google's site.
                SameSite = SameSiteMode.Lax,
                Path = GoogleMail.CallbackPath,
                MaxAge = TimeSpan.FromMinutes(10),
                IsEssential = true,
            });
            return Results.Ok(new { url });
        });

        admin.MapDelete("/google", async (GoogleMail google, MailStore store, CancellationToken ct) =>
        {
            var revoked = await google.DisconnectAsync(ct);
            return Results.Ok(new { revoked, mail = ToDto(store.Current) });
        });

        // Google sends the browser here, without the app's token: the one-time state and the cookie stand for the admin who started.
        api.MapGet("/admin/mail/google/callback", async (string? state, string? code, string? error, HttpContext http, GoogleMail google, NopdsDbContext db, CancellationToken ct) =>
        {
            var browser = http.Request.Cookies[GoogleCookie];
            http.Response.Cookies.Delete(GoogleCookie, new CookieOptions { Path = GoogleMail.CallbackPath });
            http.Response.Headers.CacheControl = "no-store";
            var result = await google.FinishAsync(state, browser, code, error,
                async id => await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct) is { IsAdmin: true } u && u.CanSignIn(DateTimeOffset.UtcNow), ct);
            return Results.Redirect("/admin/settings?google=" + System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(result.ToString()) + "#mail");
        }).AllowAnonymous();

        var me = api.MapGroup("/me/ereader").RequireAuthorization(Policies.User).AddEndpointFilter(OnlyWithMail);

        me.MapGet("", async (CurrentUser user, NopdsDbContext db, MailStore store, CancellationToken ct) =>
            new EReaderDto(await AddressAsync(db, user, ct), store.Current.SenderAddress));

        me.MapPut("", async (EReaderInput input, CurrentUser user, NopdsDbContext db, MailStore store, CancellationToken ct) =>
        {
            var address = MailAddresses.Parse(input.Address);
            if (address is null && !string.IsNullOrEmpty(input.Address))
            {
                return InvalidAddress();
            }

            await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(x => x.SetProperty(u => u.EReaderAddress, address), ct);
            return Results.Ok(new EReaderDto(address, store.Current.SenderAddress));
        });

        var send = api.MapGroup("/books/{id:long}/send").RequireAuthorization(Policies.User).AddEndpointFilter(OnlyWithMail);

        send.MapGet("", async (long id, CurrentUser user, ScopeFactory scopes, CatalogService catalog, NopdsDbContext db, BookMailer mailer, MailStore store, CancellationToken ct) =>
        {
            var book = await catalog.BookAsync(scopes.Create(), id, ct);
            if (book is null || mailer.FormatFor(book.Format) is not { } format)
            {
                return Results.NotFound();
            }

            return Results.Ok(new SendDto(format, format == book.Format ? book.FileSize : null, store.Current.MaxAttachmentBytes, await AddressAsync(db, user, ct),
                mailer.Last(user.Id!.Value, id)));
        });

        send.MapPost("", async (long id, CurrentUser user, ScopeFactory scopes, CatalogService catalog, NopdsDbContext db, BookMailer mailer, CancellationToken ct) =>
        {
            var book = await catalog.BookAsync(scopes.Create(), id, ct);
            if (book is null)
            {
                return Results.NotFound();
            }

            var (mail, _) = mailer.Send(user.Id!.Value, await AddressAsync(db, user, ct), id, book.Format, book.FileSize);
            if (mail.Failure is not { } failure)
            {
                return Results.Ok(mail);
            }

            var status = failure switch
            {
                MailFailure.Off => StatusCodes.Status404NotFound,
                MailFailure.TooMany => StatusCodes.Status429TooManyRequests,
                MailFailure.Busy => StatusCodes.Status503ServiceUnavailable,
                MailFailure.TooLarge => StatusCodes.Status413PayloadTooLarge,
                MailFailure.Unsupported => StatusCodes.Status422UnprocessableEntity,
                _ => StatusCodes.Status409Conflict,
            };
            return Results.Json(new { error = "The book was not sent.", code = failure, mail.Size, mail.Limit }, statusCode: status);
        });
    }

    private static async ValueTask<object?> OnlyWithMail(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next) =>
        ctx.HttpContext.RequestServices.GetRequiredService<MailStore>().Current.Configured ? await next(ctx) : Off();

    private static Task<string?> AddressAsync(NopdsDbContext db, CurrentUser user, CancellationToken ct) =>
        db.Users.Where(u => u.Id == user.Id).Select(u => u.EReaderAddress).FirstOrDefaultAsync(ct);

    /// <summary>Refusals carry a code the web app translates.</summary>
    private static IResult Off() => Results.NotFound(new { error = "Mail is not set up on this server.", code = MailFailure.Off });

    private static IResult InvalidAddress() => Results.BadRequest(new { error = "This is not a mail address.", code = "address" });

    private static IResult Refuse(MailInputError error) => Results.BadRequest(new
    {
        error = error switch
        {
            MailInputError.Host => "Enter the mail server.",
            MailInputError.Port => "The port must be between 1 and 65535.",
            MailInputError.Sender => "Enter a valid sender address.",
            MailInputError.AttachmentSize => $"The attachment size must be between 1 and {MailSettings.MaxAttachmentMbLimit} MB.",
            MailInputError.Security => "Unknown security.",
            MailInputError.Password => "Enter the password.",
            MailInputError.GoogleClient => "Enter the client ID.",
            MailInputError.GoogleSecret => "Enter the client secret.",
            MailInputError.PublicUrl => "Google only returns to an https address with a domain name, or to localhost.",
            MailInputError.GoogleConnection => "Connect the Google account first.",
            _ => "The server changed: enter the password again.",
        },
        code = error,
    });

    private static MailDto ToDto(MailSettings s) =>
        new(s.Enabled, s.Host, s.Port, s.Security, s.UserName, s.PasswordState, s.SmtpSender, s.SenderName, s.MaxAttachmentMb, s.Configured,
            s.Provider, s.GoogleClientId, s.GoogleSecretState, s.GoogleState, s.GoogleAccount, s.PublicUrl, GoogleMail.CallbackPath);
}
