using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Settings;
using Nopds.Mail;
using Nopds.Telegram;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Nopds.Tests.Integration;

/// <summary>Own app instance with a mail server in the test process and short waits for it.</summary>
public sealed class MailFixture : AppFixture
{
    public const string Title = "Тіні \"забутих\"\r\nBcc: evil@example.org предків";

    internal FakeSmtp Smtp { get; } = new();
    public HttpClient Admin { get; private set; } = null!;
    public int Library { get; private set; }
    private readonly SemaphoreSlim _once = new(1);

    internal FakeGoogle Google { get; } = new();

    protected override void Configure(IWebHostBuilder builder) => builder.ConfigureTestServices(s =>
    {
        s.AddSingleton(new MailTimeouts
        {
            SignIn = TimeSpan.FromSeconds(2), Stall = TimeSpan.FromSeconds(2), Total = TimeSpan.FromSeconds(10), Test = TimeSpan.FromSeconds(3),
        });
        s.AddSingleton<ILoggerFactory>(new LoggerFactory([_log], new LoggerFilterOptions { MinLevel = LogLevel.Debug }));
        s.AddHttpClient(GoogleMail.ClientName).ConfigurePrimaryHttpMessageHandler(() => Google);
    });

    public async Task PrepareAsync()
    {
        await _once.WaitAsync();
        try
        {
            Smtp.Reset();
            Google.Reset();
            if (Library != 0)
            {
                return;
            }

            Admin = await AdminClientAsync();
            var dir = Path.Combine(Root, "mail");
            Directory.CreateDirectory(dir);
            foreach (var f in new[] { "mirer.epub", "262001.fb2", "robin_cook.mobi" })
            {
                File.Copy(TestFiles.PathOf(f), Path.Combine(dir, f));
            }

            await File.WriteAllBytesAsync(Path.Combine(dir, "big.pdf"), new PdfFile { Info = { ["Title"] = "Big" }, Padding = 1_500_000 }.Build());
            await File.WriteAllTextAsync(Path.Combine(dir, "gone.txt"), "Soon gone");
            using (var zip = ZipFile.Open(Path.Combine(dir, "books.zip"), ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(TestFiles.PathOf("mirer.epub"), "inside.epub");
                await using var w = new StreamWriter(zip.CreateEntry("inside.fb2").Open(), new UTF8Encoding(false));
                await w.WriteAsync("""
                    <?xml version="1.0" encoding="utf-8"?><FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0"><description><title-info>
                    <author><first-name>Михайло</first-name><last-name>Коцюбинський</last-name></author><book-title>Zipped</book-title><lang>uk</lang></title-info></description>
                    <body><section><p>Іван був дев'ятнадцятою дитиною.</p></section></body></FictionBook>
                    """);
            }

            var res = await Admin.PostAsJsonAsync("/api/v1/admin/libraries", new { name = "mail", rootPath = dir });
            res.EnsureSuccessStatusCode();
            var id = (await res.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
            await ScanAsync(Admin, id);
            Library = id;
        }
        finally
        {
            _once.Release();
        }
    }

    public async Task<long> BookAsync(string file)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NopdsDbContext>().Books.Where(b => b.LibraryId == Library && b.FileName == file).Select(b => b.Id).SingleAsync();
    }

    /// <summary>A new user, with an e-reader address unless it is null. Mail must be on for that.</summary>
    public async Task<HttpClient> UserAsync(string name, string? address = null, int[]? libraries = null)
    {
        (await Admin.PostAsJsonAsync("/api/v1/admin/users", new { userName = name, password = "secret-1", allLibraries = libraries is null, allowedLibraryIds = libraries }))
            .EnsureSuccessStatusCode();
        var web = await ClientAsync(name, "secret-1");
        if (address is not null)
        {
            (await web.PutAsJsonAsync("/api/v1/me/ereader", new { address })).EnsureSuccessStatusCode();
        }

        return web;
    }

    /// <summary>What this app logged. Not read from its log file: Serilog's logger is shared by all apps of the process, which run side by side in tests.</summary>
    public string Logs() => string.Join('\n', _log.Lines);

    private readonly LogCapture _log = new();

    /// <summary>Takes what the shipped settings would write to the log, and debug lines of the app's own code.</summary>
    private sealed class LogCapture : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) =>
            new Writer(Lines, categoryName.StartsWith("Microsoft", StringComparison.Ordinal) || categoryName.StartsWith("System", StringComparison.Ordinal) ? LogLevel.Warning : LogLevel.Debug);

        public void Dispose()
        {
        }

        private sealed class Writer(System.Collections.Concurrent.ConcurrentQueue<string> lines, LogLevel from) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= from;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                {
                    lines.Enqueue(formatter(state, exception) + exception);
                }
            }
        }
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await Smtp.DisposeAsync();
    }
}

/// <summary>One app for both test classes: they change the same settings, so they run one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class MailCollection : ICollectionFixture<MailFixture>
{
    public const string Name = "mail";
}

/// <summary>What the tests of both ways to send have in common.</summary>
public abstract class MailTestBase(MailFixture fixture) : IAsyncLifetime
{
    protected readonly MailFixture app = fixture;

    protected const string Url = "/api/v1/admin/mail";

    public Task InitializeAsync() => app.PrepareAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    protected object Settings(bool enabled = true, string? password = FakeSmtp.Password, string host = "127.0.0.1", int? port = null, string security = "none",
        string sender = "library@example.org", string senderName = "Home library", int size = 25, bool remove = false) =>
        new
        {
            enabled, host, port = port ?? app.Smtp.Port, security, userName = FakeSmtp.User, password, removePassword = remove, senderAddress = sender, senderName, maxAttachmentMb = size,
        };

    protected Task TurnOnAsync(int size = 25) => SaveOkAsync(Settings(size: size));

    protected async Task SaveOkAsync(object settings)
    {
        var res = await app.Admin.PutAsJsonAsync(Url, settings);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
    }

    protected async Task RefusedAsync(object settings, string code)
    {
        var res = await app.Admin.PutAsJsonAsync(Url, settings);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(code, Text(await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json), "code"));
    }

    protected async Task<JsonElement> TestAsync(object? mail)
    {
        var res = await app.Admin.PostAsJsonAsync(Url + "/test", new { to = "admin@example.org", mail });
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json);
    }

    /// <summary>What is stored was encrypted with a key that is gone, as after a restore without the keys folder.</summary>
    protected async Task BreakPasswordAsync()
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        var row = await db.Settings.SingleAsync(s => s.Key == "mail");
        var stored = JsonSerializer.Deserialize<Dictionary<string, object>>(row.Value)!;
        stored["protectedPassword"] = "CfDJ8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        row.Value = JsonSerializer.Serialize(stored);
        await db.SaveChangesAsync();
        await app.Factory.Services.GetRequiredService<MailStore>().LoadAsync();
    }

    protected static async Task<JsonElement> SendAsync(HttpClient web, long book)
    {
        var res = await web.PostAsync($"/api/v1/books/{book}/send", null);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return await DoneAsync(web, book);
    }

    protected static async Task<JsonElement> DoneAsync(HttpClient web, long book)
    {
        for (var i = 0; i < 400; i++)
        {
            var mail = (await GetAsync(web, $"/api/v1/books/{book}/send")).GetProperty("mail");
            if (Text(mail, "state") is "sent" or "failed")
            {
                return mail;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("The book was neither sent nor refused");
    }

    protected static async Task<JsonElement> NotSentAsync(HttpClient web, long book, HttpStatusCode status, string code)
    {
        var res = await web.PostAsync($"/api/v1/books/{book}/send", null);
        Assert.Equal(status, res.StatusCode);
        var answer = await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json);
        Assert.Equal(code, Text(answer, "code"));
        return answer;
    }

    protected static Task<JsonElement> GetAsync(HttpClient web, string url) => web.GetFromJsonAsync<JsonElement>(url, AppFixture.Json);

    protected static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetString() : null;

    protected async Task<string> CardAsync(string user, long book) => Assert.Single(await PressAsync(user, $"b:{book}", messages: 1));

    /// <summary>Presses a button in the bot as the user; returns the bodies of the messages the bot sends.</summary>
    protected async Task<string[]> PressAsync(string user, string data, int messages)
    {
        var services = app.Factory.Services;
        long telegram;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
            var row = await db.Users.SingleAsync(u => u.UserName == user);
            telegram = row.TelegramUserId ??= Random.Shared.NextInt64(1, 1L << 40);
            await db.SaveChangesAsync();
        }

        using var api = new FakeTelegram();
        var bot = new TelegramBotClient("1:" + new string('x', 35), new HttpClient(api));
        var handler = new BotUpdateHandler(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<SettingsStore>(), new TelegramLinks(), NullLogger<BotUpdateHandler>.Instance);
        var chat = new Chat { Id = 5, Type = global::Telegram.Bot.Types.Enums.ChatType.Private };
        await handler.HandleUpdateAsync(bot, new Update
        {
            CallbackQuery = new CallbackQuery { Id = "1", From = new User { Id = telegram, FirstName = "T", LanguageCode = "en" }, Data = data, Message = new Message { Id = 1, Chat = chat } },
        }, CancellationToken.None);
        for (var i = 0; i < 400 && api.Messages.Count < messages; i++)
        {
            await Task.Delay(50);
        }

        return [.. api.Messages];
    }

    private sealed class FakeTelegram : HttpMessageHandler
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var message = request.RequestUri!.AbsolutePath.EndsWith("sendMessage", StringComparison.OrdinalIgnoreCase);
            if (message)
            {
                Messages.Enqueue(await request.Content!.ReadAsStringAsync(ct));
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(message ? """{"ok":true,"result":{"message_id":2,"date":1,"chat":{"id":5,"type":"private"}}}""" : """{"ok":true,"result":true}""", Encoding.UTF8, "application/json"),
            };
        }
    }
}

/// <summary>Mail settings and sending books to e-readers. No test talks to a real mail server.</summary>
[Collection(MailCollection.Name)]
public class MailTests(MailFixture fixture) : MailTestBase(fixture)
{
    [Fact]
    public async Task An_epub_arrives_as_it_is_and_an_fb2_as_epub()
    {
        await TurnOnAsync();
        var web = await app.UserAsync("ml-send", "reader@kindle.example");
        var epub = await app.BookAsync("mirer.epub");
        var details = await GetAsync(web, $"/api/v1/books/{epub}");
        Assert.Equal("epub", Text(details, "sendAs"));
        var info = await GetAsync(web, $"/api/v1/books/{epub}/send");
        Assert.Equal(("epub", "reader@kindle.example", 25L << 20), (Text(info, "format"), Text(info, "address"), info.GetProperty("limit").GetInt64()));
        Assert.False(info.TryGetProperty("mail", out _));

        var sent = await SendAsync(web, epub);
        Assert.Equal(("sent", "reader@kindle.example", "epub"), (Text(sent, "state"), Text(sent, "address"), Text(sent, "format")));
        var mail = Assert.Single(app.Smtp.Mails);
        Assert.Equal(("library@example.org", "reader@kindle.example"), (mail.From, mail.To));
        Assert.Equal("Home library", mail.Message.From.Mailboxes.Single().Name);
        Assert.EndsWith("@example.org", mail.Message.MessageId);
        Assert.Equal("application/epub+zip", mail.Attachment.ContentType.MimeType);
        Assert.Equal(await System.IO.File.ReadAllBytesAsync(TestFiles.PathOf("mirer.epub")), mail.Content());
        // Sending counts as opening the book, like a download.
        Assert.True((await GetAsync(web, $"/api/v1/books/{epub}")).GetProperty("onShelf").GetBoolean());

        app.Smtp.Mails.Clear();
        Assert.Equal("epub", Text(await SendAsync(web, await app.BookAsync("262001.fb2")), "format"));
        mail = Assert.Single(app.Smtp.Mails);
        Assert.EndsWith(".epub", mail.Attachment.FileName);
        using var zip = new ZipArchive(new MemoryStream(mail.Content()));
        Assert.Equal("mimetype", zip.Entries[0].FullName);
        Assert.Contains(zip.Entries, e => e.FullName.EndsWith(".opf", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Books_in_archives_are_sent_with_edited_titles_that_cannot_add_headers()
    {
        await TurnOnAsync();
        var web = await app.UserAsync("ml-zip", "zip@kindle.example");
        await SendAsync(web, await app.BookAsync("inside.epub"));
        Assert.Equal(await System.IO.File.ReadAllBytesAsync(TestFiles.PathOf("mirer.epub")), Assert.Single(app.Smtp.Mails).Content());
        app.Smtp.Reset();

        var fb2 = await app.BookAsync("inside.fb2");
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            // Past the edit form, which would clean the title.
            var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
            await db.Books.Where(b => b.Id == fb2).ExecuteUpdateAsync(s => s.SetProperty(b => b.Title, MailFixture.Title));
        }

        await SendAsync(web, fb2);
        var mail = Assert.Single(app.Smtp.Mails);
        Assert.Equal("Тіні \"забутих\" Bcc: evil@example.org предків", mail.Message.Subject);
        Assert.Empty(mail.Message.Bcc);
        Assert.Equal("zip@kindle.example", mail.Message.To.ToString());
        Assert.Single(app.Smtp.Commands, c => c.StartsWith("RCPT", StringComparison.Ordinal));
        Assert.Matches("^[A-Za-z0-9 .,()!&+-]+\\.epub$", mail.Attachment.FileName);
        Assert.Contains("Kotsjubinskij", mail.Attachment.FileName);
        using var zip = new ZipArchive(new MemoryStream(mail.Content()));
        var opf = zip.Entries.Single(e => e.FullName.EndsWith(".opf", StringComparison.Ordinal));
        using var reader = new StreamReader(opf.Open());
        Assert.Contains("Коцюбинський", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task Without_mail_settings_nothing_is_offered_and_everything_refuses()
    {
        await TurnOnAsync();
        var web = await app.UserAsync("ml-off", "off@kindle.example");
        var book = await app.BookAsync("mirer.epub");
        Assert.True((await GetAsync(web, "/api/v1/config")).GetProperty("mail").GetBoolean());

        // Off, and on without what it needs, are the same to users.
        foreach (var change in new Func<Task>[]
                 {
                     () => SaveOkAsync(Settings(enabled: false)),
                     () => BreakPasswordAsync(),
                 })
        {
            await TurnOnAsync();
            await change();
            var config = await app.Factory.CreateClient().GetStringAsync("/api/v1/config");
            Assert.DoesNotContain("mail", config, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("example.org", config);
            Assert.False((await GetAsync(web, $"/api/v1/books/{book}")).TryGetProperty("sendAs", out _));
            foreach (var refused in new[]
                     {
                         web.GetAsync("/api/v1/me/ereader"), web.PutAsJsonAsync("/api/v1/me/ereader", new { address = "x@example.org" }),
                         web.GetAsync($"/api/v1/books/{book}/send"), web.PostAsync($"/api/v1/books/{book}/send", null),
                     })
            {
                var res = await refused;
                Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
                Assert.Equal("off", Text(await res.Content.ReadFromJsonAsync<JsonElement>(AppFixture.Json), "code"));
            }

            Assert.DoesNotContain("e:", await CardAsync("ml-off", book));
        }

        Assert.Empty(app.Smtp.Mails);
        // The address is still there when mail comes back, without a restart.
        await TurnOnAsync();
        Assert.Equal("off@kindle.example", Text(await GetAsync(web, "/api/v1/me/ereader"), "address"));
        Assert.Equal("epub", Text(await GetAsync(web, $"/api/v1/books/{book}"), "sendAs"));
    }

    [Fact]
    public async Task The_password_is_never_shown_and_stays_until_it_is_removed()
    {
        await TurnOnAsync();
        var seen = new StringBuilder();
        async Task<JsonElement> Read()
        {
            var text = await app.Admin.GetStringAsync(Url);
            seen.Append(text);
            return JsonSerializer.Deserialize<JsonElement>(text);
        }

        var saved = await Read();
        Assert.Equal(("stored", true), (Text(saved, "passwordState"), saved.GetProperty("configured").GetBoolean()));

        // The other settings neither show the mail ones nor lose them.
        var other = await app.Admin.GetStringAsync("/api/v1/admin/settings");
        seen.Append(other);
        Assert.DoesNotContain("smtp", other, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("library@example.org", other);
        (await app.Admin.PutAsync("/api/v1/admin/settings", new StringContent(other, Encoding.UTF8, "application/json"))).EnsureSuccessStatusCode();
        Assert.True((await Read()).GetProperty("configured").GetBoolean());

        // Kept when left out, also with another user name and sender; the test proves that it is the right one.
        await SaveOkAsync(Settings(password: null, senderName: "New name"));
        Assert.True((await TestAsync(null)).GetProperty("sent").GetBoolean());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<NopdsDbContext>().Settings.Where(s => s.Key == "mail").Select(s => s.Value).SingleAsync();
            seen.Append(stored);
        }

        // Even when the server says it back.
        app.Smtp.Answers["AUTH"] = "535 wrong: " + FakeSmtp.Password;
        var refused = await TestAsync(null);
        Assert.Equal("signIn", Text(refused, "failure"));
        seen.Append(refused.GetRawText());
        app.Smtp.Answers.Clear();

        await SaveOkAsync(Settings(enabled: false, password: null, remove: true));
        Assert.Equal("none", Text(await Read(), "passwordState"));
        await RefusedAsync(Settings(password: null), "password");

        seen.Append(app.Logs());
        Assert.DoesNotContain(FakeSmtp.Password, seen.ToString());
        Assert.DoesNotContain("pa55", seen.ToString());
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(FakeSmtp.Password)), seen.ToString());
    }

    [Fact]
    public async Task Another_server_needs_the_password_again()
    {
        await TurnOnAsync();
        await using var other = new FakeSmtp();
        foreach (var changed in new[]
                 {
                     Settings(password: null, host: "127.0.0.2"), Settings(password: null, port: other.Port), Settings(password: null, security: "startTls"),
                     Settings(password: null, port: other.Port, enabled: false),
                 })
        {
            await RefusedAsync(changed, "passwordAgain");
            var res = await app.Admin.PostAsJsonAsync(Url + "/test", new { to = "a@example.org", mail = changed });
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        Assert.Empty(other.Commands);
        await SaveOkAsync(Settings(port: other.Port));
        Assert.True((await TestAsync(null)).GetProperty("sent").GetBoolean());
        Assert.Single(other.Mails);
    }

    [Fact]
    public async Task A_password_that_cannot_be_read_any_more_counts_as_missing()
    {
        await TurnOnAsync();
        await BreakPasswordAsync();
        var mail = await GetAsync(app.Admin, Url);
        Assert.Equal(("unreadable", false, true), (Text(mail, "passwordState"), mail.GetProperty("configured").GetBoolean(), mail.GetProperty("enabled").GetBoolean()));
        await RefusedAsync(Settings(password: null), "password");
        await SaveOkAsync(Settings());
        Assert.True((await GetAsync(app.Admin, Url)).GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task Settings_are_checked()
    {
        foreach (var (input, code) in new[]
                 {
                     (Settings(host: " "), "host"), (Settings(host: "a b"), "host"), (Settings(host: "x\r\ny"), "host"), (Settings(port: 0), "port"), (Settings(port: 70000), "port"),
                     (Settings(sender: "me"), "sender"), (Settings(sender: "a@example.org\r\nBcc: b@example.org"), "sender"), (Settings(sender: ""), "sender"),
                     (Settings(size: 51), "attachmentSize"), (Settings(size: 0), "attachmentSize"),
                 })
        {
            await RefusedAsync(input, code);
        }

        var res = await app.Admin.PutAsJsonAsync(Url, new { enabled = true, host = "x", port = 25, security = "maybe", password = "pa55-other" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.DoesNotContain("pa55", await res.Content.ReadAsStringAsync());

        await TurnOnAsync();
        var web = await app.UserAsync("ml-noadmin");
        Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await web.PutAsJsonAsync(Url, Settings())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await web.PostAsJsonAsync(Url + "/test", new { to = "a@example.org" })).StatusCode);
    }

    [Fact]
    public async Task The_test_mail_says_what_is_wrong()
    {
        await TurnOnAsync();
        var smtp = app.Smtp;
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Admin.PostAsJsonAsync(Url + "/test", new { to = "a@example.org, b@example.org" })).StatusCode);

        // Entered, not saved.
        await SaveOkAsync(Settings(enabled: false));
        Assert.True((await TestAsync(Settings())).GetProperty("sent").GetBoolean());
        Assert.Equal("admin@example.org", Assert.Single(smtp.Mails).To);
        Assert.False((await GetAsync(app.Admin, Url)).GetProperty("enabled").GetBoolean());

        async Task Fails(string failure, string? detail, object? input = null)
        {
            var res = await TestAsync(input ?? Settings());
            Assert.False(res.GetProperty("sent").GetBoolean());
            Assert.Equal(failure, Text(res, "failure"));
            if (detail is not null)
            {
                Assert.Contains(detail, Text(res, "detail"));
            }

            smtp.Reset();
        }

        await Fails("signIn", "not accepted", Settings(password: "wrong"));
        smtp.Answers["MAIL"] = "550 5.7.1 sender not yours";
        await Fails("sender", "550 5.7.1 sender not yours");
        smtp.Answers["RCPT"] = "550 no such user";
        await Fails("recipient", "no such user");
        smtp.Answers["END"] = "554 looks like spam";
        await Fails("refused", "looks like spam");
        smtp.NeedsSignIn = false;
        await Fails("signIn", null);
        smtp.HangAt = "HELLO";
        await Fails("timeout", null);
        // STARTTLS chosen, not offered: no fall-back to a readable connection.
        await Fails("tls", null, Settings(security: "startTls"));
        smtp.StartTls = true;
        await Fails("certificate", "mismatch", Settings(security: "startTls"));
        var closed = new FakeSmtp();
        var port = closed.Port;
        await closed.DisposeAsync();
        await Fails("connect", null, Settings(port: port));

        Assert.DoesNotContain(smtp.Commands, c => c.StartsWith("AUTH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_address_is_one_plain_address_and_private()
    {
        await TurnOnAsync();
        var web = await app.UserAsync("ml-address");
        var me = await GetAsync(web, "/api/v1/me/ereader");
        Assert.Equal((null, "library@example.org"), (Text(me, "address"), Text(me, "sender")));
        foreach (var bad in new[]
                 {
                     "me", "a@b", "a@example.org,b@example.org", "a@example.org b@example.org", "A <a@example.org>", "<a@example.org>", "a@example.org\r\nBcc: b@example.org", "a@example.org\n",
                     "\"a b\"@example.org", "a@example.org>", "a..b@example.org", " ", new string('a', 65) + "@example.org", "а@example.org",
                 })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await web.PutAsJsonAsync("/api/v1/me/ereader", new { address = bad })).StatusCode);
        }

        (await web.PutAsJsonAsync("/api/v1/me/ereader", new { address = " ann.k_7+x@kindle.example " })).EnsureSuccessStatusCode();
        Assert.Equal("ann.k_7+x@kindle.example", Text(await GetAsync(web, "/api/v1/me/ereader"), "address"));
        Assert.Null(Text(await GetAsync(app.Admin, "/api/v1/me/ereader"), "address"));
        Assert.DoesNotContain("ann.k_7", await app.Admin.GetStringAsync("/api/v1/admin/users"));

        (await web.PutAsJsonAsync("/api/v1/me/ereader", new { address = "" })).EnsureSuccessStatusCode();
        await NotSentAsync(web, await app.BookAsync("mirer.epub"), HttpStatusCode.Conflict, "noAddress");
    }

    [Fact]
    public async Task Only_visible_books_go_to_the_own_address()
    {
        await TurnOnAsync();
        var book = await app.BookAsync("mirer.epub");
        var url = $"/api/v1/books/{book}/send";
        var anonymous = app.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/me/ereader")).StatusCode);

        var blind = await app.UserAsync("ml-blind", "blind@kindle.example", libraries: []);
        Assert.Equal(HttpStatusCode.NotFound, (await blind.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await blind.PostAsync(url, null)).StatusCode);

        // An address in the request is ignored, and what one user sent is not shown to another.
        var web = await app.UserAsync("ml-own", "own@kindle.example");
        (await web.PostAsJsonAsync(url, new { address = "victim@example.org", to = "victim@example.org" })).EnsureSuccessStatusCode();
        await DoneAsync(web, book);
        Assert.Equal("own@kindle.example", Assert.Single(app.Smtp.Mails).To);
        Assert.False((await GetAsync(app.Admin, url)).TryGetProperty("mail", out _));

        // Access lost while the book waits.
        app.Smtp.Mails.Clear();
        var mailer = app.Factory.Services.GetRequiredService<BookMailer>();
        Guid blindId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            blindId = await scope.ServiceProvider.GetRequiredService<NopdsDbContext>().Users.Where(u => u.UserName == "ml-blind").Select(u => u.Id).SingleAsync();
        }

        var (_, done) = mailer.Send(blindId, "blind@kindle.example", book, "epub", 1);
        Assert.Equal(MailFailure.Missing, (await done!.WaitAsync(TimeSpan.FromSeconds(20))).Failure);
        Assert.Empty(app.Smtp.Mails);
    }

    [Fact]
    public async Task Large_and_unsuitable_books_are_refused_before_sending()
    {
        await TurnOnAsync(size: 1);
        var web = await app.UserAsync("ml-size", "size@kindle.example");
        var big = await app.BookAsync("big.pdf");
        var info = await GetAsync(web, $"/api/v1/books/{big}/send");
        Assert.True(info.GetProperty("size").GetInt64() > 1_500_000);
        var answer = await NotSentAsync(web, big, HttpStatusCode.RequestEntityTooLarge, "tooLarge");
        Assert.Equal((info.GetProperty("size").GetInt64(), 1L << 20), (answer.GetProperty("size").GetInt64(), answer.GetProperty("limit").GetInt64()));

        var mobi = await app.BookAsync("robin_cook.mobi");
        Assert.False((await GetAsync(web, $"/api/v1/books/{mobi}")).TryGetProperty("sendAs", out _));
        await NotSentAsync(web, mobi, HttpStatusCode.UnprocessableEntity, "unsupported");
        Assert.Empty(app.Smtp.Commands);

        // The mail server's own limit, which is only known once connected.
        await TurnOnAsync();
        app.Smtp.MaxSize = 1_000_000;
        var failed = await SendAsync(web, big);
        Assert.Equal(("failed", "tooLarge"), (Text(failed, "state"), Text(failed, "failure")));
        Assert.InRange(failed.GetProperty("limit").GetInt64(), 700_000, 740_000);
        app.Smtp.MaxSize = 0;
        Assert.Equal("sent", Text(await SendAsync(web, big), "state"));
        Assert.Equal("application/pdf", Assert.Single(app.Smtp.Mails).Attachment.ContentType.MimeType);

        var gone = await app.BookAsync("gone.txt");
        System.IO.File.Delete(Path.Combine(app.Root, "mail", "gone.txt"));
        Assert.Equal("missing", Text(await SendAsync(web, gone), "failure"));
    }

    [Fact]
    public async Task A_server_that_refuses_or_hangs_is_reported_and_holds_nobody()
    {
        await TurnOnAsync();
        var web = await app.UserAsync("ml-hang", "hang@kindle.example");
        var book = await app.BookAsync("mirer.epub");
        app.Smtp.Answers["RCPT"] = "550 no such user";
        var failed = await SendAsync(web, book);
        Assert.Equal(("failed", "recipient"), (Text(failed, "state"), Text(failed, "failure")));
        // What the server said is for admins.
        Assert.DoesNotContain("no such user", failed.GetRawText());
        app.Smtp.Answers.Clear();

        foreach (var where in new[] { "HELLO", "END" })
        {
            app.Smtp.HangAt = where;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var res = await web.PostAsync($"/api/v1/books/{book}/send", null);
            res.EnsureSuccessStatusCode();
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.5), "the request waited for the mail server");
            // Asked again while it is on its way: still one mail.
            (await web.PostAsync($"/api/v1/books/{book}/send", null)).EnsureSuccessStatusCode();
            Assert.Equal("timeout", Text(await DoneAsync(web, book), "failure"));
            app.Smtp.HangAt = null;
        }

        Assert.Empty(app.Smtp.Mails);
        Assert.Equal("sent", Text(await SendAsync(web, book), "state"));
        Assert.Single(app.Smtp.Mails);
    }

    [Fact]
    public async Task A_user_sends_a_limited_number_of_books()
    {
        await TurnOnAsync();
        var web = await app.UserAsync("ml-limit", "limit@kindle.example");
        var book = await app.BookAsync("mirer.epub");
        for (var i = 0; i < BookMailer.MaxPerWindow; i++)
        {
            Assert.Equal("sent", Text(await SendAsync(web, book), "state"));
        }

        await NotSentAsync(web, book, HttpStatusCode.TooManyRequests, "tooMany");
        Assert.Equal(BookMailer.MaxPerWindow, app.Smtp.Mails.Count);
        var other = await app.UserAsync("ml-limit2", "limit2@kindle.example");
        Assert.Equal("sent", Text(await SendAsync(other, book), "state"));
    }

    [Fact]
    public async Task The_bot_sends_books_and_reports_back()
    {
        await TurnOnAsync();
        await app.UserAsync("ml-bot", "bot@kindle.example");
        var book = await app.BookAsync("mirer.epub");
        Assert.Contains($"e:{book}", await CardAsync("ml-bot", book));
        Assert.DoesNotContain("e:", await CardAsync("ml-bot", await app.BookAsync("robin_cook.mobi")));

        var said = await PressAsync("ml-bot", $"e:{book}", messages: 2);
        Assert.Contains("bot@kindle.example", said[0]);
        Assert.Contains("is sent to", said[1]);
        Assert.Equal("bot@kindle.example", Assert.Single(app.Smtp.Mails).To);

        await app.UserAsync("ml-bot2");
        Assert.Contains("settings page", Assert.Single(await PressAsync("ml-bot2", $"e:{book}", messages: 1)));
        // A button from before mail was switched off.
        await SaveOkAsync(Settings(enabled: false));
        Assert.Contains("can't be sent", Assert.Single(await PressAsync("ml-bot", $"e:{book}", messages: 1)).Replace("\\u0027", "'"));
        Assert.Single(app.Smtp.Mails);
    }

    [Theory]
    [InlineData("  a\r\nb\t c ", "a b c")]
    [InlineData("x\u202Ey\u2028z\0", "xy z")]
    [InlineData("Їжак 🦔", "Їжак 🦔")]
    public void Header_text_is_one_line(string text, string expected) => Assert.Equal(expected, MailAddresses.HeaderText(text, 100));

    [Fact]
    public void Header_text_is_cut_between_characters()
    {
        Assert.Equal("ab", MailAddresses.HeaderText("ab🦔", 3));
        Assert.Equal("ab🦔", MailAddresses.HeaderText("ab🦔", 4));
    }
}
