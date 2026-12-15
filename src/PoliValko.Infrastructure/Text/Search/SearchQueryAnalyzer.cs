using System.Text.RegularExpressions;

namespace PoliValko.Infrastructure.Text.Search;

/// <summary>Options controlling query analysis and token extraction.</summary>
public sealed record SearchQueryOptions(
    int MaxTokens = 8,
    bool EnableSynonyms = true,
    bool EnableTransliteration = true,
    bool EnableKeyboardLayout = true,
    bool EnableBarcodeParsing = true,
    bool AllowSingleLetterFallback = false);

/// <summary>One normalized, enriched token from a user's search query.</summary>
public sealed record AnalyzedToken(
    string Original,
    string Normalized,
    string Stem,
    string Compact,
    string Homoglyph,
    bool IsStopWord,
    bool IsNumericOrUnit,
    bool IsLatin,
    string[] UnitAliases,
    string[] LayoutVariants,
    string[] LayoutDisplayVariants,
    string[] TranslitVariants,
    string[] Synonyms)
{
    public string CompactHomoglyph { get; } = SearchTextNormalizer.FoldHomoglyphs(Compact);
}

/// <summary>Complete analytical breakdown of a raw search query, ready for both in-memory scoring and SQL queries.</summary>
public sealed record AnalyzedQuery(
    string Raw,
    string Normalized,
    string CompactCode,
    string HomoglyphCompactCode,
    string? UrlSlugCandidate,
    bool IsProductUrl,
    string[] BarcodeCandidates,
    bool IsBarcodeOnlyIntent,
    bool HasNumericOrUnit,
    IReadOnlyList<AnalyzedToken> RequiredTokens,
    IReadOnlyList<AnalyzedToken> OptionalStopWords,
    IReadOnlyList<string> FullLayoutAlternatives,
    string? PhoneDigits,
    bool AllowFuzzy)
{
    public bool IsEmpty =>
        Normalized.Length == 0
        || (RequiredTokens.Count == 0 && BarcodeCandidates.Length == 0 && UrlSlugCandidate is null && PhoneDigits is null);

    public IReadOnlyList<AnalyzedToken> AllTokens =>
        OptionalStopWords.Count == 0
            ? RequiredTokens
            : [.. RequiredTokens, .. OptionalStopWords];

    public static readonly AnalyzedQuery Empty = new(
        Raw: string.Empty,
        Normalized: string.Empty,
        CompactCode: string.Empty,
        HomoglyphCompactCode: string.Empty,
        UrlSlugCandidate: null,
        IsProductUrl: false,
        BarcodeCandidates: [],
        IsBarcodeOnlyIntent: false,
        HasNumericOrUnit: false,
        RequiredTokens: [],
        OptionalStopWords: [],
        FullLayoutAlternatives: [],
        PhoneDigits: null,
        AllowFuzzy: false);
}

/// <summary>
/// Central query analyzer used by Catalog, Console, POS, Accounting, Ordering, Customers, and Delivery.
/// Produces normalized tokens, canonical measurement units, UK/RU/EN keyboard-layout flips, Cyrillic/Latin
/// homoglyphs, bidirectional transliterations, domain synonyms, barcode/GTIN variants, and Ukrainian phone digits.
/// </summary>
public static partial class SearchQueryAnalyzer
{
    private static readonly SearchQueryOptions DefaultOptions = new();

    private static readonly char[] TokenTrimEdges =
        ['.', ',', ';', ':', '!', '?', '(', ')', '[', ']', '{', '}', '«', '»', '“', '”', '\'', '-', '+', '*', '_'];

    [GeneratedRegex(@"[\s()«»“”]+")]
    private static partial Regex SplitRegex();

    [GeneratedRegex(@"^[a-z0-9,.;'\[\]]+$")]
    private static partial Regex QwertyLayoutWordRegex();

    // Preserve numeric fractions and flow units such as 4л/год while separating
    // mixed input like Gardena/25мм, 1/2/Hunter and Gardena/PV-105221.
    [GeneratedRegex(@"(?!(?<=л)/(?:год|ч)\b|(?<=l)/h\b|(?<=\d)/\d)/")]
    private static partial Regex WordSlashRegex();

    [GeneratedRegex(@"^(\p{L}{3,})(\d+(?:\.\d+)?)(\p{L}+)$")]
    private static partial Regex GluedProductMeasureRegex();

    public static AnalyzedQuery Analyze(string? rawQuery, SearchQueryOptions? options = null)
    {
        var opts = options ?? DefaultOptions;
        var raw = (rawQuery ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return AnalyzedQuery.Empty;
        }

        var normalized = SearchTextNormalizer.Normalize(raw);
        if (normalized.Length == 0)
        {
            return AnalyzedQuery.Empty;
        }

        var fullLayouts = opts.EnableKeyboardLayout
            ? SearchKeyboardLayout.FlipQueryVariants(raw)
            : [];
        var primaryLayoutAlt = fullLayouts.Count > 0 ? fullLayouts[0] : null;

        var barcode = opts.EnableBarcodeParsing
            ? SearchBarcodeParser.Parse(normalized, primaryLayoutAlt)
            : new SearchBarcodeParser.BarcodeAnalysis(null, false, [], false, false);

        var workingText = barcode.IsProductUrl && barcode.UrlSlugCandidate is not null
            ? barcode.UrlSlugCandidate
            : normalized;

        // Keep the complete SKU (e.g. T02227834) alongside a possible scanner
        // suffix. BarcodeCandidates still covers a scan appended to stale text.
        var compactCode = barcode.IsBarcodeOnlyIntent && !barcode.RescuedGluedPrefix
            ? (barcode.BarcodeCandidates.FirstOrDefault() ?? string.Empty)
            : SearchTextNormalizer.CompactAlphanumeric(workingText);
        var homoglyphCompact = barcode.IsBarcodeOnlyIntent
            ? string.Empty
            : SearchTextNormalizer.FoldHomoglyphs(compactCode);

        var phoneDigits = SearchTextNormalizer.ExtractPhoneSearchDigits(raw);

        var requiredTokens = new List<AnalyzedToken>(opts.MaxTokens);
        var optionalStopWords = new List<AnalyzedToken>();

        if (!barcode.IsBarcodeOnlyIntent)
        {
            var rawSplit = SplitRawTokens(workingText);
            var measured = SearchUnitNormalizer.ExtractMeasureTokens(rawSplit);
            var seenStems = new HashSet<string>(StringComparer.Ordinal);

            foreach (var unitToken in measured)
            {
                var token = unitToken.Canonical;
                if (string.IsNullOrEmpty(token))
                {
                    continue;
                }

                if (!token.Any(char.IsLetterOrDigit))
                {
                    continue;
                }

                if (token.Length == 1 && !char.IsAsciiDigit(token[0]))
                {
                    continue;
                }

                var isStopWord = SearchStemmer.StopWords.Contains(token);
                var isNumericOrUnit = token.Any(char.IsAsciiDigit);
                var stem = isNumericOrUnit ? token : SearchStemmer.Stem(token);
                var compact = SearchTextNormalizer.CompactAlphanumeric(token);
                var homoglyph = SearchTextNormalizer.FoldHomoglyphs(stem);
                var isLatin = SearchTextNormalizer.IsPureLatinToken(token);

                var rawLayoutFlips = opts.EnableKeyboardLayout && !isStopWord && !isNumericOrUnit
                    ? SearchKeyboardLayout.FlipTokenVariants(token)
                    : [];
                var layoutPairs = rawLayoutFlips
                    .Select(v => (Display: v, Stem: SearchStemmer.Stem(v)))
                    .Where(p => p.Stem.Length > 0 && !string.Equals(p.Stem, stem, StringComparison.Ordinal))
                    .DistinctBy(static p => p.Stem, StringComparer.Ordinal)
                    .ToArray();
                var layoutVariants = layoutPairs.Select(static p => p.Stem).ToArray();
                var layoutDisplayVariants = layoutPairs.Select(static p => p.Display).ToArray();

                var translitVariants = opts.EnableTransliteration && !isStopWord && !isNumericOrUnit
                    ? SearchTransliterator.CrossScriptVariants(token)
                        .Select(v => SearchStemmer.Stem(SearchTextNormalizer.Normalize(v)))
                        .Where(v => v.Length >= 2 && !string.Equals(v, stem, StringComparison.Ordinal))
                        .Distinct(StringComparer.Ordinal)
                        .ToArray()
                    : [];

                var synonyms = opts.EnableSynonyms && !isStopWord && !isNumericOrUnit
                    ? CollectSynonyms(stem, layoutVariants, translitVariants)
                    : [];

                var analyzed = new AnalyzedToken(
                    Original: token,
                    Normalized: token,
                    Stem: stem,
                    Compact: compact,
                    Homoglyph: homoglyph,
                    IsStopWord: isStopWord,
                    IsNumericOrUnit: isNumericOrUnit,
                    IsLatin: isLatin,
                    UnitAliases: unitToken.Aliases.ToArray(),
                    LayoutVariants: layoutVariants,
                    LayoutDisplayVariants: layoutDisplayVariants,
                    TranslitVariants: translitVariants,
                    Synonyms: synonyms);

                if (isStopWord)
                {
                    if (!optionalStopWords.Any(s => string.Equals(s.Normalized, token, StringComparison.Ordinal)))
                    {
                        optionalStopWords.Add(analyzed);
                    }

                    continue;
                }

                if (seenStems.Add(stem))
                {
                    requiredTokens.Add(analyzed);
                    if (requiredTokens.Count >= opts.MaxTokens)
                    {
                        break;
                    }
                }
            }

            if (requiredTokens.Count == 0 && opts.AllowSingleLetterFallback)
            {
                var single = workingText.Trim(TokenTrimEdges);
                if (single.Length == 1 && char.IsLetter(single[0]))
                {
                    requiredTokens.Add(new AnalyzedToken(
                        Original: single,
                        Normalized: single,
                        Stem: single,
                        Compact: single,
                        Homoglyph: SearchTextNormalizer.FoldHomoglyphs(single),
                        IsStopWord: false,
                        IsNumericOrUnit: false,
                        IsLatin: char.IsAsciiLetter(single[0]),
                        UnitAliases: [],
                        LayoutVariants: [],
                        LayoutDisplayVariants: [],
                        TranslitVariants: [],
                        Synonyms: []));
                }
            }
        }

        // Pure punctuation or stop-word-only queries should NOT match codes/barcodes.
        var hasContent = requiredTokens.Count > 0 || barcode.IsBarcodeOnlyIntent || barcode.IsProductUrl;
        var effectiveBarcodes = hasContent ? barcode.BarcodeCandidates : [];
        var effectiveCompact = hasContent ? compactCode : string.Empty;
        var effectiveHomoglyphCompact = hasContent ? homoglyphCompact : string.Empty;

        var hasNumericOrUnit = requiredTokens.Any(static t => t.IsNumericOrUnit);

        // Allow fuzzy fallback for any non-barcode-only, non-URL query containing at least one alphabetic word >= 4 chars
        // (even when paired with numbers/units like "секатр 200мм"!).
        var allowFuzzy = !barcode.IsBarcodeOnlyIntent
            && !barcode.IsProductUrl
            && requiredTokens.Any(static t => !t.IsNumericOrUnit && t.Stem.Length >= SearchFuzzyMatcher.MinFuzzyLength);

        return new AnalyzedQuery(
            Raw: raw,
            Normalized: normalized,
            CompactCode: effectiveCompact,
            HomoglyphCompactCode: effectiveHomoglyphCompact,
            UrlSlugCandidate: barcode.UrlSlugCandidate,
            IsProductUrl: barcode.IsProductUrl,
            BarcodeCandidates: effectiveBarcodes,
            IsBarcodeOnlyIntent: barcode.IsBarcodeOnlyIntent,
            HasNumericOrUnit: hasNumericOrUnit,
            RequiredTokens: requiredTokens,
            OptionalStopWords: optionalStopWords,
            FullLayoutAlternatives: fullLayouts,
            PhoneDigits: phoneDigits,
            AllowFuzzy: allowFuzzy);
    }

    /// <summary>Splits normalized text into clean tokens preserving fractions (1/2"), decimals (1.5), and hyphens inside codes.</summary>
    public static List<string> SplitRawTokens(string normalizedText)
    {
        if (string.IsNullOrEmpty(normalizedText))
        {
            return [];
        }

        var parts = SplitRegex().Split(normalizedText);
        var result = new List<string>(parts.Length);
        foreach (var rawPart in parts)
        {
            if (rawPart.Length == 0)
            {
                continue;
            }

            // A bracket can be a keyboard-layout letter. Commas and semicolons
            // separate words here. Their layout interpretation is tried separately.
            if (QwertyLayoutWordRegex().IsMatch(rawPart)
                && rawPart.Any(char.IsAsciiLetter)
                && rawPart.Any(static c => c is '[' or ']'))
            {
                var trimmedQwerty = rawPart.Trim('(', ')', '{', '}', '!', '?', '"', '+', '*');
                if (trimmedQwerty.Length >= 2)
                {
                    result.Add(trimmedQwerty);
                    continue;
                }
            }

            foreach (var piece in rawPart.Split([',', ';', '[', ']', '{', '}'], StringSplitOptions.RemoveEmptyEntries))
            {
                // Keep trailing '"' on fractions/numbers (e.g. 1/2", 3/4", 1"), strip quotes otherwise.
                var part = piece.Trim(TokenTrimEdges);
                if (part.Length == 0)
                {
                    continue;
                }

                if (part.StartsWith('"'))
                {
                    part = part.TrimStart('"');
                }

                if (part.EndsWith('"') && (part.Length == 1 || !char.IsAsciiDigit(part[^2])))
                {
                    part = part.TrimEnd('"');
                }

                part = part.Trim(TokenTrimEdges);
                if (part.Length == 0)
                {
                    continue;
                }

                if (part.Contains('/') && !SearchUnitNormalizer.IsUnitWord(part)
                    && WordSlashRegex().IsMatch(part))
                {
                    foreach (var sub in WordSlashRegex().Split(part))
                    {
                        var cleanSub = sub.Trim(TokenTrimEdges);
                        if (cleanSub.Length > 0)
                        {
                            result.Add(cleanSub);
                        }
                    }

                    continue;
                }

                if (part.Length >= 5 && char.IsLetter(part[0]) && char.IsLetter(part[^1]) && part.Any(char.IsAsciiDigit))
                {
                    var measure = GluedProductMeasureRegex().Match(part);
                    if (measure.Success && SearchUnitNormalizer.IsUnitWord(measure.Groups[3].Value))
                    {
                        result.Add(measure.Groups[1].Value);
                        result.Add(part[measure.Groups[2].Index..]);
                        continue;
                    }
                }

                // Handle hyphenated compound words ("чудо-лопата", "пістолет-розпилювач") while keeping code-like tokens ("GR-600") intact.
                if (part.Contains('-') && !part.Any(char.IsAsciiDigit))
                {
                    var segments = part.Split('-', StringSplitOptions.RemoveEmptyEntries);
                    if (segments.Length > 1 && segments.All(static s => s.Length >= 2))
                    {
                        foreach (var seg in segments)
                        {
                            result.Add(seg);
                        }

                        continue;
                    }
                }

                result.Add(part);
            }
        }

        return result;
    }

    /// <summary>Tokenizes document text into searchable normalized tokens + canonical unit tokens.</summary>
    public static string[] TokenizeDocumentText(string? text)
    {
        var normalized = SearchTextNormalizer.Normalize(text);
        if (normalized.Length == 0)
        {
            return [];
        }

        var rawSplit = SplitRawTokens(normalized);
        var measured = SearchUnitNormalizer.ExtractMeasureTokens(rawSplit);
        var tokens = new List<string>(measured.Count + 4);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in measured)
        {
            if (item.Canonical.Length > 0 && seen.Add(item.Canonical))
            {
                tokens.Add(item.Canonical);
            }

            foreach (var alias in item.Aliases)
            {
                if (alias.Length > 0 && seen.Add(alias))
                {
                    tokens.Add(alias);
                }
            }

            // Also index hyphenated code parts (e.g. "GR-600" -> "gr-600", "gr600", "gr", "600")
            if (item.Canonical.Contains('-'))
            {
                var compact = SearchTextNormalizer.CompactAlphanumeric(item.Canonical);
                if (compact.Length > 0 && seen.Add(compact))
                {
                    tokens.Add(compact);
                }

                foreach (var seg in item.Canonical.Split('-', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (seg.Length > 0 && seen.Add(seg))
                    {
                        tokens.Add(seg);
                    }
                }
            }
        }

        return tokens.ToArray();
    }

    private static string[] CollectSynonyms(string stem, string[] layoutVariants, string[] translitVariants)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { stem };

        void AddFor(string candidate)
        {
            foreach (var syn in SearchSynonymDictionary.GetSynonyms(candidate))
            {
                if (seen.Add(syn))
                {
                    list.Add(syn);
                }
            }
        }

        AddFor(stem);
        foreach (var layout in layoutVariants)
        {
            AddFor(layout);
        }

        foreach (var translit in translitVariants)
        {
            AddFor(translit);
        }

        return list.Count == 0 ? [] : list.ToArray();
    }
}
