using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Nopds.Mail;

/// <summary>Accepts one plain address: no display names, lists, comments, quoting or line breaks.</summary>
public static partial class MailAddresses
{
    public const int MaxLength = 254;

    [GeneratedRegex(@"\A[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*@([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    public static bool IsValid(string? address) =>
        address is { Length: > 0 and <= MaxLength } && address.IndexOf('@') <= 64 && Address().IsMatch(address);

    /// <summary>The address without spaces around it, or null when it isn't one.</summary>
    public static string? Parse(string? text) => text?.Trim(' ') is { } address && IsValid(address) ? address : null;

    /// <summary>Text for a header: one line, without control characters, not longer than <paramref name="max"/>.</summary>
    public static string HeaderText(string? text, int max)
    {
        var sb = new StringBuilder();
        foreach (var rune in (text ?? "").EnumerateRunes())
        {
            // Invisible marks, such as a change of direction, could disguise a name.
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format)
            {
                continue;
            }

            if (sb.Length + rune.Utf16SequenceLength > max)
            {
                break;
            }

            if (!Rune.IsControl(rune) && !Rune.IsWhiteSpace(rune))
            {
                sb.Append(rune);
            }
            else if (sb.Length > 0 && sb[^1] != ' ')
            {
                sb.Append(' ');
            }
        }

        return sb.ToString().Trim();
    }
}
