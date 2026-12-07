using PoliValko.Infrastructure.Text.Search;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Console.Products;

/// <summary>
/// Compatibility facade delegating console product query parsing to the shared
/// <see cref="SearchQueryAnalyzer"/>, <see cref="SearchBarcodeParser"/>, and <see cref="SearchTextNormalizer"/>.
/// </summary>
internal static class ConsoleProductSearchParser
{
    public const string HomoglyphFrom = SearchTextNormalizer.HomoglyphFromSql;
    public const string HomoglyphTo = SearchTextNormalizer.HomoglyphToSql;
    public const string ApostropheFrom = "’ʼ`";
    public const string ApostropheTo = "'''";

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
        var analyzed = SearchQueryAnalyzer.Analyze(raw);
        if (analyzed.Normalized.Length == 0)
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

        var layoutAlt = analyzed.FullLayoutAlternatives.FirstOrDefault();
        var altCompact = layoutAlt is not null ? SearchTextNormalizer.CompactAlphanumeric(layoutAlt) : null;
        if (string.Equals(altCompact, analyzed.CompactCode, StringComparison.Ordinal))
        {
            altCompact = null;
        }

        var tokens = analyzed.IsBarcodeOnlyIntent
            ? []
            : analyzed.AllTokens.Select(static t => t.Stem).Distinct(StringComparer.Ordinal).ToArray();

        var altTokens = !analyzed.IsBarcodeOnlyIntent && layoutAlt is not null
            ? SearchQueryAnalyzer.Analyze(layoutAlt).AllTokens.Select(static t => t.Stem).Distinct(StringComparer.Ordinal).ToArray()
            : [];
        if (altTokens.SequenceEqual(tokens, StringComparer.Ordinal))
        {
            altTokens = [];
        }

        var homoglyphTokens = analyzed.IsBarcodeOnlyIntent
            ? []
            : tokens.Select(SearchTextNormalizer.FoldHomoglyphs).Where(static t => t.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

        var hasCyrillic = analyzed.Normalized.Any(SearchTextNormalizer.IsCyrillic);
        var translitTokens = !analyzed.IsBarcodeOnlyIntent && hasCyrillic
            ? tokens.Select(static t => t.Any(SearchTextNormalizer.IsCyrillic) ? Transliteration.ToSlug(t) : t)
                .Where(static t => t.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToArray()
            : [];
        if (translitTokens.SequenceEqual(tokens, StringComparer.Ordinal))
        {
            translitTokens = [];
        }

        var allowFuzzy = analyzed.AllowFuzzy;
        var fuzzyTerm = allowFuzzy ? analyzed.Normalized : string.Empty;
        var altFuzzyTerm = allowFuzzy && layoutAlt is { Length: >= 4 } && !string.Equals(layoutAlt, analyzed.Normalized, StringComparison.Ordinal)
            ? layoutAlt
            : null;

        return new ParsedQuery(
            CleanedLower: analyzed.IsProductUrl && analyzed.UrlSlugCandidate is not null ? analyzed.UrlSlugCandidate : analyzed.Normalized,
            LayoutAltLower: layoutAlt,
            SlugCandidate: analyzed.UrlSlugCandidate,
            CompactCode: analyzed.CompactCode,
            AltCompactCode: altCompact,
            HomoglyphCompactCode: analyzed.HomoglyphCompactCode,
            BarcodeCandidates: analyzed.BarcodeCandidates,
            Tokens: tokens,
            AltTokens: altTokens,
            HomoglyphTokens: homoglyphTokens,
            TranslitTokens: translitTokens,
            FuzzyTerm: fuzzyTerm,
            AltFuzzyTerm: altFuzzyTerm,
            IsBarcodeOnlyIntent: analyzed.IsBarcodeOnlyIntent,
            AllowFuzzyFallback: allowFuzzy);
    }

    public static string FoldHomoglyphs(string input) => SearchTextNormalizer.FoldHomoglyphs(input);
}
