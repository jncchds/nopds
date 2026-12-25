using System.Globalization;
using System.Text;

namespace Nopds.Domain.Text;

/// <summary>Splits titles, names and queries into the words search compares.</summary>
public static class SearchWords
{
    /// <summary>More words than this only cost time: the longest ones are kept.</summary>
    public const int Max = 8;

    /// <summary>
    /// Distinct words of a normalized key (<see cref="TextNormalizer.SearchKey"/>) in typing order. Punctuation separates
    /// words, so "Cook, Coma", "Толстой Л.Н." and "О'Генри" work whatever the catalog puts between them.
    /// </summary>
    public static string[] Split(string key)
    {
        var distinct = Words(key).Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length <= Max)
        {
            return distinct;
        }

        var kept = distinct.OrderByDescending(w => w.Length).Take(Max).ToHashSet(StringComparer.Ordinal);
        return distinct.Where(kept.Contains).ToArray();
    }

    /// <summary>
    /// The search text of a book: all words of the given keys, each with one space before it, so " X" finds words that
    /// begin with X. The SearchText migration builds the same in SQL for books that were there before.
    /// </summary>
    public static string TextOf(IEnumerable<string> keys)
    {
        var sb = new StringBuilder();
        foreach (var word in keys.SelectMany(Words))
        {
            sb.Append(' ').Append(word);
        }

        return sb.ToString();
    }

    /// <summary>
    /// One or two letters occur inside almost every name and have no trigram to look up, so they match beginnings of words
    /// only ("Толстой Л"). Scripts written without spaces are exempt: there a word can start anywhere.
    /// </summary>
    public static bool IsShort(string word) =>
        word.Length <= 2 && word.All(c => char.IsLetterOrDigit(c) && char.GetUnicodeCategory(c) != UnicodeCategory.OtherLetter);

    private static IEnumerable<string> Words(string key)
    {
        var start = -1;
        for (var i = 0; i <= key.Length; i++)
        {
            if (i < key.Length && IsWordChar(key[i]))
            {
                start = start < 0 ? i : start;
            }
            else if (start >= 0)
            {
                yield return key[start..i];
                start = -1;
            }
        }
    }

    private static bool IsWordChar(char c) =>
        char.IsLetterOrDigit(c) || char.IsSurrogate(c)
        || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
}
