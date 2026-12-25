using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nopds.Domain.Entities;

namespace Nopds.Tests.Integration;

/// <summary>What happens between the features: corrections, shelves, marks, follows, mail and access on the same books.</summary>
public class TogetherTests(FollowFixture app) : IClassFixture<FollowFixture>, IAsyncLifetime
{
    public Task InitializeAsync() => app.ReadyAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task A_corrected_title_is_used_everywhere()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("first.fb2", "Corrected Author");
        var user = await app.UserAsync(telegram: true);
        await user.FollowAsync("Corrected Author");
        var notices = await user.ConfirmAsync();
        await lib.AddAsync("typo.fb2", "Corrected Author", title: "Wrnog Titel");
        var book = await lib.BookAsync("typo.fb2");
        await EditAsync(book, new { title = "Proper Heading" });
        await PutAsync(user, $"/api/v1/books/{book}/status", new { status = "wantToRead" });
        await ShelfAsync(user, "Summer", book);
        app.Smtp.Mails.Clear();
        await app.RoundAsync();

        // Lists and search, on the web and in OPDS.
        foreach (var list in new[] { "q=proper%20corrected", "status=wantToRead", "news=true" })
        {
            Assert.Equal(["Proper Heading"], await TitlesAsync(user.Web, list));
        }

        Assert.Empty(await TitlesAsync(user.Web, $"library={lib.Id}&q=wrnog"));
        var opds = Opds(user);
        foreach (var feed in new[] { "search/books/m/proper", "shelves/want", "shelves/following", "v2/shelves/want" })
        {
            var text = await opds.GetStringAsync("/opds/" + feed);
            Assert.Contains("Proper Heading", text);
            Assert.DoesNotContain("Wrnog", text);
        }

        // Notices by both ways.
        var telegram = await app.DbAsync(db => db.Users.Where(u => u.Id == user.Id).Select(u => u.TelegramUserId!.Value).SingleAsync());
        Assert.Contains("Proper Heading", Assert.Single(app.BotApi.To(user, telegram)).GetProperty("text").GetString());
        Assert.Contains("Proper Heading", Assert.Single(app.Smtp.Mails, m => m.To == notices).Message.TextBody);

        // The book as a mail: its name, and what is inside.
        await PutAsync(user, "/api/v1/me/ereader", new { address = "reader@kindle.example.org" });
        (await user.Web.PostAsync($"/api/v1/books/{book}/send", null)).EnsureSuccessStatusCode();
        await WaitAsync(() => app.Smtp.Mails.Any(m => m.To == "reader@kindle.example.org"));
        var mail = app.Smtp.Mails.Single(m => m.To == "reader@kindle.example.org");
        Assert.Contains("Proper", mail.Attachment.FileName);
        using var epub = new ZipArchive(new MemoryStream(mail.Content()));
        using var package = new StreamReader(epub.Entries.Single(e => e.Name.EndsWith(".opf", StringComparison.Ordinal)).Open());
        var opf = await package.ReadToEndAsync();
        Assert.Contains("Proper Heading", opf);
        Assert.DoesNotContain("Wrnog", opf);
    }

    [Fact]
    public async Task A_hidden_book_comes_back_with_everything()
    {
        var lib = await app.LibraryAsync(softDelete: true);
        lib.Write("stays.fb2", "Return Author");
        await lib.AddAsync("away.fb2", "Return Author");
        var user = await app.UserAsync();
        await user.FollowAsync("Return Author");
        var book = await lib.BookAsync("away.fb2");
        await EditAsync(book, new { title = "Came Back" });
        var shelf = await FillAsync(user, book);

        var path = Path.Combine(lib.Folder, "away.fb2");
        File.Move(path, path + ".off");
        await lib.ScanAsync();
        await app.RoundAsync();
        await AssertNothingAsync(user, book, shelf, "came");

        File.Move(path + ".off", path);
        await lib.ScanAsync();
        await app.RoundAsync();
        Assert.Equal(book, await lib.BookAsync("away.fb2"));
        await AssertEverythingAsync(user, book, shelf);
        Assert.Equal(["Came Back"], await TitlesAsync(user.Web, "q=came%20return"));
        Assert.Empty(await user.NewsAsync());
    }

    [Fact]
    public async Task An_empty_folder_is_a_drive_that_is_away_and_costs_no_books()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("mounted.fb2", "Mounted Author");
        var user = await app.UserAsync();
        var book = await lib.BookAsync("mounted.fb2");
        var shelf = await FillAsync(user, book);

        var away = lib.Folder + "-away";
        Directory.Move(lib.Folder, away);
        Directory.CreateDirectory(lib.Folder);
        Assert.Equal("failed", (await AppFixture.ScanAsync(app.Admin, lib.Id)).GetProperty("state").GetString());
        await AssertEverythingAsync(user, book, shelf);

        Directory.Delete(lib.Folder);
        Directory.Move(away, lib.Folder);
        Assert.Equal("completed", (await AppFixture.ScanAsync(app.Admin, lib.Id)).GetProperty("state").GetString());
        await AssertEverythingAsync(user, book, shelf);
    }

    [Fact]
    public async Task Nothing_of_a_lost_library_shows()
    {
        var lost = await app.LibraryAsync();
        var kept = await app.LibraryAsync();
        await lost.AddAsync("lost0.fb2", "Lost Author", "Lost Series");
        await kept.AddAsync("kept.fb2", "Kept Author");
        var user = await app.UserAsync();
        await user.FollowAsync("Lost Author");
        await lost.AddAsync("lostbook.fb2", "Lost Author", "Lost Series");
        var book = await lost.BookAsync("lostbook.fb2");
        await app.RoundAsync();
        Assert.Equal(1, await user.CountAsync());
        var shelf = await FillAsync(user, book);

        await PutAsync(app.Admin, $"/api/v1/admin/users/{user.Id}", new { allLibraries = false, allowedLibraryIds = new[] { kept.Id } });
        user = await AgainAsync(user);
        await app.RoundAsync();
        await AssertNothingAsync(user, book, shelf, "lost");
        var all = await TitlesAsync(user.Web, "");
        Assert.Contains("kept", all);
        Assert.DoesNotContain(all, t => t.StartsWith("lost", StringComparison.Ordinal));

        await PutAsync(app.Admin, $"/api/v1/admin/users/{user.Id}", new { allLibraries = true });
        user = await AgainAsync(user);
        await AssertEverythingAsync(user, book, shelf);
        Assert.Equal(1, await user.CountAsync());
    }

    [Fact]
    public async Task Nothing_of_an_upload_made_private_shows()
    {
        var owner = await app.UserAsync();
        var user = await app.UserAsync();
        var (first, _) = await UploadAsync(owner, "Hushed One", "Hushed Author");
        await user.FollowAsync("Hushed Author");
        var (book, upload) = await UploadAsync(owner, "Hushed Two", "Hushed Author");
        await app.RoundAsync();
        Assert.Equal(["Hushed Two"], await user.NewsAsync());
        var shelf = await FillAsync(user, book);

        await PutAsync(owner, $"/api/v1/uploads/{upload}", new { isPrivate = true });
        await PutAsync(owner, $"/api/v1/uploads/{await UploadOfAsync(owner, first)}", new { isPrivate = true });
        await app.RoundAsync();
        await AssertNothingAsync(user, book, shelf, "hushed");
        Assert.Equal(2, (await TitlesAsync(owner.Web, "q=hushed")).Length);

        await PutAsync(owner, $"/api/v1/uploads/{upload}", new { isPrivate = false });
        await AssertEverythingAsync(user, book, shelf);
    }

    [Fact]
    public async Task Deleting_a_user_deletes_what_was_theirs()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("d0.fb2", "Deleted Author");
        var user = await app.UserAsync(telegram: true);
        var other = await app.UserAsync();
        await user.FollowAsync("Deleted Author");
        await other.FollowAsync("Deleted Author");
        var address = await user.ConfirmAsync();
        await lib.AddAsync("d1.fb2", "Deleted Author");
        var book = await lib.BookAsync("d1.fb2");
        await FillAsync(user, book);
        var shelf = await FillAsync(other, book);
        await UploadAsync(user, "Left Behind", "Deleted Author", isPrivate: true);
        await app.RoundAsync();
        app.Smtp.Mails.Clear();

        (await app.Admin.DeleteAsync($"/api/v1/admin/users/{user.Id}")).EnsureSuccessStatusCode();
        await lib.AddAsync("d2.fb2", "Deleted Author");
        await app.RoundAsync();
        Assert.Empty(app.Smtp.Mails);
        var left = await app.DbAsync(async db => new[]
        {
            await db.Follows.CountAsync(f => f.UserId == user.Id), await db.FollowNews.CountAsync(n => n.UserId == user.Id),
            await db.NoticeSettings.CountAsync(s => s.UserId == user.Id || s.MailAddress == address), await db.BookMarks.CountAsync(m => m.UserId == user.Id),
            await db.Shelves.CountAsync(s => s.UserId == user.Id), await db.BookStatuses.CountAsync(s => s.UserId == user.Id),
            await db.ReadingStates.CountAsync(s => s.UserId == user.Id), await db.KoreaderProgress.CountAsync(p => p.UserId == user.Id),
            await db.RefreshTokens.CountAsync(t => t.UserId == user.Id), await db.Users.CountAsync(u => u.Id == user.Id),
        });
        Assert.All(left, count => Assert.Equal(0, count));

        // What others have on the same book stays, and the private upload does not become public.
        await AssertEverythingAsync(other, book, shelf);
        Assert.Empty(await TitlesAsync(other.Web, "q=left%20behind"));
        Assert.Equal(["Left Behind"], await TitlesAsync(app.Admin, "q=left%20behind"));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Position, status, shelf, bookmark and highlight.</summary>
    private static async Task<long> FillAsync(TestUser user, long book)
    {
        await PutAsync(user, $"/api/v1/progress/{book}", new { location = "epubcfi(/6/2!/4/2)", progress = 0.5 });
        foreach (var mark in new object[]
                 {
                     new { kind = "bookmark", location = "epubcfi(/6/2!/4/2)", progress = 0.1 },
                     new { kind = "highlight", location = "epubcfi(/6/2!/4/2,/1:0,/1:4)", progress = 0.2, quote = "words", note = "remember" },
                 })
        {
            (await user.Web.PostAsJsonAsync($"/api/v1/books/{book}/marks", mark)).EnsureSuccessStatusCode();
        }

        return await ShelfAsync(user, "Mine", book);
    }

    private static async Task AssertEverythingAsync(TestUser user, long book, long shelf)
    {
        var shelves = await JsonAsync(user.Web, "/api/v1/shelves");
        Assert.Equal(1, shelves.GetProperty("statuses").GetProperty("reading").GetProperty("books").GetInt32());
        Assert.Equal(1, shelves.GetProperty("history").GetProperty("books").GetInt32());
        Assert.Equal(1, Assert.Single(shelves.GetProperty("shelves").EnumerateArray()).GetProperty("books").GetInt32());
        Assert.Single(await TitlesAsync(user.Web, $"onShelf={shelf}"));
        Assert.Equal(2, (await JsonAsync(user.Web, $"/api/v1/books/{book}/marks")).GetArrayLength());
        Assert.Equal(0.5, (await JsonAsync(user.Web, $"/api/v1/progress/{book}")).GetProperty("progress").GetDouble());
        Assert.Equal(1, (await JsonAsync(user.Web, "/api/v1/shelf?unfinished=true")).GetProperty("items").GetArrayLength());
    }

    /// <summary>No list, count, feed, search or suggestion shows the book or names only it has; asked for directly it is not there.</summary>
    private static async Task AssertNothingAsync(TestUser user, long book, long shelf, string word)
    {
        foreach (var path in new[] { "", "/edit", "/cover", "/thumb", "/content", "/download", "/marks" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await user.Web.GetAsync($"/api/v1/books/{book}{path}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await user.Web.GetAsync($"/api/v1/progress/{book}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.Web.PostAsync($"/api/v1/books/{book}/send", null)).StatusCode);
        foreach (var list in new[] { "status=reading", $"onShelf={shelf}", "news=true", "shelf=true", $"q={word}", $"q={word}&match=begins" })
        {
            Assert.Empty(await TitlesAsync(user.Web, list));
        }

        var shelves = await JsonAsync(user.Web, "/api/v1/shelves?covers=true");
        Assert.Equal(0, shelves.GetProperty("statuses").GetProperty("reading").GetProperty("books").GetInt32());
        Assert.Equal(0, shelves.GetProperty("history").GetProperty("books").GetInt32());
        Assert.Equal(0, Assert.Single(shelves.GetProperty("shelves").EnumerateArray()).GetProperty("books").GetInt32());
        Assert.All(shelves.GetProperty("shelves").EnumerateArray(), s => Assert.Equal(0, s.GetProperty("covers").GetArrayLength()));
        Assert.Equal(0, (await JsonAsync(user.Web, "/api/v1/shelf")).GetProperty("items").GetArrayLength());
        Assert.Equal(0, await user.CountAsync());
        foreach (var names in new[] { "authors", "series" })
        {
            Assert.Equal(0, (await JsonAsync(user.Web, $"/api/v1/{names}?match=contains&q={word}")).GetProperty("items").GetArrayLength());
        }

        var opds = Opds(user);
        foreach (var feed in new[] { "shelf", "shelves/reading", "shelves/following", $"shelves/{shelf}", $"search/books/m/{word}", "new", "v2/new" })
        {
            var text = await opds.GetStringAsync("/opds/" + feed);
            Assert.DoesNotContain($"/download/{book}/", text);
            Assert.DoesNotContain($"/book/{book}\"", text);
            Assert.DoesNotContain($"/cover/{book}\"", text);
        }
    }

    /// <summary>Access tokens carry the libraries for up to 15 minutes; the next one has the new ones.</summary>
    private async Task<TestUser> AgainAsync(TestUser user) => user with { Web = await app.SignInAsync(user.Name) };

    private static HttpClient Opds(TestUser user)
    {
        var client = user.App.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user.Name}:secret-1")));
        return client;
    }

    private static Task<JsonElement> JsonAsync(HttpClient client, string url) => client.GetFromJsonAsync<JsonElement>(url, AppFixture.Json);

    private static async Task<string[]> TitlesAsync(HttpClient client, string query) =>
        (await JsonAsync(client, "/api/v1/books?" + query)).GetProperty("items").EnumerateArray().Select(b => b.GetProperty("title").GetString()!).ToArray();

    private static Task PutAsync(TestUser user, string url, object body) => PutAsync(user.Web, url, body);

    private static async Task PutAsync(HttpClient client, string url, object body)
    {
        var res = await client.PutAsJsonAsync(url, body);
        Assert.True(res.IsSuccessStatusCode, url + ": " + await res.Content.ReadAsStringAsync());
    }

    private static async Task<long> ShelfAsync(TestUser user, string name, long book)
    {
        var res = await user.Web.PostAsJsonAsync("/api/v1/shelves", new { name, book });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("id").GetInt64();
    }

    private async Task EditAsync(long book, object values)
    {
        var form = new MultipartFormDataContent { { new StringContent(JsonSerializer.Serialize(new { edited = new[] { "title" }, values })), "edit" } };
        (await app.Admin.PutAsync($"/api/v1/books/{book}/edit", form)).EnsureSuccessStatusCode();
    }

    private static async Task<(long Book, long Upload)> UploadAsync(TestUser user, string title, string author, bool isPrivate = false)
    {
        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(TestLibrary.Fb2(title, author))), "files", title + ".fb2" }, { new StringContent(isPrivate ? "true" : "false"), "isPrivate" },
        };
        (await user.Web.PostAsync("/api/v1/uploads", form)).EnsureSuccessStatusCode();
        JsonElement upload = default;
        await WaitAsync(async () =>
        {
            upload = (await JsonAsync(user.Web, "/api/v1/uploads")).EnumerateArray().First(u => u.GetProperty("fileName").GetString() == title + ".fb2");
            return upload.TryGetProperty("bookId", out var id) && id.ValueKind == JsonValueKind.Number;
        });
        return (upload.GetProperty("bookId").GetInt64(), upload.GetProperty("id").GetInt64());
    }

    private static async Task<long> UploadOfAsync(TestUser user, long book) =>
        (await JsonAsync(user.Web, $"/api/v1/books/{book}")).GetProperty("book").GetProperty("upload").GetProperty("id").GetInt64();

    private static Task WaitAsync(Func<bool> done) => WaitAsync(() => Task.FromResult(done()));

    private static async Task WaitAsync(Func<Task<bool>> done)
    {
        for (var i = 0; i < 300; i++)
        {
            if (await done())
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException();
    }
}
