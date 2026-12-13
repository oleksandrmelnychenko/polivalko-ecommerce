using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Infrastructure.Persistence;

/// <summary>
/// Shared SQL/EF Core query building helpers for modules searching large PostgreSQL tables
/// (Orders, Accounting documents/partners/stock, Customers, Delivery, Audit, etc.).
/// Guarantees safe LIKE escaping, Russian/Ukrainian/homoglyph parity with <see cref="SearchTextNormalizer"/>,
/// and multi-token/layout/translit pattern expansion.
/// </summary>
public static class SqlSearch
{
    public const string Escape = SqlLike.Escape;

    public const string HomoglyphFrom = SearchTextNormalizer.HomoglyphFromSql;
    public const string HomoglyphTo = SearchTextNormalizer.HomoglyphToSql;
    public const string NormalizeFrom = SearchTextNormalizer.NormalizeFromSql;
    public const string NormalizeTo = SearchTextNormalizer.NormalizeToSql;

    /// <summary>
    /// Normalized query payload formatted specifically for parameterized PostgreSQL raw SQL and EF Core queries.
    /// </summary>
    public sealed record SqlSearchTerms(
        string CleanedLower,
        string CompactCode,
        string HomoglyphCompactCode,
        string? LayoutAltLower,
        string? PhoneDigits,
        string[] RequiredStems,
        string[] AltStems,
        string[] HomoglyphStems,
        string[] TranslitStems,
        string[] BarcodeCandidates,
        string[] ContainsPatterns,
        string[] AltContainsPatterns,
        string FuzzyTerm,
        string? AltFuzzyTerm,
        bool IsBarcodeOnlyIntent,
        bool AllowFuzzy)
    {
        public bool IsEmpty =>
            CleanedLower.Length == 0
            || (RequiredStems.Length == 0 && BarcodeCandidates.Length == 0 && PhoneDigits is null);
    }

    // Only use trigram fallback for names. Keep phones, references, short
    // abbreviations and mixed alphanumeric identifiers on the exact path.
    public static string[] FuzzyNameWords(string term)
    {
        var words = SearchTextNormalizer.Normalize(term)
            .Split([' ', ',', ';', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > 6 || words.Any(static word =>
            word.Length is < 4 or > 64 || !word.All(char.IsLetter)))
        {
            return [];
        }

        // Use the longest word to narrow candidates via the pg_trgm GIN index.
        return words.Distinct(StringComparer.Ordinal).OrderByDescending(static word => word.Length).ToArray();
    }

    public static SqlSearchTerms Build(string? rawQuery, SearchQueryOptions? options = null)
    {
        var analyzed = SearchQueryAnalyzer.Analyze(rawQuery, options);
        if (analyzed.IsEmpty)
        {
            return new SqlSearchTerms(
                CleanedLower: string.Empty,
                CompactCode: string.Empty,
                HomoglyphCompactCode: string.Empty,
                LayoutAltLower: null,
                PhoneDigits: null,
                RequiredStems: [],
                AltStems: [],
                HomoglyphStems: [],
                TranslitStems: [],
                BarcodeCandidates: [],
                ContainsPatterns: [],
                AltContainsPatterns: [],
                FuzzyTerm: string.Empty,
                AltFuzzyTerm: null,
                IsBarcodeOnlyIntent: false,
                AllowFuzzy: false);
        }

        var requiredStems = analyzed.RequiredTokens.Select(static t => t.Stem).ToArray();
        var layoutAltLower = analyzed.FullLayoutAlternatives.FirstOrDefault();

        var altStems = layoutAltLower is not null
            ? SearchQueryAnalyzer.Analyze(layoutAltLower, options).RequiredTokens.Select(static t => t.Stem).ToArray()
            : [];
        if (altStems.SequenceEqual(requiredStems, StringComparer.Ordinal))
        {
            altStems = [];
        }

        var homoglyphStems = analyzed.RequiredTokens
            .Select(static t => t.Homoglyph)
            .Where(static s => s.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        // Preserve token-count parity for translit: every required token must keep a representation
        // so short numeric tokens like "20" in "добриво 20" are NEVER dropped!
        var hasTranslit = analyzed.RequiredTokens.Any(static t => t.TranslitVariants.Length > 0);
        var translitStems = hasTranslit
            ? analyzed.RequiredTokens
                .Select(static t => t.TranslitVariants.Length > 0 ? t.TranslitVariants[0] : t.Stem)
                .ToArray()
            : [];
        if (translitStems.SequenceEqual(requiredStems, StringComparer.Ordinal))
        {
            translitStems = [];
        }

        var containsPatterns = requiredStems.Select(SqlLike.Contains).ToArray();
        var altContainsPatterns = altStems.Select(SqlLike.Contains).ToArray();

        var fuzzyTerm = analyzed.AllowFuzzy ? analyzed.Normalized : string.Empty;
        var altFuzzyTerm = analyzed.AllowFuzzy && layoutAltLower is { Length: >= 4 } && !string.Equals(layoutAltLower, analyzed.Normalized, StringComparison.Ordinal)
            ? layoutAltLower
            : null;

        return new SqlSearchTerms(
            CleanedLower: analyzed.Normalized,
            CompactCode: analyzed.CompactCode,
            HomoglyphCompactCode: analyzed.HomoglyphCompactCode,
            LayoutAltLower: layoutAltLower,
            PhoneDigits: analyzed.PhoneDigits,
            RequiredStems: requiredStems,
            AltStems: altStems,
            HomoglyphStems: homoglyphStems,
            TranslitStems: translitStems,
            BarcodeCandidates: analyzed.BarcodeCandidates,
            ContainsPatterns: containsPatterns,
            AltContainsPatterns: altContainsPatterns,
            FuzzyTerm: fuzzyTerm,
            AltFuzzyTerm: altFuzzyTerm,
            IsBarcodeOnlyIntent: analyzed.IsBarcodeOnlyIntent,
            AllowFuzzy: analyzed.AllowFuzzy);
    }

    /// <summary>
    /// Returns deduplicated escaped ILIKE "%token%" patterns for a single query token across its stem,
    /// layout flip, translit, and synonyms — convenient for EF Core per-token OR filters on small/medium queries.
    /// </summary>
    public static string[] TokenLikePatterns(AnalyzedToken token, int maxVariants = 8)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>(maxVariants);

        void TryAdd(string value)
        {
            if (list.Count >= maxVariants || string.IsNullOrEmpty(value))
            {
                return;
            }

            if (set.Add(value))
            {
                list.Add(SqlLike.Contains(value));
            }
        }

        TryAdd(token.Stem);
        if (!string.Equals(token.Normalized, token.Stem, StringComparison.Ordinal))
        {
            TryAdd(token.Normalized);
        }

        foreach (var ua in token.UnitAliases) TryAdd(ua);
        foreach (var lv in token.LayoutVariants) TryAdd(lv);
        foreach (var tv in token.TranslitVariants) TryAdd(tv);
        foreach (var syn in token.Synonyms) TryAdd(syn);

        return list.ToArray();
    }
}
