using System.Text;
using System.Text.RegularExpressions;

namespace Nopds.Formats.Pdf;

/// <summary>
/// Sorts out PDF metadata: programs fill it with file names, "untitled", login and scanner names, or Cyrillic
/// text in the wrong encoding. A wrong title is worse than the file name, so doubtful values are dropped.
/// </summary>
internal static partial class PdfText
{
    private const int MaxTitle = 400;
    private const int MaxAuthor = 80;
    private const int MaxAuthors = 20;

    /// <summary>One line without control characters, with misread Cyrillic repaired; null when nothing is left.</summary>
    public static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = SpaceRegex().Replace(FixCyrillic(value), " ").Trim();
        return text.Length > 0 && text.Any(char.IsLetterOrDigit) ? text : null;
    }

    public static string? Title(string? value) =>
        Clean(value) is { Length: <= MaxTitle } title && !IsUnreadable(title) && !JunkTitleRegex().IsMatch(title) && !IsIdentifier(title) ? title : null;

    /// <summary>The names in an author value, each in a form <see cref="Parsers.DocumentMeta.AddAuthors"/> understands.</summary>
    public static IEnumerable<string> Authors(IEnumerable<string?> values)
    {
        return values.SelectMany(v => v is null ? [] : Split(FixCyrillic(v))).Select(Clean).OfType<string>()
            .Where(n => n.Length <= MaxAuthor && !IsUnreadable(n) && !JunkAuthorRegex().IsMatch(n) && !n.Any(char.IsDigit) && !IsLogin(n))
            .Select(LastNameFirst).Distinct().Take(MaxAuthors);
    }

    /// <summary>"en-US" → "en"; null for anything that is not a language tag, or cannot be the language of the title.</summary>
    public static string? Language(string? value, string? title)
    {
        var tag = Parsers.DocumentMeta.Language(value);
        if (tag is null || !LanguageRegex().IsMatch(tag))
        {
            return null;
        }

        // Programs write their own default, English, whatever the text.
        return tag == "en" && title is not null && title.Count(IsCyrillic) > title.Count(char.IsLetter) / 2 ? null : tag;
    }

    /// <summary>Year of "D:20100512…" or "2010-05-12".</summary>
    public static string? Year(string? date) => date is null ? null : Parsers.DocumentMeta.Year(date.StartsWith("D:", StringComparison.Ordinal) ? date[2..] : date);

    // ------------------------------------------------------------------ text

    /// <summary>Windows-1251 text that was stored without saying so: "Êîáçàð" → "Кобзар".</summary>
    private static string FixCyrillic(string value)
    {
        var letters = value.Count(char.IsLetter);
        var high = value.Count(c => c is >= 'À' and <= 'ÿ');
        return high < 3 || high < letters * 0.7 || value.Any(c => c > 'ÿ' && char.IsLetter(c))
            ? value
            : string.Concat(value.Select(c => c is >= '\u00a0' and <= 'ÿ' ? Encoding.GetEncoding(1251).GetString([(byte)c]) : c.ToString()));
    }

    /// <summary>Mostly question marks or replacement characters: the text was lost.</summary>
    private static bool IsUnreadable(string value) => value.Count(c => c is '?' or '\ufffd') > value.Count(char.IsLetterOrDigit) / 2;

    /// <summary>One "word" with underscores or many digits: a file name, an ISBN, a scan number.</summary>
    private static bool IsIdentifier(string title) => !title.Contains(' ') && (title.Contains('_') || title.Count(char.IsDigit) > 4);

    private static bool IsCyrillic(char c) => c is >= 'Ѐ' and <= 'ԯ';

    // ------------------------------------------------------------------ authors

    private static bool IsLogin(string name) => !name.Contains(' ') && !name.Any(char.IsUpper) && name.All(c => char.IsLower(c) || !char.IsLetter(c));

    private static IEnumerable<string> Split(string value)
    {
        foreach (var part in AuthorSeparatorRegex().Split(value))
        {
            // "Jane Doe, John Smith" are two names, "Doe, Jane" is one.
            var names = part.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (names.Length > 1 && names.All(n => n.Contains(' ')))
            {
                foreach (var name in names)
                {
                    yield return name;
                }
            }
            else
            {
                yield return part;
            }
        }
    }

    /// <summary>"Шевченко Т. Г." already starts with the last name; the comma says so.</summary>
    private static string LastNameFirst(string name)
    {
        var match = InitialsLastRegex().Match(name);
        return match.Success ? $"{match.Groups[1].Value}, {match.Groups[2].Value}" : name;
    }

    [GeneratedRegex(@"[\s\p{Cc}\p{Cf}]+")]
    private static partial Regex SpaceRegex();

    [GeneratedRegex(@"\A[a-z]{2,3}\z")]
    private static partial Regex LanguageRegex();

    [GeneratedRegex(@"[;&\r\n]|\s+(?:and|und|та|і|и|oraz)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthorSeparatorRegex();

    [GeneratedRegex(@"\A(\p{Lu}[\p{L}’'ʼ-]+) ((?:\p{Lu}\.[ -]?){1,3})\z")]
    private static partial Regex InitialsLastRegex();

    [GeneratedRegex("""
        \A(?:
            (?:microsoft\ (?:office\ )?)?(?:word|power\ ?point|excel|publisher|coreldraw)\ -\ .*
          | (?:adobe\ photoshop\ pdf|quarkxpress\W.*:.*|adobe\ scan\b.*)
          | (?:untitled|unnamed|noname|no\ (?:name|title)|unknown|none|null|title|new|test|default|blank|без\ (?:имени|названия|назви|імені)|безымянный|название|назва
              |unbenannt|ohne\ titel|titel|bez\ (?:nazwy|tytułu)|tytuł)\W*\d*\W*
          | (?:new\ |новый\ |новий\ )?(?:document|документ|dokument|doc|presentation|презентация|презентація|prezentacja|präsentation|slide|слайд|book|книга|layout|макет
              |page|image|img|picture|file|pdf|fax|sheet|лист|аркуш|cover|обложка|обкладинка)[\s\d()._№#-]*
          | (?:powerpoint\ presentation|презентация\ powerpoint|презентація\ powerpoint|powerpoint-präsentation|prezentacja\ programu\ powerpoint)
          | (?:scan(?:ned|ner)?|скан)(?:[\s\d_:.,()-]*|\ (?:document|image|doc|by|with|from|to|документ)\b.*)
          | (?:camscanner|scansnap|epson\ scan|hp\ scan|naps2|vuescan|abbyy|finereader|xerox|konica|kyocera|canon\ (?:ir|mf|scan)|skm_|skmbt|doc\d{4}).*
          | (?:https?://|www\.|file:|[a-z]:[\\/]|[\\/]).*
          | .*\\.*
          | .*\.(?:docx?|rtf|odt|pdf|txt|html?|xlsx?|pptx?|indd|indb|qx[dp]|p65|pmd|pm[56]|tex|dvi|e?ps|ai|psd|cdr|fm|book|tiff?|jpe?g|png|djvu?|fb2|epub|mobi|pub|wpd|wps|cwk|max|xps|vsdx?|dwg)
        )\z
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex JunkTitleRegex();

    [GeneratedRegex("""
        \A(?:
            (?:windows\ |system\ )?(?:user(?:\ ?name)?|admin(?:istrator)?|owner|guest|root|home|pc|student|customer|author|authors|unknown(?:\ author)?|anonymous|none|null|n/?a|default|test|scanner|scan|office|company
              |пользователь(?:\ windows)?|користувач(?:\ windows)?|администратор|адміністратор|admin|админ|адмін|автор|неизвестен|неизвестный(?:\ автор)?|невідомий(?:\ автор)?|дом|студент|гость
              |benutzer|besitzer|autor|unbekannt|użytkownik(?:\ systemu\ windows)?|właściciel|nieznany)\W*
          | (?:microsoft|adobe|acrobat|abbyy|finereader|camscanner|scansnap|hewlett[\ -]packard|hp|canon|epson|xerox|konica(?:\ minolta)?|kyocera|ricoh|calibre|latex|quarkxpress|corel
              |openoffice|libreoffice|lenovo|asus|acer|samsung|dell|apple)(?:\ (?:corporation|corp|inc|ltd|company|user|scan\w*|systems|acrobat|distiller|finereader|workcentre)\b.*)?\W*
          | .*(?:@|https?://|www\.|\\).*
        )\z
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex JunkAuthorRegex();
}
