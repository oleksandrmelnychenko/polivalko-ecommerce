using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Storefront;

/// <summary>The text of one product that search looks at.</summary>
internal sealed record SearchEntry(Guid Id, string Name, string? DisplayName, string? Brand, string Slug, string Sku, Guid CategoryId);

/// <summary>
/// What a query found: every product id, and the same ids split into groups from the best match down, the last group
/// left out (it is whatever is not in the others).
/// </summary>
/// <param name="About">Products whose name is about the first word («Шланг …», not «Перехідник для шланга»).</param>
internal sealed record SearchRanking(
    IReadOnlyList<Guid> Ids,
    IReadOnlyList<Guid[]> Better,
    IReadOnlyList<Guid> About,
    bool Approximate,
    IReadOnlyDictionary<Guid, double>? Scores = null,
    string? CorrectedQuery = null)
{
    public static readonly SearchRanking None = new([], [], [], false);

    public static SearchRanking FromResult(SearchResult<Guid> result)
    {
        if (result.Hits.Count == 0)
        {
            return None;
        }

        var tiers = result.Hits
            .GroupBy(static hit => hit.Tier)
            .OrderByDescending(static group => group.Key)
            .Select(static group => group.Select(static hit => hit.Key).ToArray())
            .ToList();

        var scores = new Dictionary<Guid, double>(result.Hits.Count);
        var ids = new List<Guid>(result.Hits.Count);
        var about = new List<Guid>();

        foreach (var hit in result.Hits)
        {
            ids.Add(hit.Key);
            scores[hit.Key] = hit.Score;
            if (hit.IsAboutSubject)
            {
                about.Add(hit.Key);
            }
        }

        return new SearchRanking(
            Ids: ids,
            Better: tiers.Count > 1 ? tiers.Take(tiers.Count - 1).ToList() : [],
            About: about,
            Approximate: result.Approximate,
            Scores: scores,
            CorrectedQuery: result.CorrectedQuery);
    }
}

/// <summary>
/// Facade delegating storefront product search to the shared <see cref="SearchCorpus{TKey}"/> analytical engine.
/// </summary>
internal static class ProductSearch
{
    public static SearchRanking Rank(string term, IReadOnlyList<SearchEntry> entries, IReadOnlyList<Category> categories)
    {
        var raw = term.Trim();
        if (raw.Length == 0 || entries.Count == 0)
        {
            return SearchRanking.None;
        }

        var byId = categories.ToDictionary(c => c.Id);
        var pathCache = new Dictionary<Guid, (string Direct, string Ancestors)>();

        (string Direct, string Ancestors) CategoryTextOf(Guid id)
        {
            if (pathCache.TryGetValue(id, out var cached))
            {
                return cached;
            }

            var chain = new List<string>(4);
            var visited = new HashSet<Guid>();
            for (Guid? current = id; current is { } at && visited.Add(at) && byId.TryGetValue(at, out var cat) && chain.Count < 10; current = cat.ParentId)
            {
                chain.Add(cat.Name);
            }

            var direct = chain.Count > 0 ? chain[0] : string.Empty;
            var ancestors = chain.Count > 1 ? string.Join(' ', chain.Skip(1)) : string.Empty;
            return pathCache[id] = (direct, ancestors);
        }

        var docs = new List<SearchDocumentInput<Guid>>(entries.Count);
        foreach (var e in entries)
        {
            var (directCat, ancestorCat) = CategoryTextOf(e.CategoryId);
            var fields = new List<SearchFieldInput>(6);
            if (!string.IsNullOrWhiteSpace(e.DisplayName))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.DisplayName, e.DisplayName));
            }

            fields.Add(new SearchFieldInput(SearchFieldKind.Name, e.Name));
            fields.Add(new SearchFieldInput(SearchFieldKind.Code, e.Sku));
            if (!string.IsNullOrWhiteSpace(e.Brand))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Brand, e.Brand));
            }

            if (directCat.Length > 0)
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.CategoryDirect, directCat));
            }

            if (ancestorCat.Length > 0)
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.CategoryAncestors, ancestorCat));
            }

            docs.Add(new SearchDocumentInput<Guid>(
                Key: e.Id,
                SortTitle: UkrainianSort.EffectiveTitle(e.DisplayName, e.Name),
                PrimaryCode: e.Sku,
                Slug: e.Slug,
                Fields: fields));
        }

        var result = SearchCorpus<Guid>.Build(docs).Search(raw);
        return SearchRanking.FromResult(result);
    }

    public static string Normalize(string text) => SearchTextNormalizer.Normalize(text);

    public static string Stem(string word) => SearchStemmer.Stem(word);

    public static IReadOnlyList<string> Words(string term) =>
        SearchQueryAnalyzer.Analyze(term).RequiredTokens.Select(static t => t.Normalized).ToList();

    internal static int Distance(string a, string b, int limit = int.MaxValue) =>
        SearchFuzzyMatcher.Distance(a, b, limit);
}
