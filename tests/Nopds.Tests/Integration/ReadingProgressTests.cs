using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nopds.Infrastructure.Data;
using Nopds.Web.Infrastructure;

namespace Nopds.Tests.Integration;

/// <summary>Own app instance: two libraries with copies of one EPUB, and an FB2 only in the first.</summary>
public sealed class ReadingFixture : AppFixture
{
    public long Epub { get; private set; }
    public long Copy { get; private set; }
    public long Fb2 { get; private set; }
    public string EpubHash { get; private set; } = "";
    public string Fb2Hash { get; private set; } = "";
    public int SecondLibrary { get; private set; }
    public HttpClient? Admin { get; private set; }

    private readonly SemaphoreSlim _once = new(1);
    private bool _ready;

    public async Task PrepareAsync()
    {
        await _once.WaitAsync();
        try
        {
            if (_ready)
            {
                return;
            }

            var admin = Admin = await AdminClientAsync();
            foreach (var (name, files) in new[] { ("one", new[] { "mirer.epub", "262001.fb2" }), ("two", ["mirer.epub"]) })
            {
                var dir = Path.Combine(Root, "reading", name);
                Directory.CreateDirectory(dir);
                foreach (var f in files)
                {
                    File.Copy(TestFiles.PathOf(f), Path.Combine(dir, f));
                }

                var res = await admin.PostAsJsonAsync("/api/v1/admin/libraries", new { name, rootPath = dir });
                res.EnsureSuccessStatusCode();
                var id = (await res.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
                await ScanAsync(admin, id);
                SecondLibrary = id;
            }

            await using var scope = Factory.Services.CreateAsyncScope();
            var books = await scope.ServiceProvider.GetRequiredService<NopdsDbContext>().Books.OrderBy(b => b.Id).ToListAsync();
            var epub = books.Single(b => b.Format == "epub" && b.LibraryId != SecondLibrary);
            var fb2 = books.Single(b => b.Format == "fb2");
            (Epub, EpubHash, Fb2, Fb2Hash) = (epub.Id, epub.KoreaderHash!, fb2.Id, fb2.KoreaderHash!);
            Copy = books.Single(b => b.Format == "epub" && b.LibraryId == SecondLibrary).Id;
            _ready = true;
        }
        finally
        {
            _once.Release();
        }
    }

    /// <summary>A new user with web and KOReader clients.</summary>
    public async Task<(HttpClient Web, HttpClient Koreader)> UserAsync(string name, int[]? libraries = null)
    {
        await PrepareAsync();
        // One sign-in for all tests: the server limits them per minute.
        var admin = Admin!;
        (await admin.PostAsJsonAsync("/api/v1/admin/users", new { userName = name, password = "secret-1", allLibraries = libraries is null, allowedLibraryIds = libraries }))
            .EnsureSuccessStatusCode();
        var web = await ClientAsync(name, "secret-1");
        (await web.PutAsJsonAsync("/api/v1/me/kosync", new { password = "sync-1" })).EnsureSuccessStatusCode();
        var koreader = Factory.CreateClient();
        koreader.DefaultRequestHeaders.Add("x-auth-user", name);
        koreader.DefaultRequestHeaders.Add("x-auth-key", Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes("sync-1"))));
        return (web, koreader);
    }
}

public class ReadingProgressTests(ReadingFixture app) : IClassFixture<ReadingFixture>
{
    private const string Place = "/body/DocFragment[13]/body/div[1]/p[5]/text()[1].0";

    [Fact]
    public async Task Koreader_position_reaches_the_web()
    {
        var (web, ko) = await app.UserAsync("ko-to-web");
        await SaveAsync(web, app.Epub, 0.1, session: "a");
        await PushAsync(ko, app.EpubHash, 0.4);

        var got = await GetAsync(web, app.Epub);
        Assert.Equal(0.4, got.GetProperty("progress").GetDouble());
        Assert.Equal(Place, got.GetProperty("koreaderPosition").GetString());
        Assert.False(got.TryGetProperty("location", out var l) && l.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Web_position_reaches_koreader_only_as_a_string_it_can_use()
    {
        var (web, ko) = await app.UserAsync("web-to-ko");
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(web, app.Epub, 0.25, position: Place)).StatusCode);
        var got = await PullAsync(ko, app.EpubHash);
        Assert.Equal(Place, got.GetProperty("progress").GetString());
        Assert.Equal(0.25, got.GetProperty("percentage").GetDouble());
        Assert.Equal(ReadingProgress.WebDevice, got.GetProperty("device").GetString());
        Assert.Equal("cfi", (await GetAsync(web, app.Epub)).GetProperty("location").GetString());

        // No string, a bad one, or a format KOReader numbers differently: KOReader keeps what it had.
        await SaveAsync(web, app.Epub, 0.5, position: null);
        await SaveAsync(web, app.Epub, 0.6, position: "epubcfi(/6/4!/4)");
        Assert.Equal(0.25, (await PullAsync(ko, app.EpubHash)).GetProperty("percentage").GetDouble());
        Assert.Equal(0.6, (await GetAsync(web, app.Epub)).GetProperty("progress").GetDouble());
        await SaveAsync(web, app.Fb2, 0.5, position: Place);
        Assert.False((await PullAsync(ko, app.Fb2Hash)).TryGetProperty("percentage", out _));
    }

    [Fact]
    public async Task Newest_position_wins_and_a_stale_tab_is_refused()
    {
        var (web, ko) = await app.UserAsync("newest");
        var first = await ReadAsync(await SaveAsync(web, app.Epub, 0.1, session: "tab"));
        var known = first.GetProperty("updatedAt").GetDateTimeOffset();
        // Its own saves never conflict, even when the reader has not seen the last answer yet.
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(web, app.Epub, 0.2, session: "tab", since: known)).StatusCode);

        // Going back in KOReader is newer too, though the percentage is lower.
        await PushAsync(ko, app.EpubHash, 0.05);
        var refused = await SaveAsync(web, app.Epub, 0.3, session: "tab", since: known);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var newer = await ReadAsync(refused);
        Assert.Equal(0.05, newer.GetProperty("progress").GetDouble());
        Assert.Equal(0.05, (await GetAsync(web, app.Epub)).GetProperty("progress").GetDouble());

        // Knowing the newer position, the user may replace it; another tab that has not seen this is refused.
        var updated = newer.GetProperty("updatedAt").GetDateTimeOffset();
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(web, app.Epub, 0.3, session: "tab", since: updated, position: Place)).StatusCode);
        Assert.Equal(0.3, (await PullAsync(ko, app.EpubHash)).GetProperty("percentage").GetDouble());
        Assert.Equal(HttpStatusCode.Conflict, (await SaveAsync(web, app.Epub, 0.9, session: "other", since: updated)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveAsync(web, app.Epub, 0.9, session: "third")).StatusCode);
    }

    [Fact]
    public async Task Opening_a_book_is_not_progress()
    {
        var (web, ko) = await app.UserAsync("opening");
        await PushAsync(ko, app.EpubHash, 0.4);
        (await web.GetAsync($"/api/v1/books/{app.Epub}/content")).EnsureSuccessStatusCode();
        Assert.Equal(Place, (await GetAsync(web, app.Epub)).GetProperty("koreaderPosition").GetString());
        (await web.GetAsync($"/api/v1/books/{app.Fb2}/content")).EnsureSuccessStatusCode();
        await PushAsync(ko, app.Fb2Hash, 0.7);
        Assert.Equal(0.7, (await GetAsync(web, app.Fb2)).GetProperty("progress").GetDouble());
    }

    [Fact]
    public async Task Invisible_books_are_left_alone()
    {
        await app.PrepareAsync();
        var (web, ko) = await app.UserAsync("limited", [app.SecondLibrary]);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(web, app.Epub, 0.5)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.GetAsync($"/api/v1/progress/{app.Epub}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.PutAsync($"/api/v1/shelf/{app.Epub}", null)).StatusCode);

        // The hash matches a hidden book and a visible copy; the FB2 only a hidden one. KOReader still syncs both.
        await PushAsync(ko, app.EpubHash, 0.3);
        await PushAsync(ko, app.Fb2Hash, 0.6);
        Assert.Equal(0.6, (await PullAsync(ko, app.Fb2Hash)).GetProperty("percentage").GetDouble());
        Assert.Equal([app.Copy], await StatesAsync("limited"));
        Assert.Equal(0.3, (await GetAsync(web, app.Copy)).GetProperty("progress").GetDouble());
    }

    [Fact]
    public async Task Copies_of_a_file_follow_the_ones_on_the_shelf()
    {
        var (web, ko) = await app.UserAsync("copies");
        (await web.PutAsync($"/api/v1/shelf/{app.Copy}", null)).EnsureSuccessStatusCode();
        await PushAsync(ko, app.EpubHash, 0.3);
        Assert.Equal([app.Copy], await StatesAsync("copies"));

        (await web.PutAsync($"/api/v1/shelf/{app.Epub}", null)).EnsureSuccessStatusCode();
        await PushAsync(ko, app.EpubHash, 0.4);
        Assert.Equal(0.4, (await GetAsync(web, app.Epub)).GetProperty("progress").GetDouble());
        Assert.Equal(0.4, (await GetAsync(web, app.Copy)).GetProperty("progress").GetDouble());
        Assert.Equal(2, (await StatesAsync("copies")).Length);
    }

    [Theory]
    [InlineData("/body/DocFragment[1]/body", true)]
    [InlineData("1", true, "pdf")]
    [InlineData("4321", true, "pdf")]
    [InlineData("0", false, "pdf")]
    [InlineData("-3", false, "pdf")]
    [InlineData("1.5", false, "pdf")]
    [InlineData("12\n", false, "pdf")]
    [InlineData("1234567", false, "pdf")]
    [InlineData("/body/DocFragment[1]/body", false, "pdf")]
    [InlineData("/body/DocFragment[1]/body", false, "fb2")]
    [InlineData("17", false, "djvu")]
    [InlineData(Place, true)]
    [InlineData("/body/DocFragment[2]/body/h1[1]", true)]
    [InlineData("/body/DocFragment[0]/body", false)]
    [InlineData("/body/DocFragment[2]/body/p[1]\n", false)]
    [InlineData("/body/DocFragment[2]/body/text()[1]", false)]
    [InlineData("17", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Recognizes_koreader_positions(string? position, bool valid, string format = "epub") =>
        Assert.Equal(valid, ReadingProgress.IsKoreaderPosition(format, position));

    private static Task<HttpResponseMessage> SaveAsync(HttpClient web, long book, double progress, string? session = null, DateTimeOffset? since = null, string? position = null) =>
        web.PutAsJsonAsync($"/api/v1/progress/{book}", new { location = "cfi", progress, finished = false, session, @base = since, koreaderPosition = position });

    private static async Task PushAsync(HttpClient ko, string document, double percentage) =>
        (await ko.PutAsJsonAsync("/kosync/syncs/progress", new { document, progress = Place, percentage, device = "reader", device_id = "r1" })).EnsureSuccessStatusCode();

    private static Task<JsonElement> PullAsync(HttpClient ko, string document) =>
        ko.GetFromJsonAsync<JsonElement>($"/kosync/syncs/progress/{document}", AppFixture.Json);

    private static Task<JsonElement> GetAsync(HttpClient web, long book) =>
        web.GetFromJsonAsync<JsonElement>($"/api/v1/progress/{book}", AppFixture.Json);

    private static Task<JsonElement> ReadAsync(HttpResponseMessage res) => res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json);

    private async Task<long[]> StatesAsync(string userName)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        return await db.ReadingStates.Where(r => db.Users.Any(u => u.Id == r.UserId && u.UserName == userName)).Select(r => r.BookId).Order().ToArrayAsync();
    }
}
