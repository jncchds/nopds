using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using Nopds.Infrastructure.Data;
using Nopds.Mail;

namespace Nopds.Tests.Integration;

/// <summary>Sending through a Google account. Google itself is never contacted.</summary>
[Collection(MailCollection.Name)]
public class GoogleMailTests(MailFixture fixture) : MailTestBase(fixture)
{
    private const string ClientId = "123-abc.apps.googleusercontent.com";
    private const string Public = "https://books.example.org";

    [Fact]
    public async Task A_connected_google_account_sends_books()
    {
        await SaveOkAsync(GoogleSettings());
        // Saved, but not connected: still not set up.
        Assert.DoesNotContain("\"mail\"", await app.Admin.GetStringAsync("/api/v1/config"));
        var res = await app.Admin.PostAsJsonAsync(Url + "/test", new { to = "a@example.org", mail = GoogleSettings() });
        Assert.Equal("googleConnection", Text(await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json), "code"));

        var (url, cookie) = await StartAsync();
        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", url);
        var query = QueryHelpers.ParseQuery(new Uri(url).Query);
        Assert.Equal((ClientId, Public + GoogleMail.CallbackPath, "offline", "consent", "S256", "openid email " + FakeGoogle.SendScope),
            (query["client_id"].ToString(), query["redirect_uri"].ToString(), query["access_type"].ToString(), query["prompt"].ToString(), query["code_challenge_method"].ToString(), query["scope"].ToString()));
        Assert.Equal("connected", await ReturnAsync(query["state"]!, cookie));
        var exchange = Assert.Single(app.Google.TokenRequests);
        Assert.Equal((Public + GoogleMail.CallbackPath, "the-code"), (exchange["redirect_uri"], exchange["code"]));
        Assert.Equal(query["code_challenge"].ToString(), Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(exchange["code_verifier"]))));

        var mail = await GetAsync(app.Admin, Url);
        Assert.Equal(("connected", "library@gmail.com", true), (Text(mail, "googleState"), Text(mail, "googleAccount"), mail.GetProperty("configured").GetBoolean()));

        // Users approve the address of the account at Amazon.
        var web = await app.UserAsync("ml-google", "google@kindle.example");
        Assert.Equal("library@gmail.com", Text(await GetAsync(web, "/api/v1/me/ereader"), "sender"));
        var epub = await app.BookAsync("mirer.epub");
        // 25 MB for a whole mail of a personal account.
        Assert.InRange((await GetAsync(web, $"/api/v1/books/{epub}/send")).GetProperty("limit").GetInt64(), 18L << 20, 19L << 20);
        Assert.Equal("sent", Text(await SendAsync(web, epub), "state"));
        Assert.Equal("sent", Text(await SendAsync(web, await app.BookAsync("262001.fb2")), "state"));
        Assert.Equal(2, app.Google.Mails.Count);
        var got = app.Google.Mails.First();
        Assert.Equal(("library@gmail.com", "google@kindle.example"), (got.From.Mailboxes.Single().Address, got.To.Mailboxes.Single().Address));
        using var ms = new MemoryStream();
        ((MimePart)Assert.Single(got.Attachments)).Content!.DecodeTo(ms);
        Assert.Equal(await File.ReadAllBytesAsync(TestFiles.PathOf("mirer.epub")), ms.ToArray());
        // One access token for both.
        Assert.Single(app.Google.TokenRequests, r => r["grant_type"] == "refresh_token");
        Assert.Empty(app.Smtp.Commands);
        Assert.True((await TestAsync(GoogleSettings(secret: null))).GetProperty("sent").GetBoolean());
    }

    [Fact]
    public async Task Only_the_admin_who_started_can_connect_and_only_once()
    {
        await SaveOkAsync(GoogleSettings());
        var user = await app.UserAsync("ml-gnoadmin");
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync(Url + "/google", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.DeleteAsync(Url + "/google")).StatusCode);

        var (state, cookie) = await StateAsync();
        Assert.Equal("expired", await ReturnAsync("made-up", cookie));
        Assert.Equal("expired", await ReturnAsync(state, null));
        // The failed try used it up.
        Assert.Equal("expired", await ReturnAsync(state, cookie));

        var (first, firstCookie) = await StateAsync();
        var (second, secondCookie) = await StateAsync();
        Assert.Equal("expired", await ReturnAsync(first, firstCookie));
        Assert.Equal("expired", await ReturnAsync(second, firstCookie));

        // No admin any more.
        (await app.Admin.PostAsJsonAsync("/api/v1/admin/users", new { userName = "ml-gadmin", password = "secret-1", isAdmin = true, allLibraries = true })).EnsureSuccessStatusCode();
        var other = await app.ClientAsync("ml-gadmin", "secret-1");
        var (theirs, theirCookie) = await StateAsync(other);
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<NopdsDbContext>().Users.Where(u => u.UserName == "ml-gadmin").ExecuteUpdateAsync(s => s.SetProperty(u => u.IsAdmin, false));
        }

        Assert.Equal("expired", await ReturnAsync(theirs, theirCookie));

        (state, cookie) = await StateAsync();
        Assert.Equal("denied", await ReturnAsync(state, cookie, "error=access_denied"));
        // Another client than when it started.
        (state, cookie) = await StateAsync();
        await SaveOkAsync(GoogleSettings(client: "other"));
        Assert.Equal("expired", await ReturnAsync(state, cookie));
        Assert.Empty(app.Google.TokenRequests);

        await SaveOkAsync(GoogleSettings());
        app.Google.Scope = "openid https://www.googleapis.com/auth/userinfo.email";
        (state, cookie) = await StateAsync();
        Assert.Equal("noPermission", await ReturnAsync(state, cookie));
        Assert.Equal([FakeGoogle.RefreshToken], app.Google.Revoked);
        Assert.Equal("notConnected", Text(await GetAsync(app.Admin, Url), "googleState"));
    }

    [Fact]
    public async Task Google_secrets_are_never_shown_and_belong_to_one_client()
    {
        await ConnectAsync();
        var seen = new StringBuilder(await app.Admin.GetStringAsync(Url)).Append(await app.Admin.GetStringAsync("/api/v1/admin/settings")).Append(await app.Admin.GetStringAsync("/api/v1/config"));
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            seen.Append(await scope.ServiceProvider.GetRequiredService<NopdsDbContext>().Settings.Where(s => s.Key == "mail").Select(s => s.Value).SingleAsync());
        }

        app.Google.SendAnswers.Enqueue((HttpStatusCode.Forbidden, "{\"error\":{\"message\":\"" + FakeGoogle.RefreshToken + "\"}}"));
        seen.Append((await TestAsync(null)).GetRawText()).Append(app.Logs());
        foreach (var secret in new[] { FakeGoogle.ClientSecret, FakeGoogle.RefreshToken, "access-", "the-code" })
        {
            Assert.DoesNotContain(secret, seen.ToString());
        }

        // Kept when left out; a new secret of the same client keeps the connection, too.
        await SaveOkAsync(GoogleSettings(secret: null));
        await SaveOkAsync(GoogleSettings());
        Assert.True((await GetAsync(app.Admin, Url)).GetProperty("configured").GetBoolean());
        // Switching to SMTP and back loses nothing.
        await SaveOkAsync(GoogleSettings(secret: null, provider: "smtp"));
        await SaveOkAsync(GoogleSettings(secret: null));
        Assert.True((await GetAsync(app.Admin, Url)).GetProperty("configured").GetBoolean());

        await RefusedAsync(GoogleSettings(secret: null, client: "other"), "googleSecret");
        Assert.Empty(app.Google.Revoked);
        await SaveOkAsync(GoogleSettings(client: "other"));
        Assert.Equal([FakeGoogle.RefreshToken], app.Google.Revoked);
        var mail = await GetAsync(app.Admin, Url);
        Assert.Equal(("notConnected", "", false), (Text(mail, "googleState"), Text(mail, "googleAccount"), mail.GetProperty("configured").GetBoolean()));

        await RefusedAsync(GoogleSettings(client: ""), "googleClient");
        foreach (var bad in new[] { "", "http://books.example.org", "https://192.168.1.5", "https://books", "https://books.example.org/path", "https://a@books.example.org", "javascript:alert(1)" })
        {
            await RefusedAsync(GoogleSettings(publicUrl: bad), "publicUrl");
        }

        foreach (var good in new[] { "http://localhost:8080", "http://127.0.0.1:8080", "https://books.example.org:8443/" })
        {
            await SaveOkAsync(GoogleSettings(publicUrl: good));
        }
    }

    [Fact]
    public async Task When_google_ends_the_connection_mail_is_off_until_it_is_made_again()
    {
        await ConnectAsync();
        var web = await app.UserAsync("ml-gone", "gone@kindle.example");
        var book = await app.BookAsync("mirer.epub");

        // Trouble that passes doesn't end the connection.
        app.Google.RefreshAnswer = (HttpStatusCode.ServiceUnavailable, "busy");
        Assert.Equal("signIn", Text(await SendAsync(web, book), "failure"));
        Assert.True((await GetAsync(app.Admin, Url)).GetProperty("configured").GetBoolean());

        app.Google.RefreshAnswer = (HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""");
        (await web.PostAsync($"/api/v1/books/{book}/send", null)).EnsureSuccessStatusCode();
        JsonElement mail = default;
        for (var i = 0; i < 100 && Text(mail = await GetAsync(app.Admin, Url), "googleState") != "expired"; i++)
        {
            await Task.Delay(50);
        }

        Assert.Equal(("expired", "library@gmail.com", false), (Text(mail, "googleState"), Text(mail, "googleAccount"), mail.GetProperty("configured").GetBoolean()));
        Assert.False((await GetAsync(web, $"/api/v1/books/{book}")).TryGetProperty("sendAs", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await web.PostAsync($"/api/v1/books/{book}/send", null)).StatusCode);

        app.Google.RefreshAnswer = null;
        await ConnectAsync();
        Assert.Equal("sent", Text(await SendAsync(web, book), "state"));
        Assert.Single(app.Google.Mails);
    }

    [Fact]
    public async Task Google_errors_are_explained_and_disconnecting_revokes()
    {
        await ConnectAsync();
        // An access token taken back early: one new token, one mail.
        app.Google.SendAnswers.Enqueue((HttpStatusCode.Unauthorized, "{}"));
        Assert.True((await TestAsync(null)).GetProperty("sent").GetBoolean());
        Assert.Single(app.Google.Mails);

        app.Google.SendAnswers.Enqueue((HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"Gmail API has not been used in project 123 before or it is disabled."}}"""));
        var failed = await TestAsync(null);
        Assert.Equal("refused", Text(failed, "failure"));
        Assert.Contains("Gmail API has not been used", Text(failed, "detail"));
        app.Google.Hangs = true;
        Assert.Equal("timeout", Text(await TestAsync(null), "failure"));
        app.Google.Hangs = false;

        var res = await app.Admin.DeleteAsync(Url + "/google");
        var answer = await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json);
        Assert.True(answer.GetProperty("revoked").GetBoolean());
        Assert.Equal("notConnected", Text(answer.GetProperty("mail"), "googleState"));
        Assert.Equal([FakeGoogle.RefreshToken], app.Google.Revoked);
        Assert.False((await GetAsync(app.Admin, Url)).GetProperty("configured").GetBoolean());
    }

    // ------------------------------------------------------------------ helpers

    private static object GoogleSettings(string? secret = FakeGoogle.ClientSecret, string client = ClientId, string publicUrl = Public, string provider = "google") => new
    {
        enabled = true, provider, googleClientId = client, googleClientSecret = secret, publicUrl, port = 587, senderName = "Home library", maxAttachmentMb = 25,
        host = provider == "smtp" ? "127.0.0.1" : "", senderAddress = provider == "smtp" ? "library@example.org" : "", removePassword = true,
    };

    private async Task ConnectAsync()
    {
        await SaveOkAsync(GoogleSettings());
        var (state, cookie) = await StateAsync();
        Assert.Equal("connected", await ReturnAsync(state, cookie));
        app.Google.TokenRequests.Clear();
    }

    private async Task<(string Url, string Cookie)> StartAsync(HttpClient? admin = null)
    {
        var res = await (admin ?? app.Admin).PostAsync(Url + "/google", null);
        res.EnsureSuccessStatusCode();
        var cookie = Assert.Single(res.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=lax", cookie);
        return (Text(await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json), "url")!, cookie.Split(';')[0]);
    }

    private async Task<(string State, string Cookie)> StateAsync(HttpClient? admin = null)
    {
        var (url, cookie) = await StartAsync(admin);
        return (QueryHelpers.ParseQuery(new Uri(url).Query)["state"]!, cookie);
    }

    /// <summary>Comes back from Google as the browser does; returns the outcome the page is told.</summary>
    private async Task<string> ReturnAsync(string state, string? cookie, string outcome = "code=the-code")
    {
        var browser = app.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{GoogleMail.CallbackPath}?state={Uri.EscapeDataString(state)}&{outcome}");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        var res = await browser.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var location = res.Headers.Location!.OriginalString;
        Assert.StartsWith("/admin/settings?google=", location);
        return location["/admin/settings?google=".Length..^"#mail".Length];
    }
}
