using System.Text.RegularExpressions;

namespace PoliValko.Infrastructure.Text.Search;

/// <summary>
/// Unified parser for storefront URL slugs, GS1-128 barcodes, EAN-8/UPC-A/EAN-13/GTIN-14 cross-format conversions
/// (including packaging indicators 0..9 with Modulo-10 check digits), 15-digit DNTrade double-scan recovery,
/// and glued scanner-prefix rescue (e.g. "газоно611698159668" -&gt; "611698159668").
/// Replaces duplicated logic across ConsoleProductSearchParser and PosSearchParser.
/// </summary>
public static partial class SearchBarcodeParser
{
    /// <summary>Canonical attribute names that store barcodes in catalog.product_attributes.</summary>
    public static readonly string[] BarcodeAttributeNames =
    [
        "штрихкод", "штрих-код", "штрих код", "barcode", "ean", "ean-13", "ean13", "ean-8", "gtin", "gtin-13", "gtin13", "upc",
    ];

    /// <summary>Canonical attribute names that store manufacturer/external SKUs in catalog.product_attributes.</summary>
    public static readonly string[] CodeAttributeNames =
    [
        "артикул виробника", "артикул dntrade", "артикул", "код виробника", "код товару", "manufacturer_sku", "mpn", "sku",
    ];

    [GeneratedRegex(@"(?:^|/)(?:product|catalog)/([a-z0-9][a-z0-9-]*)", RegexOptions.IgnoreCase)]
    private static partial Regex StorefrontUrlSlugRegex();

    [GeneratedRegex(@"\(01\)(\d{14})")]
    private static partial Regex Gs1ParenGtinRegex();

    [GeneratedRegex(@"^01(\d{14})(?:10|11|17|21|30|310\d)")]
    private static partial Regex Gs1RawGtinRegex();

    [GeneratedRegex(@"(\d{8,15})$")]
    private static partial Regex TrailingNumericBarcodeRegex();

    public sealed record BarcodeAnalysis(
        string? UrlSlugCandidate,
        bool IsProductUrl,
        string[] BarcodeCandidates,
        bool IsBarcodeOnlyIntent,
        bool RescuedGluedPrefix);

    public static BarcodeAnalysis Parse(string cleanedLower, string? layoutAltLower = null)
    {
        if (string.IsNullOrEmpty(cleanedLower))
        {
            return new BarcodeAnalysis(null, false, [], false, false);
        }

        string? slugCandidate = null;
        var isProductUrl = false;
        var urlMatch = StorefrontUrlSlugRegex().Match(cleanedLower);
        if (urlMatch.Success)
        {
            var extracted = urlMatch.Groups[1].Value.TrimEnd('-');
            if (extracted.Length > 0)
            {
                slugCandidate = extracted;
                isProductUrl = true;
            }
        }
        else if (cleanedLower.Contains('-', StringComparison.Ordinal)
            && !cleanedLower.Any(char.IsWhiteSpace)
            && cleanedLower.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
        {
            var trimmed = cleanedLower.Trim('-');
            if (trimmed.Length > 0)
            {
                slugCandidate = trimmed;
            }
        }

        var barcodeSet = new HashSet<string>(StringComparer.Ordinal);
        AddBarcodeWithVariants(barcodeSet, isProductUrl && slugCandidate is not null ? slugCandidate : cleanedLower);

        var gs1Paren = Gs1ParenGtinRegex().Match(cleanedLower);
        Match? gs1Raw = null;
        if (gs1Paren.Success)
        {
            AddNumericGtinVariants(barcodeSet, gs1Paren.Groups[1].Value);
        }
        else
        {
            gs1Raw = Gs1RawGtinRegex().Match(cleanedLower);
            if (gs1Raw.Success)
            {
                AddNumericGtinVariants(barcodeSet, gs1Raw.Groups[1].Value);
            }
        }

        // Glued scanner-prefix rescue (e.g. "газоно611698159668" or "добриво4820012345678"):
        // Only treat as barcode-only when the trailing digits are GLUED directly to a non-whitespace character
        // (or valid GTIN checksum when glued). Spaced queries like "шланг 12345678" keep normal text tokens too!
        var rescuedGlued = false;
        var trailingMatch = TrailingNumericBarcodeRegex().Match(cleanedLower);
        if (!isProductUrl && slugCandidate is null && trailingMatch.Success && trailingMatch.Index > 0)
        {
            var prefixChar = cleanedLower[trailingMatch.Index - 1];
            var digits = trailingMatch.Groups[1].Value;
            if (digits.Length >= 12 && trailingMatch.Index >= 3
                && cleanedLower[..trailingMatch.Index].All(c => c is >= 'а' and <= 'я' or 'і' or 'ї' or 'є' or 'ґ'))
            {
                rescuedGlued = true;
                barcodeSet.Clear();
                AddNumericGtinVariants(barcodeSet, digits);
            }
            else if (char.IsWhiteSpace(prefixChar) && (digits.Length is 12 or 13 or 14) && IsValidGtinChecksum(digits))
            {
                // Keep text tokens intact, but also register valid GTIN variants for lookup.
                AddNumericGtinVariants(barcodeSet, digits);
            }
        }

        var compactNoSpaces = cleanedLower.Replace(" ", string.Empty, StringComparison.Ordinal);
        var isPureLongDigits = compactNoSpaces.Length >= 8 && compactNoSpaces.All(char.IsAsciiDigit);
        var isBarcodeOnlyIntent = rescuedGlued || gs1Paren.Success || gs1Raw?.Success == true || isPureLongDigits;

        if (!isBarcodeOnlyIntent && !string.IsNullOrEmpty(layoutAltLower))
        {
            AddBarcodeWithVariants(barcodeSet, layoutAltLower);
        }

        return new BarcodeAnalysis(
            UrlSlugCandidate: slugCandidate,
            IsProductUrl: isProductUrl,
            BarcodeCandidates: barcodeSet.Where(static s => s.Length > 0).ToArray(),
            IsBarcodeOnlyIntent: isBarcodeOnlyIntent,
            RescuedGluedPrefix: rescuedGlued);
    }

    /// <summary>Standard GS1 Modulo-10 check digit for EAN-8 (7 body), UPC-A (11), EAN-13 (12), GTIN-14 (13).</summary>
    public static bool TryComputeGtinCheckDigit(ReadOnlySpan<char> body, out char checkDigit)
    {
        checkDigit = '\0';
        if (body.Length is not (7 or 11 or 12 or 13))
        {
            return false;
        }

        var sum = 0;
        for (var i = body.Length - 1; i >= 0; i--)
        {
            var ch = body[i];
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }

            var posFromRight = body.Length - 1 - i;
            sum += (ch - '0') * ((posFromRight & 1) == 0 ? 3 : 1);
        }

        var digit = (10 - (sum % 10)) % 10;
        checkDigit = (char)('0' + digit);
        return true;
    }

    public static bool IsValidGtinChecksum(ReadOnlySpan<char> digits)
    {
        if (digits.Length is not (8 or 12 or 13 or 14))
        {
            return false;
        }

        return TryComputeGtinCheckDigit(digits[..^1], out var expected) && digits[^1] == expected;
    }

    public static IReadOnlyList<string> ExpandBarcodeVariants(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var set = new HashSet<string>(StringComparer.Ordinal);
        AddBarcodeWithVariants(set, raw.Trim().ToLowerInvariant());
        return set.ToArray();
    }

    private static void AddBarcodeWithVariants(HashSet<string> target, string rawLower)
    {
        var noSpaces = rawLower.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (noSpaces.Length == 0)
        {
            return;
        }

        target.Add(noSpaces);

        var folded = SearchTextNormalizer.FoldHomoglyphs(noSpaces);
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
        if (digits.Length == 0)
        {
            return;
        }

        target.Add(digits);

        // Internal numbers remain searchable literally. Never repair a mistyped GTIN.
        if (digits.Length != 15 && !IsValidGtinChecksum(digits))
        {
            return;
        }

        if (digits.Length != 15 && digits[0] == '0')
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
        if (body12.Length != 12)
        {
            return;
        }

        for (var indicator = '0'; indicator <= '9'; indicator++)
        {
            var gtin13Body = indicator + body12;
            if (TryComputeGtinCheckDigit(gtin13Body, out var checkDigit))
            {
                target.Add(gtin13Body + checkDigit);
            }
        }
    }
}
