using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Data;

namespace Nopds.Tests.Integration;

/// <summary>PDFs through the whole app, in an instance of their own.</summary>
public class PdfTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task Pdfs_from_before_the_upgrade_are_read_once_and_keep_their_rows()
    {
        var admin = await app.AdminClientAsync();
        var dir = Path.Combine(app.Root, "old-pdfs");
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, "plain.pdf"), new PdfFile { Info = { ["Title"] = "Real Title", ["Author"] = "Jane Doe" } }.Build());
        await File.WriteAllBytesAsync(Path.Combine(dir, "broken.pdf"), Encoding.ASCII.GetBytes("%PDF-1.4 cut off"));
        File.Copy(TestFiles.PathOf("mirer.epub"), Path.Combine(dir, "other.epub"));
        using (var zip = ZipFile.Open(Path.Combine(dir, "books.zip"), ZipArchiveMode.Create))
        {
            await using (var s = zip.CreateEntry("zipped.pdf").Open())
            {
                await s.WriteAsync(new PdfFile { Info = { ["Title"] = "Zipped Title" } }.Build());
            }

            zip.CreateEntryFromFile(TestFiles.PathOf("262001.fb2"), "262001.fb2");
        }

        var library = await CreateLibraryAsync(admin, "old", dir);
        Assert.Equal(5, (await AppFixture.ScanAsync(admin, library)).GetProperty("booksAdded").GetInt32());
        var before = await BooksAsync(library);
        var plain = before.Single(b => b.FileName == "plain.pdf");
        (await admin.PutAsJsonAsync($"/api/v1/progress/{plain.Id}", new { location = "3", progress = 0.5, finished = false })).EnsureSuccessStatusCode();

        // As the previous version left them: titled by file name, "no cover" remembered.
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
            await db.Books.Where(b => b.LibraryId == library && b.Format == "pdf").ExecuteUpdateAsync(s => s
                .SetProperty(b => b.ParserVersion, (short)0).SetProperty(b => b.Title, b => b.FileName).SetProperty(b => b.Cover, CoverState.None));
            await db.BookAuthors.Where(a => a.BookId == plain.Id).ExecuteDeleteAsync();
        }

        var upgrade = await AppFixture.ScanAsync(admin, library);
        Assert.Equal(3, upgrade.GetProperty("booksUpdated").GetInt32());
        Assert.Equal(2, upgrade.GetProperty("booksSkipped").GetInt32());
        Assert.Equal(0, upgrade.GetProperty("booksAdded").GetInt32() + upgrade.GetProperty("booksDeleted").GetInt32() + upgrade.GetProperty("errors").GetInt32());

        var after = await BooksAsync(library);
        Assert.Equal(before.Select(b => (b.Id, b.Title, b.RegisteredAt)), after.Select(b => (b.Id, b.Title, b.RegisteredAt)));
        Assert.Equal(["262001", "Real Title", "Zipped Title", "broken"], after.Where(b => b.Format != "epub").Select(b => b.Format == "fb2" ? "262001" : b.Title).Order(StringComparer.Ordinal));
        Assert.All(after.Where(b => b.Format == "pdf"), b => Assert.Equal(CoverState.Unknown, b.Cover));
        var details = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/books/{plain.Id}", AppFixture.Json);
        Assert.Equal("Doe Jane", details.GetProperty("book").GetProperty("authors")[0].GetProperty("name").GetString());
        Assert.Equal(0.5, (await admin.GetFromJsonAsync<JsonElement>($"/api/v1/progress/{plain.Id}", AppFixture.Json)).GetProperty("progress").GetDouble());

        var next = await AppFixture.ScanAsync(admin, library);
        Assert.Equal(0, next.GetProperty("booksUpdated").GetInt32());
        Assert.Equal(5, next.GetProperty("booksSkipped").GetInt32());
        Assert.Equal(1, next.GetProperty("archivesSkipped").GetInt32());
    }

    [Fact]
    public async Task Pdfs_have_covers_ranges_and_feeds()
    {
        var admin = await app.AdminClientAsync();
        var dir = Path.Combine(app.Root, "new-pdfs");
        Directory.CreateDirectory(dir);
        var pdf = new PdfFile { Info = { ["Title"] = "Feed Title", ["Author"] = "Ada Writer" }, Pages = 4, Padding = 300_000 }.Build();
        await File.WriteAllBytesAsync(Path.Combine(dir, "feed.pdf"), pdf);
        using (var zip = ZipFile.Open(Path.Combine(dir, "books.zip"), ZipArchiveMode.Create))
        {
            await using var s = zip.CreateEntry("zipped.pdf").Open();
            await s.WriteAsync(pdf);
        }

        var library = await CreateLibraryAsync(admin, "new", dir);
        await AppFixture.ScanAsync(admin, library);
        var books = await BooksAsync(library);
        var plain = books.Single(b => b.Container == BookContainer.File);
        var zipped = books.Single(b => b.Container == BookContainer.Zip);

        foreach (var id in new[] { plain.Id, zipped.Id })
        {
            var cover = await admin.GetAsync($"/api/v1/books/{id}/cover");
            Assert.Equal("image/jpeg", cover.Content.Headers.ContentType?.MediaType);
            Assert.Equal("image/webp", (await admin.GetAsync($"/api/v1/books/{id}/thumb")).Content.Headers.ContentType?.MediaType);
        }

        var part = await RangeAsync(admin, plain.Id, 1000, 1999);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal("application/pdf", part.Content.Headers.ContentType?.MediaType);
        Assert.Equal(pdf.Length, part.Content.Headers.ContentRange?.Length);
        Assert.Equal(pdf[1000..2000], await part.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.GetAsync($"/api/v1/progress/{plain.Id}")).StatusCode);

        // Only the first part puts the book on the shelf; a book in an archive comes whole.
        await RangeAsync(admin, plain.Id, 0, 99);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/progress/{plain.Id}")).StatusCode);
        var whole = await RangeAsync(admin, zipped.Id, 0, 99);
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(pdf, await whole.Content.ReadAsByteArrayAsync());
        using var anonymous = app.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await RangeAsync(anonymous, plain.Id, 0, 99)).StatusCode);

        var opds = app.Factory.CreateClient();
        opds.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{AppFixture.AdminUser}:{AppFixture.AdminPassword}")));
        var feed = await opds.GetStringAsync($"/opds/search/books/m/{Uri.EscapeDataString("Feed Title")}/");
        Assert.Contains("Writer Ada", feed);
        Assert.Contains("application/pdf", feed);
        // The two are copies of one book, so the feed has one of them: whichever the scan added first.
        Assert.Single(books, b => feed.Contains($"/cover/{b.Id}"));
    }

    [Fact]
    public async Task Pages_move_between_the_web_and_koreader()
    {
        var admin = await app.AdminClientAsync();
        var dir = Path.Combine(app.Root, "sync-pdfs");
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, "sync.pdf"), new PdfFile { Info = { ["Title"] = "Sync" }, Pages = 20 }.Build());
        var library = await CreateLibraryAsync(admin, "sync", dir);
        await AppFixture.ScanAsync(admin, library);
        var book = Assert.Single(await BooksAsync(library));

        (await admin.PutAsJsonAsync("/api/v1/me/kosync", new { password = "sync-1" })).EnsureSuccessStatusCode();
        var koreader = app.Factory.CreateClient();
        koreader.DefaultRequestHeaders.Add("x-auth-user", AppFixture.AdminUser);
        koreader.DefaultRequestHeaders.Add("x-auth-key", Convert.ToHexStringLower(MD5.HashData("sync-1"u8.ToArray())));

        (await admin.PutAsJsonAsync($"/api/v1/progress/{book.Id}", new { location = "5", progress = 0.25, finished = false, koreaderPosition = "5" })).EnsureSuccessStatusCode();
        var pulled = await koreader.GetFromJsonAsync<JsonElement>($"/kosync/syncs/progress/{book.KoreaderHash}", AppFixture.Json);
        Assert.Equal("5", pulled.GetProperty("progress").GetString());
        Assert.Equal(0.25, pulled.GetProperty("percentage").GetDouble());

        // Not a page: the web keeps it, KOReader keeps what it had.
        (await admin.PutAsJsonAsync($"/api/v1/progress/{book.Id}", new { location = "6", progress = 0.3, finished = false, koreaderPosition = "page six" })).EnsureSuccessStatusCode();
        pulled = await koreader.GetFromJsonAsync<JsonElement>($"/kosync/syncs/progress/{book.KoreaderHash}", AppFixture.Json);
        Assert.Equal("5", pulled.GetProperty("progress").GetString());

        (await koreader.PutAsJsonAsync("/kosync/syncs/progress", new { document = book.KoreaderHash, progress = "12", percentage = 0.6, device = "reader", device_id = "r" }))
            .EnsureSuccessStatusCode();
        var got = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/progress/{book.Id}", AppFixture.Json);
        Assert.Equal("12", got.GetProperty("koreaderPosition").GetString());
        Assert.Equal(0.6, got.GetProperty("progress").GetDouble());
    }

    private static Task<HttpResponseMessage> RangeAsync(HttpClient client, long book, long from, long to) =>
        client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/v1/books/{book}/content") { Headers = { Range = new RangeHeaderValue(from, to) } });

    private static async Task<int> CreateLibraryAsync(HttpClient admin, string name, string dir)
    {
        var res = await admin.PostAsJsonAsync("/api/v1/admin/libraries", new { name, rootPath = dir, scanCron = "" });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("id").GetInt32();
    }

    private async Task<List<Book>> BooksAsync(int library)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NopdsDbContext>().Books.AsNoTracking().Where(b => b.LibraryId == library).OrderBy(b => b.Id).ToListAsync();
    }
}
