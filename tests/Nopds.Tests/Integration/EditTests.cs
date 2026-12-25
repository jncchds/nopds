using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nopds.Domain.Entities;
using Nopds.Formats.Parsers;
using Nopds.Infrastructure.Data;
using SkiaSharp;

namespace Nopds.Tests.Integration;

/// <summary>Own app instance with an upload library, two users, and a helper that makes a library per test.</summary>
public sealed class EditFixture : AppFixture
{
    private Task? _ready;

    public HttpClient Admin { get; private set; } = null!;
    public HttpClient Alice { get; private set; } = null!;
    public HttpClient Bob { get; private set; } = null!;

    protected override void Configure(IWebHostBuilder builder) => builder.UseSetting("Nopds:UploadPath", Path.Combine(Root, "uploads"));

    public Task ReadyAsync() => _ready ??= PrepareAsync();

    private async Task PrepareAsync()
    {
        Admin = await AdminClientAsync();
        foreach (var user in new[] { "alice", "bob" })
        {
            (await Admin.PostAsJsonAsync("/api/v1/admin/users", new { userName = user, password = user + "-pass" })).EnsureSuccessStatusCode();
        }

        Alice = await ClientAsync("alice", "alice-pass");
        Bob = await ClientAsync("bob", "bob-pass");
    }

    public async Task<(int Id, string Folder)> LibraryAsync(string name, bool softDelete, params (string File, string Content)[] books)
    {
        await ReadyAsync();
        var folder = Path.Combine(Root, name);
        Directory.CreateDirectory(folder);
        foreach (var (file, content) in books)
        {
            File.WriteAllText(Path.Combine(folder, file), content);
        }

        var created = await Admin.PostAsJsonAsync("/api/v1/admin/libraries", new { name, rootPath = folder, deleteLogical = softDelete, scanCron = "" });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
        await ScanAsync(Admin, id);
        return (id, folder);
    }
}

public class EditTests(EditFixture app) : IClassFixture<EditFixture>
{
    private static readonly string[] AllText = ["title", "authors", "series", "genres", "lang", "docDate", "annotation"];

    [Fact]
    public async Task An_edit_outlives_rescans_changes_deletion_and_removal()
    {
        var (lib, folder) = await app.LibraryAsync("survive", softDelete: false, ("a.fb2", Fb2("Wrong Title", "Nobody Known", "First text")));
        var id = await OnlyBookAsync(lib);
        var form = await FormAsync(app.Admin, id);
        Assert.False(form.TryGetProperty("version", out _));
        Assert.Equal("Wrong Title", form.GetProperty("original").GetProperty("title").GetString());

        // An empty annotation is an edit, an untouched language is not.
        form = await SaveAsync(app.Admin, id, null, ["title", "authors", "series", "genres", "annotation"], new
        {
            title = "  Right \t Title ", authors = new[] { "Writer Real", "Helper Second" }, series = new[] { new { name = "Good Series", number = 3 } },
            genres = new[] { "sf_fantasy" }, annotation = "",
        });
        Assert.Equal(["title", "authors", "series", "genres", "annotation"], Strings(form.GetProperty("edited")));
        Assert.Equal("Right Title", form.GetProperty("values").GetProperty("title").GetString());
        await AssertEditedAsync(id);

        // Touched, then really changed: the edit stays on top and the form knows the new values of the file.
        var path = Path.Combine(folder, "a.fb2");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(1));
        Assert.Equal(1, (await AppFixture.ScanAsync(app.Admin, lib)).GetProperty("booksUpdated").GetInt32());
        await AssertEditedAsync(id);
        File.WriteAllText(path, Fb2("Other Title", "Nobody Known", "Second text, longer", lang: "de"));
        await AppFixture.ScanAsync(app.Admin, lib);
        await AssertEditedAsync(id);
        form = await FormAsync(app.Admin, id);
        Assert.Equal("Other Title", form.GetProperty("original").GetProperty("title").GetString());
        Assert.Equal("Second text, longer", form.GetProperty("original").GetProperty("annotation").GetString());
        Assert.Equal("de", form.GetProperty("values").GetProperty("lang").GetString());

        // Removed from the catalog altogether, then back as a new book.
        File.WriteAllText(Path.Combine(folder, "notes.md"), "A folder without any file counts as a drive that is away.");
        var bytes = File.ReadAllBytes(path);
        File.Delete(path);
        Assert.Equal(1, (await AppFixture.ScanAsync(app.Admin, lib)).GetProperty("booksDeleted").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await app.Admin.GetAsync($"/api/v1/books/{id}/edit")).StatusCode);
        File.WriteAllBytes(path, bytes);
        await AppFixture.ScanAsync(app.Admin, lib);
        var again = await OnlyBookAsync(lib);
        Assert.NotEqual(id, again);
        await AssertEditedAsync(again);

        // One field back, then all.
        form = await FormAsync(app.Admin, again);
        form = await SaveAsync(app.Admin, again, Version(form), ["title", "authors"], new { title = "Right Title", authors = new[] { "Writer Real" } });
        Assert.Equal(["title", "authors"], Strings(form.GetProperty("edited")));
        Assert.Equal("Second text, longer", form.GetProperty("values").GetProperty("annotation").GetString());
        var reset = await app.Admin.DeleteAsync($"/api/v1/books/{again}/edit?version={Version(form)}");
        reset.EnsureSuccessStatusCode();
        form = await reset.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json);
        Assert.Empty(form.GetProperty("edited").EnumerateArray());
        Assert.Equal("Other Title", (await BookAsync(app.Admin, again)).GetProperty("title").GetString());
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        Assert.False(await db.BookEdits.AnyAsync(e => e.LibraryId == lib));

        // Names nobody uses any more are gone.
        Assert.False(await db.Authors.AnyAsync(a => a.FullName == "Writer Real" || a.FullName == "Helper Second"));
        Assert.False(await db.Series.AnyAsync(s => s.Name == "Good Series"));

        async Task AssertEditedAsync(long bookId)
        {
            var book = await BookAsync(app.Admin, bookId);
            Assert.Equal("Right Title", book.GetProperty("title").GetString());
            Assert.Equal(["Writer Real", "Helper Second"], book.GetProperty("authors").EnumerateArray().Select(a => a.GetProperty("name").GetString()!));
            Assert.Equal("Good Series", book.GetProperty("series")[0].GetProperty("name").GetString());
            Assert.Equal(3, book.GetProperty("series")[0].GetProperty("number").GetInt32());
            Assert.Equal("sf_fantasy", book.GetProperty("genres")[0].GetProperty("code").GetString());
            Assert.False(book.TryGetProperty("annotation", out _));

            // Search, letter groups and the author's page follow.
            Assert.Equal([bookId], await SearchAsync(app.Admin, lib, "right helper good"));
            Assert.Empty(await SearchAsync(app.Admin, lib, "nobody"));
            var author = book.GetProperty("authors")[0].GetProperty("id").GetInt64();
            Assert.Equal([bookId], Ids(await app.Admin.GetFromJsonAsync<JsonElement>($"/api/v1/books?library={lib}&author={author}", AppFixture.Json)));
            var letters = await app.Admin.GetFromJsonAsync<JsonElement>($"/api/v1/alphabet/books?library={lib}", AppFixture.Json);
            Assert.Equal("R", Assert.Single(letters.EnumerateArray()).GetProperty("prefix").GetString());
            var opds = await Opds("admin", AppFixture.AdminPassword).GetStringAsync($"/opds/l/{lib}/search/books/m/right/");
            Assert.Contains("Right Title", opds);
            Assert.Contains("Writer Real", opds);
        }
    }

    [Fact]
    public async Task Hidden_books_come_back_with_their_edit()
    {
        var (lib, folder) = await app.LibraryAsync("restore", softDelete: true, ("b.fb2", Fb2("Before", "Some One", "x")));
        var id = await OnlyBookAsync(lib);
        await SaveAsync(app.Admin, id, null, ["title"], new { title = "After" });
        var path = Path.Combine(folder, "b.fb2");
        var time = File.GetLastWriteTimeUtc(path);
        var bytes = File.ReadAllBytes(path);
        File.Delete(path);
        await AppFixture.ScanAsync(app.Admin, lib);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Admin.GetAsync($"/api/v1/books/{id}")).StatusCode);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, time);
        Assert.Equal(1, (await AppFixture.ScanAsync(app.Admin, lib)).GetProperty("booksRestored").GetInt32());
        Assert.Equal("After", (await BookAsync(app.Admin, id)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Books_in_archives_and_inpx_indexes_can_be_edited()
    {
        await app.ReadyAsync();
        foreach (var folder in new[] { "zips", "inpx" })
        {
            var root = Path.Combine(app.Root, "books", folder);
            var created = await app.Admin.PostAsJsonAsync("/api/v1/admin/libraries", new { name = "edit-" + folder, rootPath = root, scanCron = "", inpxSkipUnchanged = false });
            var lib = (await created.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("id").GetInt32();
            await AppFixture.ScanAsync(app.Admin, lib);
            var books = Ids(await app.Admin.GetFromJsonAsync<JsonElement>($"/api/v1/books?library={lib}&dupes=true", AppFixture.Json));
            Assert.True(books.Length > 1);
            await SaveAsync(app.Admin, books[0], null, ["title"], new { title = "Edited in " + folder });

            // Removing the books and scanning again reads everything anew.
            await using (var scope = app.Factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
                await db.Books.Where(b => b.LibraryId == lib).ExecuteDeleteAsync();
                await db.Catalogs.Where(c => c.LibraryId == lib).ExecuteDeleteAsync();
            }

            await AppFixture.ScanAsync(app.Admin, lib);
            var titles = (await app.Admin.GetFromJsonAsync<JsonElement>($"/api/v1/books?library={lib}&dupes=true", AppFixture.Json))
                .GetProperty("items").EnumerateArray().Select(b => b.GetProperty("title").GetString()).ToList();
            Assert.Equal(books.Length, titles.Count);
            Assert.Single(titles, "Edited in " + folder);
        }
    }

    [Fact]
    public async Task Only_admins_and_the_uploader_may_edit()
    {
        var (lib, _) = await app.LibraryAsync("rights", softDelete: false, ("c.fb2", Fb2("Library Book", "Ann Shared", "x")));
        var shared = await OnlyBookAsync(lib);
        var upload = await UploadAsync(app.Alice, "alices.fb2", Fb2("Alices Book", "Secret Person", "x"), isPrivate: false);
        var anonymous = app.Factory.CreateClient();

        Assert.True((await DetailsAsync(app.Alice, upload)).GetProperty("canEdit").GetBoolean());
        Assert.True((await DetailsAsync(app.Admin, upload)).GetProperty("canEdit").GetBoolean());
        Assert.False((await DetailsAsync(app.Bob, upload)).GetProperty("canEdit").GetBoolean());
        Assert.False((await DetailsAsync(app.Alice, shared)).GetProperty("canEdit").GetBoolean());

        foreach (var (client, book, status) in new[]
                 {
                     (app.Bob, upload, HttpStatusCode.Forbidden), (app.Alice, shared, HttpStatusCode.Forbidden), (anonymous, upload, HttpStatusCode.Unauthorized),
                 })
        {
            Assert.Equal(status, (await client.GetAsync($"/api/v1/books/{book}/edit")).StatusCode);
            Assert.Equal(status, (await PutAsync(client, book, null, ["title"], new { title = "Hacked" })).StatusCode);
            Assert.Equal(status, (await client.DeleteAsync($"/api/v1/books/{book}/edit")).StatusCode);
        }

        await SaveAsync(app.Alice, upload, null, ["title", "authors"], new { title = "Alices Better Book", authors = new[] { "Secret Pseudonym" } });
        Assert.Equal("Alices Better Book", (await BookAsync(app.Bob, upload)).GetProperty("title").GetString());

        // Once private, others neither see the book nor learn its names from suggestions.
        var id = (await BookAsync(app.Alice, upload)).GetProperty("upload").GetProperty("id").GetInt64();
        (await app.Alice.PutAsJsonAsync($"/api/v1/uploads/{id}", new { isPrivate = true })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await app.Bob.GetAsync($"/api/v1/books/{upload}/edit")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(app.Bob, upload, null, ["title"], new { title = "Hacked" })).StatusCode);
        const string suggest = "/api/v1/authors?match=contains&q=pseudonym";
        Assert.Empty((await app.Bob.GetFromJsonAsync<JsonElement>(suggest, AppFixture.Json)).GetProperty("items").EnumerateArray());
        Assert.Single((await app.Alice.GetFromJsonAsync<JsonElement>(suggest, AppFixture.Json)).GetProperty("items").EnumerateArray());

        // An uploader can't respell an author other people's books use; an admin can.
        var form = await SaveAsync(app.Alice, upload, Version(await FormAsync(app.Alice, upload)), ["authors"], new { authors = new[] { "SHARED ANN" } });
        Assert.Equal(["Shared Ann"], Strings(form.GetProperty("values").GetProperty("authors")));
        await SaveAsync(app.Admin, shared, null, ["authors"], new { authors = new[] { "Shared ANN" } });
        Assert.Equal("Shared ANN", (await BookAsync(app.Alice, upload)).GetProperty("authors")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Bad_values_and_stale_saves_are_refused()
    {
        var (lib, _) = await app.LibraryAsync("refuse", softDelete: false, ("d.fb2", Fb2("Plain", "Joe Doe", "x")));
        var id = await OnlyBookAsync(lib);
        foreach (var (field, values, code) in new (string, object, string)[]
                 {
                     ("title", new { title = " \u0000 " }, "title.empty"),
                     ("title", new { title = new string('x', 513) }, "title.tooLong"),
                     ("authors", new { authors = Enumerable.Range(0, 51).Select(i => "Author " + i) }, "authors.tooLong"),
                     ("series", new { series = new[] { new { name = "S", number = -1 } } }, "series.number"),
                     ("genres", new { genres = new[] { "no_such_genre" } }, "genres.unknown"),
                     ("lang", new { lang = "english!" }, "lang.invalid"),
                     ("annotation", new { annotation = new string('x', 10001) }, "annotation.tooLong"),
                     ("nonsense", new { title = "x" }, "malformed"),
                 })
        {
            var res = await PutAsync(app.Admin, id, null, [field], values);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal(code, (await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("code").GetString());
        }

        Assert.Equal("Plain", (await BookAsync(app.Admin, id)).GetProperty("title").GetString());

        // Of saves based on the same state one wins, whether at the same moment or later.
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => PutAsync(app.Admin, id, null, ["title"], new { title = "Try " + i })));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(5, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(HttpStatusCode.Conflict, (await app.Admin.DeleteAsync($"/api/v1/books/{id}/edit")).StatusCode);

        // The file's own value typed in is no edit.
        var form = await SaveAsync(app.Admin, id, Version(await FormAsync(app.Admin, id)), ["title", "lang"], new { title = "Plain", lang = "EN" });
        Assert.Empty(form.GetProperty("edited").EnumerateArray());
    }

    [Fact]
    public async Task Edits_and_a_running_scan_keep_each_others_work()
    {
        const int count = 60;
        var (lib, folder) = await app.LibraryAsync("race", softDelete: false,
            Enumerable.Range(0, count).Select(i => ($"r{i}.fb2", Fb2($"Raw {i}", $"First{i} Last{i}", "old"))).ToArray());
        var books = (await app.Admin.GetFromJsonAsync<JsonElement>($"/api/v1/books?library={lib}&pageSize=100", AppFixture.Json)).GetProperty("items").EnumerateArray()
            .ToDictionary(b => b.GetProperty("id").GetInt64(), b => b.GetProperty("title").GetString()!["Raw ".Length..]);
        Assert.Equal(count, books.Count);
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < count; i++)
            {
                File.WriteAllText(Path.Combine(folder, $"r{i}.fb2"), Fb2($"Raw {i}", $"First{i} Last{i}", $"new {round}" + new string('.', round)));
            }

            var scan = AppFixture.ScanAsync(app.Admin, lib);
            var edits = Parallel.ForEachAsync(books, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (b, _) =>
            {
                var form = await FormAsync(app.Admin, b.Key);
                await SaveAsync(app.Admin, b.Key, Version(form), ["title", "authors"], new { title = $"Edited {b.Value} {round}", authors = new[] { $"Common Name{round}" } });
            });
            await edits;
            var status = await scan;
            Assert.Equal("completed", status.GetProperty("state").GetString());
            Assert.Equal(0, status.GetProperty("errors").GetInt32());

            foreach (var (id, number) in books)
            {
                var book = await BookAsync(app.Admin, id);
                Assert.Equal($"Edited {number} {round}", book.GetProperty("title").GetString());
                Assert.Equal($"Common Name{round}", Assert.Single(book.GetProperty("authors").EnumerateArray()).GetProperty("name").GetString());
                Assert.StartsWith($"new {round}", book.GetProperty("annotation").GetString());
            }
        }
    }

    [Fact]
    public async Task Duplicates_follow_the_edit()
    {
        var (lib, _) = await app.LibraryAsync("dupes", softDelete: false, ("e1.fb2", Fb2("Twin", "Joe Doe", "x")), ("e2.fb2", Fb2("Tvin", "Joe Doe", "x")));
        var typo = Assert.Single(await SearchAsync(app.Admin, lib, "tvin"));
        Assert.Equal(1, (await BookAsync(app.Admin, typo)).GetProperty("editions").GetInt32());
        await SaveAsync(app.Admin, typo, null, ["title"], new { title = "Twin" });
        Assert.Equal(2, (await BookAsync(app.Admin, typo)).GetProperty("editions").GetInt32());
    }

    [Fact]
    public async Task Covers_are_replaced_removed_and_restored()
    {
        var own = Image(SKColors.Blue, 60, 90, SKEncodedImageFormat.Png);
        var (lib, _) = await app.LibraryAsync("covers", softDelete: false, ("f.fb2", Fb2("Covered", "Joe Doe", "x", cover: own)));
        var id = await OnlyBookAsync(lib);
        Assert.Equal(SKColors.Blue, await ColorAsync($"/api/v1/books/{id}/cover"));
        var opds = Opds("admin", AppFixture.AdminPassword);
        Assert.Contains($"/opds/thumb/{id}\"", await opds.GetStringAsync($"/opds/l/{lib}/search/books/m/covered/"));

        var form = await SaveAsync(app.Admin, id, null, [], new { }, "upload", Image(SKColors.Red, 3000, 4500, SKEncodedImageFormat.Webp));
        Assert.Equal("custom", form.GetProperty("cover").GetString());
        Assert.Equal(["cover"], Strings(form.GetProperty("edited")));
        var version = (await BookAsync(app.Admin, id)).GetProperty("coverVersion").GetInt32();
        Assert.True(version > 0);
        Assert.Contains($"/opds/thumb/{id}?v={version}\"", await opds.GetStringAsync($"/opds/l/{lib}/search/books/m/covered/"));
        foreach (var size in new[] { "cover", "thumb" })
        {
            Assert.Equal(SKColors.Red, await ColorAsync($"/api/v1/books/{id}/{size}"));
        }

        Assert.Equal(SKColors.Blue, await ColorAsync($"/api/v1/books/{id}/cover?own=1"));
        using (var stored = SKBitmap.Decode(await app.Admin.GetByteArrayAsync($"/api/v1/books/{id}/cover")))
        {
            Assert.Equal((1600, 2400), (stored.Width, stored.Height));
        }

        // Converted downloads get the new cover and the edited title, also when they were made before the edit.
        Assert.Equal("Covered", await ConvertedTitleAsync());
        var original = await app.Admin.GetByteArrayAsync($"/api/v1/books/{id}/download");
        form = await SaveAsync(app.Admin, id, Version(form), ["title", "lang"], new { title = "Uncovered", lang = "" });
        Assert.Equal("custom", form.GetProperty("cover").GetString());
        Assert.Equal("Uncovered", await ConvertedTitleAsync());
        Assert.Equal(original, await app.Admin.GetByteArrayAsync($"/api/v1/books/{id}/download"));
        var epub = new EpubParser().Parse(new MemoryStream(await app.Admin.GetByteArrayAsync($"/api/v1/books/{id}/download?format=epub")), "x.epub", includeCover: true);
        Assert.Equal(SKColors.Red, ColorOf(epub.Cover!.Data));

        // A rejected image changes nothing.
        foreach (var (bytes, code) in new[] { ("not an image"u8.ToArray(), "cover.type"), (Image(SKColors.Red, 20, 20, SKEncodedImageFormat.Png)[..60], "cover.type"),
                     (Image(SKColors.Red, 9000, 5000, SKEncodedImageFormat.Png), "cover.tooLarge") })
        {
            var res = await PutAsync(app.Admin, id, Version(form), [], new { }, "upload", bytes);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal(code, (await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("code").GetString());
        }

        Assert.Single(Directory.GetFiles(Path.Combine(app.Root, "data", "custom-covers")));

        form = await SaveAsync(app.Admin, id, Version(form), [], new { }, "none");
        var book = await BookAsync(app.Admin, id);
        Assert.Equal("none", book.GetProperty("cover").GetString());
        Assert.Equal(version + 1, book.GetProperty("coverVersion").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await app.Admin.GetAsync($"/api/v1/books/{id}/thumb")).StatusCode);
        Assert.DoesNotContain($"/opds/thumb/{id}", await opds.GetStringAsync($"/opds/l/{lib}/search/books/m/covered/"));
        Assert.Empty(Directory.GetFiles(Path.Combine(app.Root, "data", "custom-covers")));

        await SaveAsync(app.Admin, id, Version(form), [], new { }, "own");
        Assert.Equal(SKColors.Blue, await ColorAsync($"/api/v1/books/{id}/cover"));
        Assert.Equal(version + 2, (await BookAsync(app.Admin, id)).GetProperty("coverVersion").GetInt32());

        async Task<string?> ConvertedTitleAsync() =>
            new EpubParser().Parse(new MemoryStream(await app.Admin.GetByteArrayAsync($"/api/v1/books/{id}/download?format=epub")), "x.epub", includeCover: false).Title;

        async Task<SKColor> ColorAsync(string url) => ColorOf(await app.Admin.GetByteArrayAsync(url));
    }

    [Fact]
    public async Task The_form_gets_the_genre_list_in_the_users_language()
    {
        await app.ReadyAsync();
        var sections = await app.Alice.GetFromJsonAsync<JsonElement>("/api/v1/genre-list?lang=uk", AppFixture.Json);
        var names = sections.EnumerateArray().SelectMany(s => s.GetProperty("genres").EnumerateArray()).ToDictionary(g => g.GetProperty("code").GetString()!, g => g.GetProperty("name").GetString());
        Assert.True(names.Count > 100);
        Assert.Contains(names["sf_fantasy"]!, c => c is >= 'а' and <= 'я' or 'і');
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Factory.CreateClient().GetAsync("/api/v1/genre-list")).StatusCode);
    }

    // ------------------------------------------------------------------ helpers

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, long id, string? version, string[] edited, object values, string cover = "keep", byte[]? image = null)
    {
        var form = new MultipartFormDataContent { { new StringContent(JsonSerializer.Serialize(new { version, edited, values, cover }, AppFixture.Json)), "edit" } };
        if (image is not null)
        {
            form.Add(new ByteArrayContent(image), "cover", "cover.png");
        }

        return client.PutAsync($"/api/v1/books/{id}/edit", form);
    }

    private static async Task<JsonElement> SaveAsync(HttpClient client, long id, string? version, string[] edited, object values, string cover = "keep", byte[]? image = null)
    {
        var res = await PutAsync(client, id, version, edited, values, cover, image);
        Assert.True(res.IsSuccessStatusCode, $"{res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json);
    }

    private static Task<JsonElement> FormAsync(HttpClient client, long id) => client.GetFromJsonAsync<JsonElement>($"/api/v1/books/{id}/edit", AppFixture.Json);

    private static string? Version(JsonElement form) => form.TryGetProperty("version", out var v) ? v.GetString() : null;

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    private static long[] Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetInt64()).ToArray();

    private static Task<JsonElement> DetailsAsync(HttpClient client, long id) => client.GetFromJsonAsync<JsonElement>($"/api/v1/books/{id}", AppFixture.Json);

    private static async Task<JsonElement> BookAsync(HttpClient client, long id) => (await DetailsAsync(client, id)).GetProperty("book");

    private async Task<long> OnlyBookAsync(int lib) =>
        Assert.Single(Ids(await app.Admin.GetFromJsonAsync<JsonElement>($"/api/v1/books?library={lib}", AppFixture.Json)));

    private static async Task<long[]> SearchAsync(HttpClient client, int lib, string q)
    {
        var page = await client.GetFromJsonAsync<JsonElement>($"/api/v1/books?library={lib}&q={Uri.EscapeDataString(q)}", AppFixture.Json);
        return page.GetProperty("similar").GetBoolean() ? [] : Ids(page);
    }

    private HttpClient Opds(string user, string password)
    {
        var client = app.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
        return client;
    }

    private static async Task<long> UploadAsync(HttpClient client, string file, string content, bool isPrivate)
    {
        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "files", file }, { new StringContent(isPrivate ? "true" : "false"), "isPrivate" },
        };
        (await client.PostAsync("/api/v1/uploads", form)).EnsureSuccessStatusCode();
        for (var i = 0; i < 300; i++)
        {
            var list = await client.GetFromJsonAsync<JsonElement>("/api/v1/uploads", AppFixture.Json);
            if (list[0].TryGetProperty("bookId", out var id) && id.ValueKind == JsonValueKind.Number)
            {
                return id.GetInt64();
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Upload was not scanned");
    }

    private static byte[] Image(SKColor color, int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = bitmap.Encode(format, 100);
        return data.ToArray();
    }

    /// <summary>The pure color nearest to the middle pixel; compression shifts it a little.</summary>
    private static SKColor ColorOf(byte[] image)
    {
        using var bitmap = SKBitmap.Decode(image);
        var c = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
        return new SKColor(Pure(c.Red), Pure(c.Green), Pure(c.Blue));

        static byte Pure(byte v) => v > 127 ? (byte)255 : (byte)0;
    }

    private static string Fb2(string title, string author, string annotation, string lang = "en", byte[]? cover = null)
    {
        XNamespace fb = "http://www.gribuser.ru/xml/fictionbook/2.0";
        XNamespace xlink = "http://www.w3.org/1999/xlink";
        var name = author.Split(' ');
        return new XDocument(new XElement(fb + "FictionBook",
            new XElement(fb + "description", new XElement(fb + "title-info",
                new XElement(fb + "genre", "sf"),
                new XElement(fb + "author", new XElement(fb + "first-name", name[0]), new XElement(fb + "last-name", name[1])),
                new XElement(fb + "book-title", title),
                new XElement(fb + "annotation", new XElement(fb + "p", annotation)),
                cover is null ? null : new XElement(fb + "coverpage", new XElement(fb + "image", new XAttribute(xlink + "href", "#own.png"))),
                new XElement(fb + "lang", lang))),
            new XElement(fb + "body", new XElement(fb + "section", new XElement(fb + "p", "Text"))),
            cover is null ? null : new XElement(fb + "binary", new XAttribute("id", "own.png"), new XAttribute("content-type", "image/png"), Convert.ToBase64String(cover)))).ToString();
    }
}
