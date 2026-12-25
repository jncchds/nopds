using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nopds.Infrastructure.Data;
using Nopds.Web.Auth;

namespace Nopds.Tests.Integration;

[Collection(AppCollection.Name)]
public class AuthTests(AppFixture app)
{
    [Fact]
    public async Task Api_requires_token_and_rejects_bad_password()
    {
        var client = app.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/books")).StatusCode);
        var bad = await client.PostAsJsonAsync("/api/v1/auth/login", new { userName = AppFixture.AdminUser, password = "nope" });
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
    }

    [Fact]
    public async Task Refresh_token_rotates_and_reuse_revokes_family()
    {
        var client = app.Factory.CreateClient(new() { HandleCookies = false });
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { userName = AppFixture.AdminUser, password = AppFixture.AdminPassword });
        var first = Cookie(login);

        var r1 = await Refresh(client, first);
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        var second = Cookie(r1);
        Assert.NotEqual(first, second);

        // Later on, reusing the rotated token is treated as theft: it fails and revokes the newer token too.
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var hash = TokenService.Hash(first["nopds_rt=".Length..]);
            await scope.ServiceProvider.GetRequiredService<NopdsDbContext>().RefreshTokens.Where(t => t.TokenHash == hash)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(client, first)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(client, second)).StatusCode);
    }

    [Fact]
    public async Task A_page_load_cut_off_while_refreshing_does_not_sign_out()
    {
        var client = app.Factory.CreateClient(new() { HandleCookies = false });
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "10.77.0.2");
        var login = new { userName = AppFixture.AdminUser, password = AppFixture.AdminPassword };
        var first = Cookie(await client.PostAsJsonAsync("/api/v1/auth/login", login));

        // The browser never got these answers, and two more tabs start with the same cookie.
        var lost = Cookie(await Refresh(client, first));
        await Refresh(client, first);
        var last = await Refresh(client, first);
        Assert.Equal(HttpStatusCode.OK, last.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Refresh(client, lost)).StatusCode);

        // After signing out none of them works.
        var end = await Refresh(client, Cookie(last));
        var logout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logout.Headers.Add("Cookie", Cookie(end));
        (await client.SendAsync(logout)).EnsureSuccessStatusCode();
        foreach (var token in new[] { first, lost, Cookie(last), Cookie(end) })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(client, token)).StatusCode);
        }
    }

    [Fact]
    public async Task Many_page_loads_in_a_minute_keep_the_session()
    {
        var client = app.Factory.CreateClient(new() { HandleCookies = false });
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "10.77.0.1");
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { userName = AppFixture.AdminUser, password = AppFixture.AdminPassword });
        for (var i = 0; i < 30; i++)
        {
            res = await Refresh(client, Cookie(res));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
    }

    [Fact]
    public async Task Kosync_round_trip()
    {
        var admin = await app.AdminClientAsync();
        (await admin.PutAsJsonAsync("/api/v1/me/kosync", new { password = "sync-secret" })).EnsureSuccessStatusCode();

        var ko = app.Factory.CreateClient();
        ko.DefaultRequestHeaders.Add("x-auth-user", AppFixture.AdminUser);
        ko.DefaultRequestHeaders.Add("x-auth-key", Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes("sync-secret"))));
        Assert.Equal(HttpStatusCode.OK, (await ko.GetAsync("/kosync/users/auth")).StatusCode);

        var put = await ko.PutAsJsonAsync("/kosync/syncs/progress", new { document = "0123456789abcdef0123456789abcdef", progress = "/body/DocFragment[3]", percentage = 0.42, device = "test", device_id = "d1" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var got = await ko.GetFromJsonAsync<JsonElement>("/kosync/syncs/progress/0123456789abcdef0123456789abcdef", AppFixture.Json);
        Assert.Equal(0.42, got.GetProperty("percentage").GetDouble(), 3);

        var wrong = app.Factory.CreateClient();
        wrong.DefaultRequestHeaders.Add("x-auth-user", AppFixture.AdminUser);
        wrong.DefaultRequestHeaders.Add("x-auth-key", "00000000000000000000000000000000");
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.GetAsync("/kosync/users/auth")).StatusCode);
    }

    private static string Cookie(HttpResponseMessage res) =>
        res.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("nopds_rt=", StringComparison.Ordinal)).Split(';')[0];

    private static Task<HttpResponseMessage> Refresh(HttpClient client, string cookie)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        req.Headers.Add("Cookie", cookie);
        return client.SendAsync(req);
    }
}
