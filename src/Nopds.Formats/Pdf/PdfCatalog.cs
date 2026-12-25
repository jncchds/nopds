using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Nopds.Formats.Pdf;

/// <summary>
/// Finds the document's own XMP packet and language, which PDFium does not offer. Goes from the cross-reference table to the
/// document catalog and reads only those objects. Searching the file for XMP instead would also find the packets of
/// embedded pictures, with their titles and authors. Throws <see cref="FormatException"/> on anything unusual.
/// </summary>
internal sealed class PdfCatalog
{
    private const int MaxSections = 200;
    private const int MaxStream = 16 * 1024 * 1024;
    private const int MaxDepth = 32;
    private static readonly int[] Windows = [4 * 1024, 64 * 1024, 1024 * 1024];

    private readonly PdfSource _source;
    private readonly long _start;
    private readonly List<Section> _sections = [];
    private object? _root;

    private sealed record Name(string Value);

    private sealed record Reference(int Number);

    /// <param name="Offset">In the file, or the object's index in the object stream <paramref name="Container"/>.</param>
    private readonly record struct Entry(long Offset, int? Container);

    private abstract record Section
    {
        /// <summary>False when the section does not list the object; a null entry is a deleted object.</summary>
        public abstract bool TryFind(int number, PdfSource source, out Entry? entry);
    }

    private PdfCatalog(PdfSource source)
    {
        _source = source;
        // Offsets count from the header, which some files have junk in front of.
        _start = Math.Max(0, source.Window(0, 1024).AsSpan().IndexOf("%PDF-"u8));
        ReadSections();
    }

    /// <summary>XMP packet and /Lang of the catalog; either may be null.</summary>
    public static (byte[]? Xmp, string? Lang) Read(PdfSource source)
    {
        var pdf = new PdfCatalog(source);
        if (pdf.Resolve(pdf._root) is not Dictionary<string, object?> root)
        {
            return (null, null);
        }

        var lang = pdf.Resolve(root.GetValueOrDefault("Lang")) is byte[] bytes ? Text(bytes) : null;
        byte[]? xmp = null;
        try
        {
            xmp = root.GetValueOrDefault("Metadata") is Reference metadata ? pdf.StreamOf(metadata.Number).Data : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException)
        {
            // The language is still good.
        }

        return (xmp, lang);
    }

    private static string Text(byte[] bytes) =>
        bytes is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2) : Encoding.Latin1.GetString(bytes);

    // ------------------------------------------------------------------ cross-reference sections, newest first

    private void ReadSections()
    {
        var tailStart = Math.Max(0, _source.Length - 2048);
        var tail = _source.Window(tailStart, 2048);
        var at = tail.AsSpan().LastIndexOf("startxref"u8);
        if (at < 0)
        {
            throw new FormatException("No startxref.");
        }

        var lexer = new Lexer([.. tail.AsSpan(at + 9), (byte)' ']);
        var pending = new Stack<long>([Int(lexer.Value())]);
        var seen = new HashSet<long>();
        while (pending.TryPop(out var offset))
        {
            if (!seen.Add(offset))
            {
                continue;
            }

            if (_sections.Count >= MaxSections)
            {
                throw new FormatException("Too many cross-reference sections.");
            }

            var trailer = ReadSection(_start + offset);
            _root ??= trailer.GetValueOrDefault("Root");
            if (trailer.GetValueOrDefault("Prev") is long previous)
            {
                pending.Push(previous);
            }

            if (trailer.GetValueOrDefault("XRefStm") is long hybrid)
            {
                pending.Push(hybrid);
            }
        }
    }

    private Dictionary<string, object?> ReadSection(long offset)
    {
        var head = new Lexer(_source.Window(offset, 64));
        if (!head.TryKeyword("xref"))
        {
            var (dict, data) = StreamAt(offset, null);
            _sections.Add(StreamSection.Create(dict, data));
            return dict;
        }

        var ranges = new List<(long First, long Count, long Offset)>();
        var position = offset + head.Position;
        while (true)
        {
            var lexer = new Lexer(_source.Window(position, 64));
            if (lexer.TryKeyword("trailer"))
            {
                _sections.Add(new TableSection(ranges));
                return Parse(position + lexer.Position, (ref Lexer l) => l.Value()) as Dictionary<string, object?> ?? throw new FormatException("Bad trailer.");
            }

            var first = Int(lexer.Value());
            var count = Int(lexer.Value());
            lexer.SkipSpace();
            position += lexer.Position;
            if (first < 0 || count < 0 || count > _source.Length / 20 || ranges.Count > 10_000)
            {
                throw new FormatException("Bad cross-reference table.");
            }

            ranges.Add((first, count, position));
            position += count * 20;
        }
    }

    /// <summary>Entries stay in the file and are read one by one: tables of big documents have many megabytes.</summary>
    private sealed record TableSection(List<(long First, long Count, long Offset)> Ranges) : Section
    {
        public override bool TryFind(int number, PdfSource source, out Entry? entry)
        {
            entry = null;
            foreach (var (first, count, offset) in Ranges)
            {
                if (number < first || number >= first + count)
                {
                    continue;
                }

                var line = Encoding.ASCII.GetString(source.Window(offset + (number - first) * 20, 18));
                if (line.Length < 18 || !long.TryParse(line.AsSpan(0, 10), NumberStyles.None, CultureInfo.InvariantCulture, out var at))
                {
                    throw new FormatException("Bad cross-reference entry.");
                }

                entry = line[17] == 'n' ? new Entry(at, null) : null;
                return true;
            }

            return false;
        }
    }

    private sealed record StreamSection(int[] Widths, List<(long First, long Count)> Ranges, byte[] Data) : Section
    {
        public static StreamSection Create(Dictionary<string, object?> dict, byte[] data)
        {
            if (dict.GetValueOrDefault("W") is not List<object?> { Count: 3 } w || w.Any(x => x is not (long and >= 0 and <= 8)))
            {
                throw new FormatException("Bad cross-reference stream.");
            }

            var index = dict.GetValueOrDefault("Index") as List<object?> ?? [0L, dict.GetValueOrDefault("Size")];
            var ranges = new List<(long, long)>();
            for (var i = 0; i + 1 < index.Count; i += 2)
            {
                ranges.Add((Int(index[i]), Int(index[i + 1])));
            }

            return new StreamSection(w.Select(x => (int)(long)x!).ToArray(), ranges, data);
        }

        public override bool TryFind(int number, PdfSource source, out Entry? entry)
        {
            entry = null;
            long row = 0;
            foreach (var (first, count) in Ranges)
            {
                if (number < first || number >= first + count)
                {
                    row += count;
                    continue;
                }

                var at = (row + number - first) * Widths.Sum();
                if (at < 0 || at + Widths.Sum() > Data.Length)
                {
                    return false;
                }

                var fields = new long[3];
                for (var f = 0; f < 3; f++)
                {
                    for (var i = 0; i < Widths[f]; i++)
                    {
                        fields[f] = (fields[f] << 8) | Data[at++];
                    }
                }

                entry = (Widths[0] == 0 ? 1 : fields[0]) switch
                {
                    1 => new Entry(fields[1], null),
                    2 => new Entry(fields[2], (int)Math.Min(fields[1], int.MaxValue)),
                    _ => null,
                };
                return true;
            }

            return false;
        }
    }

    // ------------------------------------------------------------------ objects

    private object? Resolve(object? value, int depth = 0)
    {
        while (value is Reference r)
        {
            if (++depth > 8)
            {
                throw new FormatException("Reference loop.");
            }

            value = Find(r.Number) switch
            {
                null => null,
                { Container: { } container } entry => FromObjectStream(container, r.Number, entry.Offset),
                { } entry => ObjectAt(_start + entry.Offset, r.Number).Value,
            };
        }

        return value;
    }

    private Entry? Find(int number)
    {
        foreach (var section in _sections)
        {
            if (section.TryFind(number, _source, out var entry))
            {
                return entry;
            }
        }

        return null;
    }

    private object? FromObjectStream(int container, int number, long index)
    {
        var (dict, data) = StreamOf(container);
        var first = Int(dict.GetValueOrDefault("First"));
        var count = Int(dict.GetValueOrDefault("N"));
        var header = new Lexer(data);
        for (long i = 0; i < count; i++)
        {
            var id = Int(header.Value());
            var offset = Int(header.Value());
            if (id == number && (i == index || index >= count))
            {
                return first + offset is >= 0 and var at && at < data.Length
                    ? new Lexer([.. data.AsSpan((int)at), (byte)' ']).Value()
                    : throw new FormatException("Bad object stream.");
            }
        }

        return null;
    }

    private (Dictionary<string, object?> Dict, byte[] Data) StreamOf(int number) =>
        Find(number) is { Container: null } entry ? StreamAt(_start + entry.Offset, number) : throw new FormatException("Stream not found.");

    private (Dictionary<string, object?> Dict, byte[] Data) StreamAt(long offset, int? number)
    {
        var (value, dataStart) = ObjectAt(offset, number);
        if (value is not Dictionary<string, object?> dict || dataStart is null)
        {
            throw new FormatException("Not a stream.");
        }

        // A cross-reference stream has a direct length; there is no table yet to look it up.
        var length = Int(Resolve(dict.GetValueOrDefault("Length")));
        if (length is < 0 or > MaxStream)
        {
            throw new FormatException("Stream too long.");
        }

        var data = length == 0 ? [] : _source.Window(dataStart.Value, (int)length);
        var filter = Resolve(dict.GetValueOrDefault("Filter"));
        var parameters = Resolve(dict.GetValueOrDefault("DecodeParms"));
        if (filter is List<object?> { Count: <= 1 } filters)
        {
            filter = Resolve(filters.FirstOrDefault());
            parameters = parameters is List<object?> list ? Resolve(list.FirstOrDefault()) : parameters;
        }

        return filter switch
        {
            null => (dict, data),
            Name { Value: "FlateDecode" or "Fl" } => (dict, Unpredict(Inflate(data), parameters as Dictionary<string, object?>)),
            _ => throw new FormatException("Unsupported stream filter."),
        };
    }

    private static byte[] Inflate(byte[] data)
    {
        using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var result = new MemoryStream();
        var buffer = new byte[16 * 1024];
        for (int n; (n = zlib.Read(buffer)) > 0;)
        {
            result.Write(buffer, 0, n);
            if (result.Length > MaxStream)
            {
                throw new FormatException("Stream too long.");
            }
        }

        return result.ToArray();
    }

    /// <summary>Undoes the PNG predictors cross-reference streams are usually written with.</summary>
    private static byte[] Unpredict(byte[] data, Dictionary<string, object?>? parameters)
    {
        if (parameters?.GetValueOrDefault("Predictor") is not long predictor || predictor <= 1)
        {
            return data;
        }

        var columns = parameters.GetValueOrDefault("Columns") as long? ?? 1;
        if (predictor < 10 || columns is < 1 or > 1024 || (parameters.GetValueOrDefault("Colors") as long? ?? 1) != 1
            || (parameters.GetValueOrDefault("BitsPerComponent") as long? ?? 8) != 8)
        {
            throw new FormatException("Unsupported predictor.");
        }

        var width = (int)columns;
        var rows = data.Length / (width + 1);
        var result = new byte[rows * width];
        for (var r = 0; r < rows; r++)
        {
            var type = data[r * (width + 1)];
            for (var c = 0; c < width; c++)
            {
                int left = c > 0 ? result[r * width + c - 1] : 0;
                int up = r > 0 ? result[(r - 1) * width + c] : 0;
                int corner = c > 0 && r > 0 ? result[(r - 1) * width + c - 1] : 0;
                result[r * width + c] = (byte)(data[r * (width + 1) + 1 + c] + type switch
                {
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, corner),
                    _ => 0,
                });
            }
        }

        return result;
    }

    private static int Paeth(int left, int up, int corner)
    {
        var p = left + up - corner;
        var (a, b, c) = (Math.Abs(p - left), Math.Abs(p - up), Math.Abs(p - corner));
        return a <= b && a <= c ? left : b <= c ? up : corner;
    }

    private (object? Value, long? DataStart) ObjectAt(long offset, int? number) =>
        Parse<(object?, long?)>(offset, (ref Lexer lexer) =>
        {
            var id = Int(lexer.Value());
            Int(lexer.Value());
            if (!lexer.TryKeyword("obj") || (number is not null && id != number))
            {
                throw new FormatException("Object not found.");
            }

            var value = lexer.Value();
            return (value, value is Dictionary<string, object?> && lexer.TryStream() ? offset + lexer.Position : null);
        });

    private delegate T Parser<out T>(ref Lexer lexer);

    /// <summary>Parses at an offset, with more of the file when the first part was not enough.</summary>
    private T Parse<T>(long offset, Parser<T> parse)
    {
        foreach (var size in Windows)
        {
            var lexer = new Lexer(_source.Window(offset, size));
            try
            {
                return parse(ref lexer);
            }
            catch (EndOfStreamException)
            {
            }
        }

        throw new FormatException("Object too long.");
    }

    private static long Int(object? value) => value is long n ? n : throw new FormatException("Number expected.");

    /// <summary>Reads PDF values. Throws <see cref="EndOfStreamException"/> when the data ends inside one.</summary>
    private struct Lexer(byte[] data)
    {
        public int Position { get; private set; }

        private byte Current => Position < data.Length ? data[Position] : throw new EndOfStreamException();

        private static bool IsSpace(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

        private static bool IsDelimiter(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

        public void SkipSpace()
        {
            while (IsSpace(Current) || Current == '%')
            {
                if (data[Position++] == '%')
                {
                    while (Current is not (10 or 13))
                    {
                        Position++;
                    }
                }
            }
        }

        public bool TryKeyword(string word)
        {
            SkipSpace();
            var start = Position;
            foreach (var c in word)
            {
                if (Current != c)
                {
                    Position = start;
                    return false;
                }

                Position++;
            }

            return true;
        }

        /// <summary>"stream" and its line break; the data starts right after.</summary>
        public bool TryStream()
        {
            if (!TryKeyword("stream"))
            {
                return false;
            }

            if (Current == 13)
            {
                Position++;
            }

            if (Current == 10)
            {
                Position++;
            }

            return true;
        }

        public object? Value(int depth = 0)
        {
            if (depth > MaxDepth)
            {
                throw new FormatException("Nested too deeply.");
            }

            SkipSpace();
            switch (Current)
            {
                case (byte)'/':
                    return new Name(ReadName());
                case (byte)'(':
                    return ReadString();
                case (byte)'[':
                    Position++;
                    var list = new List<object?>();
                    while (!TryKeyword("]"))
                    {
                        list.Add(Value(depth + 1));
                    }

                    return list;
                case (byte)'<':
                    Position++;
                    if (Current != '<')
                    {
                        return ReadHex();
                    }

                    Position++;
                    var dict = new Dictionary<string, object?>();
                    while (!TryKeyword(">>"))
                    {
                        if (Current != '/')
                        {
                            throw new FormatException("Bad dictionary.");
                        }

                        var key = ReadName();
                        dict[key] = Value(depth + 1);
                    }

                    return dict;
            }

            var word = ReadWord();
            if (long.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
            {
                return number is >= 0 and <= int.MaxValue && TryReference() ? new Reference((int)number) : number;
            }

            return word switch
            {
                "true" => true,
                "false" => false,
                "null" => null,
                _ => double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) ? real : throw new FormatException("Unexpected data."),
            };
        }

        /// <summary>The "0 R" after an object number.</summary>
        private bool TryReference()
        {
            var start = Position;
            var at = start;
            while (at < data.Length && IsSpace(data[at]))
            {
                at++;
            }

            var digits = at;
            while (at < data.Length && data[at] is >= (byte)'0' and <= (byte)'9')
            {
                at++;
            }

            if (at == digits && at < data.Length)
            {
                return false;
            }

            while (at < data.Length && IsSpace(data[at]))
            {
                at++;
            }

            if (at + 1 >= data.Length)
            {
                throw new EndOfStreamException();
            }

            if (data[at] != 'R' || !(IsSpace(data[at + 1]) || IsDelimiter(data[at + 1])))
            {
                return false;
            }

            Position = at + 1;
            return true;
        }

        private string ReadWord()
        {
            var start = Position;
            while (!IsSpace(Current) && !IsDelimiter(Current))
            {
                Position++;
            }

            return Position > start ? Encoding.Latin1.GetString(data, start, Position - start) : throw new FormatException("Unexpected data.");
        }

        private string ReadName()
        {
            Position++;
            var name = new StringBuilder();
            while (!IsSpace(Current) && !IsDelimiter(Current))
            {
                var b = data[Position++];
                if (b == '#' && Position + 1 < data.Length && char.IsAsciiHexDigit((char)data[Position]) && char.IsAsciiHexDigit((char)data[Position + 1]))
                {
                    b = Convert.ToByte(Encoding.ASCII.GetString(data, Position, 2), 16);
                    Position += 2;
                }

                name.Append((char)b);
            }

            return name.ToString();
        }

        private byte[] ReadHex()
        {
            var digits = new StringBuilder();
            while (Current != '>')
            {
                if (char.IsAsciiHexDigit((char)Current))
                {
                    digits.Append((char)Current);
                }

                Position++;
            }

            Position++;
            return Convert.FromHexString(digits.Length % 2 == 0 ? digits.ToString() : digits.Append('0').ToString());
        }

        private byte[] ReadString()
        {
            Position++;
            var result = new List<byte>();
            for (var open = 1; ;)
            {
                var b = Current;
                Position++;
                switch (b)
                {
                    case (byte)'(':
                        open++;
                        break;
                    case (byte)')' when --open == 0:
                        return [.. result];
                    case (byte)'\\':
                        ReadEscape(result);
                        continue;
                }

                result.Add(b);
            }
        }

        private void ReadEscape(List<byte> result)
        {
            var b = Current;
            Position++;
            if (b is >= (byte)'0' and <= (byte)'7')
            {
                var code = b - '0';
                for (var i = 0; i < 2 && Current is >= (byte)'0' and <= (byte)'7'; i++)
                {
                    code = code * 8 + data[Position++] - '0';
                }

                result.Add((byte)code);
                return;
            }

            if (b == 13)
            {
                if (Current == 10)
                {
                    Position++;
                }

                return;
            }

            if (b != 10)
            {
                result.Add(b switch { (byte)'n' => 10, (byte)'r' => 13, (byte)'t' => 9, (byte)'b' => 8, (byte)'f' => 12, _ => b });
            }
        }
    }
}
