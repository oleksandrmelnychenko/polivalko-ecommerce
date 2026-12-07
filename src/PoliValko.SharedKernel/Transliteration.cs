using System.Globalization;
using System.Text;

namespace PoliValko.SharedKernel;

public static class Transliteration
{
    private static readonly Dictionary<char, string> Map = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "h", ['ґ'] = "g", ['д'] = "d", ['е'] = "e",
        ['є'] = "ie", ['ё'] = "e", ['ж'] = "zh", ['з'] = "z", ['и'] = "y", ['і'] = "i", ['ї'] = "i", ['й'] = "i",
        ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n", ['о'] = "o", ['п'] = "p", ['р'] = "r",
        ['с'] = "s", ['т'] = "t", ['у'] = "u", ['ў'] = "u", ['ф'] = "f", ['х'] = "kh", ['ц'] = "ts", ['ч'] = "ch",
        ['ш'] = "sh", ['щ'] = "shch", ['ы'] = "y", ['э'] = "e", ['ю'] = "iu", ['я'] = "ia",
        ['ь'] = "", ['ъ'] = "", ['\''] = "", ['’'] = "", ['ʼ'] = "",
        ['ł'] = "l", ['ß'] = "ss", ['æ'] = "ae", ['œ'] = "oe", ['ø'] = "o", ['đ'] = "d",
    };

    private static readonly Dictionary<char, string> WordStart = new()
    {
        ['є'] = "ye", ['ё'] = "yo", ['ї'] = "yi", ['й'] = "y", ['ю'] = "yu", ['я'] = "ya",
    };

    public static string ToSlug(string text)
    {
        var lower = text.Trim().ToLowerInvariant();
        var sb = new StringBuilder(lower.Length * 2);
        var atWordStart = true;

        for (var i = 0; i < lower.Length; i++)
        {
            var c = lower[i];

            if (c == 'г' && i > 0 && lower[i - 1] == 'з')
            {
                sb.Append("gh");
                atWordStart = false;
                continue;
            }

            if (atWordStart && WordStart.TryGetValue(c, out var initial))
            {
                sb.Append(initial);
                atWordStart = false;
            }
            else if (Map.TryGetValue(c, out var latin))
            {
                sb.Append(latin);
                atWordStart = false;
            }
            else if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(c);
                atWordStart = false;
            }
            else if (TryFoldLatinDiacritic(c, out var ascii))
            {
                sb.Append(ascii);
                atWordStart = false;
            }
            else
            {
                if (sb.Length > 0 && sb[^1] != '-')
                {
                    sb.Append('-');
                }

                atWordStart = true;
            }
        }

        return sb.ToString().Trim('-');
    }

    private static bool TryFoldLatinDiacritic(char c, out char ascii)
    {
        ascii = '\0';
        if (c <= 0x7F || !char.IsLetter(c))
        {
            return false;
        }

        var decomposed = c.ToString().Normalize(NormalizationForm.FormD);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark && char.IsAsciiLetter(ch))
            {
                ascii = char.ToLowerInvariant(ch);
                return true;
            }
        }

        return false;
    }
}
