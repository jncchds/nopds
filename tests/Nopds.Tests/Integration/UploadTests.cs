using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nopds.Infrastructure.Data;
using Nopds.Scanner;

namespace Nopds.Tests.Integration;

/// <summary>Own app instance with an upload library, so uploaded books do not change the counts other tests expect.</summary>
public sealed class UploadFixture : AppFixture
{
    public string Uploads => Path.Combine(Root, "uploads");

    protected override void Configure(IWebHostBuilder builder) =>
        builder.UseSetting("Nopds:UploadPath", Uploads).UseSetting("Nopds:UploadMaxMegabytes", "1");
}

public class UploadTests(UploadFixture app) : IClassFixture<UploadFixture>
{
    [Fact]
    public async Task Users_upload_books_and_private_ones_stay_with_their_owner()
    {
        var admin = await app.AdminClientAsync();
        var config = await admin.GetFromJsonAsync<JsonElement>("/api/v1/config", AppFixture.Json);
        var libraryId = config.GetProperty("uploads").GetProperty("libraryId").GetInt32();
        Assert.True(Directory.Exists(app.Uploads));

        // Bob has no library access at all, yet may use the upload library.
        (await admin.PostAsJsonAsync("/api/v1/admin/users", new { userName = "alice", password = "alice-pass" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/v1/admin/users", new { userName = "bob", password = "bob-pass-1", allLibraries = false, allowedLibraryIds = Array.Empty<int>() }))
            .EnsureSuccessStatusCode();
        var alice = await app.ClientAsync("alice", "alice-pass");
        var bob = await app.ClientAsync("bob", "bob-pass-1");

        var bad = await UploadAsync(alice, "notes.exe", isPrivate: false);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var alicesUpload = await ReadUploadAsync(await UploadAsync(alice, "262001.fb2", isPrivate: true));
        var bobsUpload = await ReadUploadAsync(await UploadAsync(bob, "mirer.epub", isPrivate: null));
        Assert.True(alicesUpload.GetProperty("isPrivate").GetBoolean());
        Assert.False(bobsUpload.GetProperty("isPrivate").GetBoolean());

        var aliceBook = await WaitForBookAsync(alice, alicesUpload.GetProperty("id").GetInt64());
        var bobBook = await WaitForBookAsync(bob, bobsUpload.GetProperty("id").GetInt64());

        // The private book is invisible to Bob everywhere; Alice and admins see both.
        Assert.Equal([bobBook], await BookIdsAsync(bob, libraryId));
        Assert.Equal([aliceBook, bobBook], (await BookIdsAsync(alice, libraryId)).Order());
        Assert.Equal([aliceBook, bobBook], (await BookIdsAsync(admin, libraryId)).Order());
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/v1/books/{aliceBook}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/v1/books/{aliceBook}/download")).StatusCode);
        var libs = await bob.GetFromJsonAsync<JsonElement>("/api/v1/libraries", AppFixture.Json);
        var uploadsLib = Assert.Single(libs.EnumerateArray());
        Assert.Equal(1, uploadsLib.GetProperty("books").GetInt32());

        var details = await alice.GetFromJsonAsync<JsonElement>($"/api/v1/books/{aliceBook}", AppFixture.Json);
        var info = details.GetProperty("book").GetProperty("upload");
        Assert.True(info.GetProperty("mine").GetBoolean());
        Assert.Equal("alice", info.GetProperty("uploadedBy").GetString());

        // Only the owner (or an admin) changes privacy; making it public shows it to Bob.
        var id = alicesUpload.GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.NotFound, (await bob.PutAsJsonAsync($"/api/v1/uploads/{id}", new { isPrivate = false })).StatusCode);
        (await alice.PutAsJsonAsync($"/api/v1/uploads/{id}", new { isPrivate = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await bob.GetAsync($"/api/v1/books/{aliceBook}")).StatusCode);

        // A file copied into the folder by hand becomes a public upload of the first user (the admin).
        File.Copy(TestFiles.PathOf("robin_cook.mobi"), Path.Combine(app.Uploads, "manual.mobi"));
        await AppFixture.ScanAsync(admin, libraryId);
        var adminUploads = await admin.GetFromJsonAsync<JsonElement>("/api/v1/uploads", AppFixture.Json);
        var manual = Assert.Single(adminUploads.EnumerateArray());
        Assert.Equal("manual.mobi", manual.GetProperty("relPath").GetString());
        Assert.Equal(AppFixture.AdminUser, manual.GetProperty("uploadedBy").GetString());
        Assert.False(manual.GetProperty("isPrivate").GetBoolean());
        Assert.Contains(manual.GetProperty("bookId").GetInt64(), await BookIdsAsync(bob, libraryId));

        // A file that disappears is hidden, and its upload record remembers it as missing.
        File.Delete(Path.Combine(app.Uploads, alicesUpload.GetProperty("relPath").GetString()!));
        var scan = await AppFixture.ScanAsync(admin, libraryId);
        Assert.Equal(1, scan.GetProperty("booksDeleted").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync($"/api/v1/books/{aliceBook}")).StatusCode);
        var mine = await alice.GetFromJsonAsync<JsonElement>("/api/v1/uploads", AppFixture.Json);
        Assert.True(Assert.Single(mine.EnumerateArray()).GetProperty("missing").GetBoolean());

        await AssertNamesArePrivateAsync(alice, bob);

        // The upload library cannot be deleted while it is configured.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/v1/admin/libraries/{libraryId}")).StatusCode);
    }

    [Fact]
    public async Task Uploader_rejects_bad_files_and_leaves_nothing_behind()
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var uploader = scope.ServiceProvider.GetRequiredService<BookUploader>();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        var userId = (await db.Users.FirstAsync()).Id;
        var before = await db.Uploads.CountAsync();

        // Streams are cut off at the size limit (1 MB here), whatever size the sender announced.
        var chunk = new byte[64 * 1024];
        var big = await Assert.ThrowsAsync<UploadRejectedException>(() => uploader.SaveAsync("big.fb2", async (s, c) =>
        {
            for (var i = 0; i < 32; i++)
            {
                await s.WriteAsync(chunk, c);
            }
        }, userId, "admin", false, "test", CancellationToken.None));
        Assert.Equal(UploadRejection.TooLarge, big.Code);
        Assert.Equal(UploadRejection.TooLarge, (await Assert.ThrowsAsync<UploadRejectedException>(() => uploader.CheckAsync("big.fb2", 2L << 20, CancellationToken.None))).Code);
        Assert.Equal(UploadRejection.Unsupported, (await Assert.ThrowsAsync<UploadRejectedException>(() =>
            uploader.SaveAsync("notes.exe", (s, c) => s.WriteAsync(chunk, c).AsTask(), userId, "admin", false, "test", CancellationToken.None))).Code);
        Assert.Equal(UploadRejection.Empty, (await Assert.ThrowsAsync<UploadRejectedException>(() =>
            uploader.SaveAsync("empty.fb2", (_, _) => Task.CompletedTask, userId, "admin", false, "test", CancellationToken.None))).Code);

        Assert.Equal(before, await db.Uploads.CountAsync());
        Assert.Empty(Directory.GetFiles(app.Uploads, "*.part"));
        Assert.Equal("evil.fb2", BookUploader.SafeFileName("../../.evil.FB2"));
    }

    /// <summary>The name of an author, series or genre known only from a private book is private too.</summary>
    private async Task AssertNamesArePrivateAsync(HttpClient alice, HttpClient bob)
    {
        const string fb2 = """
            <?xml version="1.0" encoding="UTF-8"?><FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0"><description><title-info>
            <genre>secret_genre</genre><author><first-name>Hidden</first-name><last-name>Author</last-name></author><book-title>Diary</book-title>
            <sequence name="Hidden Series" number="1"/><lang>en</lang></title-info></description><body><section><p>Text</p></section></body></FictionBook>
            """;
        var upload = await ReadUploadAsync(await UploadAsync(alice, "diary.fb2", isPrivate: true, Encoding.UTF8.GetBytes(fb2)));
        var bookId = await WaitForBookAsync(alice, upload.GetProperty("id").GetInt64());
        var book = (await alice.GetFromJsonAsync<JsonElement>($"/api/v1/books/{bookId}", AppFixture.Json)).GetProperty("book");
        var author = book.GetProperty("authors")[0].GetProperty("id").GetInt64();
        var series = book.GetProperty("series")[0].GetProperty("id").GetInt64();
        var genre = book.GetProperty("genres")[0];

        foreach (var (url, name) in new[] { ($"/api/v1/authors/{author}", "Author Hidden"), ($"/api/v1/series/{series}", "Hidden Series") })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync(url)).StatusCode);
            Assert.Equal(name, (await alice.GetFromJsonAsync<JsonElement>(url, AppFixture.Json)).GetProperty("name").GetString());
        }

        var aliceOpds = Opds("alice", "alice-pass");
        var bobOpds = Opds("bob", "bob-pass-1");
        Assert.Equal(HttpStatusCode.NotFound, (await bobOpds.GetAsync($"/opds/author/{author}/")).StatusCode);
        foreach (var (url, name) in new[]
                 {
                     ($"/opds/search/books/a/{author}/", "Author Hidden"), ($"/opds/search/books/as/{author}/", "Author Hidden"),
                     ($"/opds/search/books/as/{author}/{series}/", "Author Hidden: Hidden Series"), ($"/opds/search/books/s/{series}/", "Hidden Series"),
                     ($"/opds/search/books/g/{genre.GetProperty("id")}/", genre.GetProperty("name").GetString()!),
                 })
        {
            Assert.Contains(name, await aliceOpds.GetStringAsync(url));
            Assert.DoesNotContain(name, await bobOpds.GetStringAsync(url));
        }

        (await alice.PutAsJsonAsync($"/api/v1/uploads/{upload.GetProperty("id").GetInt64()}", new { isPrivate = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await bob.GetAsync($"/api/v1/authors/{author}")).StatusCode);
    }

    private HttpClient Opds(string user, string password)
    {
        var client = app.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
        return client;
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string file, bool? isPrivate, byte[]? content = null)
    {
        var form = new MultipartFormDataContent();
        var path = TestFiles.PathOf(file) is var p && File.Exists(p) ? p : null;
        form.Add(new ByteArrayContent(content ?? (path is null ? [1, 2, 3] : File.ReadAllBytes(path))), "files", file);
        if (isPrivate is { } v)
        {
            form.Add(new StringContent(v ? "true" : "false"), "isPrivate");
        }

        return client.PostAsync("/api/v1/uploads", form);
    }

    private static async Task<JsonElement> ReadUploadAsync(HttpResponseMessage res)
    {
        res.EnsureSuccessStatusCode();
        return Assert.Single((await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).EnumerateArray());
    }

    private static async Task<long> WaitForBookAsync(HttpClient client, long uploadId)
    {
        for (var i = 0; i < 300; i++)
        {
            var list = await client.GetFromJsonAsync<JsonElement>("/api/v1/uploads", AppFixture.Json);
            var u = list.EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == uploadId);
            if (u.TryGetProperty("bookId", out var b) && b.ValueKind == JsonValueKind.Number)
            {
                return b.GetInt64();
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Upload was not scanned");
    }

    private static async Task<long[]> BookIdsAsync(HttpClient client, int libraryId)
    {
        var page = await client.GetFromJsonAsync<JsonElement>($"/api/v1/books?library={libraryId}&pageSize=100", AppFixture.Json);
        return page.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetInt64()).ToArray();
    }
}
