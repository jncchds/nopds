using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Nopds.Tests;

/// <summary>Builds small PDF files. Page 1 is red, so a rendered cover can be told from an empty one.</summary>
internal sealed class PdfFile
{
    /// <summary>Document information, written as UTF-16; for other encodings use <see cref="RawTitle"/>.</summary>
    public Dictionary<string, string> Info { get; } = [];

    public byte[]? RawTitle { get; init; }
    public string? Xmp { get; init; }
    public string? Lang { get; init; }
    public int Pages { get; init; } = 1;

    /// <summary>Cross-reference stream and compressed objects (PDF 1.5) instead of a table.</summary>
    public bool Compressed { get; init; }

    /// <summary>XMP of a picture inside the document, before the document's own.</summary>
    public string? PictureXmp { get; init; }

    /// <summary>Bytes no page needs, to make the file big.</summary>
    public int Padding { get; init; }

    public static string XmpOf(string properties) => $"""
        <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:xmp="http://ns.adobe.com/xap/1.0/">{properties}</rdf:Description>
        </rdf:RDF></x:xmpmeta><?xpacket end="w"?>
        """;

    public byte[] Build()
    {
        var objects = new List<(byte[] Body, bool Stream)>();
        int Add(string body)
        {
            objects.Add((Encoding.Latin1.GetBytes(body), false));
            return objects.Count;
        }

        int AddStream(string dictionary, byte[] data)
        {
            objects.Add(([.. Encoding.Latin1.GetBytes($"<<{dictionary}/Length {data.Length}>>\nstream\n"), .. data, .. "\nendstream"u8], true));
            return objects.Count;
        }

        // Objects 1 and 2 are the catalog and the page tree; they refer to the ones that follow.
        Add("");
        Add("");
        if (PictureXmp is not null)
        {
            AddStream("/Type/Metadata/Subtype/XML", Encoding.UTF8.GetBytes(PictureXmp));
        }

        if (Padding > 0)
        {
            var padding = new byte[Padding];
            new Random(1).NextBytes(padding);
            AddStream("", padding);
        }

        var pages = new List<int>();
        for (var i = 0; i < Pages; i++)
        {
            var content = AddStream("", Encoding.ASCII.GetBytes(i == 0 ? "1 0 0 rg 0 0 300 400 re f" : "0 0 1 rg 50 50 100 100 re f"));
            pages.Add(Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 400]/Resources<<>>/Contents {content} 0 R>>"));
        }

        var xmp = Xmp is null ? "" : $"/Metadata {AddStream("/Type/Metadata/Subtype/XML", Encoding.UTF8.GetBytes(Xmp))} 0 R";
        objects[0] = (Encoding.Latin1.GetBytes($"<</Type/Catalog/Pages 2 0 R{xmp}{(Lang is null ? "" : $"/Lang({Lang})")}>>"), false);
        objects[1] = (Encoding.Latin1.GetBytes($"<</Type/Pages/Count {Pages}/Kids[{string.Join(' ', pages.Select(p => $"{p} 0 R"))}]>>"), false);
        var info = string.Concat(Info.Select(kv => $"/{kv.Key}<FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(kv.Value))}>"))
                   + (RawTitle is null ? "" : $"/Title<{Convert.ToHexString(RawTitle)}>");
        var trailer = $"/Root 1 0 R/Info {Add($"<<{info}>>")} 0 R";
        return Compressed ? WriteCompressed(objects, trailer) : WriteTable(objects, trailer);
    }

    private static byte[] WriteTable(List<(byte[] Body, bool Stream)> objects, string trailer)
    {
        using var file = new MemoryStream();
        file.Write("%PDF-1.4\n"u8);
        var table = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        for (var i = 0; i < objects.Count; i++)
        {
            table.Append(CultureInfo.InvariantCulture, $"{file.Position:D10} 00000 n \n");
            WriteObject(file, i + 1, objects[i].Body);
        }

        var start = file.Position;
        file.Write(Encoding.ASCII.GetBytes($"{table}trailer\n<</Size {objects.Count + 1}{trailer}>>\nstartxref\n{start}\n%%EOF"));
        return file.ToArray();
    }

    private static byte[] WriteCompressed(List<(byte[] Body, bool Stream)> objects, string trailer)
    {
        using var file = new MemoryStream();
        file.Write("%PDF-1.5\n"u8);
        var (container, table) = (objects.Count + 1, objects.Count + 2);
        var rows = new byte[table + 1][];
        rows[0] = [0, 0, 0, 0, 0];
        var (header, bodies, index) = (new StringBuilder(), new MemoryStream(), 0);
        for (var i = 0; i < objects.Count; i++)
        {
            if (objects[i].Stream)
            {
                rows[i + 1] = Row(1, file.Position, 0);
                WriteObject(file, i + 1, objects[i].Body);
                continue;
            }

            rows[i + 1] = Row(2, container, index++);
            header.Append(CultureInfo.InvariantCulture, $"{i + 1} {bodies.Position} ");
            bodies.Write(objects[i].Body);
            bodies.WriteByte((byte)' ');
        }

        rows[container] = Row(1, file.Position, 0);
        var packed = Deflate([.. Encoding.ASCII.GetBytes(header.ToString()), .. bodies.ToArray()]);
        WriteObject(file, container, [.. Encoding.ASCII.GetBytes($"<</Type/ObjStm/N {index}/First {header.Length}/Filter/FlateDecode/Length {packed.Length}>>\nstream\n"), .. packed, .. "\nendstream"u8]);

        // Rows are stored with the "up" predictor, as most programs do.
        var start = file.Position;
        rows[table] = Row(1, start, 0);
        var predicted = rows.SelectMany((row, r) => new byte[] { 2 }.Concat(row.Select((b, c) => (byte)(b - (r == 0 ? 0 : rows[r - 1][c]))))).ToArray();
        packed = Deflate(predicted);
        WriteObject(file, table, [.. Encoding.ASCII.GetBytes($"<</Type/XRef/Size {table + 1}/W[1 3 1]{trailer}/Filter/FlateDecode/DecodeParms<</Predictor 12/Columns 5>>/Length {packed.Length}>>\nstream\n"), .. packed, .. "\nendstream"u8]);
        file.Write(Encoding.ASCII.GetBytes($"startxref\n{start}\n%%EOF"));
        return file.ToArray();
    }

    private static byte[] Row(byte type, long value, int last) => [type, (byte)(value >> 16), (byte)(value >> 8), (byte)value, (byte)last];

    private static void WriteObject(Stream file, int number, byte[] body)
    {
        file.Write(Encoding.ASCII.GetBytes($"{number} 0 obj\n"));
        file.Write(body);
        file.Write("\nendobj\n"u8);
    }

    private static byte[] Deflate(byte[] data)
    {
        using var result = new MemoryStream();
        using (var zlib = new ZLibStream(result, CompressionMode.Compress))
        {
            zlib.Write(data);
        }

        return result.ToArray();
    }
}
