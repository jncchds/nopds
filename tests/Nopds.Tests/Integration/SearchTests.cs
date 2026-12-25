using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Nopds.Infrastructure.Data;

namespace Nopds.Tests.Integration;

/// <summary>Own app instance with a small library made for searching, two users, and a private upload of one of them.</summary>
public sealed class SearchFixture : AppFixture
{
    private Task? _ready;

    public int LibraryId { get; private set; }
    public HttpClient Admin { get; private set; } = null!;
    public HttpClient Alice { get; private set; } = null!;
    public HttpClient Bob { get; private set; } = null!;

    /// <summary>May only see the upload library.</summary>
    public HttpClient Guest { get; private set; } = null!;

    public string Folder => Path.Combine(Root, "search");

    protected override void Configure(IWebHostBuilder builder) => builder.UseSetting("Nopds:UploadPath", Path.Combine(Root, "uploads"));

    public Task ReadyAsync() => _ready ??= PrepareAsync();

    private async Task PrepareAsync()
    {
        Directory.CreateDirectory(Folder);
        Write("coma.fb2", "Coma", "Robin Cook", "Medical Thrillers", "en");
        WriteEpub("coma.epub", "Coma", "Robin Cook", "en-US");
        Write("coma2.fb2", "Coma Berenices", "Ann Star", null, "en");
        Write("alarm.fb2", "A Coma Ward", "Zoe Quill", null, "en");
        Write("kobzar.fb2", "Кобзар", "Тарас Шевченко", null, "uk");
        Write("haidamaky.fb2", "Гайдамаки", "Тарас Шевченко", "Поеми", "uk");
        Write("war.fb2", "Война и мир", "Лев Толстой", null, "ru");
        Write("genri.fb2", "Дары волхвов (рассказ)", "О'Генри", null, "ru");
        for (var i = 0; i < 25; i++)
        {
            Write($"saga{i}.fb2", i % 5 == 0 ? "Dragon Saga" : $"Saga part {i % 3}", $"Writer Number{i}", "Dragons", "en");
        }

        Admin = await AdminClientAsync();
        var created = await Admin.PostAsJsonAsync("/api/v1/admin/libraries", new { name = "Search", rootPath = Folder, deleteLogical = true, scanCron = "" });
        LibraryId = (await created.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
        var scan = await ScanAsync(Admin, LibraryId);
        Assert.Equal(33, scan.GetProperty("booksAdded").GetInt32());

        foreach (var user in new[] { "alice", "bob" })
        {
            (await Admin.PostAsJsonAsync("/api/v1/admin/users", new { userName = user, password = user + "-pass" })).EnsureSuccessStatusCode();
        }

        (await Admin.PostAsJsonAsync("/api/v1/admin/users", new { userName = "guest", password = "guest-pass", allLibraries = false, allowedLibraryIds = Array.Empty<int>() }))
            .EnsureSuccessStatusCode();
        Alice = await ClientAsync("alice", "alice-pass");
        Bob = await ClientAsync("bob", "bob-pass");
        Guest = await ClientAsync("guest", "guest-pass");
        await UploadPrivateAsync();
    }

    private async Task UploadPrivateAsync()
    {
        var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(Fb2("Zanzibar Diary", "Hidden Person", "Secretive Cycle", "sw"))), "files", "zanzibar.fb2");
        form.Add(new StringContent("true"), "isPrivate");
        (await Alice.PostAsync("/api/v1/uploads", form)).EnsureSuccessStatusCode();
        for (var i = 0; i < 300; i++)
        {
            var list = await Alice.GetFromJsonAsync<JsonElement>("/api/v1/uploads", Json);
            if (list[0].TryGetProperty("bookId", out var id) && id.ValueKind == JsonValueKind.Number)
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Upload was not scanned");
    }

    public void Write(string file, string title, string author, string? series, string lang) =>
        File.WriteAllText(Path.Combine(Folder, file), Fb2(title, author, series, lang));

    private static string Fb2(string title, string author, string? series, string lang)
    {
        XNamespace fb = "http://www.gribuser.ru/xml/fictionbook/2.0";
        var name = author.Split(' ');
        return new XDocument(new XElement(fb + "FictionBook",
            new XElement(fb + "description", new XElement(fb + "title-info",
                new XElement(fb + "genre", "sf"),
                new XElement(fb + "author", name.Length > 1 ? new XElement(fb + "first-name", name[0]) : null, new XElement(fb + "last-name", name[^1])),
                new XElement(fb + "book-title", title),
                new XElement(fb + "lang", lang),
                series is null ? null : new XElement(fb + "sequence", new XAttribute("name", series), new XAttribute("number", 1)))),
            new XElement(fb + "body", new XElement(fb + "section", new XElement(fb + "p", "Text"))))).ToString();
    }

    private void WriteEpub(string file, string title, string author, string lang)
    {
        using var zip = ZipFile.Open(Path.Combine(Folder, file), ZipArchiveMode.Create);
        void Add(string name, string text)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(text);
        }

        Add("mimetype", "application/epub+zip");
        Add("META-INF/container.xml", """
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="c.opf" media-type="application/oebps-package+xml"/></rootfiles></container>
            """.Trim());
        Add("c.opf", $"""
            <package version="3.0" xmlns="http://www.idpf.org/2007/opf"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>{title}</dc:title><dc:creator>{author}</dc:creator><dc:language>{lang}</dc:language></metadata><manifest/><spine/></package>
            """.Trim());
    }
}

public class SearchTests(SearchFixture app) : IClassFixture<SearchFixture>, IAsyncLifetime
{
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";

    public Task InitializeAsync() => app.ReadyAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("Cook Coma", "Coma")] // author and title
    [InlineData("coma, robin", "Coma")]
    [InlineData("thrillers cook", "Coma")] // series and author
    [InlineData("Кобзар Шевченко", "Кобзар")]
    [InlineData("тарас гайдамаки поеми", "Гайдамаки")]
    [InlineData("мир война", "Война и мир")]
    [InlineData("Толстой Л.", "Война и мир")] // an initial matches the beginning of a word
    [InlineData("и война", "Война и мир")]
    [InlineData("о'генри", "Дары волхвов (рассказ)")]
    [InlineData("рассказ волхв", "Дары волхвов (рассказ)")] // parts of words, punctuation in the title
    public async Task Every_word_matches_title_author_or_series(string query, string title)
    {
        var page = await BooksAsync(app.Bob, query);
        Assert.Equal([title], Titles(page));
        Assert.False(page.GetProperty("similar").GetBoolean());
        Assert.Equal(1, page.GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData("Coma Шевченко")] // both words exist, not in one book
    [InlineData("ар")] // two letters inside words only ("Тарас", "Кобзар"), and too short for a similarity
    [InlineData("%")]
    [InlineData("_")]
    [InlineData("qwxzjjq")]
    public async Task Nothing_is_found_without_a_match(string query)
    {
        var page = await BooksAsync(app.Bob, query);
        Assert.Empty(Titles(page));
        Assert.False(page.GetProperty("similar").GetBoolean());
        Assert.Equal(0, page.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Best_titles_come_first_and_an_explicit_sort_wins()
    {
        Assert.Equal(["Coma", "Coma Berenices", "A Coma Ward"], Titles(await BooksAsync(app.Bob, "coma")));
        Assert.Equal(["A Coma Ward", "Coma", "Coma Berenices"], Titles(await BooksAsync(app.Bob, "coma", "&sort=title")));
    }

    [Theory]
    [InlineData("dragon", false)]
    [InlineData("dargons saga", true)] // similar results are paged the same way
    public async Task Paging_is_stable(string query, bool similar)
    {
        var all = Ids(await BooksAsync(app.Bob, query));
        Assert.Equal(25, all.Length);
        var paged = new List<long>();
        for (var page = 1; ; page++)
        {
            var result = await BooksAsync(app.Bob, query, $"&page={page}&pageSize=4");
            Assert.Equal(similar, result.GetProperty("similar").GetBoolean());
            Assert.Equal(25, result.GetProperty("total").GetInt32());
            paged.AddRange(Ids(result));
            if (!result.GetProperty("hasNext").GetBoolean())
            {
                break;
            }
        }

        Assert.Equal(all, paged);

        // Past the end there is nothing, and nothing "similar" either.
        var beyond = await BooksAsync(app.Bob, "dragon", "&page=9&pageSize=4");
        Assert.Empty(Titles(beyond));
        Assert.False(beyond.GetProperty("similar").GetBoolean());
    }

    [Theory]
    [InlineData("Кобзрь", "Кобзар")]
    [InlineData("Шевчинко гайдомаки", "Гайдамаки")]
    [InlineData("Cook Comma", "Coma")]
    public async Task Typos_find_similar_books_and_say_so(string query, string title)
    {
        var page = await BooksAsync(app.Bob, query);
        Assert.True(page.GetProperty("similar").GetBoolean());
        Assert.Equal(title, Titles(page)[0]);
    }

    [Fact]
    public async Task Authors_and_series_match_words_in_any_order_and_forgive_typos()
    {
        async Task<(string[] Names, bool Similar)> Names(string kind, string query)
        {
            var page = await app.Bob.GetFromJsonAsync<JsonElement>($"/api/v1/{kind}?match=contains&q={Uri.EscapeDataString(query)}", AppFixture.Json);
            return (page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!).ToArray(), page.GetProperty("similar").GetBoolean());
        }

        var (names, similar) = await Names("authors", "Robin Cook");
        Assert.Equal(["Cook Robin"], names);
        Assert.False(similar);
        Assert.Equal(["Толстой Лев"], (await Names("authors", "л толстой")).Names);
        Assert.Equal(["Medical Thrillers"], (await Names("series", "thrill med")).Names);

        (names, similar) = await Names("authors", "Шевчинко");
        Assert.Equal(["Шевченко Тарас"], names);
        Assert.True(similar);
        (names, similar) = await Names("series", "Medicul Thrilers");
        Assert.Equal(["Medical Thrillers"], names);
        Assert.True(similar);
    }

    [Fact]
    public async Task Filters_narrow_results_and_pick_the_matching_edition()
    {
        // The EPUB is the preferred edition of "Coma"; its FB2 copy must not get lost behind it.
        async Task<string[]> Formats(string filter) =>
            (await BooksAsync(app.Bob, "cook", filter)).GetProperty("items").EnumerateArray().Select(b => b.GetProperty("format").GetString()!).ToArray();
        Assert.Equal(["epub"], await Formats(""));
        Assert.Equal(["fb2"], await Formats("&format=fb2"));
        Assert.Equal(["epub"], await Formats("&language=en&format=epub")); // tagged en-US
        Assert.Equal(["epub", "fb2"], (await Formats("&dupes=true")).Order());

        Assert.Equal(["Гайдамаки", "Кобзар"], Titles(await BooksAsync(app.Bob, null, "&language=uk")));
        var letters = await app.Bob.GetFromJsonAsync<JsonElement>("/api/v1/alphabet/books?language=uk&format=fb2", AppFixture.Json);
        Assert.Equal(["Г", "К"], letters.EnumerateArray().Select(l => l.GetProperty("prefix").GetString()));

        // The words exist, only not in this language: nothing found rather than something similar.
        var none = await BooksAsync(app.Bob, "кобзар", "&language=en");
        Assert.Empty(Titles(none));
        Assert.False(none.GetProperty("similar").GetBoolean());

        // Similar results respect the filters too.
        Assert.Equal(["Coma"], Titles(await BooksAsync(app.Bob, "Cook Comma", "&format=epub")));
        Assert.Empty(Titles(await BooksAsync(app.Bob, "Cook Comma", "&format=pdf")));
    }

    [Fact]
    public async Task Filter_values_follow_what_the_user_can_see()
    {
        static string[] Values(JsonElement filters, string name) => filters.GetProperty(name).EnumerateArray().Select(v => v.GetString()!).ToArray();
        async Task<JsonElement> Filters(HttpClient client, string query = "") => await client.GetFromJsonAsync<JsonElement>("/api/v1/books/filters" + query, AppFixture.Json);

        var bob = await Filters(app.Bob);
        Assert.Equal("en", Values(bob, "languages")[0]); // most frequent first, en-US folded in
        Assert.Equal(["en", "ru", "uk"], Values(bob, "languages").Order());
        Assert.Equal(["fb2", "epub"], Values(bob, "formats"));

        Assert.Contains("sw", Values(await Filters(app.Alice), "languages"));
        Assert.Contains("sw", Values(await Filters(app.Admin), "languages"));
        Assert.DoesNotContain("sw", Values(await Filters(app.Alice, $"?library={app.LibraryId}"), "languages"));
        Assert.Empty(Values(await Filters(app.Guest), "languages"));
        Assert.Empty(Values(await Filters(app.Guest, $"?library={app.LibraryId}"), "formats"));
    }

    [Theory]
    [InlineData("zanzibar")]
    [InlineData("hidden person")]
    [InlineData("secretive diary")]
    [InlineData("zanzibr diary")] // similar
    public async Task Private_books_are_found_by_their_owner_and_admins_only(string query)
    {
        Assert.Equal(["Zanzibar Diary"], Titles(await BooksAsync(app.Alice, query)));
        Assert.Equal(["Zanzibar Diary"], Titles(await BooksAsync(app.Admin, query)));
        foreach (var other in new[] { app.Bob, app.Guest })
        {
            Assert.Empty(Titles(await BooksAsync(other, query)));
            foreach (var kind in new[] { "authors", "series" })
            {
                foreach (var text in new[] { query, "hiden persn", "secretve cycle", "hidden", "secretive" })
                {
                    var names = await other.GetFromJsonAsync<JsonElement>($"/api/v1/{kind}?match=contains&q={Uri.EscapeDataString(text)}", AppFixture.Json);
                    Assert.Empty(names.GetProperty("items").EnumerateArray());
                }
            }
        }

        Assert.Empty(OpdsTitles(await OpdsAsync("bob", "books", query)));
        Assert.Equal(["Zanzibar Diary"], OpdsTitles(await OpdsAsync("alice", "books", query)));
    }

    [Theory]
    [InlineData("Coma")]
    [InlineData("Comma")]
    public async Task Books_of_other_libraries_stay_hidden(string query) => Assert.Empty(Titles(await BooksAsync(app.Guest, query)));

    [Fact]
    public async Task Opds_search_uses_the_same_rules()
    {
        var exact = await OpdsAsync("bob", "books", "Cook Coma");
        Assert.Equal(["Coma"], OpdsTitles(exact));
        Assert.Equal("Books found", exact.Root!.Element(Atom + "title")!.Value);
        Assert.Equal(["Coma", "Coma Berenices", "A Coma Ward"], OpdsTitles(await OpdsAsync("bob", "books", "coma")));

        var similar = await OpdsAsync("bob", "books", "Кобзрь");
        Assert.Equal(["Кобзар"], OpdsTitles(similar));
        Assert.Equal("Nothing found. Similar books", similar.Root!.Element(Atom + "title")!.Value);

        Assert.Equal(["Cook Robin"], OpdsTitles(await OpdsAsync("bob", "authors", "robin cook")));
        Assert.Equal(["Medical Thrillers"], OpdsTitles(await OpdsAsync("bob", "series", "thrillers medical")));
    }

    [Fact]
    public async Task Search_text_follows_rescans_and_the_migration_builds_the_same()
    {
        app.Write("changing.fb2", "Moving Target", "Olga Before", "Old Cycle", "en");
        await AppFixture.ScanAsync(app.Admin, app.LibraryId);
        Assert.Equal(["Moving Target"], Titles(await BooksAsync(app.Bob, "olga cycle target")));

        app.Write("changing.fb2", "Moving Target: «Second» edition", "Olga Afterwards", null, "en");
        await AppFixture.ScanAsync(app.Admin, app.LibraryId);
        Assert.Single(Titles(await BooksAsync(app.Bob, "afterwards second")));
        Assert.Empty(Titles(await BooksAsync(app.Bob, "target cycle", "&format=fb2")));

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NopdsDbContext>();
        Task<Dictionary<long, string>> Texts() => db.Books.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.SearchText);
        var before = await Texts();
        Assert.Contains(" MOVING TARGET SECOND EDITION AFTERWARDS OLGA", before.Values);
        Assert.Contains(" ДАРЫ ВОЛХВОВ РАССКАЗ О ГЕНРИ", before.Values);

        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("ReadingProgressTimes");
        await migrator.MigrateAsync();
        Assert.Equal(before.OrderBy(t => t.Key), (await Texts()).OrderBy(t => t.Key));
    }

    /// <param name="more">More query parameters.</param>
    private static async Task<JsonElement> BooksAsync(HttpClient client, string? query, string more = "")
    {
        var size = more.Contains("pageSize=") ? "" : "&pageSize=100";
        return await client.GetFromJsonAsync<JsonElement>($"/api/v1/books?total=true&q={Uri.EscapeDataString(query ?? "")}{size}{more}", AppFixture.Json);
    }

    private static string[] Titles(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("title").GetString()!).ToArray();

    private static long[] Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetInt64()).ToArray();

    private async Task<XDocument> OpdsAsync(string user, string what, string terms)
    {
        var client = app.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{user}-pass")));
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var res = await client.GetAsync($"/opds/search/{what}/m/{Uri.EscapeDataString(terms)}/");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return XDocument.Parse(await res.Content.ReadAsStringAsync());
    }

    private static string[] OpdsTitles(XDocument feed) => feed.Root!.Elements(Atom + "entry").Select(e => e.Element(Atom + "title")!.Value).ToArray();
}
