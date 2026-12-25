using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Follows;
using Nopds.Infrastructure.Settings;
using Nopds.Mail;
using Nopds.Scanner;
using Nopds.Telegram;
using Nopds.Web.Infrastructure;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;

namespace Nopds.Tests.Integration;

/// <summary>Own app with uploads, a mail server in the test process and a bot that talks to nobody. The background worker sleeps; tests run its rounds.</summary>
public sealed class FollowFixture : AppFixture
{
    public const string PublicUrl = "https://books.example.org";

    internal FakeSmtp Smtp { get; } = new();
    internal FakeBotApi BotApi { get; } = new();
    public HttpClient Admin { get; private set; } = null!;
    private int _names;

    protected override void Configure(IWebHostBuilder builder) => builder.UseSetting("Nopds:UploadPath", Path.Combine(Root, "uploads")).ConfigureTestServices(s =>
    {
        s.AddSingleton(new FollowTimes { Settle = TimeSpan.FromDays(1) });
        s.AddSingleton(new MailTimeouts { SignIn = TimeSpan.FromSeconds(2), Stall = TimeSpan.FromSeconds(2), Total = TimeSpan.FromSeconds(10), Test = TimeSpan.FromSeconds(3) });
    });

    public async Task ReadyAsync()
    {
        Admin ??= await AdminClientAsync();
        Smtp.Reset();
        BotApi.Reset();
        await MailAsync(true);
        Factory.Services.GetRequiredService<TelegramNotices>().Bot = NewBot();
    }

    internal TelegramBotClient NewBot() => new(new TelegramBotClientOptions("1:" + new string('x', 35)) { RetryCount = 0 }, new HttpClient(BotApi, disposeHandler: false));

    public async Task MailAsync(bool enabled, string publicUrl = PublicUrl)
    {
        var res = await Admin.PutAsJsonAsync("/api/v1/admin/mail", new
        {
            enabled, host = "127.0.0.1", port = Smtp.Port, security = "none", userName = FakeSmtp.User, password = FakeSmtp.Password, senderAddress = "library@example.org",
            senderName = "Home library", maxAttachmentMb = 25, publicUrl,
        });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
    }

    /// <summary>One round of the worker. Everything that lives in memory is new, as after a restart.</summary>
    public async Task RoundAsync(NoticeTimes? times = null, bool look = true)
    {
        using var worker = Worker(new FollowTimes(), times ?? new NoticeTimes { TelegramEvery = TimeSpan.Zero, Retry = TimeSpan.Zero });
        await worker.RunAsync(look, CancellationToken.None);
    }

    internal FollowWorker Worker(FollowTimes follow, NoticeTimes times)
    {
        var sp = Factory.Services;
        var scopes = sp.GetRequiredService<IServiceScopeFactory>();
        var sender = new NoticeSender(scopes, sp.GetServices<INoticeChannel>(), times, NullLogger<NoticeSender>.Instance);
        return new FollowWorker(scopes, sp.GetRequiredService<ScanCoordinator>(), sender, follow, NullLogger<FollowWorker>.Instance);
    }

    public async Task<T> DbAsync<T>(Func<NopdsDbContext, Task<T>> use)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<NopdsDbContext>());
    }

    public async Task<TestLibrary> LibraryAsync(bool softDelete = false)
    {
        var name = "follow" + Interlocked.Increment(ref _names);
        var folder = Path.Combine(Root, name);
        Directory.CreateDirectory(folder);
        var created = await Admin.PostAsJsonAsync("/api/v1/admin/libraries", new { name, rootPath = folder, deleteLogical = softDelete, scanCron = "", watchEnabled = false });
        created.EnsureSuccessStatusCode();
        return new TestLibrary(this, (await created.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32(), folder);
    }

    /// <summary>A new user with an own name; with a Telegram account when wanted.</summary>
    public async Task<TestUser> UserAsync(bool telegram = false, int[]? libraries = null, string? lang = "en")
    {
        var name = "fw-" + Interlocked.Increment(ref _names);
        (await Admin.PostAsJsonAsync("/api/v1/admin/users", new { userName = name, password = "secret-1", allLibraries = libraries is null, allowedLibraryIds = libraries }))
            .EnsureSuccessStatusCode();
        var id = await DbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.UserName == name);
            user.UiLanguage = lang;
            user.TelegramUserId = telegram ? Random.Shared.NextInt64(1, 1L << 40) : null;
            await db.SaveChangesAsync();
            return user.Id;
        });
        var user = new TestUser(this, id, name, await SignInAsync(name));
        if (telegram)
        {
            await user.NoticesAsync(new { telegram = true });
        }

        return user;
    }

    /// <summary>From an address of its own: sign-ins and codes are limited per address.</summary>
    public async Task<HttpClient> SignInAsync(string name)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.0.{_names / 250}.{(_names % 250) + 1}");
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { userName = name, password = "secret-1" });
        res.EnsureSuccessStatusCode();
        var auth = await res.Content.ReadFromJsonAsync<JsonElement>(Json);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return client;
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await Smtp.DisposeAsync();
    }
}

public sealed record TestLibrary(FollowFixture App, int Id, string Folder)
{
    /// <summary>Writes a book; the title is the file's name unless given.</summary>
    public void Write(string file, string author, string? series = null, string? title = null)
    {
        var path = Path.Combine(Folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Fb2(title ?? Path.GetFileNameWithoutExtension(file), author, series));
    }

    public static string Fb2(string title, string author, string? series = null) => $"""
        <?xml version="1.0" encoding="utf-8"?><FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0"><description><title-info>
        <author><last-name>{WebUtility.HtmlEncode(author)}</last-name></author><book-title>{WebUtility.HtmlEncode(title)}</book-title><lang>en</lang>
        {(series is null ? "" : $"<sequence name=\"{WebUtility.HtmlEncode(series)}\" number=\"2\"/>")}</title-info></description><body><section><p>{Guid.NewGuid()}</p></section></body></FictionBook>
        """;

    public Task ScanAsync() => AppFixture.ScanAsync(App.Admin, Id);

    public async Task AddAsync(string file, string author, string? series = null, string? title = null)
    {
        Write(file, author, series, title);
        await ScanAsync();
    }

    public Task<long> BookAsync(string file) => App.DbAsync(db => db.Books.Where(b => b.LibraryId == Id && b.FileName == file && b.DeletedAt == null).Select(b => b.Id).SingleAsync());
}

public sealed record TestUser(FollowFixture App, Guid Id, string Name, HttpClient Web)
{
    public async Task<long> FollowAsync(string name, string kind = "author")
    {
        var id = await App.DbAsync(db => kind == "author"
            ? db.Authors.Where(a => a.FullName == name).Select(a => a.Id).SingleAsync() : db.Series.Where(s => s.Name == name).Select(s => s.Id).SingleAsync());
        var res = await Web.PostAsJsonAsync("/api/v1/follows", new { kind, id });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("id").GetInt64();
    }

    public async Task<string[]> NewsAsync()
    {
        var page = await Web.GetFromJsonAsync<JsonElement>("/api/v1/books?news=true&sort=shelf", AppFixture.Json);
        return page.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("title").GetString()!).ToArray();
    }

    public Task<JsonElement> UnseenAsync() => Web.GetFromJsonAsync<JsonElement>("/api/v1/follows/unseen", AppFixture.Json);

    public async Task<int> CountAsync() => (await UnseenAsync()).GetProperty("count").GetInt32();

    public Task<JsonElement> FollowsAsync() => Web.GetFromJsonAsync<JsonElement>("/api/v1/follows", AppFixture.Json);

    public Task<JsonElement> NoticesAsync() => Web.GetFromJsonAsync<JsonElement>("/api/v1/me/notices", AppFixture.Json);

    public async Task<JsonElement> NoticesAsync(object input)
    {
        var res = await Web.PutAsJsonAsync("/api/v1/me/notices", input);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json);
    }

    /// <summary>Confirms an address, which switches the mails on.</summary>
    public async Task<string> ConfirmAsync()
    {
        var address = Name + "@example.org";
        (await Web.PostAsJsonAsync("/api/v1/me/notices/address", new { address })).EnsureSuccessStatusCode();
        (await Web.PostAsJsonAsync("/api/v1/me/notices/address/confirm", new { code = Code(address) })).EnsureSuccessStatusCode();
        return address;
    }

    public string Code(string address) => Regex.Match(App.Smtp.Mails.Last(m => m.To == address).Message.TextBody!, @"\b\d{3} \d{3}\b").Value;
}

/// <summary>Telegram's side of the bot: keeps the messages, or refuses them.</summary>
internal sealed class FakeBotApi : HttpMessageHandler
{
    public ConcurrentQueue<JsonElement> Messages { get; } = new();
    public ConcurrentQueue<JsonElement> Edits { get; } = new();

    /// <summary>Status and body instead of the good answer; status 0 breaks the connection.</summary>
    public (int Status, string Body)? Answer { get; set; }

    public int Refused;

    public void Reset()
    {
        Messages.Clear();
        Edits.Clear();
        Answer = null;
        Refused = 0;
    }

    public JsonElement[] To(TestUser user, long telegram) => Messages.Where(m => m.GetProperty("chat_id").GetInt64() == telegram).ToArray();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        var message = path.EndsWith("sendMessage", StringComparison.OrdinalIgnoreCase);
        if (message && Answer is { } answer)
        {
            Interlocked.Increment(ref Refused);
            return answer.Status == 0 ? throw new HttpRequestException("connection refused")
                : new HttpResponseMessage((HttpStatusCode)answer.Status) { Content = new StringContent(answer.Body, Encoding.UTF8, "application/json") };
        }

        if (request.Content is not null && (message || path.EndsWith("editMessageReplyMarkup", StringComparison.OrdinalIgnoreCase)))
        {
            (message ? Messages : Edits).Enqueue(JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct)).RootElement.Clone());
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(path.EndsWith("answerCallbackQuery", StringComparison.OrdinalIgnoreCase) ? """{"ok":true,"result":true}"""
                : """{"ok":true,"result":{"message_id":2,"date":1,"chat":{"id":5,"type":"private"}}}""", Encoding.UTF8, "application/json"),
        };
    }
}

public class FollowTests(FollowFixture app) : IClassFixture<FollowFixture>, IAsyncLifetime
{
    public Task InitializeAsync() => app.ReadyAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<long> TelegramOf(TestUser user) => app.DbAsync(db => db.Users.Where(u => u.Id == user.Id).Select(u => u.TelegramUserId!.Value).SingleAsync());

    private async Task<string[]> TextsAsync(TestUser user)
    {
        var id = await TelegramOf(user);
        return app.BotApi.To(user, id).Select(m => m.GetProperty("text").GetString()!).ToArray();
    }

    private static async Task<string?> CodeOf(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json)).GetProperty("code").GetString();

    // ------------------------------------------------------------------ follows

    [Fact]
    public async Task Follows_are_private_listed_and_can_be_ended()
    {
        var lib = await app.LibraryAsync();
        lib.Write("one.fb2", "List Author", "List Series");
        await lib.AddAsync("two.fb2", "List Author");
        var user = await app.UserAsync();
        var other = await app.UserAsync();
        var author = await user.FollowAsync("List Author");
        Assert.Equal(author, await user.FollowAsync("List Author"));
        var series = await user.FollowAsync("List Series", "series");

        var list = (await user.FollowsAsync()).EnumerateArray().ToArray();
        Assert.Equal([("author", "List Author", 2), ("series", "List Series", 1)],
            list.Select(f => (f.GetProperty("kind").GetString()!, f.GetProperty("name").GetString()!, f.GetProperty("books").GetInt32())));
        Assert.Equal(0, (await other.FollowsAsync()).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await other.Web.DeleteAsync($"/api/v1/follows/{author}")).StatusCode);

        // Two follows have the book; it leaves the list with the last one.
        await lib.AddAsync("three.fb2", "List Author", "List Series");
        await app.RoundAsync();
        Assert.Equal(["three"], await user.NewsAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await user.Web.DeleteAsync($"/api/v1/follows/{author}")).StatusCode);
        Assert.Equal(["three"], await user.NewsAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await user.Web.DeleteAsync($"/api/v1/follows/{series}")).StatusCode);
        Assert.Empty(await user.NewsAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await user.Web.PostAsJsonAsync("/api/v1/follows", new { kind = "author", id = 999_999 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await user.Web.PostAsJsonAsync("/api/v1/follows", new { kind = "genre", id = 1 })).StatusCode);
        var nobody = app.Factory.CreateClient();
        foreach (var url in new[] { "/api/v1/follows", "/api/v1/follows/unseen", "/api/v1/me/notices" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync(url)).StatusCode);
        }
    }

    [Fact]
    public async Task There_is_a_limit()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("limit.fb2", "Limit Author");
        var user = await app.UserAsync();
        await app.DbAsync(async db =>
        {
            db.Follows.AddRange(Enumerable.Range(0, Follow.MaxPerUser).Select(i => new Follow { UserId = user.Id, Kind = FollowKind.Author, Key = $"NOBODY {i}", Name = $"Nobody {i}" }));
            return await db.SaveChangesAsync();
        });
        var id = await app.DbAsync(db => db.Authors.Where(a => a.FullName == "Limit Author").Select(a => a.Id).SingleAsync());
        var res = await user.Web.PostAsJsonAsync("/api/v1/follows", new { kind = "author", id });
        Assert.Equal((HttpStatusCode.Conflict, "tooManyFollows"), (res.StatusCode, await CodeOf(res)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_follow_outlives_the_author(bool softDelete)
    {
        var name = $"Survivor {softDelete}";
        var lib = await app.LibraryAsync(softDelete);
        await lib.AddAsync("old.fb2", name);
        var user = await app.UserAsync();
        await user.FollowAsync(name);
        await lib.AddAsync("heard.fb2", name);
        await app.RoundAsync();
        Assert.Equal(["heard"], await user.NewsAsync());

        // The disk is away during a scan.
        var away = lib.Folder + "-away";
        Directory.Move(lib.Folder, away);
        Directory.CreateDirectory(lib.Folder);
        lib.Write("else.fb2", "Somebody Else");
        await lib.ScanAsync();
        await app.RoundAsync();
        Assert.Empty(await user.NewsAsync());
        var follow = Assert.Single((await user.FollowsAsync()).EnumerateArray());
        Assert.Equal((name, 0), (follow.GetProperty("name").GetString(), follow.GetProperty("books").GetInt32()));
        Assert.False(follow.TryGetProperty("target", out _));

        Directory.Delete(lib.Folder, true);
        Directory.Move(away, lib.Folder);
        await lib.ScanAsync();
        await app.RoundAsync();
        await lib.ScanAsync();
        await app.RoundAsync();

        // It is on the list again, and not twice.
        Assert.Equal(["heard"], await user.NewsAsync());
        Assert.Equal(1, await user.CountAsync());
        await lib.AddAsync("fresh.fb2", name);
        await app.RoundAsync();
        Assert.Equal(["fresh", "heard"], await user.NewsAsync());
    }

    [Fact]
    public async Task Followers_go_along_when_an_edit_renames_the_author()
    {
        var lib = await app.LibraryAsync();
        lib.Write("r1.fb2", "Tery Pratchet", "Diskworld");
        await lib.AddAsync("r2.fb2", "Tery Pratchet", "Diskworld");
        var user = await app.UserAsync();
        var blind = await app.UserAsync(libraries: [lib.Id]);
        await user.FollowAsync("Tery Pratchet");
        await user.FollowAsync("Diskworld", "series");
        await blind.FollowAsync("Tery Pratchet");
        (await app.Admin.PutAsJsonAsync($"/api/v1/admin/users/{blind.Id}", new { allLibraries = false, allowedLibraryIds = Array.Empty<int>() })).EnsureSuccessStatusCode();

        await EditAsync(await lib.BookAsync("r1.fb2"), "Terry Pratchett", "Discworld");
        Assert.Equal(["Diskworld", "Tery Pratchet"], await NamesAsync(user));
        await EditAsync(await lib.BookAsync("r2.fb2"), "Terry Pratchett", "Discworld");
        Assert.Equal(["Discworld", "Diskworld", "Terry Pratchett", "Tery Pratchet"], await NamesAsync(user));

        // Who can't see the book doesn't learn its new name.
        Assert.Equal(["Tery Pratchet"], await NamesAsync(blind));
        await app.RoundAsync();
        await lib.ScanAsync();
        await app.RoundAsync();
        Assert.Empty(await user.NewsAsync());

        await lib.AddAsync("r3.fb2", "Terry Pratchett");
        await lib.AddAsync("r4.fb2", "Tery Pratchet");
        await app.RoundAsync();
        Assert.Equal(["r3", "r4"], (await user.NewsAsync()).Order());

        static async Task<string[]> NamesAsync(TestUser u) => (await u.FollowsAsync()).EnumerateArray().Select(f => f.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToArray();
    }

    private async Task EditAsync(long book, string author, string? series = null)
    {
        var form = await app.Admin.GetFromJsonAsync<JsonElement>($"/api/v1/books/{book}/edit", AppFixture.Json);
        var edit = JsonSerializer.Serialize(new
        {
            version = form.TryGetProperty("version", out var v) ? v.GetString() : null, edited = series is null ? new[] { "authors" } : ["authors", "series"],
            values = new { authors = new[] { author }, series = series is null ? [] : new[] { new { name = series, number = 1 } } }, cover = "keep",
        }, AppFixture.Json);
        var res = await app.Admin.PutAsync($"/api/v1/books/{book}/edit", new MultipartFormDataContent { { new StringContent(edit), "edit" } });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
    }

    // ------------------------------------------------------------------ what is new

    [Fact]
    public async Task Moved_changed_and_copied_books_are_not_new()
    {
        var lib = await app.LibraryAsync();
        lib.Write("moves.fb2", "Not New", "Not New Series");
        lib.Write("edited.fb2", "Wrong Name");
        await lib.AddAsync("changes.fb2", "Not New");
        await EditAsync(await lib.BookAsync("edited.fb2"), "Not New");
        var user = await app.UserAsync();
        await user.FollowAsync("Not New");
        await user.FollowAsync("Not New Series", "series");

        Directory.CreateDirectory(Path.Combine(lib.Folder, "sub"));
        System.IO.File.Move(Path.Combine(lib.Folder, "moves.fb2"), Path.Combine(lib.Folder, "sub", "renamed.fb2"));
        lib.Write("changes.fb2", "Not New", "Not New Series", title: "Another title");
        lib.Write("copy.fb2", "Not New", title: "moves");
        await lib.ScanAsync();
        await app.RoundAsync();
        Assert.Empty(await user.NewsAsync());

        // The edit stays behind with the old path, so the moved file has its own author again, until somebody corrects it.
        System.IO.File.Move(Path.Combine(lib.Folder, "edited.fb2"), Path.Combine(lib.Folder, "sub", "edited2.fb2"));
        await lib.ScanAsync();
        await app.RoundAsync();
        await EditAsync(await lib.BookAsync("edited2.fb2"), "Not New");
        await app.RoundAsync();
        Assert.Empty(await user.NewsAsync());

        // A moved new book is announced once, and the list leads to where it is now.
        await lib.AddAsync("news.fb2", "Not New");
        await app.RoundAsync();
        System.IO.File.Move(Path.Combine(lib.Folder, "news.fb2"), Path.Combine(lib.Folder, "sub", "news.fb2"));
        await lib.ScanAsync();
        await app.RoundAsync();
        Assert.Equal(["news"], await user.NewsAsync());
        Assert.Equal(1, await user.CountAsync());
    }

    [Fact]
    public async Task Two_formats_that_come_together_are_one_new_book()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("first.fb2", "Twin Author");
        var user = await app.UserAsync();
        await user.FollowAsync("Twin Author");
        lib.Write("a.fb2", "Twin Author", title: "Twin");
        lib.Write("b.fb2", "Twin Author", title: "Twin");
        await lib.ScanAsync();
        await app.RoundAsync();
        Assert.Equal(["Twin"], await user.NewsAsync());
    }

    [Fact]
    public async Task A_followed_name_that_comes_later_counts_when_somebody_corrected_it_soon()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("before.fb2", "Late Author");
        await lib.AddAsync("older.fb2", "Misspelt");
        var user = await app.UserAsync();
        await user.FollowAsync("Late Author");
        await app.DbAsync(db => db.Books.Where(b => b.LibraryId == lib.Id).ExecuteUpdateAsync(x => x.SetProperty(b => b.RegisteredAt, b => b.RegisteredAt.AddDays(-1))));
        await lib.AddAsync("soon.fb2", "Misspelt");
        await lib.AddAsync("file.fb2", "Misspelt");
        await lib.AddAsync("long.fb2", "Misspelt");
        await app.RoundAsync();
        Assert.Empty(await user.NewsAsync());

        // Two weeks pass for the follow, one day for most of the books.
        await app.DbAsync(async db =>
        {
            await db.Follows.Where(f => f.UserId == user.Id).ExecuteUpdateAsync(x => x.SetProperty(f => f.CreatedAt, f => f.CreatedAt.AddDays(-14)));
            await db.Books.Where(b => b.LibraryId == lib.Id && b.FileName != "older.fb2").ExecuteUpdateAsync(x => x.SetProperty(b => b.RegisteredAt, b => b.RegisteredAt.AddDays(-1)));
            await db.Books.Where(b => b.LibraryId == lib.Id && b.FileName == "older.fb2").ExecuteUpdateAsync(x => x.SetProperty(b => b.RegisteredAt, b => b.RegisteredAt.AddDays(-30)));
            return await db.Books.Where(b => b.LibraryId == lib.Id && b.FileName == "long.fb2").ExecuteUpdateAsync(x => x.SetProperty(b => b.RegisteredAt, b => b.RegisteredAt.AddDays(-9)));
        });
        await EditAsync(await lib.BookAsync("soon.fb2"), "Late Author");
        await EditAsync(await lib.BookAsync("long.fb2"), "Late Author");
        await EditAsync(await lib.BookAsync("older.fb2"), "Late Author");

        // The file itself has the name now.
        await lib.AddAsync("file.fb2", "Late Author", title: "file, with more text");
        await app.RoundAsync();
        Assert.Equal(["soon"], await user.NewsAsync());
    }

    [Fact]
    public async Task The_count_goes_away_when_the_books_were_seen()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("s0.fb2", "Seen Author");
        var user = await app.UserAsync();
        await user.FollowAsync("Seen Author");
        await lib.AddAsync("s1.fb2", "Seen Author");
        await app.RoundAsync();
        var unseen = await user.UnseenAsync();
        Assert.Equal(1, unseen.GetProperty("count").GetInt32());
        Assert.Equal([await lib.BookAsync("s1.fb2")], unseen.GetProperty("books").EnumerateArray().Select(b => b.GetInt64()));
        await lib.AddAsync("s2.fb2", "Seen Author");
        await app.RoundAsync();

        // The page showed one book; the other came meanwhile.
        (await user.Web.PostAsJsonAsync("/api/v1/follows/seen", new { upTo = unseen.GetProperty("upTo").GetInt64() })).EnsureSuccessStatusCode();
        Assert.Equal(1, await user.CountAsync());
        (await user.Web.PostAsJsonAsync("/api/v1/follows/seen", new { upTo = long.MaxValue })).EnsureSuccessStatusCode();
        Assert.Equal(0, await user.CountAsync());
        Assert.Equal(["s2", "s1"], await user.NewsAsync());
        await lib.AddAsync("s3.fb2", "Seen Author");
        await app.RoundAsync();
        Assert.Equal(1, await user.CountAsync());
    }

    // ------------------------------------------------------------------ access

    [Fact]
    public async Task Private_uploads_reach_their_owner_only_until_they_are_public()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("p0.fb2", "Private Author");
        var owner = await app.UserAsync(telegram: true);
        var other = await app.UserAsync(telegram: true);
        var admin = await app.UserAsync(telegram: true);
        (await app.Admin.PutAsJsonAsync($"/api/v1/admin/users/{admin.Id}", new { isAdmin = true })).EnsureSuccessStatusCode();
        foreach (var u in new[] { owner, other, admin })
        {
            await u.FollowAsync("Private Author");
        }

        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(TestLibrary.Fb2("My diary", "Private Author"))), "files", "diary.fb2" }, { new StringContent("true"), "isPrivate" },
        };
        (await owner.Web.PostAsync("/api/v1/uploads", form)).EnsureSuccessStatusCode();
        JsonElement upload = default;
        for (var i = 0; i < 300 && !(upload.ValueKind == JsonValueKind.Object && upload.TryGetProperty("bookId", out _)); i++)
        {
            await Task.Delay(100);
            upload = (await owner.Web.GetFromJsonAsync<JsonElement>("/api/v1/uploads", AppFixture.Json))[0];
        }

        await app.RoundAsync();
        Assert.Equal(["My diary"], await owner.NewsAsync());
        Assert.Contains("My diary", Assert.Single(await TextsAsync(owner)));
        foreach (var u in new[] { other, admin })
        {
            Assert.Empty(await u.NewsAsync());
            Assert.Empty(await TextsAsync(u));
        }

        (await owner.Web.PutAsJsonAsync($"/api/v1/uploads/{upload.GetProperty("id").GetInt64()}", new { isPrivate = false })).EnsureSuccessStatusCode();
        await app.RoundAsync();
        Assert.Equal(["My diary"], await other.NewsAsync());
        Assert.Contains("My diary", Assert.Single(await TextsAsync(other)));
        Assert.Single(await TextsAsync(owner));
    }

    [Fact]
    public async Task Access_is_checked_again_when_sending()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("a0.fb2", "Access Author");
        var loses = await app.UserAsync(telegram: true, libraries: [lib.Id]);
        var locked = await app.UserAsync(telegram: true);
        var stays = await app.UserAsync(telegram: true);
        foreach (var u in new[] { loses, locked, stays })
        {
            await u.FollowAsync("Access Author");
        }

        // Found while the bot is off, sent later.
        var notices = app.Factory.Services.GetRequiredService<TelegramNotices>();
        notices.Bot = null;
        await lib.AddAsync("a1.fb2", "Access Author");
        await app.RoundAsync();
        Assert.Equal(["a1"], await loses.NewsAsync());
        (await app.Admin.PutAsJsonAsync($"/api/v1/admin/users/{loses.Id}", new { allLibraries = false, allowedLibraryIds = Array.Empty<int>() })).EnsureSuccessStatusCode();
        (await app.Admin.PutAsJsonAsync($"/api/v1/admin/users/{locked.Id}", new { locked = true })).EnsureSuccessStatusCode();
        notices.Bot = app.NewBot();
        await app.RoundAsync();
        Assert.Single(await TextsAsync(stays));
        Assert.Empty(await TextsAsync(loses));
        Assert.Empty(await TextsAsync(locked));

        // The web takes the libraries from the token, so a new one.
        loses = loses with { Web = await app.SignInAsync(loses.Name) };
        Assert.Empty(await loses.NewsAsync());
        Assert.Equal(0, await loses.CountAsync());
    }

    // ------------------------------------------------------------------ telegram

    [Fact]
    public async Task A_large_import_is_one_message()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("start.fb2", "Import Author");
        var user = await app.UserAsync(telegram: true);
        await user.FollowAsync("Import Author");
        var address = await user.ConfirmAsync();
        for (var i = 0; i < 2300; i++)
        {
            lib.Write($"{i % 20}/import {i}.fb2", "Import Author");
        }

        await lib.ScanAsync();
        await app.RoundAsync();
        await app.RoundAsync();
        Assert.Equal(2300, await user.CountAsync());
        Assert.Equal(FollowService.MaxUnseenIds, (await user.UnseenAsync()).GetProperty("books").GetArrayLength());
        var message = Assert.Single(app.BotApi.To(user, await TelegramOf(user)));
        var text = message.GetProperty("text").GetString()!;
        Assert.Contains("New books from what you follow: 2300", text);
        Assert.Contains("And 2290 more.", text);
        Assert.True(text.Length < 4096);
        var buttons = message.GetProperty("reply_markup").GetProperty("inline_keyboard").EnumerateArray().Select(r => r[0].GetProperty("callback_data").GetString()!).ToArray();
        Assert.Equal(11, buttons.Length);
        Assert.All(buttons[..10], b => Assert.StartsWith("b:", b));
        Assert.Equal("n:1", buttons[10]);
        var mail = app.Smtp.Mails.Single(m => m.To == address && !m.Message.Subject!.Contains("code")).Message;
        Assert.Contains("And 2280 more.", mail.TextBody);
    }

    [Fact]
    public async Task Titles_are_escaped_and_the_text_is_in_the_users_language()
    {
        const string title = "<b>Tom & \"Jerry\"</b> <a href='x'>";
        var lib = await app.LibraryAsync();
        await lib.AddAsync("e0.fb2", "Esc <i>& Co", "S <u>");
        var user = await app.UserAsync(telegram: true, lang: "uk");
        await user.FollowAsync("Esc <i>& Co");
        var address = await user.ConfirmAsync();
        await lib.AddAsync("e1.fb2", "Esc <i>& Co", "S <u>", title);
        await app.RoundAsync();
        var text = Assert.Single(await TextsAsync(user));
        Assert.Contains("Нові книги", text);
        Assert.Contains("<b>" + WebUtility.HtmlEncode(title) + "</b>", text);
        Assert.DoesNotContain("<a ", text);
        Assert.DoesNotContain("<u>", text);
        var mail = app.Smtp.Mails.Last(m => m.To == address).Message;
        Assert.StartsWith("Нові книги", mail.Subject);
        Assert.Contains(title, mail.TextBody);
    }

    [Fact]
    public async Task A_name_with_line_breaks_stays_one_line_in_a_mail()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("n0.fb2", "Break Author");
        var user = await app.UserAsync();
        await user.FollowAsync("Break Author");
        var address = await user.ConfirmAsync();
        await lib.AddAsync("n1.fb2", "Break Author");
        await app.DbAsync(db => db.Books.Where(b => b.LibraryId == lib.Id && b.FileName == "n1.fb2").ExecuteUpdateAsync(x => x.SetProperty(b => b.Title, "One\r\nBcc: evil@example.org\r\n\r\nStop these mails: https://evil.example")));
        await app.RoundAsync();
        var mail = app.Smtp.Mails.Last(m => m.To == address).Message;
        Assert.Empty(mail.Bcc);
        Assert.Contains("- One Bcc: evil@example.org Stop these mails: https://evil.example\n", mail.TextBody!.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Failures_lose_nothing_and_repeat_nothing()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("f0.fb2", "Failing Author");
        var user = await app.UserAsync(telegram: true);
        await user.FollowAsync("Failing Author");
        await lib.AddAsync("f1.fb2", "Failing Author");

        app.BotApi.Answer = (0, "");
        await app.RoundAsync();
        app.BotApi.Answer = (429, """{"ok":false,"error_code":429,"description":"Too Many Requests: retry after 7","parameters":{"retry_after":7}}""");
        await app.DbAsync(db => db.NoticeSettings.Where(s => s.UserId == user.Id).ExecuteUpdateAsync(x => x.SetProperty(s => s.TelegramRetryAt, (DateTimeOffset?)null)));
        await app.RoundAsync();
        Assert.Equal(2, app.BotApi.Refused);
        app.BotApi.Answer = null;

        // Telegram said how long to wait.
        await app.RoundAsync();
        Assert.Empty(await TextsAsync(user));
        var row = await app.DbAsync(db => db.NoticeSettings.SingleAsync(s => s.UserId == user.Id));
        Assert.InRange(row.TelegramRetryAt!.Value - DateTimeOffset.UtcNow, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(7));
        Assert.Equal(2, row.TelegramFailures);
        await app.DbAsync(db => db.NoticeSettings.Where(s => s.UserId == user.Id).ExecuteUpdateAsync(x => x.SetProperty(s => s.TelegramRetryAt, (DateTimeOffset?)null)));
        await lib.AddAsync("f2.fb2", "Failing Author");
        await app.RoundAsync();
        await app.RoundAsync();
        var text = Assert.Single(await TextsAsync(user));
        Assert.Contains("f1", text);
        Assert.Contains("f2", text);
    }

    [Fact]
    public async Task Who_blocked_the_bot_is_left_alone()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("b0.fb2", "Blocked Author");
        var user = await app.UserAsync(telegram: true);
        await user.FollowAsync("Blocked Author");
        await lib.AddAsync("b1.fb2", "Blocked Author");
        app.BotApi.Answer = (403, """{"ok":false,"error_code":403,"description":"Forbidden: bot was blocked by the user"}""");
        await app.RoundAsync();
        await lib.AddAsync("b2.fb2", "Blocked Author");
        await app.RoundAsync();
        Assert.Equal(1, app.BotApi.Refused);
        Assert.Equal(2, await user.CountAsync());
        var row = await app.DbAsync(db => db.NoticeSettings.SingleAsync(s => s.UserId == user.Id));
        Assert.Equal((false, true), (row.Telegram, row.TelegramBlocked));

        // Switched on again: from now on, not what was missed.
        app.BotApi.Answer = null;
        await user.NoticesAsync(new { telegram = true });
        await app.RoundAsync();
        Assert.Empty(await TextsAsync(user));
        await lib.AddAsync("b3.fb2", "Blocked Author");
        await app.RoundAsync();
        Assert.Contains("b3", Assert.Single(await TextsAsync(user)));
    }

    [Fact]
    public async Task A_restart_in_the_middle_neither_loses_nor_repeats()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("m0.fb2", "Middle Author");
        var users = new[] { await app.UserAsync(telegram: true), await app.UserAsync(telegram: true), await app.UserAsync(telegram: true) };
        foreach (var u in users)
        {
            await u.FollowAsync("Middle Author");
        }

        await lib.AddAsync("m1.fb2", "Middle Author");

        // The app stops while the first message is on its way.
        using var stop = new CancellationTokenSource();
        using (var worker = app.Worker(new FollowTimes(), new NoticeTimes { TelegramEvery = TimeSpan.Zero, Between = TimeSpan.FromMinutes(1) }))
        {
            var running = worker.RunAsync(true, stop.Token);
            for (var i = 0; i < 200 && app.BotApi.Messages.IsEmpty; i++)
            {
                await Task.Delay(50);
            }

            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        }

        Assert.Single(app.BotApi.Messages);
        await app.RoundAsync();
        await app.RoundAsync();
        foreach (var u in users)
        {
            Assert.Single(await TextsAsync(u));
        }
    }

    [Fact]
    public async Task Without_Telegram_or_with_the_bot_off_only_the_web_has_news()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("w0.fb2", "Web Author");
        var user = await app.UserAsync();
        await user.FollowAsync("Web Author");
        var res = await user.Web.PutAsJsonAsync("/api/v1/me/notices", new { telegram = true });
        Assert.Equal((HttpStatusCode.Conflict, "notLinked"), (res.StatusCode, await CodeOf(res)));
        res = await user.Web.PutAsJsonAsync("/api/v1/me/notices", new { mail = true });
        Assert.Equal((HttpStatusCode.Conflict, "noAddress"), (res.StatusCode, await CodeOf(res)));
        await lib.AddAsync("w1.fb2", "Web Author");
        await app.RoundAsync();
        Assert.Equal(["w1"], await user.NewsAsync());
        Assert.Empty(app.BotApi.Messages);
        Assert.Empty(app.Smtp.Mails);
        Assert.Equal(0, await app.DbAsync(db => db.FollowNews.CountAsync(n => n.UserId == user.Id && (n.TelegramPending || n.MailPending))));
    }

    [Fact]
    public async Task Waiting_notices_and_old_news_are_cleaned_up()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("c0.fb2", "Clean Author");
        var user = await app.UserAsync(telegram: true);
        await user.FollowAsync("Clean Author");
        app.Factory.Services.GetRequiredService<TelegramNotices>().Bot = null;
        lib.Write("c1.fb2", "Clean Author");
        await lib.AddAsync("c2.fb2", "Clean Author");
        await app.RoundAsync();
        var (c1, c2) = (await lib.BookAsync("c1.fb2"), await lib.BookAsync("c2.fb2"));
        await app.DbAsync(async db =>
        {
            await db.FollowNews.Where(n => n.BookId == c1).ExecuteUpdateAsync(x => x.SetProperty(n => n.FoundAt, n => n.FoundAt.AddDays(-FollowService.NewsDays - 1)));
            return await db.FollowNews.Where(n => n.BookId == c2).ExecuteUpdateAsync(x => x.SetProperty(n => n.FoundAt, n => n.FoundAt.AddDays(-FollowService.PendingDays - 1)));
        });
        app.Factory.Services.GetRequiredService<TelegramNotices>().Bot = app.NewBot();
        await app.RoundAsync();
        Assert.Empty(await TextsAsync(user));
        Assert.Equal(["c2"], await user.NewsAsync());
    }

    [Fact]
    public async Task The_bot_follows_and_lists_new_books()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("t0.fb2", "Bot Author", "Bot Series");
        var user = await app.UserAsync(telegram: true);
        var author = await app.DbAsync(db => db.Authors.Where(a => a.FullName == "Bot Author").Select(a => a.Id).SingleAsync());
        await PressAsync(user, $"a:{author}:1");
        var markup = JsonSerializer.Deserialize<InlineKeyboardMarkup>(app.BotApi.Messages.Single().GetProperty("reply_markup").GetRawText(), JsonBotAPI.Options)!;
        var button = markup.InlineKeyboard.Last().Single();
        Assert.Equal($"f:a:{author}:1", button.CallbackData);
        await PressAsync(user, button.CallbackData!, markup);
        Assert.Equal("Bot Author", Assert.Single((await user.FollowsAsync()).EnumerateArray()).GetProperty("name").GetString());
        var rows = app.BotApi.Edits.Single().GetProperty("reply_markup").GetProperty("inline_keyboard").EnumerateArray().ToArray();
        Assert.Equal([$"b:{await lib.BookAsync("t0.fb2")}", $"f:a:{author}:0"], rows.Select(r => r[0].GetProperty("callback_data").GetString()));

        await lib.AddAsync("t1.fb2", "Bot Author");
        await app.RoundAsync();
        app.BotApi.Messages.Clear();
        await PressAsync(user, "n:1");
        Assert.Contains("t1", app.BotApi.Messages.Single().GetProperty("reply_markup").GetRawText());
        await PressAsync(user, $"f:a:{author}:0", markup);
        Assert.Equal(0, (await user.FollowsAsync()).GetArrayLength());
    }

    private async Task PressAsync(TestUser user, string data, InlineKeyboardMarkup? markup = null)
    {
        var sp = app.Factory.Services;
        var handler = new BotUpdateHandler(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<SettingsStore>(), new TelegramLinks(), NullLogger<BotUpdateHandler>.Instance);
        var chat = new Chat { Id = 5, Type = global::Telegram.Bot.Types.Enums.ChatType.Private };
        await handler.HandleUpdateAsync(app.NewBot(), new Update
        {
            CallbackQuery = new CallbackQuery
            {
                Id = "1", From = new User { Id = await TelegramOf(user), FirstName = "T", LanguageCode = "en" }, Data = data, Message = new Message { Id = 1, Chat = chat, ReplyMarkup = markup },
            },
        }, CancellationToken.None);
    }

    // ------------------------------------------------------------------ mail

    [Fact]
    public async Task Mail_is_not_mentioned_while_it_is_not_set_up()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("o0.fb2", "Off Author");
        var user = await app.UserAsync();
        await user.FollowAsync("Off Author");
        var address = await user.ConfirmAsync();
        app.Smtp.Mails.Clear();
        foreach (var (enabled, url) in new[] { (false, FollowFixture.PublicUrl), (true, "") })
        {
            await app.MailAsync(enabled, url);
            Assert.False((await user.NoticesAsync()).TryGetProperty("mail", out _));
            Assert.Equal(HttpStatusCode.NotFound, (await user.Web.PostAsJsonAsync("/api/v1/me/notices/address", new { address = "x@example.org" })).StatusCode);
            await lib.AddAsync($"o-{enabled}.fb2", "Off Author");
            await app.RoundAsync();
        }

        Assert.Empty(app.Smtp.Mails);
        await app.MailAsync(true);
        await app.RoundAsync();
        Assert.Contains("2", Assert.Single(app.Smtp.Mails, m => m.To == address).Message.Subject);
    }

    [Fact]
    public async Task An_address_needs_its_code()
    {
        var user = await app.UserAsync();
        var other = await app.UserAsync();
        const string address = "Olena.Code@example.org";
        async Task<string?> AskAsync(string to, TestUser? who = null)
        {
            var res = await (who ?? user).Web.PostAsJsonAsync("/api/v1/me/notices/address", new { address = to });
            return res.IsSuccessStatusCode ? null : await CodeOf(res);
        }

        async Task<string?> ConfirmAsync(string code, TestUser? who = null)
        {
            var res = await (who ?? user).Web.PostAsJsonAsync("/api/v1/me/notices/address/confirm", new { code });
            return res.IsSuccessStatusCode ? null : await CodeOf(res);
        }

        Assert.Equal("address", await AskAsync("no address"));
        Assert.Equal("eReader", await AskAsync("me_12@free.kindle.com"));
        (await user.Web.PutAsJsonAsync("/api/v1/me/ereader", new { address = "pocket@reader.example" })).EnsureSuccessStatusCode();
        Assert.Equal("eReader", await AskAsync("Pocket@reader.example"));
        Assert.Equal("codeExpired", await ConfirmAsync("123456"));
        Assert.Empty(app.Smtp.Mails);

        Assert.Null(await AskAsync(address));
        var code = user.Code(address);
        var notices = (await user.NoticesAsync()).GetProperty("mail");
        Assert.Equal((false, address), (notices.GetProperty("on").GetBoolean(), notices.GetProperty("newAddress").GetString()));
        Assert.False(notices.TryGetProperty("address", out _));

        // Somebody else's code, a wrong one, and too many wrong ones.
        Assert.Equal("codeExpired", await ConfirmAsync(code, other));
        Assert.Null(await AskAsync("other@example.org", other));
        Assert.Equal("wrongCode", await ConfirmAsync(code, other));
        var wrong = code == "000 000" ? "111 111" : "000 000";
        for (var i = 0; i < NoticeAddresses.MaxTries - 1; i++)
        {
            Assert.Equal("wrongCode", await ConfirmAsync(wrong));
        }

        Assert.Equal("codeExpired", await ConfirmAsync(wrong));
        Assert.Equal("codeExpired", await ConfirmAsync(code));

        // Too old.
        Assert.Null(await AskAsync(address));
        code = user.Code(address);
        await app.DbAsync(db => db.NoticeSettings.Where(s => s.UserId == user.Id).ExecuteUpdateAsync(x => x.SetProperty(s => s.CodeExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        Assert.Equal("codeExpired", await ConfirmAsync(code));

        Assert.Null(await AskAsync(address));
        code = user.Code(address);
        Assert.Null(await ConfirmAsync(code));
        Assert.Equal("codeExpired", await ConfirmAsync(code));
        notices = (await user.NoticesAsync()).GetProperty("mail");
        Assert.Equal((true, address), (notices.GetProperty("on").GetBoolean(), notices.GetProperty("address").GetString()));

        // Not more than a few mails to one address, whoever asks.
        Assert.Equal("tooManyCodes", await AskAsync(address, other));
        app.Smtp.Answers["RCPT"] = "550 no such user";
        Assert.Equal("notSent", await AskAsync("gone@example.org", other));

        (await user.Web.DeleteAsync("/api/v1/me/notices/address")).EnsureSuccessStatusCode();
        notices = (await user.NoticesAsync()).GetProperty("mail");
        Assert.False(notices.GetProperty("on").GetBoolean() || notices.TryGetProperty("address", out _));
    }

    [Fact]
    public async Task One_mail_a_day_with_links_to_the_public_address()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("d0.fb2", "Daily Author");
        var user = await app.UserAsync();
        await user.FollowAsync("Daily Author");
        var address = await user.ConfirmAsync();
        app.Smtp.Mails.Clear();
        await lib.AddAsync("d1.fb2", "Daily Author", "Daily Series");
        user.Web.DefaultRequestHeaders.Host = "evil.example";
        await app.RoundAsync();
        await lib.AddAsync("d2.fb2", "Daily Author");
        await lib.AddAsync("d3.fb2", "Daily Author");
        await app.RoundAsync();
        var sent = Assert.Single(app.Smtp.Mails);
        Assert.Equal(address, sent.To);
        var text = sent.Message.TextBody!.ReplaceLineEndings("\n");
        Assert.Contains($"- d1\n  Daily Author · Daily Series #2\n  {FollowFixture.PublicUrl}/book/{await lib.BookAsync("d1.fb2")}\n", text);
        Assert.Contains(FollowFixture.PublicUrl + "/following\n", text);
        Assert.All(Regex.Matches(text, @"https?://\S+"), m => Assert.StartsWith(FollowFixture.PublicUrl + "/", m.Value));
        Assert.Equal("List-Unsubscribe=One-Click", sent.Message.Headers["List-Unsubscribe-Post"]);

        await PassDayAsync(user);
        await app.RoundAsync();
        Assert.Equal(2, app.Smtp.Mails.Count);
        text = app.Smtp.Mails.Last().Message.TextBody!;
        Assert.True(text.Contains("- d2") && text.Contains("- d3") && !text.Contains("- d1"));

        // The address became the one of the e-reader: no notices there.
        (await user.Web.PutAsJsonAsync("/api/v1/me/ereader", new { address = address.ToUpperInvariant() })).EnsureSuccessStatusCode();
        await PassDayAsync(user);
        await lib.AddAsync("d4.fb2", "Daily Author");
        await app.RoundAsync();
        Assert.Equal(2, app.Smtp.Mails.Count);
    }

    private Task PassDayAsync(TestUser user) => app.DbAsync(db => db.NoticeSettings.Where(s => s.UserId == user.Id)
        .ExecuteUpdateAsync(x => x.SetProperty(s => s.MailSentAt, s => s.MailSentAt!.Value.AddDays(-1)).SetProperty(s => s.MailRetryAt, (DateTimeOffset?)null)));

    [Fact]
    public async Task The_link_in_the_mail_ends_the_mails_of_that_account_only()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("u0.fb2", "Unsub Author");
        var user = await app.UserAsync(telegram: true);
        var other = await app.UserAsync();
        foreach (var u in new[] { user, other })
        {
            await u.FollowAsync("Unsub Author");
            await u.ConfirmAsync();
        }

        await lib.AddAsync("u1.fb2", "Unsub Author");
        await app.RoundAsync();
        var mail = app.Smtp.Mails.Last(m => m.To == user.Name + "@example.org").Message;
        var token = Regex.Match(mail.TextBody!, "/unsubscribe/([0-9a-f]{40})").Groups[1].Value;
        Assert.Equal($"<{FollowFixture.PublicUrl}/api/v1/unsubscribe/{token}>", mail.Headers["List-Unsubscribe"]);

        // A mail scanner opens the links; that changes nothing.
        var nobody = app.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var opened = await nobody.GetAsync($"/api/v1/unsubscribe/{token}");
        Assert.Equal((HttpStatusCode.Redirect, $"/unsubscribe/{token}"), (opened.StatusCode, opened.Headers.Location!.ToString()));
        Assert.True((await user.NoticesAsync()).GetProperty("mail").GetProperty("on").GetBoolean());

        Assert.Equal(HttpStatusCode.NotFound, (await nobody.PostAsync($"/api/v1/unsubscribe/{new string('0', 40)}", null)).StatusCode);
        var oneClick = new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click")]);
        Assert.Equal(HttpStatusCode.NoContent, (await nobody.PostAsync($"/api/v1/unsubscribe/{token}", oneClick)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await nobody.PostAsync($"/api/v1/unsubscribe/{token}", null)).StatusCode);
        Assert.False((await user.NoticesAsync()).GetProperty("mail").GetProperty("on").GetBoolean());
        Assert.True((await other.NoticesAsync()).GetProperty("mail").GetProperty("on").GetBoolean());

        // Follows and Telegram stay; the token is no key to anything else.
        Assert.Equal(1, (await user.FollowsAsync()).GetArrayLength());
        nobody.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync("/api/v1/follows")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync($"/opds/t/{token}/")).StatusCode);
        app.Smtp.Mails.Clear();
        await PassDayAsync(user);
        await PassDayAsync(other);
        await lib.AddAsync("u2.fb2", "Unsub Author");
        await app.RoundAsync();
        Assert.Equal(other.Name + "@example.org", Assert.Single(app.Smtp.Mails).To);
        Assert.Equal(2, (await TextsAsync(user)).Length);
    }

    [Fact]
    public async Task A_mail_server_that_fails_gets_the_mail_later()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("x0.fb2", "Down Author");
        var user = await app.UserAsync();
        await user.FollowAsync("Down Author");
        var address = await user.ConfirmAsync();
        app.Smtp.Mails.Clear();
        await lib.AddAsync("x1.fb2", "Down Author");
        app.Smtp.Answers["END"] = "451 try again later";
        await app.RoundAsync();
        app.Smtp.Answers.Clear();
        app.Smtp.HangAt = "HELLO";
        await app.RoundAsync();
        app.Smtp.HangAt = null;
        Assert.Empty(app.Smtp.Mails);
        Assert.Equal(["x1"], await user.NewsAsync());
        await app.DbAsync(db => db.NoticeSettings.Where(s => s.UserId == user.Id).ExecuteUpdateAsync(x => x.SetProperty(s => s.MailRetryAt, (DateTimeOffset?)null)));
        await app.RoundAsync();
        await app.RoundAsync();
        Assert.Equal(address, Assert.Single(app.Smtp.Mails).To);
    }

    [Theory]
    [InlineData("http://192.168.1.5:8080", true)]
    [InlineData("https://books.example.org/", true)]
    [InlineData("https://books.example.org/path", false)]
    [InlineData("https://user:pw@books.example.org", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("books.example.org", false)]
    public async Task With_smtp_any_address_browsers_open_is_a_public_address(string url, bool ok)
    {
        var res = await app.Admin.PutAsJsonAsync("/api/v1/admin/mail", new { enabled = true, host = "127.0.0.1", port = app.Smtp.Port, security = "none", senderAddress = "library@example.org", maxAttachmentMb = 25, publicUrl = url });
        Assert.Equal(ok, res.IsSuccessStatusCode);
        if (!ok)
        {
            Assert.Equal("publicUrl", await CodeOf(res));
        }
    }

    // ------------------------------------------------------------------ opds, worker

    [Fact]
    public async Task Opds_has_the_new_books_next_to_the_shelves()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("q0.fb2", "Opds Author");
        var user = await app.UserAsync();
        await user.FollowAsync("Opds Author");
        await lib.AddAsync("q1.fb2", "Opds Author");
        await app.RoundAsync();
        var reader = app.Factory.CreateClient();
        reader.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user.Name}:secret-1")));
        Assert.Contains("shelves/following", await reader.GetStringAsync("/opds/shelves"));
        var feed = await reader.GetStringAsync("/opds/shelves/following");
        Assert.Contains(">q1<", feed);
        Assert.DoesNotContain(">q0<", feed);
        Assert.Contains("\"q1\"", await reader.GetStringAsync("/opds/v2/shelves/following"));

        var settings = await app.Admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings", AppFixture.Json);
        var open = settings.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
        open["access"] = "public";
        (await app.Admin.PutAsJsonAsync("/api/v1/admin/settings", open)).EnsureSuccessStatusCode();
        try
        {
            var nobody = app.Factory.CreateClient();
            Assert.DoesNotContain("shelves", await nobody.GetStringAsync("/opds/"));
            Assert.Equal(HttpStatusCode.NotFound, (await nobody.GetAsync("/opds/shelves/following")).StatusCode);
            Assert.Equal(0, (await nobody.GetFromJsonAsync<JsonElement>("/api/v1/books?news=true", AppFixture.Json)).GetProperty("items").GetArrayLength());
        }
        finally
        {
            (await app.Admin.PutAsJsonAsync("/api/v1/admin/settings", settings)).EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task The_worker_notices_a_scan_by_itself()
    {
        var lib = await app.LibraryAsync();
        await lib.AddAsync("z0.fb2", "Worker Author");
        var user = await app.UserAsync(telegram: true);
        await user.FollowAsync("Worker Author");
        var short_ = TimeSpan.FromMilliseconds(100);
        using var worker = app.Worker(new FollowTimes { Settle = short_, ScanPoll = short_, Look = TimeSpan.FromDays(1), Send = TimeSpan.FromDays(1) }, new NoticeTimes());
        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(500);
        await lib.AddAsync("z1.fb2", "Worker Author");
        for (var i = 0; i < 200 && (await TextsAsync(user)).Length == 0; i++)
        {
            await Task.Delay(50);
        }

        await worker.StopAsync(CancellationToken.None);
        Assert.Contains("z1", Assert.Single(await TextsAsync(user)));
    }
}
