using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Reading;

namespace Nopds.Tests.Integration;

/// <summary>Statuses and named shelves; the rules themselves are in ReadingStatusRulesTests.</summary>
public class ShelvesTests(ReadingFixture app) : IClassFixture<ReadingFixture>
{
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";

    [Fact]
    public async Task Reading_in_either_reader_moves_the_status()
    {
        var (web, ko) = await app.UserAsync("st-read");
        await SetAsync(web, app.Epub, "wantToRead");
        await SetAsync(web, app.Fb2, "wantToRead");
        Assert.Equal("wantToRead", await StatusAsync(web, app.Epub));
        Assert.Empty(Ids(await web.GetFromJsonAsync<JsonElement>("/api/v1/shelf", AppFixture.Json), "book"));

        // Opening and downloading are not reading.
        (await web.GetAsync($"/api/v1/books/{app.Epub}/content")).EnsureSuccessStatusCode();
        (await web.GetAsync($"/api/v1/books/{app.Epub}/download")).EnsureSuccessStatusCode();
        Assert.Equal("wantToRead", await StatusAsync(web, app.Epub));

        await SaveAsync(web, app.Epub, 0.1);
        await PushAsync(ko, app.Fb2Hash, 0.2);
        Assert.Equal("reading", await StatusAsync(web, app.Epub));
        Assert.Equal("reading", await StatusAsync(web, app.Fb2));
        Assert.Equal([app.Fb2, app.Epub], await ListAsync(web, "status=reading&sort=shelf"));
        Assert.Equal(2, (await web.GetFromJsonAsync<JsonElement>("/api/v1/shelf?unfinished=true", AppFixture.Json)).GetProperty("items").GetArrayLength());

        await SaveAsync(web, app.Epub, 0.997, finished: true);
        await PushAsync(ko, app.Fb2Hash, 1);
        Assert.Equal(new[] { app.Epub, app.Fb2 }.Order(), (await ListAsync(web, "status=finished")).Order());
        Assert.Empty(await ListAsync(web, "status=reading"));

        // Leafing back in the reader that finished it changes nothing.
        await SaveAsync(web, app.Epub, 0.9);
        await SaveAsync(web, app.Epub, 0.91);
        Assert.Equal("finished", await StatusAsync(web, app.Epub));
    }

    [Fact]
    public async Task A_status_set_by_hand_outlives_old_positions()
    {
        var (web, ko) = await app.UserAsync("st-hand");
        await PushAsync(ko, app.EpubHash, 0.4);
        await SetAsync(web, app.Epub, "finished");
        await PushAsync(ko, app.EpubHash, 0.4);
        await PushAsync(ko, app.EpubHash, 0.4);
        Assert.Equal("finished", await StatusAsync(web, app.Epub));

        // KOReader had read further before the choice, and only now syncs. Reading on from there counts.
        await PushAsync(ko, app.EpubHash, 0.6);
        Assert.Equal("finished", await StatusAsync(web, app.Epub));
        await PushAsync(ko, app.EpubHash, 0.65);
        Assert.Equal("reading", await StatusAsync(web, app.Epub));

        // "No status" is a choice too.
        await SetAsync(web, app.Epub, "none");
        await PushAsync(ko, app.EpubHash, 0.65);
        Assert.Null(await StatusAsync(web, app.Epub));

        // A page turned a minute before the choice, saved after it; then one turned now.
        await SaveAsync(web, app.Epub, 0.7, age: 60_000);
        Assert.Null(await StatusAsync(web, app.Epub));
        await SaveAsync(web, app.Epub, 0.71);
        Assert.Equal("reading", await StatusAsync(web, app.Epub));
    }

    [Fact]
    public async Task Forgetting_the_history_keeps_plans_and_finished_books()
    {
        var (web, _) = await app.UserAsync("st-forget");
        await SaveAsync(web, app.Epub, 0.3);
        await SaveAsync(web, app.Fb2, 1, finished: true);
        (await web.DeleteAsync("/api/v1/shelf")).EnsureSuccessStatusCode();
        Assert.Null(await StatusAsync(web, app.Epub));
        Assert.Equal("finished", await StatusAsync(web, app.Fb2));
    }

    [Fact]
    public async Task Existing_positions_become_statuses()
    {
        await app.UserAsync("st-old");
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        var user = (await db.Users.SingleAsync(u => u.UserName == "st-old")).Id;
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("BookEdits");
        try
        {
            async Task<ReadingStatus?> MigratedAsync(string? location, double progress, bool finished, bool saved, string? session = null)
            {
                await migrator.MigrateAsync("BookEdits");
                await db.Database.ExecuteSqlAsync($"DELETE FROM reading_states WHERE user_id = {user}");
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO reading_states (user_id, book_id, added_at, last_opened_at, location, progress, finished, progress_updated_at, progress_session)
                    VALUES ({user}, {app.Epub}, now(), now(), {location}, {progress}, {finished}, CASE WHEN {saved} THEN now() END, {session})
                    """);
                await migrator.MigrateAsync();
                return (await db.BookStatuses.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == user))?.Status;
            }

            Assert.Null(await MigratedAsync(null, 0, false, false));
            Assert.Null(await MigratedAsync("cfi", 0.006, false, true));
            Assert.Equal(ReadingStatus.Reading, await MigratedAsync("cfi", 0.006, false, true, "tab"));
            Assert.Equal(ReadingStatus.Reading, await MigratedAsync("cfi", 0.4, false, true));
            Assert.Equal(ReadingStatus.Reading, await MigratedAsync(null, 0.004, false, true));
            Assert.Equal(ReadingStatus.Finished, await MigratedAsync("cfi", 0.997, true, true));
        }
        finally
        {
            await migrator.MigrateAsync();
        }
    }

    [Fact]
    public async Task Shelves_have_names_order_and_limits()
    {
        var (web, _) = await app.UserAsync("sh-crud");
        var first = await CreateAsync(web, "  Зимові \n вечори ", app.Epub);
        var second = await CreateAsync(web, "Club");
        var third = await CreateAsync(web, "Lend");
        Assert.Equal(["Зимові вечори", "Club", "Lend"], await NamesAsync(web));
        Assert.Equal([app.Epub], await ListAsync(web, $"onShelf={first}"));

        await RefusedAsync(web.PostAsJsonAsync("/api/v1/shelves", new { name = "ЗИМОВІ вечори" }), "nameTaken");
        await RefusedAsync(web.PutAsJsonAsync($"/api/v1/shelves/{second}", new { name = "lend" }), "nameTaken");
        await RefusedAsync(web.PostAsJsonAsync("/api/v1/shelves", new { name = " " }), "nameInvalid");
        await RefusedAsync(web.PostAsJsonAsync("/api/v1/shelves", new { name = new string('x', Shelf.MaxName + 1) }), "nameInvalid");
        (await web.PutAsJsonAsync($"/api/v1/shelves/{second}", new { name = "CLUB" })).EnsureSuccessStatusCode();
        (await web.PutAsJsonAsync("/api/v1/shelves/order", new { ids = new[] { third, first } })).EnsureSuccessStatusCode();
        Assert.Equal(["Lend", "Зимові вечори", "CLUB"], await NamesAsync(web));

        // A book on several shelves, added twice; several removed at once.
        foreach (var (shelf, book) in new[] { (second, app.Epub), (second, app.Epub), (second, app.Fb2) })
        {
            (await web.PutAsync($"/api/v1/shelves/{shelf}/books/{book}", null)).EnsureSuccessStatusCode();
        }

        Assert.Equal([app.Fb2, app.Epub], await ListAsync(web, $"onShelf={second}&sort=shelf"));
        var overview = await web.GetFromJsonAsync<JsonElement>($"/api/v1/shelves?book={app.Epub}&covers=true", AppFixture.Json);
        Assert.Equal([false, true, true], overview.GetProperty("shelves").EnumerateArray().Select(s => s.GetProperty("contains").GetBoolean()));
        Assert.Equal([0, 1, 2], overview.GetProperty("shelves").EnumerateArray().Select(s => s.GetProperty("covers").GetArrayLength()));
        (await web.PostAsJsonAsync($"/api/v1/shelves/{second}/books/remove", new { ids = new[] { app.Epub, app.Fb2 } })).EnsureSuccessStatusCode();
        Assert.Empty(await ListAsync(web, $"onShelf={second}"));

        (await web.DeleteAsync($"/api/v1/shelves/{first}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync($"/api/v1/books/{app.Epub}")).StatusCode);
        Assert.Equal(["Lend", "CLUB"], await NamesAsync(web));

        // Limits, filled up behind the API's back.
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO shelves (user_id, name, name_key, position, created_at)
            SELECT user_id, 'n' || i, 'n' || i, i, now() FROM shelves CROSS JOIN generate_series(1, {Shelf.MaxPerUser - 2}) i WHERE id = {second}
            """);
        await RefusedAsync(web.PostAsJsonAsync("/api/v1/shelves", new { name = "One more" }), "tooManyShelves");
        await FillAsync(db, second, Shelf.MaxBooks);
        await RefusedAsync(web.PutAsync($"/api/v1/shelves/{second}/books/{app.Epub}", null), "shelfFull");
        await db.Books.Where(b => b.RelPath.StartsWith("fill")).ExecuteDeleteAsync();
        (await web.PutAsync($"/api/v1/shelves/{second}/books/{app.Epub}", null)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Other_peoples_shelves_do_not_exist()
    {
        var (web, _) = await app.UserAsync("sh-owner");
        var (other, _) = await app.UserAsync("sh-other");
        var id = await CreateAsync(web, "Mine", app.Epub);
        await SetAsync(web, app.Epub, "finished");
        foreach (var refused in new[]
                 {
                     other.GetAsync($"/api/v1/shelves/{id}"), other.GetAsync($"/api/v1/books?onShelf={id}"), other.DeleteAsync($"/api/v1/shelves/{id}"),
                     other.PutAsJsonAsync($"/api/v1/shelves/{id}", new { name = "Theirs" }), other.PutAsync($"/api/v1/shelves/{id}/books/{app.Fb2}", null),
                     other.DeleteAsync($"/api/v1/shelves/{id}/books/{app.Epub}"), other.PostAsJsonAsync($"/api/v1/shelves/{id}/books/remove", new { ids = new[] { app.Epub } }),
                     other.PutAsJsonAsync("/api/v1/shelves/order", new { ids = new[] { id } }), Opds("sh-other").GetAsync($"/opds/shelves/{id}/"),
                 })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await refused).StatusCode);
        }

        Assert.Null(await StatusAsync(other, app.Epub));
        Assert.Empty(await NamesAsync(other));
        Assert.Equal([app.Epub], await ListAsync(web, $"onShelf={id}"));

        var anonymous = app.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/shelves")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync($"/api/v1/books/{app.Epub}/status", new { status = "reading" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await web.PutAsJsonAsync($"/api/v1/books/{app.Epub}/status", new { status = "7" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await web.GetAsync("/api/v1/books?status=none")).StatusCode);
    }

    [Fact]
    public async Task Books_leave_and_return_with_access()
    {
        var (web, _) = await app.UserAsync("sh-access");
        var id = await CreateAsync(web, "Both", app.Epub);
        (await web.PutAsync($"/api/v1/shelves/{id}/books/{app.Copy}", null)).EnsureSuccessStatusCode();
        await SetAsync(web, app.Epub, "wantToRead");
        // Both editions were put there, so both are shown though duplicates are hidden; the catalog shows one.
        Assert.Equal([app.Epub, app.Copy], (await ListAsync(web, $"onShelf={id}&dupes=false")).Order());

        var admin = app.Admin!;
        var users = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/users", AppFixture.Json);
        var user = users.EnumerateArray().Single(u => u.GetProperty("userName").GetString() == "sh-access").GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/v1/admin/users/{user}", new { allLibraries = false, allowedLibraryIds = new[] { app.SecondLibrary } })).EnsureSuccessStatusCode();
        web = await app.ClientAsync("sh-access", "secret-1");
        Assert.Equal([app.Copy], await ListAsync(web, $"onShelf={id}"));
        Assert.Empty(await ListAsync(web, "status=wantToRead"));
        var overview = await web.GetFromJsonAsync<JsonElement>("/api/v1/shelves?covers=true", AppFixture.Json);
        Assert.Equal(1, overview.GetProperty("shelves")[0].GetProperty("books").GetInt32());
        Assert.Equal(1, overview.GetProperty("shelves")[0].GetProperty("covers").GetArrayLength());
        Assert.Equal(0, overview.GetProperty("statuses").GetProperty("wantToRead").GetProperty("books").GetInt32());
        foreach (var url in new[] { $"/opds/shelves/{id}/", "/opds/shelves/want/", "/opds/v2/shelves/want/" })
        {
            Assert.DoesNotContain($"/download/{app.Epub}/", await Opds("sh-access").GetStringAsync(url));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await web.PutAsync($"/api/v1/shelves/{id}/books/{app.Fb2}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.PostAsJsonAsync("/api/v1/shelves", new { name = "New", book = app.Fb2 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.PutAsJsonAsync($"/api/v1/books/{app.Fb2}/status", new { status = "finished" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.GetAsync($"/api/v1/shelves?book={app.Fb2}")).StatusCode);

        (await admin.PutAsJsonAsync($"/api/v1/admin/users/{user}", new { allLibraries = true })).EnsureSuccessStatusCode();
        web = await app.ClientAsync("sh-access", "secret-1");
        Assert.Equal([app.Epub, app.Copy], (await ListAsync(web, $"onShelf={id}")).Order());
        Assert.Equal([app.Epub], await ListAsync(web, "status=wantToRead"));
    }

    [Fact]
    public async Task Rescans_keep_shelves_and_statuses()
    {
        var (web, _) = await app.UserAsync("sh-rescan");
        var admin = app.Admin!;
        var dir = Path.Combine(app.Root, "reading", "kept");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "book.fb2");
        File.Copy(TestFiles.PathOf("262001.fb2"), file);
        var res = await admin.PostAsJsonAsync("/api/v1/admin/libraries", new { name = "kept", rootPath = dir, deleteLogical = true });
        var library = (await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("id").GetInt32();
        await AppFixture.ScanAsync(admin, library);
        var book = Assert.Single(await ListAsync(web, $"library={library}"));
        var shelf = await CreateAsync(web, "Kept", book);
        await SetAsync(web, book, "finished");

        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-3));
        await AppFixture.ScanAsync(admin, library);
        Assert.Equal([book], await ListAsync(web, $"onShelf={shelf}"));

        File.Move(file, file + ".away");
        await AppFixture.ScanAsync(admin, library);
        Assert.Empty(await ListAsync(web, $"onShelf={shelf}"));
        File.Move(file + ".away", file);
        await AppFixture.ScanAsync(admin, library);
        Assert.Equal([book], await ListAsync(web, $"onShelf={shelf}"));
        Assert.Equal("finished", await StatusAsync(web, book));
        (await admin.DeleteAsync($"/api/v1/admin/libraries/{library}")).EnsureSuccessStatusCode();
        Assert.Empty(await ListAsync(web, $"onShelf={shelf}"));
    }

    [Fact]
    public async Task Feeds_for_statuses_and_shelves()
    {
        var (web, _) = await app.UserAsync("sh-opds");
        var shelf = await CreateAsync(web, "Evenings & more", app.Epub);
        await SetAsync(web, app.Fb2, "wantToRead");
        var token = (await web.GetFromJsonAsync<JsonElement>("/api/v1/me/feed-token", AppFixture.Json)).GetProperty("token").GetString();
        var admin = app.Admin!;
        var settings = await admin.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("/api/v1/admin/settings", AppFixture.Json);
        foreach (var (client, prefix) in new[] { (Opds("sh-opds"), "/opds"), (Lang(app.Factory.CreateClient()), $"/opds/t/{token}") })
        {
            Assert.Contains($"{prefix}/shelves/", await client.GetStringAsync($"{prefix}/"));
            var nav = XDocument.Parse(await client.GetStringAsync($"{prefix}/shelves/"));
            Assert.Equal(["Want to read", "Reading", "Finished", "Evenings & more"], nav.Root!.Elements(Atom + "entry").Select(e => e.Element(Atom + "title")!.Value));
            var feed = await client.GetStringAsync($"{prefix}/shelves/{shelf}/");
            Assert.Contains($"tag:nopds:book:{app.Epub}<", feed);
            Assert.DoesNotContain($"tag:nopds:book:{app.Fb2}<", feed);
            Assert.Contains($"tag:nopds:book:{app.Fb2}<", await client.GetStringAsync($"{prefix}/shelves/want/"));

            var nav2 = JsonDocument.Parse(await client.GetStringAsync($"{prefix}/v2/shelves/")).RootElement.GetProperty("navigation");
            Assert.Equal(4, nav2.GetArrayLength());
            Assert.Equal(1, JsonDocument.Parse(await client.GetStringAsync($"{prefix}/v2/shelves/{shelf}/")).RootElement.GetProperty("publications").GetArrayLength());
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{prefix}/shelf/")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{prefix}/search/books/u/0/")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{prefix}/shelves/nonsense/")).StatusCode);
        }

        // Paged like other feeds, and nothing for anonymous callers even in a public catalog.
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        await FillAsync(db, shelf, 10);
        var original = settings!.ToJsonString();
        settings["maxItems"] = 10;
        settings["access"] = "public";
        try
        {
            (await admin.PutAsJsonAsync("/api/v1/admin/settings", settings)).EnsureSuccessStatusCode();
            // The book was added first, so it comes last.
            var first = await Opds("sh-opds").GetStringAsync($"/opds/shelves/{shelf}/");
            Assert.Contains($"/opds/shelves/{shelf}/?page=2", first);
            Assert.DoesNotContain($"tag:nopds:book:{app.Epub}<", first);
            Assert.Contains($"tag:nopds:book:{app.Epub}<", await Opds("sh-opds").GetStringAsync($"/opds/shelves/{shelf}/?page=2"));

            var anonymous = app.Factory.CreateClient();
            Assert.DoesNotContain("/opds/shelves/", await anonymous.GetStringAsync("/opds/"));
            foreach (var url in new[] { "/opds/shelves/", "/opds/shelves/want/", $"/opds/shelves/{shelf}/", "/opds/v2/shelves/" })
            {
                Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(url)).StatusCode);
            }

            Assert.Empty(await ListAsync(anonymous, "status=wantToRead"));
        }
        finally
        {
            await db.Books.Where(b => b.RelPath.StartsWith("fill")).ExecuteDeleteAsync();
            (await admin.PutAsync("/api/v1/admin/settings", new StringContent(original, Encoding.UTF8, "application/json"))).EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task The_bots_button_only_takes_off_plans()
    {
        var (web, _) = await app.UserAsync("st-bot");
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        var shelves = scope.ServiceProvider.GetRequiredService<UserShelves>();
        var user = (await db.Users.SingleAsync(u => u.UserName == "st-bot")).Id;
        await shelves.SetStatusAsync(user, app.Epub, ReadingStatus.WantToRead);
        Assert.Equal("wantToRead", await StatusAsync(web, app.Epub));
        await shelves.UnplanAsync(user, app.Epub);
        Assert.Null(await StatusAsync(web, app.Epub));
        await shelves.SetStatusAsync(user, app.Epub, ReadingStatus.Finished);
        await shelves.UnplanAsync(user, app.Epub);
        Assert.Equal("finished", await StatusAsync(web, app.Epub));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Puts copies of the FB2's row on a shelf; delete them by their path "fill…".</summary>
    private async Task FillAsync(NopdsDbContext db, long shelf, int count)
    {
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO books (library_id, catalog_id, container, rel_path, file_name, format, file_size, registered_at, title, search_title, search_text,
                               lang_code, dup_group_key, parser_version, cover, cover_version)
            SELECT library_id, catalog_id, container, 'fill' || i, file_name, format, file_size, registered_at, title, search_title, search_text,
                   lang_code, dup_group_key, parser_version, cover, cover_version
            FROM books CROSS JOIN generate_series(1, {count}) i WHERE id = {app.Fb2}
            """);
        await db.Database.ExecuteSqlAsync($"INSERT INTO shelf_books (shelf_id, book_id, added_at) SELECT {shelf}, id, now() FROM books WHERE rel_path LIKE 'fill%'");
    }

    private static async Task SetAsync(HttpClient web, long book, string status) =>
        (await web.PutAsJsonAsync($"/api/v1/books/{book}/status", new { status })).EnsureSuccessStatusCode();

    /// <summary>Null for no status.</summary>
    private static async Task<string?> StatusAsync(HttpClient web, long book)
    {
        var got = (await web.GetFromJsonAsync<JsonElement>($"/api/v1/books/{book}", AppFixture.Json)).GetProperty("book");
        return got.TryGetProperty("reading", out var r) && r.GetProperty("status").GetString() is { } s and not "none" ? s : null;
    }

    private static async Task SaveAsync(HttpClient web, long book, double progress, bool finished = false, double age = 0) =>
        (await web.PutAsJsonAsync($"/api/v1/progress/{book}", new { location = $"cfi{progress}", progress, finished, session = "tab", @base = DateTimeOffset.UtcNow, age }))
            .EnsureSuccessStatusCode();

    private static async Task PushAsync(HttpClient ko, string document, double percentage) =>
        (await ko.PutAsJsonAsync("/kosync/syncs/progress", new { document, progress = $"/body/DocFragment[1]/body/p[{(int)(percentage * 1000)}]", percentage, device = "reader", device_id = "r1" }))
            .EnsureSuccessStatusCode();

    private static async Task<long> CreateAsync(HttpClient web, string name, long? book = null)
    {
        var res = await web.PostAsJsonAsync("/api/v1/shelves", new { name, book });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("id").GetInt64();
    }

    private static async Task RefusedAsync(Task<HttpResponseMessage> request, string code)
    {
        var res = await request;
        Assert.False(res.IsSuccessStatusCode);
        Assert.Equal(code, (await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("code").GetString());
    }

    private static async Task<string[]> NamesAsync(HttpClient web) =>
        (await web.GetFromJsonAsync<JsonElement>("/api/v1/shelves", AppFixture.Json)).GetProperty("shelves").EnumerateArray().Select(s => s.GetProperty("name").GetString()!).ToArray();

    private static async Task<long[]> ListAsync(HttpClient web, string query) => Ids(await web.GetFromJsonAsync<JsonElement>($"/api/v1/books?{query}", AppFixture.Json));

    private static long[] Ids(JsonElement page, string? inside = null) =>
        page.GetProperty("items").EnumerateArray().Select(b => (inside is null ? b : b.GetProperty(inside)).GetProperty("id").GetInt64()).ToArray();

    private HttpClient Opds(string user)
    {
        var client = Lang(app.Factory.CreateClient());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:secret-1")));
        return client;
    }

    private static HttpClient Lang(HttpClient client)
    {
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        return client;
    }
}
