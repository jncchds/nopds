using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Data;

namespace Nopds.Tests.Integration;

/// <summary>Bookmarks and highlights of the web reader.</summary>
public class MarksTests(ReadingFixture app) : IClassFixture<ReadingFixture>
{
    [Fact]
    public async Task Marks_are_created_edited_and_deleted()
    {
        var (web, _) = await app.UserAsync("mk-crud");
        var highlight = await AddAsync(web, app.Epub, Highlight(0.5, "A quote", color: "green", note: " First\r\nline "));
        var bookmark = await AddAsync(web, app.Epub, Bookmark(0.2));
        // The same bookmark again is the same bookmark; two highlights may share a place.
        Assert.Equal(bookmark, await AddAsync(web, app.Epub, Bookmark(0.2)));
        var second = await AddAsync(web, app.Epub, Highlight(0.5, "A quote"));

        var marks = await ListAsync(web, app.Epub);
        Assert.Equal([bookmark, highlight, second], marks.Select(Id));
        var got = marks[1];
        Assert.Equal(("highlight", "A quote", "before ", " after", "green", "First\nline", "Chapter", 0.5),
            (Text(got, "kind"), Text(got, "quote"), Text(got, "before"), Text(got, "after"), Text(got, "color"), Text(got, "note"), Text(got, "chapter"), got.GetProperty("progress").GetDouble()));
        Assert.Empty(await ListAsync(web, app.Fb2));

        var url = $"/api/v1/books/{app.Epub}/marks/{highlight}";
        (await web.PutAsJsonAsync(url, new { color = "pink" })).EnsureSuccessStatusCode();
        got = (await ListAsync(web, app.Epub))[1];
        Assert.Equal(("pink", "First\nline"), (Text(got, "color"), Text(got, "note")));
        (await web.PutAsJsonAsync(url, new { note = "" })).EnsureSuccessStatusCode();
        got = (await ListAsync(web, app.Epub))[1];
        Assert.Equal(("pink", null), (Text(got, "color"), Text(got, "note")));

        // The mark belongs to one book.
        Assert.Equal(HttpStatusCode.NotFound, (await web.DeleteAsync($"/api/v1/books/{app.Fb2}/marks/{highlight}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await web.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.PutAsJsonAsync(url, new { color = "blue" })).StatusCode);
        Assert.Equal([bookmark, second], (await ListAsync(web, app.Epub)).Select(Id));
    }

    [Fact]
    public async Task Wrong_and_long_input_is_refused()
    {
        var (web, _) = await app.UserAsync("mk-limits");
        await RefusedAsync(web, new { kind = "scribble", location = "x" }, "invalid");
        await RefusedAsync(web, new { kind = "bookmark", location = " " }, "invalid");
        await RefusedAsync(web, new { kind = "highlight", location = "x", quote = " " }, "invalid");
        await RefusedAsync(web, Highlight(0.1, "x", color: "7"), "invalid");
        await RefusedAsync(web, new { kind = "bookmark", location = new string('x', BookMark.MaxLocation + 1) }, "tooLong");
        await RefusedAsync(web, Highlight(0.1, new string('x', BookMark.MaxQuote + 1)), "tooLong");
        await RefusedAsync(web, Highlight(0.1, "x", note: new string('x', BookMark.MaxNote + 1)), "tooLong");
        await RefusedAsync(web, new { kind = "bookmark", location = "x", before = new string('x', BookMark.MaxContext + 1) }, "tooLong");

        var id = await AddAsync(web, app.Epub, Highlight(7, "nul\0 and <script>", note: "a\0b"));
        var got = Assert.Single(await ListAsync(web, app.Epub));
        Assert.Equal(("nul and <script>", "ab", 1.0), (Text(got, "quote"), Text(got, "note"), got.GetProperty("progress").GetDouble()));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await web.PutAsJsonAsync($"/api/v1/books/{app.Epub}/marks/{id}", new { note = new string('x', BookMark.MaxNote + 1) })).StatusCode);

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO book_marks (user_id, book_id, kind, location, progress, color, created_at, updated_at)
            SELECT user_id, book_id, 0, 'fill' || i, 0, 0, now(), now() FROM book_marks CROSS JOIN generate_series(1, {BookMark.MaxPerBook - 1}) i WHERE id = {id}
            """);
        await RefusedAsync(web, Bookmark(0.3), "tooManyMarks");
        // Another book has its own limit.
        await AddAsync(web, app.Fb2, Bookmark(0.3));
    }

    [Fact]
    public async Task Other_peoples_marks_do_not_exist()
    {
        var (web, _) = await app.UserAsync("mk-owner");
        var (other, _) = await app.UserAsync("mk-other");
        var id = await AddAsync(web, app.Epub, Highlight(0.5, "Mine", note: "Private"));
        var url = $"/api/v1/books/{app.Epub}/marks";
        Assert.Empty(await ListAsync(other, app.Epub));
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"{url}/{id}", new { note = "Theirs" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"{url}/{id}")).StatusCode);
        Assert.Equal("Private", Text(Assert.Single(await ListAsync(web, app.Epub)), "note"));

        var anonymous = app.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(url, Bookmark(0.1))).StatusCode);
    }

    [Fact]
    public async Task Marks_leave_and_return_with_access()
    {
        var (web, _) = await app.UserAsync("mk-access");
        var id = await AddAsync(web, app.Epub, Bookmark(0.5));
        var url = $"/api/v1/books/{app.Epub}/marks";

        var admin = app.Admin!;
        var users = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/users", AppFixture.Json);
        var user = users.EnumerateArray().Single(u => u.GetProperty("userName").GetString() == "mk-access").GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/v1/admin/users/{user}", new { allLibraries = false, allowedLibraryIds = new[] { app.SecondLibrary } })).EnsureSuccessStatusCode();
        web = await app.ClientAsync("mk-access", "secret-1");
        foreach (var refused in new[]
                 {
                     web.GetAsync(url), web.PostAsJsonAsync(url, Bookmark(0.6)), web.PutAsJsonAsync($"{url}/{id}", new { note = "x" }), web.DeleteAsync($"{url}/{id}"),
                 })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await refused).StatusCode);
        }

        (await admin.PutAsJsonAsync($"/api/v1/admin/users/{user}", new { allLibraries = true })).EnsureSuccessStatusCode();
        web = await app.ClientAsync("mk-access", "secret-1");
        Assert.Equal([id], (await ListAsync(web, app.Epub)).Select(Id));
    }

    [Fact]
    public async Task Rescans_and_a_cleared_history_keep_marks()
    {
        var (web, _) = await app.UserAsync("mk-rescan");
        var admin = app.Admin!;
        var dir = Path.Combine(app.Root, "reading", "marked");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "book.fb2");
        File.Copy(TestFiles.PathOf("262001.fb2"), file);
        var res = await admin.PostAsJsonAsync("/api/v1/admin/libraries", new { name = "marked", rootPath = dir, deleteLogical = true });
        var library = (await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("id").GetInt32();
        await AppFixture.ScanAsync(admin, library);
        var books = await web.GetFromJsonAsync<JsonElement>($"/api/v1/books?library={library}", AppFixture.Json);
        var book = Id(Assert.Single(books.GetProperty("items").EnumerateArray()));
        var id = await AddAsync(web, book, Highlight(0.4, "Kept"));
        (await web.PutAsJsonAsync($"/api/v1/progress/{book}", new { location = "cfi", progress = 0.4 })).EnsureSuccessStatusCode();

        (await web.DeleteAsync($"/api/v1/shelf/{book}")).EnsureSuccessStatusCode();
        (await web.DeleteAsync("/api/v1/shelf")).EnsureSuccessStatusCode();
        Assert.Equal([id], (await ListAsync(web, book)).Select(Id));

        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-3));
        await AppFixture.ScanAsync(admin, library);
        Assert.Equal([id], (await ListAsync(web, book)).Select(Id));

        File.Move(file, file + ".away");
        await AppFixture.ScanAsync(admin, library);
        Assert.Equal(HttpStatusCode.NotFound, (await web.GetAsync($"/api/v1/books/{book}/marks")).StatusCode);
        File.Move(file + ".away", file);
        await AppFixture.ScanAsync(admin, library);
        Assert.Equal([id], (await ListAsync(web, book)).Select(Id));
        (await admin.DeleteAsync($"/api/v1/admin/libraries/{library}")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Files_never_pass_for_scripts()
    {
        var (web, _) = await app.UserAsync("mk-headers");
        var file = await web.GetAsync($"/api/v1/books/{app.Fb2}/download");
        Assert.Equal("nosniff", Assert.Single(file.Headers.GetValues("X-Content-Type-Options")));
        Assert.False(file.Headers.Contains("Content-Security-Policy"));
    }

    // ------------------------------------------------------------------ helpers

    private static object Bookmark(double progress) => new { kind = "bookmark", location = $"epubcfi(/6/{progress})", progress, chapter = "Chapter" };

    private static object Highlight(double progress, string quote, string? color = null, string? note = null) =>
        new { kind = "highlight", location = $"epubcfi(/6/{progress})", progress, chapter = "Chapter", quote, before = "before ", after = " after", color, note };

    private static async Task<long> AddAsync(HttpClient web, long book, object mark)
    {
        var res = await web.PostAsJsonAsync($"/api/v1/books/{book}/marks", mark);
        res.EnsureSuccessStatusCode();
        return Id(await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json));
    }

    private async Task RefusedAsync(HttpClient web, object mark, string code)
    {
        var res = await web.PostAsJsonAsync($"/api/v1/books/{app.Epub}/marks", mark);
        Assert.False(res.IsSuccessStatusCode);
        Assert.Equal(code, Text(await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json), "code"));
    }

    private static async Task<JsonElement[]> ListAsync(HttpClient web, long book) =>
        [.. (await web.GetFromJsonAsync<JsonElement>($"/api/v1/books/{book}/marks", AppFixture.Json)).EnumerateArray()];

    private static long Id(JsonElement e) => e.GetProperty("id").GetInt64();

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetString() : null;
}
