using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Nopds.Domain.Entities;
using Nopds.Formats;
using Nopds.Formats.Parsers;

namespace Nopds.Conversion.Epub;

/// <summary>
/// Puts catalog edits into a copy of an EPUB, for external converters that take the metadata from the file they are given.
/// </summary>
internal static class EpubMetadata
{
    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";

    /// <summary>The EPUB with the fields in <see cref="BookMetadata.Edited"/> replaced; the input itself when it has no usable package document.</summary>
    public static byte[] Apply(byte[] epub, BookMetadata meta)
    {
        if (meta.Edited == EditedFields.None)
        {
            return epub;
        }

        try
        {
            using var ms = new MemoryStream();
            ms.Write(epub);
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
            {
                var path = EpubParser.FindOpf(zip);
                var entry = path is null ? null : zip.GetEntry(path);
                if (entry is null)
                {
                    return epub;
                }

                XDocument opf;
                using (var s = entry.Open())
                using (var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null }))
                {
                    opf = XDocument.Load(reader);
                }

                if (opf.Root?.Element(Opf + "metadata") is not { } metadata)
                {
                    return epub;
                }

                Edit(metadata, meta);
                if (meta.Edited.HasFlag(EditedFields.Cover))
                {
                    SetCover(zip, opf.Root, metadata, path!, meta.Cover);
                }

                entry.Delete();
                using var target = zip.CreateEntry(path!, CompressionLevel.Optimal).Open();
                using var writer = XmlWriter.Create(target, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
                opf.Save(writer);
            }

            return ms.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException)
        {
            return epub;
        }
    }

    private static void Edit(XElement metadata, BookMetadata meta)
    {
        void Set(EditedFields field, string name, IEnumerable<string?> values)
        {
            if (meta.Edited.HasFlag(field))
            {
                Remove(metadata, metadata.Elements(Dc + name).ToList());
                metadata.Add(values.Where(v => !string.IsNullOrEmpty(v)).Select(v => new XElement(Dc + name, v)));
            }
        }

        Set(EditedFields.Title, "title", [meta.Title]);
        Set(EditedFields.Lang, "language", [string.IsNullOrEmpty(meta.Lang) ? "und" : meta.Lang]);
        Set(EditedFields.DocDate, "date", [meta.DocDate]);
        Set(EditedFields.Annotation, "description", [meta.Annotation]);
        Set(EditedFields.Genres, "subject", meta.Genres);

        if (meta.Edited.HasFlag(EditedFields.Authors))
        {
            // Translators and illustrators stay.
            Remove(metadata, metadata.Elements(Dc + "creator").Where(c => (c.Attribute(Opf + "role")?.Value ?? RefinedRole(metadata, c)) is null or "aut").ToList());
            for (var i = 0; i < meta.Authors.Count; i++)
            {
                var id = $"nopds-author{i + 1}";
                metadata.Add(new XElement(Dc + "creator", new XAttribute("id", id), EpubWriter.DisplayName(meta.Authors[i])));
                metadata.Add(Refines(id, "file-as", meta.Authors[i]));
                metadata.Add(Refines(id, "role", "aut"));
            }
        }

        if (meta.Edited.HasFlag(EditedFields.Series))
        {
            metadata.Elements(Opf + "meta").Where(m => m.Attribute("name")?.Value is "calibre:series" or "calibre:series_index").Remove();
            Remove(metadata, metadata.Elements(Opf + "meta").Where(m => m.Attribute("property")?.Value == "belongs-to-collection").ToList());
            if (meta.Series.FirstOrDefault() is { } series)
            {
                metadata.Add(new XElement(Opf + "meta", new XAttribute("name", "calibre:series"), new XAttribute("content", series.Name)));
                metadata.Add(new XElement(Opf + "meta", new XAttribute("name", "calibre:series_index"), new XAttribute("content", series.Number)));
            }
        }
    }

    private static void SetCover(ZipArchive zip, XElement package, XElement metadata, string opfPath, CoverImage? cover)
    {
        // The old image stays in the book, only no longer as its cover: pages may show it.
        metadata.Elements(Opf + "meta").Where(m => m.Attribute("name")?.Value == "cover").Remove();
        var manifest = package.Element(Opf + "manifest");
        foreach (var item in manifest?.Elements(Opf + "item") ?? [])
        {
            var properties = (item.Attribute("properties")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "cover-image").ToList();
            item.SetAttributeValue("properties", properties.Count == 0 ? null : string.Join(' ', properties));
        }

        if (cover is null || manifest is null)
        {
            return;
        }

        const string file = "nopds-cover.jpg";
        using (var image = zip.CreateEntry(EpubParser.ResolvePath(opfPath, file), CompressionLevel.NoCompression).Open())
        {
            image.Write(cover.Data);
        }

        manifest.Add(new XElement(Opf + "item", new XAttribute("id", "nopds-cover"), new XAttribute("href", file),
            new XAttribute("media-type", cover.MediaType), new XAttribute("properties", "cover-image")));
        metadata.Add(new XElement(Opf + "meta", new XAttribute("name", "cover"), new XAttribute("content", "nopds-cover")));
    }

    private static XElement Refines(string id, string property, string value) =>
        new(Opf + "meta", new XAttribute("refines", "#" + id), new XAttribute("property", property), value);

    private static string? RefinedRole(XElement metadata, XElement creator) =>
        creator.Attribute("id")?.Value is { } id
            ? metadata.Elements(Opf + "meta").FirstOrDefault(m => m.Attribute("refines")?.Value == "#" + id && m.Attribute("property")?.Value == "role")?.Value
            : null;

    /// <summary>Removes elements together with the EPUB 3 details that refer to them.</summary>
    private static void Remove(XElement metadata, List<XElement> elements)
    {
        var ids = elements.Select(e => e.Attribute("id")?.Value).OfType<string>().Select(id => "#" + id).ToHashSet();
        elements.ForEach(e => e.Remove());
        metadata.Elements(Opf + "meta").Where(m => m.Attribute("refines")?.Value is { } r && ids.Contains(r)).Remove();
    }
}
