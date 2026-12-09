using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Console.Features.Accounting;

internal sealed record AccountingSearchInput(
    bool HasQuery,
    string Lower,
    string LayoutAlt,
    string CompactCode,
    string AltCompactCode,
    string HomoglyphCompactCode,
    string PhoneDigits,
    string[] BarcodeCandidates,
    string[] Tokens,
    string[] RawTokens,
    string[] AltTokens,
    string[] HomoglyphTokens,
    string[] TranslitTokens,
    string FuzzyTerm,
    string AltFuzzyTerm,
    float FuzzyThreshold,
    bool HasTokens,
    bool HasRawTokens,
    bool HasAltTokens,
    bool HasHomoglyphTokens,
    bool HasTranslitTokens,
    bool HasBarcodes,
    bool HasPhoneDigits,
    bool HasFallbackLiteral,
    bool IsBarcodeOnlyIntent,
    bool AllowFuzzy)
{
    public static readonly AccountingSearchInput Empty = new(
        HasQuery: false,
        Lower: string.Empty,
        LayoutAlt: string.Empty,
        CompactCode: string.Empty,
        AltCompactCode: string.Empty,
        HomoglyphCompactCode: string.Empty,
        PhoneDigits: string.Empty,
        BarcodeCandidates: [],
        Tokens: [],
        RawTokens: [],
        AltTokens: [],
        HomoglyphTokens: [],
        TranslitTokens: [],
        FuzzyTerm: string.Empty,
        AltFuzzyTerm: string.Empty,
        FuzzyThreshold: 0.42f,
        HasTokens: false,
        HasRawTokens: false,
        HasAltTokens: false,
        HasHomoglyphTokens: false,
        HasTranslitTokens: false,
        HasBarcodes: false,
        HasPhoneDigits: false,
        HasFallbackLiteral: false,
        IsBarcodeOnlyIntent: false,
        AllowFuzzy: false);
}

internal static class AccountingSearch
{
    internal static readonly string[] UnitAttributeNames =
    [
        "одиниця виміру", "од. виміру", "одиниця", "unit",
    ];

    internal static readonly string[] BarcodeAndCodeAttributeNames =
        [.. SearchBarcodeParser.BarcodeAttributeNames, .. SearchBarcodeParser.CodeAttributeNames];

    internal static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static int ClampPageSize(int? value, int defaultSize = 50, int maxSize = 200) =>
        Math.Clamp(value ?? defaultSize, 1, maxSize);

    internal static AccountingSearchInput Build(string? rawQuery, bool enableBarcodeParsing = true)
    {
        var trimmed = NullIfBlank(rawQuery);
        if (trimmed is null)
        {
            return AccountingSearchInput.Empty;
        }

        var options = new SearchQueryOptions(
            EnableBarcodeParsing: enableBarcodeParsing,
            AllowSingleLetterFallback: true);
        var terms = SqlSearch.Build(trimmed, options);
        var lower = terms.CleanedLower;
        if (lower.Length == 0)
        {
            return AccountingSearchInput.Empty;
        }

        var layoutAlt = terms.LayoutAltLower ?? string.Empty;
        var compactCode = terms.CompactCode;
        var altCompactCode = layoutAlt.Length > 0 ? SearchTextNormalizer.CompactAlphanumeric(layoutAlt) : string.Empty;
        if (string.Equals(altCompactCode, compactCode, StringComparison.Ordinal))
        {
            altCompactCode = string.Empty;
        }

        var homoglyphCompact = terms.HomoglyphCompactCode;
        var phoneDigits = terms.PhoneDigits ?? string.Empty;
        var tokens = terms.RequiredStems;
        string[] rawTokens = [];
        if (!terms.IsBarcodeOnlyIntent)
        {
            var split = SearchQueryAnalyzer.SplitRawTokens(lower);
            var rawList = new List<string>(Math.Min(split.Count, 8));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in split)
            {
                if (part.Length == 0 || !part.Any(char.IsLetterOrDigit)) continue;
                if (part.Length == 1 && !char.IsAsciiDigit(part[0])) continue;
                if (SearchStemmer.StopWords.Contains(part)) continue;
                var stem = part.Any(char.IsAsciiDigit) ? part : SearchStemmer.Stem(part);
                if (seen.Add(stem))
                {
                    rawList.Add(stem);
                    if (rawList.Count >= 8) break;
                }
            }

            if (rawList.Count > 0 && !rawList.SequenceEqual(tokens, StringComparer.Ordinal))
            {
                rawTokens = rawList.ToArray();
            }
        }

        var altTokens = terms.AltStems;
        var homoglyphTokens = terms.HomoglyphStems;
        var translitTokens = terms.TranslitStems;
        var barcodeCandidates = terms.BarcodeCandidates;
        var allowFuzzy = terms.AllowFuzzy && terms.FuzzyTerm.Length > 0;
        var fuzzyTerm = allowFuzzy ? terms.FuzzyTerm : string.Empty;
        var altFuzzyTerm = allowFuzzy ? (terms.AltFuzzyTerm ?? string.Empty) : string.Empty;
        var fuzzyThreshold = lower.Length >= 5 ? 0.40f : 0.48f;
        var hasFallbackLiteral = terms.IsEmpty && lower.Length > 0;

        return new AccountingSearchInput(
            HasQuery: true,
            Lower: lower,
            LayoutAlt: layoutAlt,
            CompactCode: compactCode,
            AltCompactCode: altCompactCode,
            HomoglyphCompactCode: homoglyphCompact,
            PhoneDigits: phoneDigits,
            BarcodeCandidates: barcodeCandidates,
            Tokens: tokens,
            RawTokens: rawTokens,
            AltTokens: altTokens,
            HomoglyphTokens: homoglyphTokens,
            TranslitTokens: translitTokens,
            FuzzyTerm: fuzzyTerm,
            AltFuzzyTerm: altFuzzyTerm,
            FuzzyThreshold: fuzzyThreshold,
            HasTokens: tokens.Length > 0,
            HasRawTokens: rawTokens.Length > 0,
            HasAltTokens: altTokens.Length > 0,
            HasHomoglyphTokens: homoglyphTokens.Length > 0,
            HasTranslitTokens: translitTokens.Length > 0,
            HasBarcodes: barcodeCandidates.Length > 0,
            HasPhoneDigits: phoneDigits.Length > 0,
            HasFallbackLiteral: hasFallbackLiteral,
            IsBarcodeOnlyIntent: terms.IsBarcodeOnlyIntent,
            AllowFuzzy: allowFuzzy);
    }

    internal static (
        string P1,
        string? P2,
        string? PAlt,
        string? PTranslit,
        string? BarcodeTrgm,
        string? PhoneLike,
        string? TrgmFuzzy,
        string? TrgmAltFuzzy) BuildDocumentCandidatePatterns(AccountingSearchInput search)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var orderedTokens = search.Tokens
            .OrderByDescending(t => t.Length)
            .ThenByDescending(t => t.Any(char.IsAsciiDigit))
            .ThenBy(t => t, StringComparer.Ordinal)
            .ToList();

        var primaryRaw = orderedTokens.FirstOrDefault() ?? search.Lower;
        seen.Add(primaryRaw);
        var p1 = SqlLike.Contains(primaryRaw);

        string? p2 = null;
        var secondToken = orderedTokens.Skip(1).FirstOrDefault(t => t.Length >= 4 && seen.Add(t));
        if (secondToken is not null)
        {
            p2 = SqlLike.Contains(secondToken);
        }
        else
        {
            // Support compact alphanumeric codes without hyphens (e.g. "пн12345" -> "%12345%")
            var digitRun = ExtractLongestDigitRun(search.Lower);
            if (digitRun.Length >= 4 && seen.Add(digitRun))
            {
                p2 = SqlLike.Contains(digitRun);
            }
        }

        var altToken = search.AltTokens
            .OrderByDescending(t => t.Length)
            .FirstOrDefault(t => t.Length >= 3 && seen.Add(t));
        var pAlt = altToken is not null ? SqlLike.Contains(altToken) : null;

        var translitToken = search.TranslitTokens
            .OrderByDescending(t => t.Length)
            .FirstOrDefault(t => t.Length >= 3 && seen.Add(t));
        var pTranslit = translitToken is not null ? SqlLike.Contains(translitToken) : null;

        string? barcodeTrgm = null;
        if (search.HasBarcodes)
        {
            var shortestBarcode = search.BarcodeCandidates
                .Where(c => c.Length >= 6)
                .OrderBy(c => c.Length)
                .FirstOrDefault()
                ?? search.BarcodeCandidates[0];
            if (!string.IsNullOrEmpty(shortestBarcode))
            {
                barcodeTrgm = SqlLike.Contains(shortestBarcode);
            }
        }

        var phoneLike = search.HasPhoneDigits ? SqlLike.Contains(search.PhoneDigits) : null;
        var trgmFuzzy = search.AllowFuzzy && search.FuzzyTerm.Length >= 4 ? search.FuzzyTerm : null;
        var trgmAltFuzzy = search.AllowFuzzy && search.AltFuzzyTerm.Length >= 4 ? search.AltFuzzyTerm : null;

        return (p1, p2, pAlt, pTranslit, barcodeTrgm, phoneLike, trgmFuzzy, trgmAltFuzzy);
    }

    private static string ExtractLongestDigitRun(string input)
    {
        var bestStart = 0;
        var bestLen = 0;
        var curStart = -1;
        for (var i = 0; i < input.Length; i++)
        {
            if (char.IsAsciiDigit(input[i]))
            {
                if (curStart < 0) curStart = i;
                var len = i - curStart + 1;
                if (len > bestLen)
                {
                    bestStart = curStart;
                    bestLen = len;
                }
            }
            else
            {
                curStart = -1;
            }
        }

        return bestLen > 0 ? input.Substring(bestStart, bestLen) : string.Empty;
    }
}
