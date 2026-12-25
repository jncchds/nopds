using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Nopds.Formats.Pdf;

/// <summary>The Dublin Core values of an XMP packet.</summary>
internal sealed record XmpPacket(
    string? Title, IReadOnlyList<string> Creators, IReadOnlyList<string> Subjects, string? Description, string? Language, string? Date)
{
    private const int MaxCharacters = 4 * 1024 * 1024;

    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";

    /// <summary>Null when the packet is not readable XML.</summary>
    public static XmpPacket? Parse(byte[] packet)
    {
        XElement? rdf;
        try
        {
            // The XML reader detects the encoding. Packets are padded with white space, some also with zeros.
            var length = packet.Length;
            while (length > 0 && packet[length - 1] == 0)
            {
                length--;
            }

            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxCharacters };
            using var reader = XmlReader.Create(new MemoryStream(packet, 0, length), settings);
            var document = XDocument.Load(reader);
            rdf = document.Descendants(Rdf + "RDF").FirstOrDefault();
        }
        catch (Exception ex) when (ex is XmlException or DecoderFallbackException or ArgumentException)
        {
            return null;
        }

        if (rdf is null)
        {
            return null;
        }

        return new XmpPacket(
            Values(rdf, Dc + "title").FirstOrDefault(), Values(rdf, Dc + "creator"), Values(rdf, Dc + "subject"),
            Values(rdf, Dc + "description").FirstOrDefault(), Values(rdf, Dc + "language").FirstOrDefault(),
            Values(rdf, Dc + "date").FirstOrDefault() ?? Values(rdf, Xmp + "CreateDate").FirstOrDefault());
    }

    /// <summary>A property as an array (the default language first), an element or an attribute.</summary>
    private static List<string> Values(XElement rdf, XName name)
    {
        foreach (var description in rdf.Elements(Rdf + "Description"))
        {
            if (description.Element(name) is { } element)
            {
                var items = element.Descendants(Rdf + "li").ToList();
                var values = items.Count == 0
                    ? [element.Value]
                    : items.OrderBy(i => i.Attribute(XNamespace.Xml + "lang")?.Value == "x-default" ? 0 : 1).Select(i => i.Value);
                return values.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            }

            if (description.Attribute(name) is { } attribute && !string.IsNullOrWhiteSpace(attribute.Value))
            {
                return [attribute.Value];
            }
        }

        return [];
    }
}
