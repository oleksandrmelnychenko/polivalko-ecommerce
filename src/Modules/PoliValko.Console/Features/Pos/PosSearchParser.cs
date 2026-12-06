using System.Text;
using System.Text.RegularExpressions;

namespace PoliValko.Console.Features.Pos;

/// <summary>
/// Parses raw POS / warehouse search queries and hardware barcode scans into normalized lookup signals:
/// exact barcode/SKU candidates (including GS1-128, UPC-A/EAN-13/GTIN-14 packaging-indicator 0..9
/// Mod-10 check-digit conversions, 15-digit DNTrade double-scan recovery, glued stale-prefix recovery
/// like "газоно611698159668"), Ukrainian-stemmed multi-word tokens, Cyrillic/Latin homoglyph folding
/// ("МР 100090" &lt;-&gt; "MP 100090", "IRRITEС" &lt;-&gt; "IRRITEC"), compact SKU keys, and bidirectional
/// EN/UK keyboard-layout alternatives.
/// </summary>
internal static partial class PosSearchParser
{
    public const string HomoglyphFrom = "авеікмнорстху";
    public const string HomoglyphTo = "abeikmhopctxy";

    private const int MaxTokens = 6;
    private const int MinStemLength = 4;

    private static readonly string[] UkrainianEndings =
    [
        "ами", "ями", "ові", "еві", "єві", "ого", "ому", "ими", "іми",
        "ах", "ях", "ам", "ям", "ів", "їв", "ом", "ем", "єм", "ою", "ею", "єю",
        "ий", "ій", "ої", "их", "іх", "им", "ім", "ую", "юю",
        "а", "я", "о", "е", "є", "и", "і", "ї", "у", "ю", "ь", "й",
    ];

    private static readonly Dictionary<char, char> CyrillicToLatin = new()
    {
        ['й'] = 'q', ['ц'] = 'w', ['у'] = 'e', ['к'] = 'r', ['е'] = 't', ['н'] = 'y',
        ['г'] = 'u', ['ш'] = 'i', ['щ'] = 'o', ['з'] = 'p', ['х'] = '[', ['ї'] = ']', ['ъ'] = ']',
        ['ф'] = 'a', ['і'] = 's', ['ы'] = 's', ['в'] = 'd', ['а'] = 'f', ['п'] = 'g',
        ['р'] = 'h', ['о'] = 'j', ['л'] = 'k', ['д'] = 'l', ['ж'] = ';', ['є'] = '\'', ['э'] = '\'',
        ['я'] = 'z', ['ч'] = 'x', ['с'] = 'c', ['м'] = 'v', ['и'] = 'b', ['т'] = 'n',
        ['ь'] = 'm', ['б'] = ',', ['ю'] = '.', ['ґ'] = '\\', ['ё'] = '`',
    };

    private static readonly Dictionary<char, char> LatinToUkrainian = new()
    {
        ['q'] = 'й', ['w'] = 'ц', ['e'] = 'у', ['r'] = 'к', ['t'] = 'е', ['y'] = 'н',
        ['u'] = 'г', ['i'] = 'ш', ['o'] = 'щ', ['p'] = 'з', ['['] = 'х', [']'] = 'ї',
        ['a'] = 'ф', ['s'] = 'і', ['d'] = 'в', ['f'] = 'а', ['g'] = 'п', ['h'] = 'р',
        ['j'] = 'о', ['k'] = 'л', ['l'] = 'д', [';'] = 'ж', ['\''] = 'є',
        ['z'] = 'я', ['x'] = 'ч', ['c'] = 'с', ['v'] = 'м', ['b'] = 'и', ['n'] = 'т',
        ['m'] = 'ь', [','] = 'б', ['.'] = 'ю',
    };

    private static readonly Dictionary<char, char> HomoglyphMap = new()
    {
        ['а'] = 'a', ['в'] = 'b', ['е'] = 'e', ['і'] = 'i', ['к'] = 'k',
        ['м'] = 'm', ['н'] = 'h', ['о'] = 'o', ['р'] = 'p', ['с'] = 'c',
        ['т'] = 't', ['х'] = 'x', ['у'] = 'y',
    };

    [GeneratedRegex(@"[\u0000-\u001f\u007f]+")]
    private static partial Regex ControlCharsRegex();

    [GeneratedRegex(@"\(01\)(\d{14})")]
    private static partial Regex Gs1ParenGtinRegex();

    [GeneratedRegex(@"^01(\d{14})(?:10|11|17|21|30|310\d)")]
    private static partial Regex Gs1RawGtinRegex();

    [GeneratedRegex(@"(\d{8,15})$")]
    private static partial Regex TrailingNumericBarcodeRegex();

    [GeneratedRegex(@"[^a-zа-яіїєґ0-9]+", RegexOptions.IgnoreCase)]
    private static partial Regex NonAlnumRegex();

    [GeneratedRegex(@"[\s,;()\[\]«»""“”]+")]
    private static partial Regex TokenSplitRegex();

    public sealed record ParsedQuery(
        string CleanedLower,
        string? LayoutAltLower,
        string CompactCode,
        string? AltCompactCode,
        string HomoglyphCompactCode,
        string[] BarcodeCandidates,
        string[] Tokens,
        string[] AltTokens,
        string[] HomoglyphTokens,
        string FuzzyTerm,
        string? AltFuzzyTerm,
        bool IsBarcodeOnlyIntent);

    public static ParsedQuery Parse(string? raw)
    {
        var cleaned = ControlCharsRegex().Replace(raw ?? string.Empty, string.Empty).Trim();
        var lower = cleaned.ToLowerInvariant();
        if (lower.Length == 0)
        {
            return new ParsedQuery(
                CleanedLower: string.Empty,
                LayoutAltLower: null,
                CompactCode: string.Empty,
                AltCompactCode: null,
                HomoglyphCompactCode: string.Empty,
                BarcodeCandidates: [],
                Tokens: [],
                AltTokens: [],
                HomoglyphTokens: [],
                FuzzyTerm: string.Empty,
                AltFuzzyTerm: null,
                IsBarcodeOnlyIntent: false);
        }

        var barcodeSet = new HashSet<string>(StringComparer.Ordinal);
        AddBarcodeWithVariants(barcodeSet, lower);

        // Extract GS1-128 GTIN-14 if present: "(01)04820012345678..." or "010482001234567821..."
        var gs1Paren = Gs1ParenGtinRegex().Match(lower);
        Match? gs1Raw = null;
        if (gs1Paren.Success)
        {
            AddNumericGtinVariants(barcodeSet, gs1Paren.Groups[1].Value);
        }
        else
        {
            gs1Raw = Gs1RawGtinRegex().Match(lower);
            if (gs1Raw.Success)
            {
                AddNumericGtinVariants(barcodeSet, gs1Raw.Groups[1].Value);
            }
        }

        // Rescue glued stale prefix + scanned barcode: e.g. "газоно611698159668" -> "611698159668"
        var rescuedBarcode = false;
        var trailingMatch = TrailingNumericBarcodeRegex().Match(lower);
        if (trailingMatch.Success && trailingMatch.Index > 0)
        {
            var prefixChar = lower[trailingMatch.Index - 1];
            if (!char.IsAsciiDigit(prefixChar))
            {
                rescuedBarcode = true;
                barcodeSet.Clear();
                AddNumericGtinVariants(barcodeSet, trailingMatch.Groups[1].Value);
            }
        }

        var compactNoSpaces = lower.Replace(" ", string.Empty, StringComparison.Ordinal);
        var isPureLongDigits = compactNoSpaces.Length >= 8 && compactNoSpaces.All(char.IsAsciiDigit);
        var isBarcodeOnlyIntent = rescuedBarcode || gs1Paren.Success || gs1Raw?.Success == true || isPureLongDigits;

        // Bidirectional keyboard layout flip
        var hasCyrillic = lower.Any(IsCyrillic);
        var hasLatin = lower.Any(char.IsAsciiLetter);
        string? layoutAlt = null;
        if (!isBarcodeOnlyIntent)
        {
            if (hasCyrillic && !hasLatin)
            {
                layoutAlt = FlipLayout(lower, CyrillicToLatin);
                AddBarcodeWithVariants(barcodeSet, layoutAlt);
            }
            else if (hasLatin && !hasCyrillic)
            {
                layoutAlt = FlipLayout(lower, LatinToUkrainian);
            }
        }

        var compact = isBarcodeOnlyIntent
            ? (barcodeSet.FirstOrDefault() ?? string.Empty)
            : NonAlnumRegex().Replace(lower, string.Empty);
        var altCompact = layoutAlt is not null ? NonAlnumRegex().Replace(layoutAlt, string.Empty) : null;
        if (string.Equals(altCompact, compact, StringComparison.Ordinal))
        {
            altCompact = null;
        }

        var homoglyphCompact = isBarcodeOnlyIntent ? string.Empty : FoldHomoglyphs(compact);
        if (string.Equals(homoglyphCompact, compact, StringComparison.Ordinal))
        {
            // Keep it populated for non-barcode queries so SQL can compare against folded DB values
            // (e.g. query "mp100090" matching folded Cyrillic DB "мр100090" -> "mp100090").
            homoglyphCompact = isBarcodeOnlyIntent ? string.Empty : FoldHomoglyphs(compact);
        }

        var tokens = isBarcodeOnlyIntent ? [] : ExtractStemTokens(lower);
        var altTokens = !isBarcodeOnlyIntent && layoutAlt is { } altText ? ExtractStemTokens(altText) : [];
        if (altTokens.SequenceEqual(tokens, StringComparer.Ordinal))
        {
            altTokens = [];
        }

        var homoglyphTokens = isBarcodeOnlyIntent
            ? []
            : tokens.Select(FoldHomoglyphs).Where(static t => t.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

        // Disable fuzzy text fallback for pure numeric barcodes / GS1 / rescued glued scans so an
        // unknown barcode reports "not found" instead of fuzzy-matching an unrelated product.
        var fuzzyTerm = !isBarcodeOnlyIntent && lower.Length >= 3 ? lower : string.Empty;
        var altFuzzyTerm = !isBarcodeOnlyIntent && layoutAlt is { Length: >= 3 } && !string.Equals(layoutAlt, lower, StringComparison.Ordinal)
            ? layoutAlt
            : null;

        return new ParsedQuery(
            CleanedLower: lower,
            LayoutAltLower: layoutAlt,
            CompactCode: compact,
            AltCompactCode: altCompact,
            HomoglyphCompactCode: homoglyphCompact,
            BarcodeCandidates: barcodeSet.Where(static s => s.Length > 0).ToArray(),
            Tokens: tokens,
            AltTokens: altTokens,
            HomoglyphTokens: homoglyphTokens,
            FuzzyTerm: fuzzyTerm,
            AltFuzzyTerm: altFuzzyTerm,
            IsBarcodeOnlyIntent: isBarcodeOnlyIntent);
    }

    public static string FoldHomoglyphs(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            sb.Append(HomoglyphMap.TryGetValue(ch, out var mapped) ? mapped : ch);
        }

        return sb.ToString();
    }

    /// <summary>Standard GS1 Modulo-10 check digit for EAN-8 (7 body), UPC-A (11), EAN-13 (12), GTIN-14 (13).</summary>
    public static bool TryComputeGtinCheckDigit(ReadOnlySpan<char> body, out char checkDigit)
    {
        checkDigit = '\0';
        if (body.Length is not (7 or 11 or 12 or 13)) return false;

        var sum = 0;
        for (var i = body.Length - 1; i >= 0; i--)
        {
            var ch = body[i];
            if (!char.IsAsciiDigit(ch)) return false;
            var posFromRight = body.Length - 1 - i;
            sum += (ch - '0') * ((posFromRight & 1) == 0 ? 3 : 1);
        }

        var digit = (10 - (sum % 10)) % 10;
        checkDigit = (char)('0' + digit);
        return true;
    }

    public static bool IsValidGtinChecksum(ReadOnlySpan<char> digits)
    {
        if (digits.Length is not (8 or 12 or 13 or 14)) return false;
        return TryComputeGtinCheckDigit(digits[..^1], out var expected) && digits[^1] == expected;
    }

    private static void AddBarcodeWithVariants(HashSet<string> target, string rawLower)
    {
        var noSpaces = rawLower.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (noSpaces.Length == 0) return;
        target.Add(noSpaces);

        var folded = FoldHomoglyphs(noSpaces);
        if (!string.Equals(folded, noSpaces, StringComparison.Ordinal))
        {
            target.Add(folded);
        }

        if (noSpaces.All(char.IsAsciiDigit))
        {
            AddNumericGtinVariants(target, noSpaces);
        }
    }

    private static void AddNumericGtinVariants(HashSet<string> target, string digits)
    {
        if (digits.Length == 0) return;
        target.Add(digits);

        // Leading-zero stripped variant (when Excel/DNTrade dropped leading zeros) for codes >= 8 digits.
        if (digits[0] == '0')
        {
            var stripped = digits.TrimStart('0');
            if (stripped.Length >= 8)
            {
                target.Add(stripped);
            }
        }

        if (digits.Length == 12)
        {
            // UPC-A (12) -> EAN-13 (0 + UPC-A) and GTIN-14 for packaging indicators 0..9 (with Mod-10 check digit).
            target.Add("0" + digits);
            target.Add("00" + digits);
            var upcBody11 = digits[..11];
            AddGtin14PackagingVariants(target, "0" + upcBody11);
        }
        else if (digits.Length == 13)
        {
            // EAN-13 (13) -> UPC-A (if leading '0') and GTIN-14 for packaging indicators 0..9.
            target.Add("0" + digits);
            if (digits[0] == '0')
            {
                target.Add(digits[1..]);
            }

            AddGtin14PackagingVariants(target, digits[..12]);
        }
        else if (digits.Length == 14)
        {
            // GTIN-14 (14, ANY packaging indicator 0..9) -> inner EAN-13, inner UPC-A (if leading '0'),
            // and sibling GTIN-14 indicators 0..9 (e.g. box 20611698152854 <-> unit 611698152850 / 0611698152850).
            var inner12 = digits[1..13];
            if (TryComputeGtinCheckDigit(inner12, out var eanCheck))
            {
                target.Add(inner12 + eanCheck);
            }

            if (inner12[0] == '0')
            {
                var upcBody11 = inner12[1..];
                if (TryComputeGtinCheckDigit(upcBody11, out var upcCheck))
                {
                    target.Add(upcBody11 + upcCheck);
                }
            }

            if (digits[0] == '0')
            {
                var ean13Raw = digits[1..];
                target.Add(ean13Raw);
                if (ean13Raw[0] == '0')
                {
                    target.Add(ean13Raw[1..]);
                }
            }

            AddGtin14PackagingVariants(target, inner12);
        }
        else if (digits.Length == 15)
        {
            // Rescue DNTrade 15-digit double-scan values like "482307371011148" (valid EAN-13 + 2 stray digits).
            var prefix13 = digits[..13];
            if (IsValidGtinChecksum(prefix13))
            {
                AddNumericGtinVariants(target, prefix13);
            }
        }
    }

    private static void AddGtin14PackagingVariants(HashSet<string> target, string body12)
    {
        if (body12.Length != 12) return;
        for (var indicator = '0'; indicator <= '9'; indicator++)
        {
            var gtin13Body = indicator + body12;
            if (TryComputeGtinCheckDigit(gtin13Body, out var checkDigit))
            {
                target.Add(gtin13Body + checkDigit);
            }
        }
    }

    private static string[] ExtractStemTokens(string text)
    {
        var rawParts = TokenSplitRegex().Split(text);
        var result = new List<string>(MaxTokens);
        foreach (var part in rawParts)
        {
            var trimmed = part.Trim('.', '-', '/', '\'', '’', 'ʼ', '`', '!', '?');
            if (trimmed.Length == 0) continue;
            if (trimmed.Length == 1 && !char.IsAsciiDigit(trimmed[0])) continue;

            var stemmed = StemUkrainian(trimmed);
            if (!result.Contains(stemmed, StringComparer.Ordinal))
            {
                result.Add(stemmed);
                if (result.Count >= MaxTokens) break;
            }
        }

        return result.ToArray();
    }

    private static string StemUkrainian(string word)
    {
        if (!word.All(c => IsCyrillic(c) || c is '\'' or '’' or 'ʼ' or '`'))
        {
            return word;
        }

        foreach (var ending in UkrainianEndings)
        {
            if (word.Length - ending.Length >= MinStemLength && word.EndsWith(ending, StringComparison.Ordinal))
            {
                return word[..^ending.Length];
            }
        }

        return word;
    }

    private static string FlipLayout(string text, Dictionary<char, char> map)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            sb.Append(map.TryGetValue(ch, out var mapped) ? mapped : ch);
        }

        return sb.ToString();
    }

    private static bool IsCyrillic(char c) => c is >= 'а' and <= 'я' or 'є' or 'і' or 'ї' or 'ґ' or 'ё' or 'ы' or 'э' or 'ъ';
}
