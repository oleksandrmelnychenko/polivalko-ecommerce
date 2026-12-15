using System.Numerics;

namespace PoliValko.Infrastructure.Text.Search;

/// <summary>Semantic field categories with calibrated analytical weights.</summary>
public enum SearchFieldKind
{
    TitleHead = 0,
    DisplayName = 1,
    Name = 2,
    Brand = 3,
    CategoryDirect = 4,
    Variant = 5,
    Attributes = 6,
    CategoryAncestors = 7,
    Labels = 8,
    Supplier = 9,
    Slug = 10,
    Seo = 11,
    Description = 12,
    Code = 13,
    Other = 14,
}

/// <summary>One weighted text field belonging to a searchable document.</summary>
public readonly record struct SearchFieldInput(SearchFieldKind Kind, string? Text, double? WeightOverride = null);

/// <summary>Raw input document fed into <see cref="SearchCorpus{TKey}"/>.</summary>
public sealed record SearchDocumentInput<TKey>(
    TKey Key,
    string SortTitle,
    string? PrimaryCode = null,
    string? Slug = null,
    IReadOnlyList<string>? Barcodes = null,
    IReadOnlyList<string>? SecondaryCodes = null,
    IReadOnlyList<SearchFieldInput>? Fields = null)
    where TKey : notnull;

/// <summary>Ranked match returned by <see cref="SearchCorpus{TKey}"/> and <see cref="AnalyticalSearchScorer"/>.</summary>
public sealed record SearchHit<TKey>(
    TKey Key,
    double Score,
    int Tier,
    bool IsExactCode,
    bool IsAboutSubject,
    int MatchedTokenCount)
    where TKey : notnull;

/// <summary>Complete ranked search outcome including approximate/fuzzy state and optional layout correction hint.</summary>
public sealed record SearchResult<TKey>(
    IReadOnlyList<SearchHit<TKey>> Hits,
    bool Approximate,
    string? CorrectedQuery)
    where TKey : notnull
{
    public static readonly SearchResult<TKey> Empty = new([], false, null);
}

/// <summary>Convenience static entry point for ad-hoc in-memory analytical search over small/medium collections.</summary>
public static class AnalyticalSearchScorer
{
    public static SearchResult<TKey> Search<TKey>(
        IReadOnlyList<SearchDocumentInput<TKey>> documents,
        string? rawQuery,
        SearchQueryOptions? options = null,
        IReadOnlySet<TKey>? allowedKeys = null,
        int? limit = null)
        where TKey : notnull =>
        SearchCorpus<TKey>.Build(documents).Search(rawQuery, options, allowedKeys, limit);
}

/// <summary>
/// Pre-indexed, immutable, thread-safe in-memory search corpus supporting sub-millisecond multi-field analytical
/// scoring, IDF rarity weighting, barcode/SKU/homoglyph lookup, UK/RU/EN transliteration, keyboard layout correction,
/// domain synonyms, unit equivalence, and first-letter-tolerant Damerau-Levenshtein fuzzy fallback.
/// </summary>
public sealed class SearchCorpus<TKey>
    where TKey : notnull
{
    private const int InvertedIndexThreshold = 64;

    private readonly ParsedDocument[] _documents;
    private readonly Dictionary<string, double> _idf;
    private readonly Dictionary<int, VocabularyEntry[]> _vocabByLength;
    private readonly Dictionary<string, List<int>> _barcodeIndex;
    private readonly Dictionary<string, List<int>> _exactCodeIndex;
    private readonly Dictionary<string, int[]>? _prefix2Postings;
    private readonly Dictionary<string, int[]>? _trigramPostings;

    private readonly record struct VocabularyEntry(string Word, ulong Letters);

    // A substitution or deletion can remove at most one distinct letter.
    // Collisions only admit extra candidates. The edit distance still decides.
    private static ulong LetterMask(string word)
    {
        ulong mask = 0;
        foreach (var ch in word)
        {
            mask |= 1UL << (ch & 63);
        }

        return mask;
    }

    public int Count => _documents.Length;

    private SearchCorpus(
        ParsedDocument[] documents,
        Dictionary<string, double> idf,
        Dictionary<int, VocabularyEntry[]> vocabByLength,
        Dictionary<string, List<int>> barcodeIndex,
        Dictionary<string, List<int>> exactCodeIndex,
        Dictionary<string, int[]>? prefix2Postings,
        Dictionary<string, int[]>? trigramPostings)
    {
        _documents = documents;
        _idf = idf;
        _vocabByLength = vocabByLength;
        _barcodeIndex = barcodeIndex;
        _exactCodeIndex = exactCodeIndex;
        _prefix2Postings = prefix2Postings;
        _trigramPostings = trigramPostings;
    }

    public static SearchCorpus<TKey> Build(IReadOnlyList<SearchDocumentInput<TKey>> inputs, bool cacheTitleOrder = false) =>
        BuildCancellable(inputs, cacheTitleOrder, CancellationToken.None);

    public static SearchCorpus<TKey> BuildCancellable(
        IReadOnlyList<SearchDocumentInput<TKey>> inputs, bool cacheTitleOrder, CancellationToken cancellationToken)
    {
        var docs = new ParsedDocument[inputs.Count];
        var docFreq = new Dictionary<string, int>(Math.Max(64, inputs.Count * 4), StringComparer.Ordinal);
        // Prefixes, trigrams and words repeat across products. Bound the initial
        // allocation and let each dictionary grow with actual vocabulary diversity.
        var vocabSet = new HashSet<string>(Math.Clamp(inputs.Count, 64, 65536), StringComparer.Ordinal);
        var sharedFields = new Dictionary<SearchFieldInput, ParsedField>();
        var uniqueTokens = new HashSet<string>(StringComparer.Ordinal);
        var barcodeIndex = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var exactCodeIndex = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var buildPostings = inputs.Count >= InvertedIndexThreshold;
        var prefix2Builder = buildPostings ? new Dictionary<string, List<int>>(Math.Clamp(inputs.Count, 256, 4096), StringComparer.Ordinal) : null;
        var trigramBuilder = buildPostings ? new Dictionary<string, List<int>>(Math.Clamp(inputs.Count, 1024, 65536), StringComparer.Ordinal) : null;
        var docPrefix2 = buildPostings ? new HashSet<string>(StringComparer.Ordinal) : null;
        var docTrigrams = buildPostings ? new HashSet<string>(StringComparer.Ordinal) : null;

        for (var i = 0; i < inputs.Count; i++)
        {
            if ((i & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            uniqueTokens.Clear();
            var doc = ParsedDocument.From(inputs[i], sharedFields, uniqueTokens);
            docs[i] = doc;

            foreach (var token in uniqueTokens)
            {
                docFreq.TryGetValue(token, out var existing);
                docFreq[token] = existing + 1;

                if (token.Length >= SearchFuzzyMatcher.MinFuzzyLength && !token.Any(char.IsAsciiDigit))
                {
                    vocabSet.Add(token);
                }
            }

            foreach (var bc in doc.BarcodeKeys)
            {
                AddToIndex(barcodeIndex, bc, i);
            }

            foreach (var code in doc.ExactCodeKeys)
            {
                AddToIndex(exactCodeIndex, code, i);
            }

            if (buildPostings)
            {
                docPrefix2!.Clear();
                docTrigrams!.Clear();
                CollectDocumentGrams(doc, docPrefix2, docTrigrams);
                foreach (var p2 in docPrefix2)
                {
                    AddToIndex(prefix2Builder!, p2, i);
                }

                foreach (var tri in docTrigrams)
                {
                    AddToIndex(trigramBuilder!, tri, i);
                }
            }
        }

        // Catalog snapshots are reused across requests. Precompute the same
        // locale-aware tie-break once, without reordering document postings.
        cancellationToken.ThrowIfCancellationRequested();
        if (cacheTitleOrder && buildPostings)
        {
            var rank = 0;
            foreach (var doc in docs.OrderBy(static d => d.SortTitle, UkrainianSort.NaturalIgnoreCase)
                         .ThenBy(static d => d.Key))
            {
                doc.TitleOrder = rank++;
            }
        }

        var n = Math.Max(1, docs.Length);
        var idf = new Dictionary<string, double>(docFreq.Count, StringComparer.Ordinal);
        foreach (var (token, df) in docFreq)
        {
            // Smooth IDF in range ~[1.0 .. 3.0] so rare technical/brand words outweigh ubiquitous adjectives.
            idf[token] = 1.0 + Math.Log((n + 1.0) / (df + 1.0)) * 0.35;
        }

        var vocabByLength = vocabSet
            .GroupBy(static w => w.Length)
            .ToDictionary(static g => g.Key, static g => g.Select(static word => new VocabularyEntry(word, LetterMask(word))).ToArray());

        Dictionary<string, int[]>? prefix2Postings = null;
        Dictionary<string, int[]>? trigramPostings = null;
        if (buildPostings)
        {
            prefix2Postings = new Dictionary<string, int[]>(prefix2Builder!.Count, StringComparer.Ordinal);
            foreach (var (k, list) in prefix2Builder)
            {
                prefix2Postings[k] = list.ToArray();
            }

            trigramPostings = new Dictionary<string, int[]>(trigramBuilder!.Count, StringComparer.Ordinal);
            foreach (var (k, list) in trigramBuilder)
            {
                trigramPostings[k] = list.ToArray();
            }
        }

        return new SearchCorpus<TKey>(docs, idf, vocabByLength, barcodeIndex, exactCodeIndex, prefix2Postings, trigramPostings);
    }

    private static void CollectDocumentGrams(ParsedDocument doc, HashSet<string> prefix2, HashSet<string> trigrams)
    {
        static void AddPrefix2(HashSet<string> set, string value)
        {
            if (value.Length >= 2)
            {
                set.Add(value[..2]);
            }
        }

        static void AddTrigrams(HashSet<string> set, string value)
        {
            var len = value.Length;
            if (len < 3)
            {
                return;
            }

            for (var i = 0; i <= len - 3; i++)
            {
                set.Add(value.Substring(i, 3));
            }
        }

        foreach (var field in doc.Fields)
        {
            foreach (var t in field.Tokens)
            {
                AddPrefix2(prefix2, t);
                // Unit conversions and compact codes can exist only in Tokens.
                AddTrigrams(trigrams, t);
            }

            foreach (var ht in field.HomoglyphTokens)
            {
                AddPrefix2(prefix2, ht);
                AddTrigrams(trigrams, ht);
            }

            AddTrigrams(trigrams, field.NormalizedText);
        }

        foreach (var code in doc.CompactCodes)
        {
            AddPrefix2(prefix2, code);
            AddTrigrams(trigrams, code);
        }

        foreach (var code in doc.HomoglyphCompactCodes)
        {
            AddPrefix2(prefix2, code);
            AddTrigrams(trigrams, code);
        }

        foreach (var bc in doc.BarcodeKeys)
        {
            AddPrefix2(prefix2, bc);
            AddTrigrams(trigrams, bc);
        }
    }

    /// <summary>Executes full algorithmic &amp; analytical search over this corpus.</summary>
    public SearchResult<TKey> Search(
        string? rawQuery,
        SearchQueryOptions? options = null,
        IReadOnlySet<TKey>? allowedKeys = null,
        int? limit = null) =>
        SearchAnalyzed(SearchQueryAnalyzer.Analyze(rawQuery, options), options, allowedKeys, limit);

    public SearchResult<TKey> SearchAnalyzed(
        AnalyzedQuery analyzed,
        SearchQueryOptions? options = null,
        IReadOnlySet<TKey>? allowedKeys = null,
        int? limit = null)
    {
        if (analyzed.IsEmpty || _documents.Length == 0)
        {
            return SearchResult<TKey>.Empty;
        }

        // 1. Strict pass on the original query (exact codes, barcodes, all required tokens + per-token variants)
        var (strictHits, strictCorrected) = EvaluateStrict(analyzed, allowedKeys);
        if (strictHits.Count > 0)
        {
            return FinalizeResult(strictHits, approximate: false, correctedQuery: strictCorrected, limit);
        }

        // 2. Full-query keyboard layout correction pass (e.g. "uhf,ks" -> "граблі", "ашілфкі" -> "fiskars")
        foreach (var layoutAlt in analyzed.FullLayoutAlternatives)
        {
            var altQuery = SearchQueryAnalyzer.Analyze(layoutAlt, options);
            if (altQuery.IsEmpty)
            {
                continue;
            }

            var (altHits, _) = EvaluateStrict(altQuery, allowedKeys);
            if (altHits.Count > 0)
            {
                return FinalizeResult(altHits, approximate: false, correctedQuery: layoutAlt, limit);
            }
        }

        // 3. Relaxed + Fuzzy typo pass (never runs for barcode-only or URL-only queries)
        if (!analyzed.IsBarcodeOnlyIntent && !analyzed.IsProductUrl)
        {
            var relaxedHits = EvaluateRelaxed(analyzed, allowedKeys);
            if (relaxedHits.Count > 0)
            {
                return FinalizeResult(relaxedHits, approximate: true, correctedQuery: null, limit);
            }

            // 4. Combined layout flip + fuzzy typo pass (e.g. "ctrfnh" -> "секатр" -> "секатор")
            foreach (var layoutAlt in analyzed.FullLayoutAlternatives)
            {
                var altQuery = SearchQueryAnalyzer.Analyze(layoutAlt, options);
                if (altQuery.IsEmpty || altQuery.IsBarcodeOnlyIntent)
                {
                    continue;
                }

                var altRelaxed = EvaluateRelaxed(altQuery, allowedKeys);
                if (altRelaxed.Count > 0)
                {
                    return FinalizeResult(altRelaxed, approximate: true, correctedQuery: layoutAlt, limit);
                }
            }
        }

        return SearchResult<TKey>.Empty;
    }

    private (List<ScoredDoc> Hits, string? CorrectedQuery) EvaluateStrict(AnalyzedQuery query, IReadOnlySet<TKey>? allowedKeys)
    {
        var hits = new List<ScoredDoc>();
        var exactBarcodeDocIndexes = FindIndexedDocs(_barcodeIndex, query.BarcodeCandidates);
        var exactCodeDocIndexes = FindExactCodeDocs(query);

        // Fast path for barcode-only scans: check indexed barcodes & codes + partial barcode fallback only.
        if (query.IsBarcodeOnlyIntent)
        {
            var matched = new HashSet<int>();
            if (exactBarcodeDocIndexes is not null)
            {
                foreach (var idx in exactBarcodeDocIndexes)
                {
                    if (IsAllowed(_documents[idx].Key, allowedKeys) && matched.Add(idx))
                    {
                        hits.Add(new ScoredDoc(_documents[idx], Score: 10_000.0, Tier: 5, IsExactCode: true, IsAbout: true, MatchedTokens: 1));
                    }
                }
            }

            if (exactCodeDocIndexes is not null)
            {
                foreach (var idx in exactCodeDocIndexes)
                {
                    if (IsAllowed(_documents[idx].Key, allowedKeys) && matched.Add(idx))
                    {
                        hits.Add(new ScoredDoc(_documents[idx], Score: 9_000.0, Tier: 5, IsExactCode: true, IsAbout: true, MatchedTokens: 1));
                    }
                }
            }

            if (hits.Count > 0)
            {
                return (hits, null);
            }

            // Partial barcode/SKU fallback (e.g. 8+ digits appearing inside a 15-digit DNTrade barcode)
            for (var i = 0; i < _documents.Length; i++)
            {
                var doc = _documents[i];
                if (!IsAllowed(doc.Key, allowedKeys))
                {
                    continue;
                }

                if (MatchesBarcodePartial(doc, query.BarcodeCandidates, query.CompactCode))
                {
                    hits.Add(new ScoredDoc(doc, Score: 4_500.0, Tier: 4, IsExactCode: false, IsAbout: true, MatchedTokens: 1));
                }
            }

            return (hits, null);
        }

        var required = query.RequiredTokens;
        var anyNonLayoutHit = false;
        string? bestLayoutCorrected = null;
        var bestLayoutScore = double.NegativeInfinity;

        var candidateMask = BuildStrictCandidateMask(query, exactBarcodeDocIndexes, exactCodeDocIndexes);
        if (candidateMask is not null)
        {
            for (var w = 0; w < candidateMask.Length; w++)
            {
                var bits = candidateMask[w];
                var baseIdx = w << 6;
                while (bits != 0)
                {
                    var bit = BitOperations.TrailingZeroCount(bits);
                    bits &= bits - 1;
                    var idx = baseIdx + bit;
                    if (idx >= _documents.Length)
                    {
                        break;
                    }

                    EvaluateStrictDocument(
                        idx,
                        query,
                        required,
                        allowedKeys,
                        exactBarcodeDocIndexes,
                        exactCodeDocIndexes,
                        hits,
                        ref anyNonLayoutHit,
                        ref bestLayoutCorrected,
                        ref bestLayoutScore);
                }
            }
        }
        else
        {
            for (var i = 0; i < _documents.Length; i++)
            {
                EvaluateStrictDocument(
                    i,
                    query,
                    required,
                    allowedKeys,
                    exactBarcodeDocIndexes,
                    exactCodeDocIndexes,
                    hits,
                    ref anyNonLayoutHit,
                    ref bestLayoutCorrected,
                    ref bestLayoutScore);
            }
        }

        var corrected = !anyNonLayoutHit && hits.Count > 0
            ? (bestLayoutCorrected ?? query.FullLayoutAlternatives.FirstOrDefault())
            : null;
        return (hits, corrected);
    }

    private ulong[]? BuildStrictCandidateMask(
        AnalyzedQuery query,
        HashSet<int>? exactBarcodeDocIndexes,
        HashSet<int>? exactCodeDocIndexes)
    {
        if (_prefix2Postings is null || _trigramPostings is null)
        {
            return null;
        }

        var wordCount = (_documents.Length + 63) >> 6;
        var candidateMask = new ulong[wordCount];
        var required = query.RequiredTokens;
        var narrowedByTokens = false;

        if (required.Count > 0)
        {
            Array.Fill(candidateMask, ulong.MaxValue);
            var rem = _documents.Length & 63;
            if (rem != 0)
            {
                candidateMask[wordCount - 1] = (1UL << rem) - 1UL;
            }

            var tokenMask = new ulong[wordCount];
            foreach (var token in required)
            {
                if (!CanFilterToken(token))
                {
                    continue;
                }

                Array.Clear(tokenMask);
                OrTokenPostings(tokenMask, token);
                narrowedByTokens = true;
                for (var w = 0; w < wordCount; w++)
                {
                    candidateMask[w] &= tokenMask[w];
                }
            }
        }

        if (!narrowedByTokens && required.Count > 0)
        {
            // Every required token was 1-char (unfilterable); fall back to full linear scan.
            return null;
        }

        // Always OR in code/barcode match candidates because ScoreCodeMatch > 0 keeps a doc even if !allMatched.
        if (exactBarcodeDocIndexes is not null)
        {
            foreach (var idx in exactBarcodeDocIndexes)
            {
                candidateMask[idx >> 6] |= 1UL << (idx & 63);
            }
        }

        if (exactCodeDocIndexes is not null)
        {
            foreach (var idx in exactCodeDocIndexes)
            {
                candidateMask[idx >> 6] |= 1UL << (idx & 63);
            }
        }

        if (query.CompactCode.Length >= 2)
        {
            OrFormPostings(candidateMask, query.CompactCode);
        }

        if (query.HomoglyphCompactCode.Length >= 2)
        {
            OrFormPostings(candidateMask, query.HomoglyphCompactCode);
        }

        foreach (var cand in query.BarcodeCandidates)
        {
            if (cand.Length >= 3)
            {
                OrFormPostings(candidateMask, cand);
            }
        }

        return candidateMask;
    }

    private void OrTokenPostings(ulong[] tokenMask, AnalyzedToken token)
    {
        OrFormPostings(tokenMask, token.Stem);
        if (token.Normalized != token.Stem)
        {
            OrFormPostings(tokenMask, token.Normalized);
        }
        foreach (var alias in token.UnitAliases)
        {
            OrFormPostings(tokenMask, alias);
        }

        if (!string.Equals(token.Homoglyph, token.Stem, StringComparison.Ordinal) || token.IsLatin)
        {
            OrFormPostings(tokenMask, token.Homoglyph);
        }

        foreach (var layout in token.LayoutVariants)
        {
            OrFormPostings(tokenMask, layout);
        }

        foreach (var translit in token.TranslitVariants)
        {
            OrFormPostings(tokenMask, translit);
        }

        foreach (var synonym in token.Synonyms)
        {
            OrFormPostings(tokenMask, synonym);
        }

        if (token.Compact.Length >= 2)
        {
            if (token.Compact != token.Normalized && token.Compact != token.Stem)
            {
                OrFormPostings(tokenMask, token.Compact);
            }

            if (token.CompactHomoglyph != token.Compact && token.CompactHomoglyph != token.Homoglyph)
            {
                OrFormPostings(tokenMask, token.CompactHomoglyph);
            }
        }
    }

    private static bool CanFilterToken(AnalyzedToken token)
    {
        if (token.Normalized.Length < 2 || token.Stem.Length < 2)
        {
            return false;
        }

        foreach (var alias in token.UnitAliases)
        {
            if (alias.Length < 2)
            {
                return false;
            }
        }

        foreach (var layout in token.LayoutVariants)
        {
            if (layout.Length < 2)
            {
                return false;
            }
        }

        foreach (var translit in token.TranslitVariants)
        {
            if (translit.Length < 2)
            {
                return false;
            }
        }

        foreach (var synonym in token.Synonyms)
        {
            if (synonym.Length < 2)
            {
                return false;
            }
        }

        return true;
    }

    private void OrFormPostings(ulong[] mask, string form)
    {
        if (form.Length < 2)
        {
            return;
        }

        int[]? postings;
        if (form.Length >= 3)
        {
            // Every exact, prefix or infix match contains every trigram of the
            // form. A rare suffix often reduces an entire SKU family to one row.
            postings = null;
            for (var i = 0; i <= form.Length - 3; i++)
            {
                if (!_trigramPostings!.TryGetValue(form.Substring(i, 3), out var current))
                {
                    return;
                }

                if (postings is null || current.Length < postings.Length)
                {
                    postings = current;
                    if (postings.Length == 1)
                    {
                        break;
                    }
                }
            }

            if (postings is null)
            {
                return;
            }
        }
        else if (!_prefix2Postings!.TryGetValue(form, out postings))
        {
            return;
        }

        for (var i = 0; i < postings.Length; i++)
        {
            var idx = postings[i];
            mask[idx >> 6] |= 1UL << (idx & 63);
        }
    }

    private void EvaluateStrictDocument(
        int i,
        AnalyzedQuery query,
        IReadOnlyList<AnalyzedToken> required,
        IReadOnlySet<TKey>? allowedKeys,
        HashSet<int>? exactBarcodeDocIndexes,
        HashSet<int>? exactCodeDocIndexes,
        List<ScoredDoc> hits,
        ref bool anyNonLayoutHit,
        ref string? bestLayoutCorrected,
        ref double bestLayoutScore)
    {
        {
            var doc = _documents[i];
            if (!IsAllowed(doc.Key, allowedKeys))
            {
                return;
            }

            var isExactBarcode = exactBarcodeDocIndexes?.Contains(i) == true;
            var isExactCode = exactCodeDocIndexes?.Contains(i) == true;
            var codeScore = ScoreCodeMatch(doc, query, isExactBarcode, isExactCode);

            if (isExactBarcode || isExactCode)
            {
                anyNonLayoutHit = true;
                hits.Add(new ScoredDoc(doc, Score: codeScore, Tier: 5, IsExactCode: true, IsAbout: true, MatchedTokens: Math.Max(1, required.Count)));
                return;
            }

            // Check multi-token conjunction
            var tokenScore = 0.0;
            var allMatched = required.Count > 0;
            var minFieldRank = int.MaxValue;
            var matchedCount = 0;
            var docUsedLayout = false;
            string[]? correctedParts = null;

            if (required.Count > 0)
            {
                for (var tIdx = 0; tIdx < required.Count; tIdx++)
                {
                    var token = required[tIdx];
                    var match = MatchToken(doc, token, fuzzyOverrides: null);
                    if (match is null)
                    {
                        allMatched = false;
                        break;
                    }

                    matchedCount++;
                    var idfWeight = GetIdf(token.Stem);
                    tokenScore += match.Value.Score * idfWeight;
                    if (match.Value.RankBand < minFieldRank)
                    {
                        minFieldRank = match.Value.RankBand;
                    }

                    if (match.Value.LayoutReplacement is { } repl)
                    {
                        docUsedLayout = true;
                        correctedParts ??= required.Select(static r => r.Original).ToArray();
                        correctedParts[tIdx] = repl;
                    }
                }
            }

            if (!allMatched && codeScore <= 0.0)
            {
                return;
            }

            var isAbout = required.Count > 0 && IsAboutHead(doc, required[0], fuzzyOverrides: null);
            var finalScore = codeScore;

            if (allMatched)
            {
                var phraseBonus = ComputePhraseProximityBonus(doc, required);
                var aboutBonus = isAbout ? tokenScore * 0.25 : 0.0;
                var stopBonus = ComputeOptionalStopWordBonus(doc, query.OptionalStopWords);
                var compactnessBonus = ComputeCompactnessBonus(doc, required.Count);
                finalScore += tokenScore + phraseBonus + aboutBonus + stopBonus + compactnessBonus;
            }

            if (!docUsedLayout)
            {
                anyNonLayoutHit = true;
            }
            else if (correctedParts is not null && finalScore > bestLayoutScore)
            {
                bestLayoutScore = finalScore;
                bestLayoutCorrected = string.Join(' ', correctedParts);
            }

            var tier = codeScore >= 4_500.0
                ? 4
                : allMatched
                    ? Math.Clamp(minFieldRank, 0, 3)
                    : 1;

            hits.Add(new ScoredDoc(doc, finalScore, tier, IsExactCode: false, IsAbout: isAbout, MatchedTokens: allMatched ? matchedCount : 1));
        }
    }

    private List<ScoredDoc> EvaluateRelaxed(AnalyzedQuery query, IReadOnlySet<TKey>? allowedKeys)
    {
        var required = query.RequiredTokens;
        if (required.Count == 0)
        {
            return [];
        }

        // A typo can be a real word elsewhere in the catalog. Keep both direct and
        // corrected candidates until we know which words occur together.
        var alternatives = new Dictionary<string, int>?[required.Count];
        ulong[]?[] masks = new ulong[required.Count][];
        var wordCount = (_documents.Length + 63) >> 6;
        for (var t = 0; t < required.Count; t++)
        {
            var token = required[t];
            if (query.AllowFuzzy && !token.IsNumericOrUnit && token.Stem.Length >= SearchFuzzyMatcher.MinFuzzyLength)
            {
                alternatives[t] = FindFuzzyCatalogWords(token);
            }

            if (_prefix2Postings is null || _trigramPostings is null || !CanFilterToken(token))
            {
                continue;
            }

            var mask = new ulong[wordCount];
            OrTokenPostings(mask, token);
            if (alternatives[t] is { } words)
            {
                foreach (var word in words.Keys)
                {
                    OrFormPostings(mask, word);
                }
            }

            masks[t] = mask;
        }

        var hits = new List<ScoredDoc>();
        var seen = new bool[required.Count];
        var maxMatched = 0;
        // Once a complete match exists partial results cannot survive ranking.
        // Skip the rest of those documents using a word-wise intersection.
        ulong[]? complete = null;
        if (required.Count > 1 && _trigramPostings is not null)
        {
            foreach (var mask in masks)
            {
                if (mask is null)
                {
                    continue;
                }

                if (complete is null)
                {
                    complete = (ulong[])mask.Clone();
                    continue;
                }

                for (var w = 0; w < wordCount; w++)
                {
                    complete[w] &= mask[w];
                }
            }
        }

        for (var i = 0; i < _documents.Length; i++)
        {
            if (maxMatched == required.Count && complete is not null && (complete[i >> 6] & (1UL << (i & 63))) == 0)
            {
                continue;
            }

            var doc = _documents[i];
            if (!IsAllowed(doc.Key, allowedKeys))
            {
                continue;
            }

            var matchedCount = 0;
            var score = 0.0;
            var minRank = int.MaxValue;
            var isAbout = false;
            var missingNumber = false;
            for (var t = 0; t < required.Count; t++)
            {
                var token = required[t];
                var candidate = masks[t] is not { } mask || (mask[i >> 6] & (1UL << (i & 63))) != 0;
                var match = candidate ? MatchToken(doc, token, fuzzyOverrides: null) : null;
                var direct = match is not null;
                if (candidate && !direct && alternatives[t] is { Count: > 0 } fuzzy)
                {
                    match = MatchToken(doc, token, fuzzy);
                }

                if (match is null)
                {
                    if (token.IsNumericOrUnit)
                    {
                        missingNumber = true;
                        break;
                    }

                    continue;
                }

                if (matchedCount == 0)
                {
                    isAbout = IsAboutHead(doc, token, direct ? null : alternatives[t]);
                }

                seen[t] = true;
                matchedCount++;
                score += match.Value.Score * GetIdf(token.Stem);
                minRank = Math.Min(minRank, match.Value.RankBand);
            }

            if (missingNumber || matchedCount == 0)
            {
                continue;
            }

            maxMatched = Math.Max(maxMatched, matchedCount);
            var coverageScore = matchedCount * 1_000.0 + score + (isAbout ? score * 0.20 : 0.0);
            var tier = matchedCount * 10 + Math.Clamp(minRank, 0, 3);
            hits.Add(new ScoredDoc(doc, coverageScore, tier, IsExactCode: false, IsAbout: isAbout, MatchedTokens: matchedCount));
        }

        // Ignore completely unknown words, but prefer full coverage of all surviving terms.
        if (maxMatched > 1 && maxMatched == seen.Count(static matched => matched))
        {
            hits.RemoveAll(h => h.MatchedTokens < maxMatched);
        }

        return hits;
    }

    private Dictionary<string, int> FindFuzzyCatalogWords(AnalyzedToken token)
    {
        var forms = new List<string>(3) { token.Stem };
        foreach (var tr in token.TranslitVariants)
        {
            if (tr.Length >= SearchFuzzyMatcher.MinFuzzyLength && !forms.Contains(tr, StringComparer.Ordinal))
            {
                forms.Add(tr);
            }
        }

        foreach (var lv in token.LayoutVariants)
        {
            if (lv.Length >= SearchFuzzyMatcher.MinFuzzyLength && !forms.Contains(lv, StringComparer.Ordinal))
            {
                forms.Add(lv);
            }
        }

        var bestByWord = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var form in forms)
        {
            var allowed = SearchFuzzyMatcher.MaxAllowedEdits(form.Length);
            if (allowed == 0)
            {
                continue;
            }

            var letters = LetterMask(form);
            // Candidate tokens can be longer than the stem (inflected catalog words), so scan lengths >= form.Length - allowed.
            foreach (var (wordLen, words) in _vocabByLength)
            {
                if (wordLen < Math.Max(SearchFuzzyMatcher.MinFuzzyLength, form.Length - allowed))
                {
                    continue;
                }

                foreach (var (candidate, candidateLetters) in words)
                {
                    if (BitOperations.PopCount(letters & ~candidateLetters) > allowed)
                    {
                        continue;
                    }

                    var dist = SearchFuzzyMatcher.TryMatchPrefixOrWhole(form, candidate);
                    if (dist is { } d && (!bestByWord.TryGetValue(candidate, out var prev) || d < prev))
                    {
                        bestByWord[candidate] = d;
                    }
                }
            }
        }

        return bestByWord
            .OrderBy(static kv => kv.Value)
            .ThenBy(static kv => kv.Key.Length)
            .ThenBy(static kv => kv.Key, StringComparer.Ordinal)
            .Take(24)
            .ToDictionary(static kv => kv.Key, static kv => kv.Value, StringComparer.Ordinal);
    }

    private static TokenMatch? MatchToken(
        ParsedDocument doc,
        AnalyzedToken token,
        Dictionary<string, int>? fuzzyOverrides)
    {
        if (fuzzyOverrides is not null)
        {
            TokenMatch? bestFuzzy = null;
            foreach (var field in doc.Fields)
            {
                foreach (var word in field.Tokens)
                {
                    if (!fuzzyOverrides.TryGetValue(word, out var distance))
                    {
                        continue;
                    }

                    var score = field.Weight * (distance <= 1 ? 0.55 : 0.38);
                    if (bestFuzzy is null || score > bestFuzzy.Value.Score)
                    {
                        bestFuzzy = new TokenMatch(score, RankBandFor(field.Kind, exactOrWordForm: true));
                    }
                }
            }

            return bestFuzzy;
        }

        TokenMatch? best = null;

        void Consider(TokenMatch? candidate)
        {
            if (candidate is not null && (best is null || candidate.Value.Score > best.Value.Score))
            {
                best = candidate;
            }
        }

        // A specified measure must match the entire token or an equivalent unit.
        // Bare numbers are also indexed for queries without a unit, but a query
        // for 25mm must not accept 25m, 125mm or a separate "25" in the SKU.
        if (token.IsNumericOrUnit && token.UnitAliases.Length > 0)
        {
            Consider(MatchWholeTokenAcrossFields(doc, token.Normalized, multiplier: 1.0));
            foreach (var alias in token.UnitAliases)
            {
                if (alias.Any(static ch => !char.IsAsciiDigit(ch) && ch != '.'))
                {
                    Consider(MatchWholeTokenAcrossFields(doc, alias, multiplier: 0.96));
                }
            }

            return best;
        }

        // 1. Primary stem & exact normalized token (highest multiplier 1.0 / 0.95 / 0.80 / 0.45)
        Consider(MatchStemAcrossFields(doc, token.Normalized, token.Stem, baseMultiplier: 1.0, allowInfix: true));

        // 3. Homoglyph folded stem (e.g. "мр" <-> "mp")
        if (!string.Equals(token.Homoglyph, token.Stem, StringComparison.Ordinal) || token.IsLatin)
        {
            Consider(MatchHomoglyphAcrossFields(doc, token.Homoglyph, multiplier: 0.88));
        }

        // 4. Per-token layout flip (e.g. "uhf,ks" -> "граблі")
        for (var li = 0; li < token.LayoutVariants.Length; li++)
        {
            var layout = token.LayoutVariants[li];
            var displayFlip = li < token.LayoutDisplayVariants.Length ? token.LayoutDisplayVariants[li] : layout;
            var layoutMatch = MatchStemAcrossFields(doc, layout, layout, baseMultiplier: 0.90, allowInfix: false);
            if (layoutMatch is not null)
            {
                Consider(layoutMatch.Value with { LayoutReplacement = displayFlip });
            }
        }

        // 5. Bidirectional transliteration (e.g. "shlang" <-> "шланг", "вікінг" <-> "viking")
        foreach (var translit in token.TranslitVariants)
        {
            Consider(MatchStemAcrossFields(doc, translit, translit, baseMultiplier: 0.82, allowInfix: false));
        }

        // 6. Domain synonyms (whole/stem/prefix ONLY — never inside unrelated words like "роза" in "мороза"!)
        foreach (var synonym in token.Synonyms)
        {
            Consider(MatchStemAcrossFields(doc, synonym, synonym, baseMultiplier: 0.78, allowInfix: false));
        }

        // 7. Code/SKU prefix or compact substring (for code-like tokens len >= 2)
        if (token.Compact.Length >= 2)
        {
            Consider(MatchCodeToken(doc, token.Compact, token.CompactHomoglyph));
        }

        return best;
    }

    private static TokenMatch? MatchStemAcrossFields(
        ParsedDocument doc,
        string exactForm,
        string stem,
        double baseMultiplier,
        bool allowInfix)
    {
        TokenMatch? best = null;
        var stemLen = stem.Length;

        foreach (var field in doc.Fields)
        {
            double fieldMult = 0.0;
            int rankBand = 0;

            foreach (var docToken in field.Tokens)
            {
                if (string.Equals(docToken, exactForm, StringComparison.Ordinal))
                {
                    fieldMult = 1.0;
                    rankBand = RankBandFor(field.Kind, exactOrWordForm: true);
                    break;
                }

                if (docToken.StartsWith(stem, StringComparison.Ordinal))
                {
                    var isWordForm = docToken.Length - stemLen <= 3;
                    var m = isWordForm ? 0.95 : 0.80;
                    if (m > fieldMult)
                    {
                        fieldMult = m;
                        rankBand = RankBandFor(field.Kind, exactOrWordForm: isWordForm, isPrefix: !isWordForm);
                    }
                }
            }

            // Infix substring ONLY for original non-synonym tokens >= 4 chars on non-slug fields
            if (fieldMult == 0.0 && allowInfix && stemLen >= 4 && field.Kind != SearchFieldKind.Slug)
            {
                if (field.NormalizedText.Contains(stem, StringComparison.Ordinal))
                {
                    fieldMult = 0.45;
                    rankBand = field.Kind is SearchFieldKind.TitleHead or SearchFieldKind.DisplayName or SearchFieldKind.Name ? 1 : 0;
                }
            }

            if (fieldMult > 0.0)
            {
                var score = field.Weight * fieldMult * baseMultiplier;
                if (best is null || score > best.Value.Score)
                {
                    best = new TokenMatch(score, rankBand);
                }
            }
        }

        return best;
    }

    private static TokenMatch? MatchWholeTokenAcrossFields(ParsedDocument doc, string exactToken, double multiplier)
    {
        TokenMatch? best = null;
        foreach (var field in doc.Fields)
        {
            foreach (var docToken in field.Tokens)
            {
                if (string.Equals(docToken, exactToken, StringComparison.Ordinal))
                {
                    var score = field.Weight * multiplier;
                    var rankBand = RankBandFor(field.Kind, exactOrWordForm: true);
                    if (best is null || score > best.Value.Score)
                    {
                        best = new TokenMatch(score, rankBand);
                    }

                    break;
                }
            }
        }

        return best;
    }

    private static TokenMatch? MatchHomoglyphAcrossFields(ParsedDocument doc, string homoglyphStem, double multiplier)
    {
        if (homoglyphStem.Length < 2)
        {
            return null;
        }

        TokenMatch? best = null;
        foreach (var field in doc.Fields)
        {
            foreach (var docToken in field.HomoglyphTokens)
            {
                if (!docToken.StartsWith(homoglyphStem, StringComparison.Ordinal))
                {
                    continue;
                }

                var isWordForm = docToken.Length - homoglyphStem.Length <= 3;
                var score = field.Weight * (isWordForm ? 0.95 : 0.80) * multiplier;
                var rankBand = RankBandFor(field.Kind, exactOrWordForm: isWordForm, isPrefix: !isWordForm);
                if (best is null || score > best.Value.Score)
                {
                    best = new TokenMatch(score, rankBand);
                }
            }
        }

        return best;
    }

    private static TokenMatch? MatchCodeToken(ParsedDocument doc, string compact, string homoglyphCompact)
    {
        foreach (var code in doc.CompactCodes)
        {
            if (code.StartsWith(compact, StringComparison.Ordinal))
            {
                return new TokenMatch(280.0, RankBand: 2);
            }

            if (compact.Length >= 3 && code.Contains(compact, StringComparison.Ordinal))
            {
                return new TokenMatch(160.0, RankBand: 1);
            }
        }

        foreach (var code in doc.HomoglyphCompactCodes)
        {
            if (code.StartsWith(homoglyphCompact, StringComparison.Ordinal))
            {
                return new TokenMatch(240.0, RankBand: 2);
            }

            if (homoglyphCompact.Length >= 3 && code.Contains(homoglyphCompact, StringComparison.Ordinal))
            {
                return new TokenMatch(140.0, RankBand: 1);
            }
        }

        return null;
    }

    private static double ScoreCodeMatch(ParsedDocument doc, AnalyzedQuery query, bool isExactBarcode, bool isExactCode)
    {
        if (isExactBarcode)
        {
            return 10_000.0;
        }

        if (isExactCode)
        {
            return 9_000.0;
        }

        if (query.RequiredTokens.Count == 1 && query.RequiredTokens[0].UnitAliases.Length > 0)
        {
            return 0.0;
        }

        if (query.CompactCode.Length >= 2)
        {
            foreach (var code in doc.CompactCodes)
            {
                if (code.StartsWith(query.CompactCode, StringComparison.Ordinal))
                {
                    return 4_500.0;
                }
            }

            if (query.HomoglyphCompactCode.Length >= 2)
            {
                foreach (var code in doc.HomoglyphCompactCodes)
                {
                    if (code.StartsWith(query.HomoglyphCompactCode, StringComparison.Ordinal))
                    {
                        return 4_200.0;
                    }
                }
            }

            if (query.CompactCode.Length >= 3)
            {
                foreach (var code in doc.CompactCodes)
                {
                    if (code.Contains(query.CompactCode, StringComparison.Ordinal))
                    {
                        return 2_000.0;
                    }
                }

                foreach (var code in doc.HomoglyphCompactCodes)
                {
                    if (code.Contains(query.HomoglyphCompactCode, StringComparison.Ordinal))
                    {
                        return 1_800.0;
                    }
                }
            }
        }

        if (MatchesBarcodePartial(doc, query.BarcodeCandidates, query.CompactCode))
        {
            return 2_200.0;
        }

        return 0.0;
    }

    private static bool MatchesBarcodePartial(ParsedDocument doc, string[] barcodeCandidates, string compactCode)
    {
        if (compactCode.Length >= 8 && compactCode.All(char.IsAsciiDigit)
            && doc.CompactCodes.Any(code => code.Contains(compactCode, StringComparison.Ordinal)))
        {
            return true;
        }

        if (doc.BarcodeKeys.Length == 0)
        {
            return false;
        }

        foreach (var stored in doc.BarcodeKeys)
        {
            foreach (var cand in barcodeCandidates)
            {
                if (cand.Length >= 4 && stored.Contains(cand, StringComparison.Ordinal))
                {
                    return true;
                }

                // DNTrade 15-digit barcode recovery where prefix is product SKU or 13-digit EAN
                if (stored.Length == 15 && cand.Length >= 12 && stored.StartsWith(cand[..Math.Min(13, cand.Length)], StringComparison.Ordinal))
                {
                    return true;
                }

                if (stored.Length >= 9 && cand.Length >= 12 && cand.StartsWith(stored, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            if (compactCode.Length >= 4 && stored.Contains(compactCode, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAboutHead(
        ParsedDocument doc,
        AnalyzedToken primaryToken,
        Dictionary<string, int>? fuzzyOverrides)
    {
        if (doc.HeadTokens.Length == 0)
        {
            return false;
        }

        if (fuzzyOverrides is not null)
        {
            foreach (var word in doc.HeadTokens)
            {
                if (fuzzyOverrides.ContainsKey(word))
                {
                    return true;
                }
            }

            return false;
        }

        foreach (var head in doc.HeadTokens)
        {
            if (head.StartsWith(primaryToken.Stem, StringComparison.Ordinal))
            {
                return true;
            }

            foreach (var syn in primaryToken.Synonyms)
            {
                if (head.StartsWith(syn, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            foreach (var lv in primaryToken.LayoutVariants)
            {
                if (head.StartsWith(lv, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            foreach (var tv in primaryToken.TranslitVariants)
            {
                if (head.StartsWith(tv, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static double ComputePhraseProximityBonus(ParsedDocument doc, IReadOnlyList<AnalyzedToken> required)
    {
        if (required.Count < 2 || doc.TitleTokens.Length < 2)
        {
            return 0.0;
        }

        var positions = new int[required.Count];
        for (var q = 0; q < required.Count; q++)
        {
            var foundPos = -1;
            var stem = required[q].Stem;
            for (var t = 0; t < doc.TitleTokens.Length; t++)
            {
                if (doc.TitleTokens[t].StartsWith(stem, StringComparison.Ordinal))
                {
                    foundPos = t;
                    break;
                }
            }

            if (foundPos < 0)
            {
                return 0.0;
            }

            positions[q] = foundPos;
        }

        var adjacentOrdered = 0;
        for (var i = 1; i < positions.Length; i++)
        {
            var delta = positions[i] - positions[i - 1];
            if (delta == 1)
            {
                adjacentOrdered += 2;
            }
            else if (delta is > 1 and <= 3)
            {
                adjacentOrdered += 1;
            }
        }

        return adjacentOrdered * 25.0;
    }

    private static double ComputeOptionalStopWordBonus(ParsedDocument doc, IReadOnlyList<AnalyzedToken> stopWords)
    {
        if (stopWords.Count == 0 || doc.TitleTokens.Length == 0)
        {
            return 0.0;
        }

        var bonus = 0.0;
        foreach (var stop in stopWords)
        {
            if (doc.TitleTokens.Contains(stop.Normalized, StringComparer.Ordinal))
            {
                bonus += 4.0;
            }
        }

        return bonus;
    }

    private static double ComputeCompactnessBonus(ParsedDocument doc, int queryTokenCount)
    {
        if (doc.TitleTokens.Length == 0)
        {
            return 0.0;
        }

        var ratio = Math.Min(1.0, (double)queryTokenCount / doc.TitleTokens.Length);
        return ratio * 20.0;
    }

    private static int RankBandFor(SearchFieldKind kind, bool exactOrWordForm, bool isPrefix = false) =>
        kind switch
        {
            SearchFieldKind.TitleHead or SearchFieldKind.DisplayName or SearchFieldKind.Name =>
                exactOrWordForm ? 3 : isPrefix ? 2 : 1,
            SearchFieldKind.Slug => exactOrWordForm ? 3 : 2,
            SearchFieldKind.Code => 3,
            _ => 0,
        };

    private HashSet<int>? FindIndexedDocs(Dictionary<string, List<int>> index, string[] keys)
    {
        HashSet<int>? found = null;
        foreach (var key in keys)
        {
            if (index.TryGetValue(key, out var list))
            {
                found ??= [];
                foreach (var idx in list)
                {
                    found.Add(idx);
                }
            }
        }

        return found;
    }

    private HashSet<int>? FindExactCodeDocs(AnalyzedQuery query)
    {
        HashSet<int>? found = null;

        void Lookup(string? key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            if (_exactCodeIndex.TryGetValue(key, out var list))
            {
                found ??= [];
                foreach (var idx in list)
                {
                    found.Add(idx);
                }
            }
        }

        Lookup(query.Normalized);
        // Removing punctuation changes the value of fractions and decimal sizes.
        if (query.RequiredTokens.Count == 1 && query.RequiredTokens[0].UnitAliases.Length > 0)
        {
            return found;
        }

        Lookup(query.CompactCode);
        Lookup(query.HomoglyphCompactCode);
        Lookup(query.UrlSlugCandidate);
        foreach (var bc in query.BarcodeCandidates)
        {
            Lookup(bc);
        }

        foreach (var alt in query.FullLayoutAlternatives)
        {
            Lookup(alt);
            Lookup(SearchTextNormalizer.CompactAlphanumeric(alt));
        }

        return found;
    }

    private double GetIdf(string stem) =>
        _idf.TryGetValue(stem, out var value) ? value : 1.5;

    private static bool IsAllowed(TKey key, IReadOnlySet<TKey>? allowedKeys) =>
        allowedKeys is null || allowedKeys.Contains(key);

    private static SearchResult<TKey> FinalizeResult(
        List<ScoredDoc> hits,
        bool approximate,
        string? correctedQuery,
        int? limit)
    {
        var count = limit is > 0 ? Math.Min(limit.Value, hits.Count) : hits.Count;
        if (count > 0 && count <= 50 && hits.Count > Math.Max(64, count * 4))
        {
            // A palette usually needs five results. Keep the worst retained hit
            // at the top, then drain backwards to preserve the full ranking.
            var best = new PriorityQueue<int, ScoredDoc>(count, WorstFirst);
            for (var i = 0; i < hits.Count; i++)
            {
                if (i < count)
                {
                    best.Enqueue(i, hits[i]);
                }
                else
                {
                    best.EnqueueDequeue(i, hits[i]);
                }
            }

            var limited = new SearchHit<TKey>[count];
            for (var i = count - 1; i >= 0; i--)
            {
                limited[i] = ToHit(hits[best.Dequeue()]);
            }

            return new SearchResult<TKey>(limited, approximate, correctedQuery);
        }

        hits.Sort(CompareHits);
        var resultHits = new SearchHit<TKey>[count];
        for (var i = 0; i < count; i++)
        {
            resultHits[i] = ToHit(hits[i]);
        }

        return new SearchResult<TKey>(resultHits, approximate, correctedQuery);
    }

    private static readonly IComparer<ScoredDoc> WorstFirst =
        Comparer<ScoredDoc>.Create(static (a, b) => CompareHits(b, a));

    private static int CompareHits(ScoredDoc a, ScoredDoc b)
    {
        var cmp = b.Tier.CompareTo(a.Tier);
        if (cmp != 0) return cmp;
        cmp = b.Score.CompareTo(a.Score);
        if (cmp != 0) return cmp;
        cmp = a.Doc.TitleOrder.CompareTo(b.Doc.TitleOrder);
        if (cmp != 0) return cmp;
        cmp = UkrainianSort.Compare(a.Doc.SortTitle, b.Doc.SortTitle);
        return cmp != 0 ? cmp : Comparer<TKey>.Default.Compare(a.Doc.Key, b.Doc.Key);
    }

    private static SearchHit<TKey> ToHit(ScoredDoc h) =>
        new(h.Doc.Key, h.Score, h.Tier, h.IsExactCode, h.IsAbout, h.MatchedTokens);

    private static void AddToIndex(Dictionary<string, List<int>> index, string key, int docIndex)
    {
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        if (!index.TryGetValue(key, out var list))
        {
            list = [];
            index[key] = list;
        }

        if (list.Count == 0 || list[^1] != docIndex)
        {
            list.Add(docIndex);
        }
    }

    public static double DefaultWeight(SearchFieldKind kind) => kind switch
    {
        SearchFieldKind.TitleHead => 320.0,
        SearchFieldKind.DisplayName => 260.0,
        SearchFieldKind.Name => 240.0,
        SearchFieldKind.Code => 230.0,
        SearchFieldKind.Brand => 180.0,
        SearchFieldKind.CategoryDirect => 150.0,
        SearchFieldKind.Variant => 140.0,
        SearchFieldKind.Attributes => 125.0,
        SearchFieldKind.CategoryAncestors => 110.0,
        SearchFieldKind.Labels => 100.0,
        SearchFieldKind.Supplier => 95.0,
        SearchFieldKind.Slug => 90.0,
        SearchFieldKind.Seo => 85.0,
        SearchFieldKind.Description => 65.0,
        _ => 60.0,
    };

    private readonly record struct TokenMatch(double Score, int RankBand, string? LayoutReplacement = null);

    private readonly record struct ScoredDoc(
        ParsedDocument Doc,
        double Score,
        int Tier,
        bool IsExactCode,
        bool IsAbout,
        int MatchedTokens);

    private sealed class ParsedField
    {
        public required SearchFieldKind Kind { get; init; }
        public required double Weight { get; init; }
        public required string NormalizedText { get; init; }
        public required string[] Tokens { get; init; }
        public required string[] HomoglyphTokens { get; init; }
    }

    private sealed class ParsedDocument
    {
        public required TKey Key { get; init; }
        public required string SortTitle { get; init; }
        public int TitleOrder { get; set; }
        public required ParsedField[] Fields { get; init; }
        public required string[] TitleTokens { get; init; }
        public required string[] HeadTokens { get; init; }
        public required string[] BarcodeKeys { get; init; }
        public required string[] ExactCodeKeys { get; init; }
        public required string[] CompactCodes { get; init; }
        public required string[] HomoglyphCompactCodes { get; init; }

        public static ParsedDocument From(
            SearchDocumentInput<TKey> input,
            Dictionary<SearchFieldInput, ParsedField> sharedFields,
            HashSet<string> uniqueTokens)
        {
            var fields = new List<ParsedField>();
            string[]? primaryTitleTokens = null;
            string[]? headTokens = null;

            foreach (var rawField in input.Fields ?? [])
            {
                if (string.IsNullOrWhiteSpace(rawField.Text))
                {
                    continue;
                }

                // These immutable fields are independent of title/head selection.
                // The key includes kind and weight, so a slug retains its own score.
                var share = rawField.Kind is SearchFieldKind.Brand or SearchFieldKind.CategoryDirect or SearchFieldKind.CategoryAncestors;
                if (share && sharedFields.TryGetValue(rawField, out var cached))
                {
                    fields.Add(cached);
                    uniqueTokens.UnionWith(cached.Tokens);
                    continue;
                }

                var normalized = SearchTextNormalizer.Normalize(rawField.Text);
                if (normalized.Length == 0)
                {
                    continue;
                }

                var tokens = rawField.Kind == SearchFieldKind.Slug
                    ? normalized.Split('-', StringSplitOptions.RemoveEmptyEntries)
                    : SearchQueryAnalyzer.TokenizeDocumentText(normalized);

                if (tokens.Length == 0)
                {
                    continue;
                }

                var homoglyphTokens = tokens.Select(SearchTextNormalizer.FoldHomoglyphs).Distinct(StringComparer.Ordinal).ToArray();
                var weight = rawField.WeightOverride ?? DefaultWeight(rawField.Kind);

                fields.Add(new ParsedField
                {
                    Kind = rawField.Kind,
                    Weight = weight,
                    NormalizedText = normalized,
                    Tokens = tokens,
                    HomoglyphTokens = homoglyphTokens,
                });
                if (share && sharedFields.Count < 32768)
                {
                    sharedFields.Add(rawField, fields[^1]);
                }

                foreach (var t in tokens)
                {
                    uniqueTokens.Add(t);
                }

                if (rawField.Kind == SearchFieldKind.DisplayName || (rawField.Kind == SearchFieldKind.Name && primaryTitleTokens is null))
                {
                    primaryTitleTokens = tokens;
                    headTokens = tokens.TakeWhile(static t => !SearchStemmer.HeadBoundaryWords.Contains(t)).ToArray();
                }
                else if (rawField.Kind == SearchFieldKind.TitleHead && headTokens is null)
                {
                    headTokens = tokens;
                }
            }

            // Add explicit TitleHead field derived from the primary title if caller didn't supply one
            if (headTokens is { Length: > 0 } && !fields.Any(static f => f.Kind == SearchFieldKind.TitleHead))
            {
                var headHomoglyphs = headTokens.Select(SearchTextNormalizer.FoldHomoglyphs).Distinct(StringComparer.Ordinal).ToArray();
                fields.Insert(0, new ParsedField
                {
                    Kind = SearchFieldKind.TitleHead,
                    Weight = DefaultWeight(SearchFieldKind.TitleHead),
                    NormalizedText = string.Join(' ', headTokens),
                    Tokens = headTokens,
                    HomoglyphTokens = headHomoglyphs,
                });
            }

            // Index slug as field too if provided on input and not already in Fields
            if (!string.IsNullOrWhiteSpace(input.Slug) && !fields.Any(static f => f.Kind == SearchFieldKind.Slug))
            {
                var slugNorm = input.Slug.Trim().ToLowerInvariant();
                var slugTokens = slugNorm.Split('-', StringSplitOptions.RemoveEmptyEntries);
                if (slugTokens.Length > 0)
                {
                    fields.Add(new ParsedField
                    {
                        Kind = SearchFieldKind.Slug,
                        Weight = DefaultWeight(SearchFieldKind.Slug),
                        NormalizedText = slugNorm,
                        Tokens = slugTokens,
                        HomoglyphTokens = slugTokens,
                    });
                    foreach (var t in slugTokens)
                    {
                        uniqueTokens.Add(t);
                    }
                }
            }

            // Barcodes & Exact codes
            var barcodeKeys = new HashSet<string>(StringComparer.Ordinal);
            var exactCodeKeys = new HashSet<string>(StringComparer.Ordinal);
            var compactCodes = new HashSet<string>(StringComparer.Ordinal);
            var homoglyphCompactCodes = new HashSet<string>(StringComparer.Ordinal);

            void RegisterCode(string? rawCode, bool isBarcode)
            {
                if (string.IsNullOrWhiteSpace(rawCode))
                {
                    return;
                }

                var trimmedLower = rawCode.Trim().ToLowerInvariant();
                var noSpace = trimmedLower.Replace(" ", string.Empty, StringComparison.Ordinal);
                var compact = SearchTextNormalizer.CompactAlphanumeric(trimmedLower);
                var homoglyph = SearchTextNormalizer.FoldHomoglyphs(compact);

                if (isBarcode)
                {
                    foreach (var variant in SearchBarcodeParser.ExpandBarcodeVariants(trimmedLower))
                    {
                        barcodeKeys.Add(variant);
                    }

                    if (noSpace.Length == 15)
                    {
                        // Also index 13-char prefix of DNTrade 15-digit double-scan values
                        barcodeKeys.Add(noSpace[..13]);
                        // And SKU-prefixed 15-char values: if PrimaryCode is 3..6 chars and starts this value, index suffix
                        if (!string.IsNullOrWhiteSpace(input.PrimaryCode))
                        {
                            var skuNoSpace = input.PrimaryCode.Trim().ToLowerInvariant().Replace(" ", string.Empty, StringComparison.Ordinal);
                            if (skuNoSpace.Length is >= 3 and <= 6 && noSpace.StartsWith(skuNoSpace, StringComparison.Ordinal))
                            {
                                barcodeKeys.Add(noSpace[skuNoSpace.Length..]);
                            }
                        }
                    }
                }
                else
                {
                    exactCodeKeys.Add(trimmedLower);
                    if (noSpace.Length > 0) exactCodeKeys.Add(noSpace);
                    if (compact.Length > 0)
                    {
                        exactCodeKeys.Add(compact);
                        compactCodes.Add(compact);
                    }

                    if (homoglyph.Length > 0)
                    {
                        exactCodeKeys.Add(homoglyph);
                        homoglyphCompactCodes.Add(homoglyph);
                    }
                }
            }

            RegisterCode(input.PrimaryCode, isBarcode: false);
            if (!string.IsNullOrWhiteSpace(input.Slug))
            {
                exactCodeKeys.Add(input.Slug.Trim().ToLowerInvariant());
            }

            foreach (var bc in input.Barcodes ?? [])
            {
                // Split multi-barcode attribute values (",", ";", newline)
                foreach (var part in bc.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    RegisterCode(part, isBarcode: true);
                }
            }

            foreach (var sec in input.SecondaryCodes ?? [])
            {
                RegisterCode(sec, isBarcode: false);
            }

            return new ParsedDocument
            {
                Key = input.Key,
                SortTitle = input.SortTitle,
                Fields = fields.ToArray(),
                TitleTokens = primaryTitleTokens ?? [],
                HeadTokens = headTokens ?? [],
                BarcodeKeys = barcodeKeys.ToArray(),
                ExactCodeKeys = exactCodeKeys.ToArray(),
                CompactCodes = compactCodes.ToArray(),
                HomoglyphCompactCodes = homoglyphCompactCodes.ToArray(),
            };
        }
    }
}
