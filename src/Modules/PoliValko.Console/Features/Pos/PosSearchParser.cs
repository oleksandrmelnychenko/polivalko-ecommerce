using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Console.Features.Pos;

/// <summary>
/// Parses raw POS / warehouse search queries and hardware barcode scans into normalized lookup signals
/// powered by the shared <see cref="SearchQueryAnalyzer"/> and <see cref="SearchBarcodeParser"/>:
/// exact barcode/SKU candidates (GS1-128, UPC-A/EAN-13/GTIN-14 packaging indicators 0..9 with Mod-10
/// check digits, 15-digit DNTrade double-scan recovery, glued stale-prefix recovery), UK/RU-normalized
/// stemmed multi-word tokens, Cyrillic/Latin homoglyph folding, bidirectional transliteration,
/// compact SKU keys, and keyboard-layout alternatives.
/// </summary>
internal static class PosSearchParser
{
    public const string HomoglyphFrom = SearchTextNormalizer.HomoglyphFromSql;
    public const string HomoglyphTo = SearchTextNormalizer.HomoglyphToSql;
    public const string NormalizeFrom = SearchTextNormalizer.NormalizeFromSql;
    public const string NormalizeTo = SearchTextNormalizer.NormalizeToSql;

    private static readonly SearchQueryOptions PosOptions = new(
        MaxTokens: 8,
        EnableSynonyms: true,
        EnableTransliteration: true,
        EnableKeyboardLayout: true,
        EnableBarcodeParsing: true,
        AllowSingleLetterFallback: false);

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
        bool IsBarcodeOnlyIntent,
        string[]? TranslitTokens = null);

    public static ParsedQuery Parse(string? raw)
    {
        var analyzed = SearchQueryAnalyzer.Analyze(raw, PosOptions);
        if (analyzed.Normalized.Length == 0)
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
                IsBarcodeOnlyIntent: false,
                TranslitTokens: []);
        }

        var lower = analyzed.Normalized;
        var layoutAlt = analyzed.IsBarcodeOnlyIntent ? null : analyzed.FullLayoutAlternatives.FirstOrDefault();
        var compact = analyzed.CompactCode;
        var altCompact = layoutAlt is not null ? SearchTextNormalizer.CompactAlphanumeric(layoutAlt) : null;
        if (string.IsNullOrEmpty(altCompact) || string.Equals(altCompact, compact, StringComparison.Ordinal))
        {
            altCompact = null;
        }

        var tokens = analyzed.IsBarcodeOnlyIntent ? [] : ExtractSqlTokens(analyzed.RequiredTokens);
        var altAnalyzed = !analyzed.IsBarcodeOnlyIntent && layoutAlt is not null
            ? SearchQueryAnalyzer.Analyze(layoutAlt, PosOptions)
            : null;
        var altTokens = altAnalyzed is not null ? ExtractSqlTokens(altAnalyzed.RequiredTokens) : [];
        if (altTokens.SequenceEqual(tokens, StringComparer.Ordinal))
        {
            altTokens = [];
        }

        var sqlTerms = SqlSearch.Build(raw, PosOptions);
        var translitTokens = analyzed.IsBarcodeOnlyIntent
            ? []
            : ExtractTranslitSqlTokens(analyzed.RequiredTokens, tokens, sqlTerms.TranslitStems);

        var homoglyphTokens = analyzed.IsBarcodeOnlyIntent
            ? []
            : tokens.Select(SearchTextNormalizer.FoldHomoglyphs)
                .Where(static t => t.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

        // Keep fuzzy fallback disabled for barcode-only / URL-only scans so unknown barcodes report empty.
        var fuzzyTerm = !analyzed.IsBarcodeOnlyIntent && !analyzed.IsProductUrl && lower.Length >= 3
            ? lower
            : string.Empty;
        var altFuzzyTerm = !analyzed.IsBarcodeOnlyIntent && !analyzed.IsProductUrl
            && layoutAlt is { Length: >= 3 }
            && !string.Equals(layoutAlt, lower, StringComparison.Ordinal)
            ? layoutAlt
            : null;

        return new ParsedQuery(
            CleanedLower: lower,
            LayoutAltLower: layoutAlt,
            CompactCode: compact,
            AltCompactCode: altCompact,
            HomoglyphCompactCode: analyzed.HomoglyphCompactCode,
            BarcodeCandidates: analyzed.BarcodeCandidates,
            Tokens: tokens,
            AltTokens: altTokens,
            HomoglyphTokens: homoglyphTokens,
            FuzzyTerm: fuzzyTerm,
            AltFuzzyTerm: altFuzzyTerm,
            IsBarcodeOnlyIntent: analyzed.IsBarcodeOnlyIntent,
            TranslitTokens: translitTokens);
    }

    public static string FoldHomoglyphs(string input) => SearchTextNormalizer.FoldHomoglyphs(input);

    public static bool TryComputeGtinCheckDigit(ReadOnlySpan<char> body, out char checkDigit) =>
        SearchBarcodeParser.TryComputeGtinCheckDigit(body, out checkDigit);

    public static bool IsValidGtinChecksum(ReadOnlySpan<char> digits) =>
        SearchBarcodeParser.IsValidGtinChecksum(digits);

    /// <summary>
    /// Converts analyzed tokens to raw-SQL strpos tokens so canonicalized units like "30m" / "25mm"
    /// still match un-normalized database text ("30 м", "25 мм") and dimensions like "20x25" split cleanly.
    /// </summary>
    private static string[] ExtractSqlTokens(IReadOnlyList<AnalyzedToken> requiredTokens)
    {
        var list = new List<string>(requiredTokens.Count + 2);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void TryAdd(string value)
        {
            if (value.Length > 0 && seen.Add(value))
            {
                list.Add(value);
            }
        }

        foreach (var token in requiredTokens)
        {
            if (token.IsNumericOrUnit && token.UnitAliases.Length > 0)
            {
                // Dimension token (e.g. "20x25" -> aliases ["20", "25"]): keep both numeric parts for raw SQL matching
                if (token.Stem.Contains('x', StringComparison.Ordinal) && token.UnitAliases.All(IsNumericLiteral))
                {
                    foreach (var dimPart in token.UnitAliases)
                    {
                        TryAdd(dimPart);
                    }

                    continue;
                }

                // Glued/spaced measurement (e.g. "30m" -> aliases ["30", ...]): match numeric core so "30 м" / "30м" / "30m" all hit
                if (IsNumericLiteral(token.UnitAliases[0]))
                {
                    TryAdd(token.UnitAliases[0]);
                    continue;
                }
            }

            TryAdd(token.Stem);
        }

        return list.ToArray();
    }

    private static string[] ExtractTranslitSqlTokens(
        IReadOnlyList<AnalyzedToken> requiredTokens,
        string[] baseSqlTokens,
        string[] defaultTranslitStems)
    {
        if (defaultTranslitStems.Length == 0)
        {
            return [];
        }

        var list = new List<string>(requiredTokens.Count + 2);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void TryAdd(string value)
        {
            if (value.Length > 0 && seen.Add(value))
            {
                list.Add(value);
            }
        }

        foreach (var token in requiredTokens)
        {
            if (token.TranslitVariants.Length > 0)
            {
                TryAdd(token.TranslitVariants[0]);
            }
            else if (token.IsNumericOrUnit && token.UnitAliases.Length > 0 && IsNumericLiteral(token.UnitAliases[0]))
            {
                TryAdd(token.UnitAliases[0]);
            }
            else
            {
                TryAdd(token.Stem);
            }
        }

        var result = list.ToArray();
        return result.SequenceEqual(baseSqlTokens, StringComparer.Ordinal) ? [] : result;
    }

    private static bool IsNumericLiteral(string value) =>
        value.Length > 0 && value.All(static c => char.IsAsciiDigit(c) || c == '.');
}
