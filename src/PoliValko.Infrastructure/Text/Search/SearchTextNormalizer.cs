using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PoliValko.Infrastructure.Text.Search;

/// <summary>
/// Canonical text normalization for PoliValko's shared search engine across Ukrainian, Russian, and English:
/// strips control characters, folds Latin diacritics (e.g. "GRÜNTEK" -&gt; "gruntek"), folds Russian/Ukrainian
/// orthographic variants, normalizes apostrophes, dashes, Unicode fractions, decimal commas, dimension separators,
/// Cyrillic/Latin visual homoglyphs, HTML markup, and Ukrainian phone numbers.
/// </summary>
public static partial class SearchTextNormalizer
{
    /// <summary>Cyrillic characters visually identical to ASCII Latin letters (used in C# and PostgreSQL translate()).</summary>
    public const string HomoglyphFromSql = "авеікмнорстхуёэї";
    public const string HomoglyphToSql = "abeikmhopctxyeei";

    /// <summary>Apostrophe and orthographic variants folded in PostgreSQL translate().</summary>
    public const string NormalizeFromSql = "’ʼ`‘´ёэыъґў–—−‐×✕";
    public const string NormalizeToSql = "'''''ееи'гу----xx";

    private static readonly Dictionary<char, char> HomoglyphMap = new()
    {
        ['а'] = 'a', ['в'] = 'b', ['е'] = 'e', ['і'] = 'i', ['ї'] = 'i',
        ['к'] = 'k', ['м'] = 'm', ['н'] = 'h', ['о'] = 'o', ['р'] = 'p',
        ['с'] = 'c', ['т'] = 't', ['х'] = 'x', ['у'] = 'y', ['ё'] = 'e', ['э'] = 'e',
    };

    private static readonly Dictionary<char, string> SpecialLatinFold = new()
    {
        ['ł'] = "l", ['ß'] = "ss", ['æ'] = "ae", ['œ'] = "oe", ['ø'] = "o", ['đ'] = "d",
    };

    private static readonly Dictionary<char, string> UnicodeFractions = new()
    {
        ['½'] = "1/2", ['¼'] = "1/4", ['¾'] = "3/4", ['⅓'] = "1/3",
        ['⅔'] = "2/3", ['⅛'] = "1/8", ['⅜'] = "3/8", ['⅝'] = "5/8", ['⅞'] = "7/8",
    };

    [GeneratedRegex(@"[\u0000-\u001F\u007F]+")]
    private static partial Regex ControlCharsRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();

    /// <summary>
    /// Normalizes free-form text for indexing and querying: lowercase, control chars stripped, apostrophes/dashes
    /// unified, Russian/Ukrainian variants folded, Latin diacritics stripped, Unicode fractions expanded, decimal commas
    /// between digits converted to dots, and dimension separators between digits unified to ASCII 'x'.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var cleaned = ControlCharsRegex().Replace(text, " ");
        var lower = cleaned.ToLowerInvariant();
        var sb = new StringBuilder(lower.Length + 8);
        var lastWasSpace = true;

        for (var i = 0; i < lower.Length; i++)
        {
            var c = lower[i];

            if (char.IsWhiteSpace(c) || c == '\u00A0')
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            if (UnicodeFractions.TryGetValue(c, out var fraction))
            {
                // Preserve boundary when written like "1½" -> "1 1/2"
                if (sb.Length > 0 && char.IsAsciiDigit(sb[^1]))
                {
                    sb.Append(' ');
                }

                sb.Append(fraction);
                lastWasSpace = false;
                continue;
            }

            // Decimal comma between digits: "1,5" -> "1.5"
            if (c == ',' && i > 0 && i + 1 < lower.Length
                && char.IsAsciiDigit(lower[i - 1]) && char.IsAsciiDigit(lower[i + 1]))
            {
                sb.Append('.');
                lastWasSpace = false;
                continue;
            }

            // Multiplication signs always normalize to ASCII 'x'
            if (c is '×' or '✕')
            {
                sb.Append('x');
                lastWasSpace = false;
                continue;
            }

            // Cyrillic 'х' or '*' between digits: "20х25", "20*25" -> "20x25"
            if (c is 'х' or '*' && i > 0 && i + 1 < lower.Length
                && char.IsAsciiDigit(lower[i - 1]) && char.IsAsciiDigit(lower[i + 1]))
            {
                sb.Append('x');
                lastWasSpace = false;
                continue;
            }

            // Inch double-prime or double single-quote after a digit -> '"'
            if (c is '″' or '“' or '”')
            {
                if (sb.Length > 0 && char.IsAsciiDigit(sb[^1]))
                {
                    sb.Append('"');
                    lastWasSpace = false;
                }
                else if (!lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            if (c is '’' or 'ʼ' or '`' or '‘' or '´')
            {
                sb.Append('\'');
                lastWasSpace = false;
                continue;
            }

            if (c is '–' or '—' or '−' or '‐' or '‑')
            {
                sb.Append('-');
                lastWasSpace = false;
                continue;
            }

            switch (c)
            {
                case 'ё' or 'э':
                    sb.Append('е');
                    lastWasSpace = false;
                    continue;
                case 'ы':
                    sb.Append('и');
                    lastWasSpace = false;
                    continue;
                case 'ъ':
                    sb.Append('\'');
                    lastWasSpace = false;
                    continue;
                case 'ґ':
                    sb.Append('г');
                    lastWasSpace = false;
                    continue;
                case 'ў':
                    sb.Append('у');
                    lastWasSpace = false;
                    continue;
            }

            if ((c is 'ø' or '⌀' && i + 1 < lower.Length && char.IsAsciiDigit(lower[i + 1])) || c == '№')
            {
                // Diameter sign before digits ("Ø32" -> "32") or number sign ("№ 12" / "№12" -> "12")
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            if (SpecialLatinFold.TryGetValue(c, out var special))
            {
                sb.Append(special);
                lastWasSpace = false;
                continue;
            }

            if (c > 0x7F && !IsCyrillic(c) && char.IsLetter(c))
            {
                var folded = FoldLatinDiacritic(c);
                sb.Append(folded);
                lastWasSpace = false;
                continue;
            }

            sb.Append(c);
            lastWasSpace = false;
        }

        return sb.ToString().Trim();
    }

    /// <summary>Folds Cyrillic visual homoglyphs to ASCII Latin equivalents ("мр 100" -&gt; "mp 100").</summary>
    public static string FoldHomoglyphs(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            var lower = char.ToLowerInvariant(ch);
            sb.Append(HomoglyphMap.TryGetValue(lower, out var mapped) ? mapped : lower);
        }

        return sb.ToString();
    }

    /// <summary>Keeps only normalized letters and digits ("GR-600 / 1" -&gt; "gr6001").</summary>
    public static string CompactAlphanumeric(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var normalized = Normalize(input);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    /// <summary>Strips HTML tags, decodes HTML entities, and collapses whitespace into clean plain text.</summary>
    public static string StripHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var withoutTags = HtmlTagRegex().Replace(html, " ");
        var decoded = WebUtility.HtmlDecode(withoutTags).Replace('\u00A0', ' ');
        return MultiWhitespaceRegex().Replace(decoded, " ").Trim();
    }

    /// <summary>Extracts ASCII digits from arbitrary text.</summary>
    public static string ExtractDigits(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (char.IsAsciiDigit(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Extracts a searchable Ukrainian phone digit string when the query looks phone-like.
    /// Avoids matching overly short prefixes like "067" across half the database by requiring at least 4 digits,
    /// and normalizes "+380...", "380...", "80...", "0..." into canonical search digits.
    /// </summary>
    public static string? ExtractPhoneSearchDigits(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        // Ignore queries that contain letters (e.g. product SKUs or names with numbers).
        if (input.Any(char.IsLetter))
        {
            return null;
        }

        var digits = ExtractDigits(input);
        if (digits.Length < 4 || digits.Length > 15)
        {
            return null;
        }

        // Full Ukrainian formats -> canonical 12-digit "380XXXXXXXXX"
        if (digits.Length == 12 && digits.StartsWith("380", StringComparison.Ordinal))
        {
            return digits;
        }

        if (digits.Length == 11 && digits.StartsWith("80", StringComparison.Ordinal))
        {
            return "3" + digits;
        }

        if (digits.Length == 10 && digits[0] == '0')
        {
            return "38" + digits;
        }

        if (digits.Length == 9 && digits[0] != '0')
        {
            return "380" + digits;
        }

        // Partial phone fragment: strip leading "38" / "8" / "0" only when user typed a country/operator prefix with more digits
        if (digits.Length >= 5 && digits.StartsWith("380", StringComparison.Ordinal))
        {
            return digits;
        }

        if (digits.Length >= 5 && digits[0] == '0')
        {
            return digits[1..];
        }

        return digits;
    }

    public static bool IsCyrillic(char c) =>
        c is >= 'а' and <= 'я' or >= 'А' and <= 'Я'
            or 'є' or 'Є' or 'і' or 'І' or 'ї' or 'Ї' or 'ґ' or 'Ґ'
            or 'ё' or 'Ё' or 'ы' or 'Ы' or 'э' or 'Э' or 'ъ' or 'Ъ' or 'ў' or 'Ў';

    public static bool IsPureLatinToken(string token) =>
        token.Length > 0
        && token.Any(char.IsAsciiLetter)
        && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '/');

    private static string FoldLatinDiacritic(char c)
    {
        var decomposed = c.ToString().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.Length > 0 ? sb.ToString() : c.ToString();
    }
}
