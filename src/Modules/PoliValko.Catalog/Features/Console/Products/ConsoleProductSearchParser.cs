using System.Text;
using System.Text.RegularExpressions;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Console.Products;

/// <summary>
/// Parses console catalog and quick-search product queries into normalized lookup signals:
/// storefront URL slug extraction, GS1/EAN-13/UPC-A/GTIN-14 barcode variants, 15-digit DNTrade double-scan
/// recovery, glued-prefix barcode rescue, compact alphanumeric SKU keys, Cyrillic/Latin homoglyph folding,
/// bidirectional EN/UK keyboard layout alternatives, Ukrainian-stemmed multi-word tokens, transliterated slug
/// tokens, and a guarded fuzzy-fallback flag for human-word typos.
/// </summary>
internal static partial class ConsoleProductSearchParser
{
    public const string HomoglyphFrom = "авеікмнорстху";
    public const string HomoglyphTo = "abeikmhopctxy";
    public const string ApostropheFrom = "’ʼ`";
    public const string ApostropheTo = "'''";

    private const int MaxTokens = 8;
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

    [GeneratedRegex(@"(?:^|/)product/([a-z0-9][a-z0-9-]*)", RegexOptions.IgnoreCase)]
    private static partial Regex ProductUrlSlugRegex();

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
        string? SlugCandidate,
        string CompactCode,
        string? AltCompactCode,
        string HomoglyphCompactCode,
        string[] BarcodeCandidates,
        string[] Tokens,
        string[] AltTokens,
        string[] HomoglyphTokens,
        string[] TranslitTokens,
        string FuzzyTerm,
        string? AltFuzzyTerm,
        bool IsBarcodeOnlyIntent,
        bool AllowFuzzyFallback);

    public static ParsedQuery Parse(string? raw)
    {
        var cleaned = NormalizeApostrophes(ControlCharsRegex().Replace(raw ?? string.Empty, string.Empty).Trim());
        var lower = cleaned.ToLowerInvariant();
        if (lower.Length == 0)
        {
            return new ParsedQuery(
                CleanedLower: string.Empty,
                LayoutAltLower: null,
                SlugCandidate: null,
                CompactCode: string.Empty,
                AltCompactCode: null,
                HomoglyphCompactCode: string.Empty,
                BarcodeCandidates: [],
                Tokens: [],
                AltTokens: [],
                HomoglyphTokens: [],
                TranslitTokens: [],
                FuzzyTerm: string.Empty,
                AltFuzzyTerm: null,
                IsBarcodeOnlyIntent: false,
                AllowFuzzyFallback: false);
        }

        string? slugCandidate = null;
        var urlSlugMatch = ProductUrlSlugRegex().Match(lower);
        if (urlSlugMatch.Success)
        {
            slugCandidate = urlSlugMatch.Groups[1].Value.TrimEnd('-');
            if (slugCandidate.Length > 0)
            {
                lower = slugCandidate;
            }
        }
        else if (lower.Contains('-', StringComparison.Ordinal)
            && !lower.Any(char.IsWhiteSpace)
            && lower.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
        {
            slugCandidate = lower.Trim('-');
            if (slugCandidate.Length == 0) slugCandidate = null;
        }

        var barcodeSet = new HashSet<string>(StringComparer.Ordinal);
        AddBarcodeWithVariants(barcodeSet, lower);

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

        var rescuedBarcode = false;
        var trailingMatch = TrailingNumericBarcodeRegex().Match(lower);
        if (slugCandidate is null && trailingMatch.Success && trailingMatch.Index > 0)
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

        var hasCyrillic = lower.Any(IsCyrillic);
        var hasLatin = lower.Any(char.IsAsciiLetter);
        string? layoutAlt = null;
        if (!isBarcodeOnlyIntent && slugCandidate is null)
        {
            if (hasCyrillic && !hasLatin)
            {
                layoutAlt = NormalizeApostrophes(FlipLayout(lower, CyrillicToLatin));
                AddBarcodeWithVariants(barcodeSet, layoutAlt);
            }
            else if (hasLatin && !hasCyrillic)
            {
                layoutAlt = NormalizeApostrophes(FlipLayout(lower, LatinToUkrainian));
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

        var tokens = isBarcodeOnlyIntent ? [] : ExtractStemTokens(lower);
        var altTokens = !isBarcodeOnlyIntent && layoutAlt is { } altText ? ExtractStemTokens(altText) : [];
        if (altTokens.SequenceEqual(tokens, StringComparer.Ordinal))
        {
            altTokens = [];
        }

        var homoglyphTokens = isBarcodeOnlyIntent
            ? []
            : tokens.Select(FoldHomoglyphs).Where(static t => t.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

        var translitTokens = !isBarcodeOnlyIntent && hasCyrillic
            ? tokens.Select(Transliteration.ToSlug)
                .Where(static t => t.Length >= 3)
                .Distinct(StringComparer.Ordinal)
                .ToArray()
            : [];
        if (translitTokens.SequenceEqual(tokens, StringComparer.Ordinal))
        {
            translitTokens = [];
        }

        // Only allow pg_trgm typo fallback for genuine alphabetic words (>= 4 chars, no digits/hyphens/code-like tokens)
        // so SKUs, barcodes, and unique markers remain 100% exact with zero false positives.
        var looksLikeHumanText = !isBarcodeOnlyIntent
            && slugCandidate is null
            && lower.Length >= 4
            && !lower.Any(char.IsAsciiDigit)
            && !lower.Contains('-', StringComparison.Ordinal)
            && !lower.Contains('_', StringComparison.Ordinal)
            && tokens.Length > 0
            && tokens.All(static t => t.Length >= 3);

        var fuzzyTerm = looksLikeHumanText ? lower : string.Empty;
        var altFuzzyTerm = looksLikeHumanText && layoutAlt is { Length: >= 4 } && !string.Equals(layoutAlt, lower, StringComparison.Ordinal)
            ? layoutAlt
            : null;

        return new ParsedQuery(
            CleanedLower: lower,
            LayoutAltLower: layoutAlt,
            SlugCandidate: slugCandidate,
            CompactCode: compact,
            AltCompactCode: altCompact,
            HomoglyphCompactCode: homoglyphCompact,
            BarcodeCandidates: barcodeSet.Where(static s => s.Length > 0).ToArray(),
            Tokens: tokens,
            AltTokens: altTokens,
            HomoglyphTokens: homoglyphTokens,
            TranslitTokens: translitTokens,
            FuzzyTerm: fuzzyTerm,
            AltFuzzyTerm: altFuzzyTerm,
            IsBarcodeOnlyIntent: isBarcodeOnlyIntent,
            AllowFuzzyFallback: looksLikeHumanText);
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

    private static string NormalizeApostrophes(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        return input
            .Replace('’', '\'')
            .Replace('ʼ', '\'')
            .Replace('`', '\'');
    }

    private static bool TryComputeGtinCheckDigit(ReadOnlySpan<char> body, out char checkDigit)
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

    private static bool IsValidGtinChecksum(ReadOnlySpan<char> digits)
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
            target.Add("0" + digits);
            target.Add("00" + digits);
            AddGtin14PackagingVariants(target, "0" + digits[..11]);
        }
        else if (digits.Length == 13)
        {
            target.Add("0" + digits);
            if (digits[0] == '0')
            {
                target.Add(digits[1..]);
            }

            AddGtin14PackagingVariants(target, digits[..12]);
        }
        else if (digits.Length == 14)
        {
            var inner12 = digits[1..13];
            if (TryComputeGtinCheckDigit(inner12, out var eanCheck))
            {
                target.Add(inner12 + eanCheck);
            }

            if (inner12[0] == '0' && TryComputeGtinCheckDigit(inner12.AsSpan(1), out var upcCheck))
            {
                target.Add(inner12[1..] + upcCheck);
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

        if (result.Count == 0 && text.Length > 0 && text.Any(char.IsLetterOrDigit))
        {
            result.Add(text);
        }

        return result.ToArray();
    }

    private static string StemUkrainian(string word)
    {
        if (!word.All(c => IsCyrillic(c) || c == '\''))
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
