using System.Diagnostics;
using System.Text;
using Nopds.Domain.Entities;
using Nopds.Formats;
using Nopds.Formats.Covers;
using Nopds.Formats.Pdf;
using SkiaSharp;

namespace Nopds.Tests.Formats;

public class PdfParserTests
{
    private readonly BookParsers _parsers = BookParsers.CreateDefault();

    private BookMetadata Parse(byte[] pdf, string fileName = "my_file.pdf") => _parsers.Parse(new MemoryStream(pdf), fileName);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Xmp_comes_before_the_document_information(bool compressed)
    {
        var meta = Parse(new PdfFile
        {
            Compressed = compressed,
            Lang = "de-DE",
            Info = { ["Title"] = "Old title", ["Author"] = "Somebody Else", ["CreationDate"] = "D:19990101000000Z" },
            PictureXmp = PdfFile.XmpOf("<dc:title><rdf:Alt><rdf:li xml:lang='x-default'>Figure 1</rdf:li></rdf:Alt></dc:title>"),
            Xmp = PdfFile.XmpOf("""
                <dc:title><rdf:Alt><rdf:li xml:lang="de">Die Verwandlung</rdf:li><rdf:li xml:lang="x-default">The Metamorphosis</rdf:li></rdf:Alt></dc:title>
                <dc:creator><rdf:Seq><rdf:li>Franz Kafka</rdf:li><rdf:li>Doe, Jane</rdf:li></rdf:Seq></dc:creator>
                <dc:subject><rdf:Bag><rdf:li>Prose_Classic</rdf:li></rdf:Bag></dc:subject>
                <dc:description><rdf:Alt><rdf:li xml:lang="x-default">A story.</rdf:li></rdf:Alt></dc:description>
                <xmp:CreateDate>2015-03-01T10:00:00Z</xmp:CreateDate>
                """),
        }.Build());

        Assert.Equal("The Metamorphosis", meta.Title);
        Assert.Equal(["Kafka Franz", "Doe Jane"], meta.Authors);
        Assert.Equal(["prose_classic"], meta.Genres);
        Assert.Equal("A story.", meta.Annotation);
        Assert.Equal("2015", meta.DocDate);
        Assert.Equal("de", meta.Lang);
    }

    [Fact]
    public void Document_information_alone_is_enough()
    {
        var meta = Parse(new PdfFile
        {
            Info = { ["Title"] = " Кобзар\0 ", ["Author"] = "Шевченко Т. Г.; Іван Франко", ["Subject"] = "Вірші", ["CreationDate"] = "D:20100512093000+03'00'" },
            Lang = "en-US",
        }.Build());

        Assert.Equal("Кобзар", meta.Title);
        Assert.Equal(["Шевченко Т. Г", "Франко Іван"], meta.Authors);
        Assert.Equal("Вірші", meta.Annotation);
        Assert.Equal("2010", meta.DocDate);
        Assert.Null(meta.Lang);
    }

    [Fact]
    public void Cyrillic_stored_in_the_wrong_encoding_is_repaired() =>
        Assert.Equal("Тіні забутих предків", Parse(new PdfFile { RawTitle = Encoding.GetEncoding(1251).GetBytes("Тіні забутих предків") }.Build()).Title);

    [Fact]
    public void Without_metadata_the_file_name_is_the_title()
    {
        var meta = Parse(new PdfFile().Build());
        Assert.Equal("my file", meta.Title);
        Assert.Empty(meta.Authors);
        Assert.Null(meta.DocDate);
    }

    [Theory]
    [InlineData("Microsoft Word - doc1.docx")]
    [InlineData("untitled")]
    [InlineData("Без имени-1")]
    [InlineData("Документ1")]
    [InlineData("PowerPoint Presentation")]
    [InlineData("Scan_20200131.pdf")]
    [InlineData("Scanned Document")]
    [InlineData("CamScanner 01-02-2020 10.11")]
    [InlineData("SKM_C224e19010112340")]
    [InlineData("978-5-17-080115-2")]
    [InlineData("kniga_1_final")]
    [InlineData(@"C:\Users\me\book")]
    [InlineData("layout.indd")]
    [InlineData("?????? ????")]
    [InlineData("...")]
    [InlineData("")]
    public void Junk_titles_are_dropped(string title) => Assert.Null(PdfText.Title(title));

    [Theory]
    [InlineData("1984")]
    [InlineData("Untitled Stories")]
    [InlineData("Microsoft Excel 2019 Bible")]
    [InlineData("Printing with Python")]
    [InlineData("The Book of Disquiet")]
    [InlineData("Scan Artist")]
    [InlineData("Документы эпохи")]
    [InlineData("Éloge de l’ombre")]
    [InlineData("Who?")]
    public void Real_titles_are_kept(string title) => Assert.Equal(title, PdfText.Title(title));

    [Theory]
    [InlineData("Administrator", "")]
    [InlineData("jsmith", "")]
    [InlineData("User1", "")]
    [InlineData("Пользователь Windows", "")]
    [InlineData("me@example.com", "")]
    [InlineData("Microsoft Corporation", "")]
    [InlineData("HP Lovecraft", "HP Lovecraft")]
    [InlineData("Jane Doe, John Smith", "Jane Doe|John Smith")]
    [InlineData("Doe, Jane", "Doe, Jane")]
    [InlineData("Jane Doe and John Smith", "Jane Doe|John Smith")]
    [InlineData("Иванов И.И., Петров П.П.", "Иванов, И.И.|Петров, П.П.")]
    public void Authors_are_split_and_login_names_dropped(string value, string expected) =>
        Assert.Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries), PdfText.Authors([value]));

    [Fact]
    public void Encrypted_files_are_read_when_they_need_no_password()
    {
        using var open = TestFiles.Open("encrypted-open.pdf");
        var meta = _parsers.Parse(open, "a.pdf");
        Assert.Equal("Protected Title", meta.Title);
        Assert.Equal(["Reader Ann"], meta.Authors);
        Assert.NotNull(_parsers.Parse(open, "a.pdf", includeCover: true).Cover);

        using var locked = TestFiles.Open("encrypted-locked.pdf");
        Assert.Equal("some book", _parsers.Parse(locked, "some_book.pdf").Title);
        Assert.Null(_parsers.Parse(locked, "some_book.pdf", includeCover: true).Cover);
    }

    [Fact]
    public void Broken_files_fall_back_to_the_file_name()
    {
        var good = new PdfFile { Info = { ["Title"] = "Good" }, Xmp = PdfFile.XmpOf("<dc:title>Good</dc:title>"), Compressed = true }.Build();
        for (var length = 0; length < good.Length; length += 7)
        {
            Assert.NotNull(Parse(good[..length]).Title);
        }

        // Every byte pattern has to end in a title, never in an exception.
        var random = new Random(7);
        for (var i = 0; i < 300; i++)
        {
            var bad = good.ToArray();
            for (var n = 0; n < 5; n++)
            {
                bad[random.Next(bad.Length)] = (byte)random.Next(256);
            }

            Assert.NotNull(Parse(bad).Title);
        }

        Assert.Equal("my file", Parse("not a pdf"u8.ToArray()).Title);
        Assert.Null(_parsers.Parse(new MemoryStream(good[..(good.Length / 2)]), "a.pdf", includeCover: true).Cover);
    }

    [Fact]
    public void Big_files_are_not_read_whole()
    {
        var pdf = new PdfFile { Info = { ["Title"] = "Big" }, Padding = 12_000_000, Pages = 50 }.Build();
        var stream = new CountingStream(pdf);
        Assert.Equal("Big", _parsers.Parse(stream, "big.pdf").Title);
        Assert.NotNull(_parsers.Parse(stream, "big.pdf", includeCover: true).Cover);
        Assert.InRange(stream.BytesRead, 1, 1_000_000);
    }

    [Fact]
    public void Limits_stop_the_repair_of_a_broken_file()
    {
        var broken = new PdfFile { Info = { ["Title"] = "Lost" }, Padding = 12_000_000 }.Build()[..^200];
        var stream = new CountingStream(broken);
        var watch = Stopwatch.StartNew();
        Assert.Null(Pdfium.ReadInfo(stream, 1_000_000, TimeSpan.FromSeconds(5), "Title"));
        Assert.InRange(stream.BytesRead, 1, 1_000_000);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
        Assert.Null(Pdfium.ReadInfo(new MemoryStream(broken), long.MaxValue, TimeSpan.FromMilliseconds(-1), "Title"));
    }

    [Fact]
    public void A_failing_disk_is_an_error_not_a_book_without_metadata() =>
        Assert.Throws<IOException>(() => _parsers.Parse(new CountingStream(new PdfFile().Build(), failAfter: 100), "a.pdf"));

    [Fact]
    public async Task Cover_is_page_one()
    {
        var root = Directory.CreateTempSubdirectory("nopds-pdf-").FullName;
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(root, "a.pdf"), new PdfFile { Pages = 3 }.Build());
            await File.WriteAllBytesAsync(Path.Combine(root, "b.pdf"), new byte[500]);
            var library = new Library { Name = "x", RootPath = root };
            Book Book(long id, string name) => new() { Id = id, RelPath = name, FileName = name, Format = "pdf", Title = name, SearchTitle = name, FileSize = 1 };
            var covers = new CoverService(Path.Combine(root, "cache"), _parsers);

            // Before this version PDFs had no cover, and that was remembered.
            var shard = Directory.CreateDirectory(Path.Combine(root, "cache", "covers", "01")).FullName;
            await File.WriteAllBytesAsync(Path.Combine(shard, "1_1.none"), []);

            var cover = await covers.GetCoverAsync(library, Book(1, "a.pdf"));
            Assert.Equal("image/jpeg", cover!.MediaType);
            using var picture = SKBitmap.Decode(cover.Path);
            Assert.Equal((800, 1067), (picture.Width, picture.Height));
            var pixel = picture.GetPixel(400, 500);
            Assert.True(pixel is { Red: > 240, Green: < 15, Blue: < 15 }, pixel.ToString());
            Assert.Equal("image/webp", (await covers.GetThumbnailAsync(library, Book(1, "a.pdf")))!.MediaType);
            Assert.Null(await covers.GetCoverAsync(library, Book(2, "b.pdf")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Pdfium_is_safe_to_use_from_many_threads()
    {
        var pdf = new PdfFile { Info = { ["Title"] = "Shared" }, Pages = 2 }.Build();
        Parallel.For(0, 40, i =>
        {
            var meta = _parsers.Parse(new MemoryStream(pdf), "a.pdf", includeCover: i % 2 == 0);
            Assert.True(i % 2 == 0 ? meta.Cover is not null : meta.Title == "Shared");
        });
    }

    private sealed class CountingStream(byte[] data, long failAfter = long.MaxValue) : MemoryStream(data, 0, data.Length, writable: false, publiclyVisible: true)
    {
        public long BytesRead { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            var n = (int)Math.Min(buffer.Length, Length - Position);
            GetBuffer().AsSpan((int)Position, n).CopyTo(buffer);
            Position += n;
            BytesRead += n;
            return BytesRead > failAfter ? throw new IOException("Disk failure") : n;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    }
}
