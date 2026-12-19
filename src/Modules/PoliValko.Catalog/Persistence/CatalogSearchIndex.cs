using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Storefront;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Persistence;

/// <summary>
/// Unified, fingerprint-cached omni-field analytical search index for both Storefront and Console catalog searches
/// (products, categories/groups, and brands). Checks a lightweight catalog version fingerprint on each call so
/// mutations are reflected immediately with zero stale results while warm queries execute in-memory in ~1-2ms.
/// </summary>
internal sealed partial class CatalogSearchIndex : IDisposable
{
    private static readonly HashSet<string> BarcodeAttrSet = new(SearchBarcodeParser.BarcodeAttributeNames, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> CodeAttrSet = new(SearchBarcodeParser.CodeAttributeNames, StringComparer.OrdinalIgnoreCase);

    private readonly SemaphoreSlim _storefrontLock = new(1, 1);
    private readonly SemaphoreSlim _consoleActiveLock = new(1, 1);
    private readonly SemaphoreSlim _consoleArchivedLock = new(1, 1);

    private static volatile bool _hasGenerationTable;

    private readonly Histogram<double> _buildDuration;
    private readonly Histogram<double> _lockWait;
    private readonly ILogger<CatalogSearchIndex> _logger;
    private volatile bool _building;

    public CatalogSearchIndex(IMeterFactory meters, ILogger<CatalogSearchIndex> logger)
    {
        _logger = logger;
        var meter = meters.Create("PoliValko.Catalog.Search");
        _buildDuration = meter.CreateHistogram<double>("storefront.index.build.duration", "s");
        _lockWait = meter.CreateHistogram<double>("storefront.index.lock.wait", "s");
        // No database access during metric collection. A resident index may still need refreshing.
        meter.CreateObservableGauge("storefront.index.resident", () => _storefrontSlot is null ? 0 : 1);
        meter.CreateObservableGauge("storefront.index.building", () => _building ? 1 : 0);
    }

    private sealed record CachedSlot<T>(string Fingerprint, T Value);

    private volatile CachedSlot<StorefrontSnapshot>? _storefrontSlot;
    private volatile CachedSlot<ConsoleSnapshot>? _consoleActiveSlot;
    private volatile CachedSlot<ConsoleSnapshot>? _consoleArchivedSlot;

    public sealed record StorefrontSearchOutcome(
        SearchResult<Guid> Products,
        IReadOnlyList<CategorySearchHitDto> Categories,
        IReadOnlyList<BrandSearchHitDto> Brands);

    public async Task<StorefrontSearchOutcome> SearchStorefrontAsync(
        PoliValkoDbContext db,
        string query,
        IReadOnlySet<Guid>? allowedProductIds,
        int categoriesLimit,
        int brandsLimit,
        CancellationToken ct)
    {
        var snapshot = await LoadStorefrontAsync(db, ct);
        var analyzed = SearchQueryAnalyzer.Analyze(query);
        var products = snapshot.Products.SearchAnalyzed(analyzed, allowedKeys: allowedProductIds);
        var categories = MapCategoryHits(snapshot, snapshot.Categories.SearchAnalyzed(analyzed, limit: Math.Clamp(categoriesLimit, 1, 50)));
        var brands = MapBrandHits(snapshot, snapshot.Brands.SearchAnalyzed(analyzed, limit: Math.Clamp(brandsLimit, 1, 50)));
        return new StorefrontSearchOutcome(products, categories, brands);
    }

    public async Task<SearchResult<Guid>> SearchStorefrontProductsAsync(
        PoliValkoDbContext db,
        string query,
        IReadOnlySet<Guid>? allowedProductIds,
        CancellationToken ct)
    {
        var snapshot = await LoadStorefrontAsync(db, ct);
        return snapshot.Products.SearchAnalyzed(SearchQueryAnalyzer.Analyze(query), allowedKeys: allowedProductIds);
    }

    public async Task<IReadOnlyList<CategorySearchHitDto>> SearchStorefrontCategoriesAsync(
        PoliValkoDbContext db,
        string query,
        int limit,
        CancellationToken ct)
    {
        var snapshot = await LoadStorefrontAsync(db, ct);
        return MapCategoryHits(snapshot, snapshot.Categories.Search(query, limit: Math.Clamp(limit, 1, 50)));
    }

    public async Task<IReadOnlyList<BrandSearchHitDto>> SearchStorefrontBrandsAsync(
        PoliValkoDbContext db,
        string query,
        int limit,
        CancellationToken ct)
    {
        var snapshot = await LoadStorefrontAsync(db, ct);
        return MapBrandHits(snapshot, snapshot.Brands.Search(query, limit: Math.Clamp(limit, 1, 50)));
    }

    private static IReadOnlyList<CategorySearchHitDto> MapCategoryHits(StorefrontSnapshot snapshot, SearchResult<Guid> result) =>
        result.Hits.Count == 0
            ? []
            : result.Hits
                .Where(h => snapshot.CategoryMeta.ContainsKey(h.Key))
                .Select(h => snapshot.CategoryMeta[h.Key])
                .ToList();

    private static IReadOnlyList<BrandSearchHitDto> MapBrandHits(StorefrontSnapshot snapshot, SearchResult<Guid> result) =>
        result.Hits.Count == 0
            ? []
            : result.Hits
                .Where(h => snapshot.BrandMeta.ContainsKey(h.Key))
                .Select(h => snapshot.BrandMeta[h.Key])
                .ToList();

    public async Task<SearchResult<Guid>> SearchConsoleProductsAsync(
        PoliValkoDbContext db,
        string query,
        bool archived,
        IReadOnlySet<Guid>? allowedProductIds,
        int? limit,
        CancellationToken ct)
    {
        var snapshot = await LoadConsoleAsync(db, archived, ct);
        return snapshot.Products.SearchAnalyzed(SearchQueryAnalyzer.Analyze(query), allowedKeys: allowedProductIds, limit: limit);
    }

    public async Task<(Guid[] ProductIds, IReadOnlyList<CategorySearchHit> Categories)> SearchConsoleAsync(
        PoliValkoDbContext db, string query, bool includeProducts, int limit, CancellationToken ct)
    {
        var snapshot = await LoadConsoleAsync(db, archived: false, ct);
        var analyzed = SearchQueryAnalyzer.Analyze(query);
        Guid[] ids = includeProducts
            ? snapshot.Products.SearchAnalyzed(analyzed, limit: limit).Hits.Select(static h => h.Key).ToArray()
            : [];
        var categories = snapshot.Categories.SearchAnalyzed(analyzed, limit: limit);
        return (ids, MapConsoleCategories(snapshot, categories));
    }

    public async Task<IReadOnlyList<CategorySearchHit>> SearchConsoleCategoriesAsync(
        PoliValkoDbContext db,
        string query,
        int? limit,
        CancellationToken ct)
    {
        var snapshot = await LoadConsoleAsync(db, archived: false, ct);
        return MapConsoleCategories(snapshot, snapshot.Categories.Search(query, limit: limit));
    }

    private static IReadOnlyList<CategorySearchHit> MapConsoleCategories(ConsoleSnapshot snapshot, SearchResult<Guid> result)
    {
        if (result.Hits.Count == 0)
        {
            return [];
        }

        return result.Hits
            .Where(h => snapshot.CategoryMeta.ContainsKey(h.Key))
            .Select(h => snapshot.CategoryMeta[h.Key])
            .ToList();
    }

    // Keep the completed startup task free of references to the first snapshot.
    internal async Task WarmStorefrontAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        await LoadStorefrontAsync(db, ct, "startup");
    }

    private StorefrontSnapshot? CachedStorefront(string fingerprint) =>
        _storefrontSlot is { } slot && slot.Fingerprint == fingerprint ? slot.Value : null;

    // Poll only the cheap generation counter. Legacy databases keep on-demand fingerprinting.
    // Wait for two matching observations so a multi-batch import can settle first.
    internal async Task<string?> RefreshStorefrontAsync(PoliValkoDbContext db, string? pending, CancellationToken ct)
    {
        if (!_hasGenerationTable || !await _storefrontLock.WaitAsync(0, ct)) return null;

        try
        {
            var generation = await ReadStorefrontGenerationAsync(db, ct);
            if (generation is null || CachedStorefront(generation) is not null) return null;
            if (generation != pending) return generation;

            // Drop the obsolete corpus before allocating a new one. Readers already using
            // it own their references and can finish independently.
            var result = await RebuildStorefrontAsync(db, generation, "refresh", ct);
            return result.Pending;
        }
        finally
        {
            _storefrontLock.Release();
        }
    }

    private static Task<string?> ReadStorefrontGenerationAsync(PoliValkoDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<string>($"""
            SELECT generation::text AS "Value" FROM catalog.search_generation WHERE scope = 'storefront'
            """).FirstOrDefaultAsync(ct);

    // Called only under _storefrontLock. Keep the tags bounded and never log query text.
    private async Task<(StorefrontSnapshot? Snapshot, string? Pending)> RebuildStorefrontAsync(
        PoliValkoDbContext db, string generation, string trigger, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = "failed";
        _building = true;
        _storefrontSlot = null;
        try
        {
            var snapshot = await BuildStorefrontSnapshotAsync(db, ct);
            if (trigger == "refresh")
            {
                var latest = await ReadStorefrontGenerationAsync(db, ct);
                if (latest != generation)
                {
                    outcome = "superseded";
                    return (null, latest);
                }
            }

            _storefrontSlot = new CachedSlot<StorefrontSnapshot>(generation, snapshot);
            outcome = "published";
            return (snapshot, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        finally
        {
            _building = false;
            var elapsed = Stopwatch.GetElapsedTime(started);
            _buildDuration.Record(elapsed.TotalSeconds, new("trigger", trigger), new("outcome", outcome));
            _logger.LogInformation("Storefront index {Trigger} {Outcome} in {ElapsedMs} ms",
                trigger, outcome, elapsed.TotalMilliseconds);
        }
    }

    private async Task<StorefrontSnapshot> LoadStorefrontAsync(PoliValkoDbContext db, CancellationToken ct, string trigger = "request")
    {
        var fingerprint = await ReadFingerprintAsync(db, includeInternal: false, archived: false, ct);
        if (CachedStorefront(fingerprint) is { } cached) return cached;

        var waiting = Stopwatch.GetTimestamp();
        await _storefrontLock.WaitAsync(ct);
        try
        {
            _lockWait.Record(Stopwatch.GetElapsedTime(waiting).TotalSeconds);
            // An import may have committed while we waited for another builder.
            fingerprint = await ReadFingerprintAsync(db, includeInternal: false, archived: false, ct);
            if (CachedStorefront(fingerprint) is { } ready) return ready;

            var result = await RebuildStorefrontAsync(db, fingerprint, trigger, ct);
            return result.Snapshot!;
        }
        finally
        {
            _storefrontLock.Release();
        }
    }

    private async Task<ConsoleSnapshot> LoadConsoleAsync(PoliValkoDbContext db, bool archived, CancellationToken ct)
    {
        var fingerprint = await ReadFingerprintAsync(db, includeInternal: true, archived: archived, ct);
        var current = archived ? _consoleArchivedSlot : _consoleActiveSlot;
        if (current is not null && string.Equals(current.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return current.Value;
        }

        var gate = archived ? _consoleArchivedLock : _consoleActiveLock;
        await gate.WaitAsync(ct);
        try
        {
            current = archived ? _consoleArchivedSlot : _consoleActiveSlot;
            if (current is not null && string.Equals(current.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                return current.Value;
            }

            var snapshot = await BuildConsoleSnapshotAsync(db, archived, ct);
            var next = new CachedSlot<ConsoleSnapshot>(fingerprint, snapshot);
            if (archived)
            {
                _consoleArchivedSlot = next;
            }
            else
            {
                _consoleActiveSlot = next;
            }

            return snapshot;
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<StorefrontSnapshot> BuildStorefrontSnapshotAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var categories = await CatalogVisibility.CategoriesAsync(db, ct);
        var visibleCategoryIds = categories.Select(c => c.Id).ToArray();
        var categoryPaths = BuildCategoryPaths(categories);
        var childrenLookup = categories.ToLookup(c => c.ParentId);

        var products = await db.Set<Product>().AsNoTracking()
            .Where(p => p.IsVisible && !p.IsArchived && visibleCategoryIds.Contains(p.CategoryId))
            .Select(p => new ProductRow(
                p.Id,
                p.Sku,
                p.NavkoloId,
                p.SourceCode,
                p.NavkoloGroupRef,
                p.Name,
                p.DisplayName,
                p.Slug,
                p.CategoryId,
                p.Brand,
                p.VariantGroup,
                p.VariantLabel,
                p.SeoTitle,
                p.SeoDescription,
                p.DescriptionHtml,
                p.Stock.WarehouseStoreId,
                p.Images.Any()))
            .ToListAsync(ct);

        var productIds = products.Select(p => p.Id).ToArray();
        var shared = await LoadProductEnrichmentsAsync(db, productIds, includeInternal: false, ct);

        var productDocs = new List<SearchDocumentInput<Guid>>(products.Count);
        foreach (var p in products)
        {
            productDocs.Add(BuildProductDocument(p, categoryPaths, shared, includeInternal: false));
        }

        // Category documents & counts (visible products including descendants)
        var directCounts = products.GroupBy(p => p.CategoryId).ToDictionary(g => g.Key, g => g.Count());
        var categoryDocs = new List<SearchDocumentInput<Guid>>(categories.Count);
        var categoryMeta = new Dictionary<Guid, CategorySearchHitDto>(categories.Count);

        foreach (var cat in categories)
        {
            var (_, _, fullPath, ancestors, parentName) = categoryPaths[cat.Id];

            var subtreeIds = ExpandSubtreeIds(cat.Id, childrenLookup);
            var totalProducts = subtreeIds.Sum(id => directCounts.GetValueOrDefault(id));
            var childNames = string.Join(' ', childrenLookup[cat.Id].Select(c => c.Name));

            var fields = new List<SearchFieldInput>(7)
            {
                new(SearchFieldKind.DisplayName, cat.Name),
                new(SearchFieldKind.Slug, cat.Slug),
            };
            if (!string.IsNullOrWhiteSpace(ancestors))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.CategoryAncestors, ancestors));
            }

            if (!string.IsNullOrWhiteSpace(childNames))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Other, childNames, WeightOverride: 75.0));
            }

            if (!string.IsNullOrWhiteSpace(cat.SeoTitle) || !string.IsNullOrWhiteSpace(cat.SeoDescription))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Seo, $"{cat.SeoTitle} {cat.SeoDescription}"));
            }

            if (!string.IsNullOrWhiteSpace(cat.Description))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Description, SearchTextNormalizer.StripHtml(cat.Description)));
            }

            categoryDocs.Add(new SearchDocumentInput<Guid>(
                Key: cat.Id,
                SortTitle: cat.Name,
                Slug: cat.Slug,
                Fields: fields));

            categoryMeta[cat.Id] = new CategorySearchHitDto(
                cat.Id,
                cat.Slug,
                cat.Name,
                fullPath,
                parentName,
                totalProducts,
                cat.ImageUrl);
        }

        // Brand documents (visible products grouped by normalized brand name, with canonical Brand metadata & page slug eligibility)
        var brandStats = products
            .Where(p => !string.IsNullOrWhiteSpace(p.Brand))
            .GroupBy(p => Brand.Normalize(p.Brand!))
            .ToDictionary(
                g => g.Key,
                g => (
                    Count: g.Count(),
                    WithPhoto: g.Count(x => x.HasImage),
                    FirstName: g.Select(x => x.Brand!.Trim()).Order(UkrainianSort.IgnoreCase).First()));

        var brandDocs = new List<SearchDocumentInput<Guid>>(brandStats.Count);
        var brandMeta = new Dictionary<Guid, BrandSearchHitDto>(brandStats.Count);

        foreach (var (normName, stat) in brandStats)
        {
            shared.BrandsByNorm.TryGetValue(normName, out var brandEntity);
            var id = brandEntity?.Id ?? DeterministicGuid(normName);
            var displayName = brandEntity?.Name ?? stat.FirstName;
            var slug = brandEntity is not null && stat.WithPhoto >= BrandPages.MinProductsWithPhoto
                ? brandEntity.Slug
                : null;
            var fields = new List<SearchFieldInput>(3)
            {
                new(SearchFieldKind.DisplayName, displayName),
            };
            if (!string.IsNullOrWhiteSpace(brandEntity?.Slug))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Slug, brandEntity.Slug));
            }

            if (!string.IsNullOrWhiteSpace(brandEntity?.Description))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Description, SearchTextNormalizer.StripHtml(brandEntity.Description)));
            }

            brandDocs.Add(new SearchDocumentInput<Guid>(
                Key: id,
                SortTitle: displayName,
                Slug: brandEntity?.Slug,
                Fields: fields));

            brandMeta[id] = new BrandSearchHitDto(displayName, slug, brandEntity?.LogoUrl, stat.Count);
        }

        return new StorefrontSnapshot(
            new ProductIndex(products, productDocs, ct),
            SearchCorpus<Guid>.Build(categoryDocs),
            categoryMeta,
            SearchCorpus<Guid>.Build(brandDocs),
            brandMeta);
    }

    private static async Task<ConsoleSnapshot> BuildConsoleSnapshotAsync(PoliValkoDbContext db, bool archived, CancellationToken ct)
    {
        var categories = (await db.Set<Category>().AsNoTracking().ToListAsync(ct))
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name, UkrainianSort.NaturalIgnoreCase)
            .ThenBy(c => c.Id)
            .ToList();
        var categoryPaths = BuildCategoryPaths(categories);
        var childrenLookup = categories.ToLookup(c => c.ParentId);

        var products = await db.Set<Product>().AsNoTracking()
            .Where(p => p.IsArchived == archived)
            .Select(p => new ProductRow(
                p.Id,
                p.Sku,
                p.NavkoloId,
                p.SourceCode,
                p.NavkoloGroupRef,
                p.Name,
                p.DisplayName,
                p.Slug,
                p.CategoryId,
                p.Brand,
                p.VariantGroup,
                p.VariantLabel,
                p.SeoTitle,
                p.SeoDescription,
                p.DescriptionHtml,
                p.Stock.WarehouseStoreId,
                false))
            .ToListAsync(ct);

        var productIds = products.Select(p => p.Id).ToArray();
        var shared = await LoadProductEnrichmentsAsync(db, productIds, includeInternal: true, ct);
        var aliases = (await db.Database.SqlQuery<MergeAlias>($"""
            SELECT primary_id, old_code, old_sku FROM catalog.product_merges WHERE primary_id = ANY({productIds})
            """).ToListAsync(ct)).ToLookup(a => a.PrimaryId);

        var productDocs = new List<SearchDocumentInput<Guid>>(products.Count);
        foreach (var p in products)
        {
            productDocs.Add(BuildProductDocument(p, categoryPaths, shared, includeInternal: true, aliases[p.Id]));
        }

        // Category search corpus for Console (all categories, counting non-archived products including descendants)
        var activeCategoryCounts = archived
            ? await db.Set<Product>().AsNoTracking().Where(p => !p.IsArchived).GroupBy(p => p.CategoryId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct)
            : products.GroupBy(p => p.CategoryId).ToDictionary(g => g.Key, g => g.Count());

        var categoryDocs = new List<SearchDocumentInput<Guid>>(categories.Count);
        var categoryMeta = new Dictionary<Guid, CategorySearchHit>(categories.Count);

        foreach (var cat in categories)
        {
            var (_, _, fullPath, ancestors, parentName) = categoryPaths[cat.Id];
            var subtreeIds = ExpandSubtreeIds(cat.Id, childrenLookup);
            var totalProducts = subtreeIds.Sum(id => activeCategoryCounts.GetValueOrDefault(id));

            var fields = new List<SearchFieldInput>(7)
            {
                new(SearchFieldKind.DisplayName, cat.Name),
                new(SearchFieldKind.Slug, cat.Slug),
            };
            if (!string.IsNullOrWhiteSpace(ancestors))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.CategoryAncestors, ancestors));
            }

            if (!string.IsNullOrWhiteSpace(cat.NavkoloRef))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Code, cat.NavkoloRef));
            }

            if (!string.IsNullOrWhiteSpace(cat.SeoTitle) || !string.IsNullOrWhiteSpace(cat.SeoDescription))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Seo, $"{cat.SeoTitle} {cat.SeoDescription}"));
            }

            if (!string.IsNullOrWhiteSpace(cat.Description))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Description, SearchTextNormalizer.StripHtml(cat.Description)));
            }

            categoryDocs.Add(new SearchDocumentInput<Guid>(
                Key: cat.Id,
                SortTitle: cat.Name,
                PrimaryCode: cat.NavkoloRef,
                Slug: cat.Slug,
                Fields: fields));

            categoryMeta[cat.Id] = new CategorySearchHit(
                cat.Id,
                cat.Slug,
                cat.Name,
                fullPath,
                parentName,
                totalProducts,
                cat.IsVisible);
        }

        return new ConsoleSnapshot(
            new ProductIndex(products, productDocs, ct),
            SearchCorpus<Guid>.Build(categoryDocs),
            categoryMeta);
    }

    private sealed record MergeAlias(Guid PrimaryId, string? OldCode, string OldSku);

    // Keep model aliases out of the general-purpose search engine (orders, people, addresses).
    [GeneratedRegex(@"[a-zA-Z0-9]+(?:[\s\p{Pd}\u2212\u00AD]+[a-zA-Z0-9]+)+", RegexOptions.NonBacktracking)]
    private static partial Regex ModelParts();

    private static void AddModelAliases(List<SearchFieldInput> fields, string? title)
    {
        if (title is null || !title.Any(char.IsAsciiDigit)) return;
        foreach (Match match in ModelParts().Matches(title))
        {
            var part = match.Value;
            if (part.Any(char.IsAsciiLetter) && part.Any(char.IsAsciiDigit))
                fields.Add(new(SearchFieldKind.Variant, SearchTextNormalizer.CompactAlphanumeric(part)));
        }
    }

    private sealed class ProductIndex
    {
        private readonly SearchCorpus<Guid> _corpus;
        private readonly Dictionary<string, Guid> _uniqueCodes = new(StringComparer.Ordinal);

        public ProductIndex(List<ProductRow> products, List<SearchDocumentInput<Guid>> documents, CancellationToken ct)
        {
            _corpus = SearchCorpus<Guid>.BuildCancellable(documents, cacheTitleOrder: true, cancellationToken: ct);
            foreach (var p in products)
            {
                var code = ProductIdentifiers.Resolve(p.Id, p.NavkoloId, p.SourceCode, p.Sku, null).Code;
                if (code is not null && code.All(char.IsAsciiDigit) && !_uniqueCodes.TryAdd(code, p.Id))
                    _uniqueCodes[code] = Guid.Empty; // Ambiguous codes still need normal ranking.
            }
        }

        public SearchResult<Guid> SearchAnalyzed(AnalyzedQuery query, IReadOnlySet<Guid>? allowedKeys = null, int? limit = null)
        {
            if (_uniqueCodes.TryGetValue(query.Raw.Trim(), out var id) && id != Guid.Empty &&
                (allowedKeys is null || allowedKeys.Contains(id)))
                return new([new SearchHit<Guid>(id, 10_000, 5, true, true, 1)], false, null);

            // Try the same model token first for NODE-100, Node 100 and node100. If it isn't a
            // model (e.g. a product name and a separate size), retain the normal multi-word search.
            var compact = query.CompactCode;
            if (compact.Length >= 3 && compact.Any(char.IsAsciiLetter) && compact.Any(char.IsAsciiDigit) &&
                query.Normalized != compact && query.Normalized.All(c => char.IsAsciiLetterOrDigit(c) ||
                    char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.DashPunctuation ||
                    c is '\u2212' or '\u00ad'))
            {
                var match = _corpus.Search(compact, allowedKeys: allowedKeys, limit: limit);
                if (!match.Approximate && match.Hits.Count > 0) return match;
            }
            return _corpus.SearchAnalyzed(query, allowedKeys: allowedKeys, limit: limit);
        }
    }

    private static SearchDocumentInput<Guid> BuildProductDocument(
        ProductRow p,
        IReadOnlyDictionary<Guid, CategoryPath> categoryPaths,
        ProductEnrichments enrich,
        bool includeInternal, IEnumerable<MergeAlias>? aliases = null)
    {
        var effectiveTitle = UkrainianSort.EffectiveTitle(p.DisplayName, p.Name);
        var fields = new List<SearchFieldInput>(16);

        if (!string.IsNullOrWhiteSpace(p.DisplayName))
        {
            fields.Add(new SearchFieldInput(SearchFieldKind.DisplayName, p.DisplayName));
        }

        fields.Add(new SearchFieldInput(SearchFieldKind.Name, p.Name));
        AddModelAliases(fields, p.Name);
        if (p.DisplayName != p.Name) AddModelAliases(fields, p.DisplayName);
        fields.Add(new SearchFieldInput(SearchFieldKind.Code, p.Sku));
        fields.Add(new SearchFieldInput(SearchFieldKind.Slug, p.Slug));

        if (!string.IsNullOrWhiteSpace(p.Brand))
        {
            fields.Add(new SearchFieldInput(SearchFieldKind.Brand, p.Brand));
            if (enrich.BrandsByNorm.TryGetValue(Brand.Normalize(p.Brand), out var brandEntity))
            {
                if (!string.IsNullOrWhiteSpace(brandEntity.Slug))
                {
                    fields.Add(new SearchFieldInput(SearchFieldKind.Brand, brandEntity.Slug.Replace('-', ' '), WeightOverride: 150.0));
                }
            }
        }

        // Full category hierarchy (direct + every ancestor up to root!)
        if (categoryPaths.TryGetValue(p.CategoryId, out var path))
        {
            var direct = path.Category;
            fields.Add(new SearchFieldInput(SearchFieldKind.CategoryDirect, direct.Name));
            if (path.SlugWords is not null)
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.CategoryDirect, path.SlugWords, WeightOverride: 100.0));
            }

            if (path.Ancestors is not null)
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.CategoryAncestors, path.Ancestors));
            }

            if (includeInternal && !string.IsNullOrWhiteSpace(direct.NavkoloRef))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Code, direct.NavkoloRef, WeightOverride: 90.0));
            }
        }

        if (!string.IsNullOrWhiteSpace(p.VariantLabel) || !string.IsNullOrWhiteSpace(p.VariantGroup))
        {
            fields.Add(new SearchFieldInput(SearchFieldKind.Variant, $"{p.VariantLabel} {p.VariantGroup}"));
        }

        var barcodes = new List<string>();
        var secondaryCodes = new List<string>();
        if (includeInternal && aliases != null)
        {
            foreach (var alias in aliases)
            {
                secondaryCodes.Add(alias.OldSku);
                if (!string.IsNullOrWhiteSpace(alias.OldCode)) secondaryCodes.Add(alias.OldCode);
            }
        }
        if (!string.IsNullOrWhiteSpace(p.SourceCode))
        {
            secondaryCodes.Add(p.SourceCode);
            fields.Add(new SearchFieldInput(SearchFieldKind.Code, p.SourceCode));
        }

        if (!string.IsNullOrWhiteSpace(p.NavkoloId))
        {
            secondaryCodes.Add(p.NavkoloId);
            var colonIdx = p.NavkoloId.LastIndexOf(':');
            if (colonIdx >= 0 && colonIdx + 1 < p.NavkoloId.Length)
            {
                var rawExternalCode = p.NavkoloId[(colonIdx + 1)..];
                secondaryCodes.Add(rawExternalCode);
                if (rawExternalCode.Length is >= 8 and <= 15 && rawExternalCode.All(char.IsAsciiDigit))
                {
                    barcodes.Add(rawExternalCode);
                }
            }
            else if (p.NavkoloId.Length is >= 8 and <= 15 && p.NavkoloId.All(char.IsAsciiDigit))
            {
                barcodes.Add(p.NavkoloId);
            }

            if (includeInternal)
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Code, p.NavkoloId, WeightOverride: 110.0));
            }
        }

        if (includeInternal && !string.IsNullOrWhiteSpace(p.NavkoloGroupRef))
        {
            fields.Add(new SearchFieldInput(SearchFieldKind.Code, p.NavkoloGroupRef, WeightOverride: 95.0));
        }

        if (enrich.AttributesByProduct.TryGetValue(p.Id, out var attrs) && attrs.Count > 0)
        {
            var attrParts = new List<string>(attrs.Count * 2);
            foreach (var attr in attrs)
            {
                var trimmedName = attr.Name.Trim();
                var trimmedValue = attr.Value.Trim();
                if (trimmedName.Equals("Артикул DNTrade", StringComparison.OrdinalIgnoreCase)
                    && ProductIdentifiers.Resolve(p.Id, p.NavkoloId, p.SourceCode, p.Sku, null).Article is not null)
                {
                    continue;
                }
                if (trimmedValue.Length == 0)
                {
                    continue;
                }

                attrParts.Add($"{trimmedName} {trimmedValue}");

                // Include AttributeDefinition aliases & unit if defined
                var normAttr = AttributeDefinition.Normalize(trimmedName);
                if (enrich.AttrDefByNorm.TryGetValue(normAttr, out var def))
                {
                    if (!string.IsNullOrWhiteSpace(def.Unit))
                    {
                        attrParts.Add($"{trimmedValue}{def.Unit}");
                    }

                    if (def.Aliases is { Count: > 0 })
                    {
                        attrParts.Add(string.Join(' ', def.Aliases));
                    }
                }

                if (BarcodeAttrSet.Contains(trimmedName))
                {
                    barcodes.Add(trimmedValue);
                }
                else if (CodeAttrSet.Contains(trimmedName) || trimmedName.Equals("Модель", StringComparison.OrdinalIgnoreCase)
                    || trimmedName.Equals("Model", StringComparison.OrdinalIgnoreCase))
                {
                    secondaryCodes.Add(trimmedValue);
                }
            }

            if (attrParts.Count > 0)
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Attributes, string.Join(' ', attrParts)));
            }
        }

        if (enrich.LabelsByProduct.TryGetValue(p.Id, out var labels) && labels.Count > 0)
        {
            fields.Add(new SearchFieldInput(SearchFieldKind.Labels, string.Join(' ', labels)));
        }

        if (!string.IsNullOrWhiteSpace(p.SeoTitle) || !string.IsNullOrWhiteSpace(p.SeoDescription))
        {
            fields.Add(new SearchFieldInput(SearchFieldKind.Seo, $"{p.SeoTitle} {p.SeoDescription}"));
        }

        if (!string.IsNullOrWhiteSpace(p.DescriptionHtml))
        {
            var plain = SearchTextNormalizer.StripHtml(p.DescriptionHtml);
            if (plain.Length > 0)
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Description, plain));
            }
        }

        if (enrich.ImageAltsByProduct.TryGetValue(p.Id, out var alts) && alts.Count > 0)
        {
            fields.Add(new SearchFieldInput(SearchFieldKind.Other, string.Join(' ', alts), WeightOverride: 60.0));
        }

        if (includeInternal)
        {
            if (enrich.SupplierOffersByProduct.TryGetValue(p.Id, out var offers) && offers.Count > 0)
            {
                var supplierParts = new List<string>(offers.Count * 3);
                foreach (var offer in offers)
                {
                    if (!string.IsNullOrWhiteSpace(offer.SupplierSku))
                    {
                        secondaryCodes.Add(offer.SupplierSku);
                        supplierParts.Add(offer.SupplierSku);
                    }

                    if (!string.IsNullOrWhiteSpace(offer.SupplierName))
                    {
                        supplierParts.Add(offer.SupplierName);
                    }

                    if (!string.IsNullOrWhiteSpace(offer.PartnerTitle))
                    {
                        supplierParts.Add(offer.PartnerTitle);
                    }

                    if (!string.IsNullOrWhiteSpace(offer.Note))
                    {
                        supplierParts.Add(offer.Note);
                    }
                }

                if (supplierParts.Count > 0)
                {
                    fields.Add(new SearchFieldInput(SearchFieldKind.Supplier, string.Join(' ', supplierParts)));
                }
            }

            if (p.WarehouseStoreId is { } storeId && enrich.StoreTitlesById.TryGetValue(storeId, out var storeTitle) && !string.IsNullOrWhiteSpace(storeTitle))
            {
                fields.Add(new SearchFieldInput(SearchFieldKind.Other, storeTitle, WeightOverride: 75.0));
            }
        }

        return new SearchDocumentInput<Guid>(
            Key: p.Id,
            SortTitle: effectiveTitle,
            PrimaryCode: p.Sku,
            Slug: p.Slug,
            Barcodes: barcodes,
            SecondaryCodes: secondaryCodes,
            Fields: fields);
    }

    private static async Task<ProductEnrichments> LoadProductEnrichmentsAsync(
        PoliValkoDbContext db,
        Guid[] productIds,
        bool includeInternal,
        CancellationToken ct)
    {
        var brandsByNorm = (await db.Set<Brand>().AsNoTracking().ToListAsync(ct))
            .ToDictionary(b => b.NormalizedName, StringComparer.Ordinal);

        var attrDefByNorm = (await db.Set<AttributeDefinition>().AsNoTracking().ToListAsync(ct))
            .ToDictionary(d => d.NormalizedName, StringComparer.Ordinal);

        if (productIds.Length == 0)
        {
            return new ProductEnrichments(brandsByNorm, attrDefByNorm, [], [], [], [], []);
        }

        var attrs = await db.Set<ProductAttribute>().AsNoTracking()
            .Where(a => productIds.Contains(a.ProductId))
            .Select(a => new AttrRow(a.ProductId, a.Name, a.Value))
            .ToListAsync(ct);
        var attributesByProduct = attrs.GroupBy(a => a.ProductId).ToDictionary(g => g.Key, g => g.ToList());

        var labels = await db.Set<ProductLabelLink>().AsNoTracking()
            .Where(l => productIds.Contains(l.ProductId))
            .Join(
                db.Set<ProductLabel>().AsNoTracking().Where(l => l.IsActive),
                link => link.LabelId,
                label => label.Id,
                (link, label) => new { link.ProductId, label.Name })
            .ToListAsync(ct);
        var labelsByProduct = labels.GroupBy(x => x.ProductId).ToDictionary(g => g.Key, g => g.Select(x => x.Name).ToList());

        var imageAlts = await db.Set<ProductImage>().AsNoTracking()
            .Where(i => productIds.Contains(i.ProductId) && i.Alt != string.Empty)
            .Select(i => new { i.ProductId, i.Alt })
            .ToListAsync(ct);
        var imageAltsByProduct = imageAlts.GroupBy(x => x.ProductId).ToDictionary(g => g.Key, g => g.Select(x => x.Alt).Distinct(StringComparer.Ordinal).ToList());

        Dictionary<Guid, List<SupplierOfferRow>> supplierOffersByProduct = [];
        Dictionary<Guid, string> storeTitlesById = [];

        if (includeInternal)
        {
            var offers = await db.Database.SqlQuery<SupplierOfferRow>($"""
                SELECT
                    so.product_id,
                    so.supplier_sku,
                    so.supplier_name,
                    so.note,
                    pt.title AS partner_title
                FROM accounting.supplier_offers so
                LEFT JOIN accounting.partners pt ON pt.id = so.partner_id
                WHERE NOT so.is_disabled
                  AND so.product_id = ANY({productIds})
                """).ToListAsync(ct);
            supplierOffersByProduct = offers.GroupBy(o => o.ProductId).ToDictionary(g => g.Key, g => g.ToList());

            var stores = await db.Database.SqlQuery<StoreRow>($"""
                SELECT id, title
                FROM accounting.references
                WHERE kind = 'store'
                """).ToListAsync(ct);
            storeTitlesById = stores.ToDictionary(s => s.Id, s => s.Title);
        }

        return new ProductEnrichments(
            brandsByNorm,
            attrDefByNorm,
            attributesByProduct,
            labelsByProduct,
            imageAltsByProduct,
            supplierOffersByProduct,
            storeTitlesById);
    }

    private static async Task<string> ReadFingerprintAsync(PoliValkoDbContext db, bool includeInternal, bool archived, CancellationToken ct)
    {
        if (!_hasGenerationTable)
        {
            var exists = await db.Database.SqlQuery<bool>($"""
                SELECT (to_regclass('catalog.search_generation') IS NOT NULL) AS "Value"
                """).SingleAsync(ct);
            if (exists)
            {
                _hasGenerationTable = true;
            }
        }

        if (_hasGenerationTable)
        {
            var scope = includeInternal ? "console" : "storefront";
            var gen = await db.Database.SqlQuery<string>($"""
                SELECT generation::text AS "Value"
                FROM catalog.search_generation
                WHERE scope = {scope}
                """).FirstOrDefaultAsync(ct);
            if (gen is not null)
            {
                return includeInternal ? $"{gen}:{(archived ? '1' : '0')}" : gen;
            }
        }

        return await (includeInternal
            ? db.Database.SqlQuery<string>($"""
                SELECT
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        p.id::text || '|' || p.sku || '|' || coalesce(p.source_code,'') || '|' || p.navkolo_id || '|' || p.name || '|' || coalesce(p.display_name,'')
                        || '|' || p.slug || '|' || p.category_id::text || '|' || coalesce(p.brand,'')
                        || '|' || coalesce(p.variant_group,'') || '|' || coalesce(p.variant_label,'')
                        || '|' || coalesce(p.seo_title,'') || '|' || coalesce(p.seo_description,'')
                        || '|' || p.is_visible::text
                        || '|' || coalesce(p.navkolo_group_ref,'') || '|' || p.updated_at::text, 0)), 0)::text
                     FROM catalog.products p WHERE p.is_archived = {archived})
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        c.id::text || '|' || coalesce(c.parent_id::text,'') || '|' || c.name || '|' || c.slug
                        || '|' || c.is_visible::text || '|' || c.sort_order::text || '|' || coalesce(c.navkolo_ref,'')
                        || '|' || coalesce(c.description,'') || '|' || coalesce(c.seo_title,'') || '|' || coalesce(c.seo_description,''), 0)), 0)::text
                     FROM catalog.categories c)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        a.product_id::text || '|' || a.name || '=' || a.value, 0)), 0)::text
                     FROM catalog.product_attributes a)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        pl.product_id::text || '|' || l.name || '|' || l.is_active::text, 0)), 0)::text
                     FROM catalog.product_label_links pl JOIN catalog.product_labels l ON l.id = pl.label_id)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        b.id::text || '|' || b.name || '|' || b.slug || '|' || coalesce(b.description,''), 0)), 0)::text
                     FROM catalog.brands b)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        d.id::text || '|' || d.name || '|' || coalesce(d.unit,'') || '|' || coalesce(array_to_string(d.aliases,','),''), 0)), 0)::text
                     FROM catalog.attribute_definitions d)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        i.product_id::text || '|' || i.alt, 0)), 0)::text
                     FROM catalog.product_images i)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        so.id::text || '|' || so.product_id::text || '|' || coalesce(so.supplier_sku,'')
                        || '|' || coalesce(so.supplier_name,'') || '|' || coalesce(so.note,'')
                        || '|' || so.is_disabled::text || '|' || coalesce(pt.title,''), 0)), 0)::text
                     FROM accounting.supplier_offers so LEFT JOIN accounting.partners pt ON pt.id = so.partner_id)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        r.id::text || '|' || r.title, 0)), 0)::text
                     FROM accounting.references r WHERE r.kind = 'store') AS "Value"
                """).SingleAsync(ct)
            : db.Database.SqlQuery<string>($"""
                SELECT
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        p.id::text || '|' || p.sku || '|' || coalesce(p.source_code,'') || '|' || p.navkolo_id || '|' || p.name || '|' || coalesce(p.display_name,'')
                        || '|' || p.slug || '|' || p.category_id::text || '|' || coalesce(p.brand,'')
                        || '|' || coalesce(p.variant_group,'') || '|' || coalesce(p.variant_label,'')
                        || '|' || coalesce(p.seo_title,'') || '|' || coalesce(p.seo_description,'')
                        || '|' || p.updated_at::text, 0)), 0)::text
                     FROM catalog.products p WHERE p.is_visible AND NOT p.is_archived)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        c.id::text || '|' || coalesce(c.parent_id::text,'') || '|' || c.name || '|' || c.slug
                        || '|' || c.is_visible::text || '|' || c.sort_order::text
                        || '|' || coalesce(c.description,'') || '|' || coalesce(c.seo_title,'') || '|' || coalesce(c.seo_description,''), 0)), 0)::text
                     FROM catalog.categories c)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        a.product_id::text || '|' || a.name || '=' || a.value, 0)), 0)::text
                     FROM catalog.product_attributes a JOIN catalog.products p ON p.id = a.product_id WHERE p.is_visible AND NOT p.is_archived)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        pl.product_id::text || '|' || l.name, 0)), 0)::text
                     FROM catalog.product_label_links pl JOIN catalog.product_labels l ON l.id = pl.label_id AND l.is_active)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        b.id::text || '|' || b.name || '|' || b.slug || '|' || coalesce(b.description,''), 0)), 0)::text
                     FROM catalog.brands b)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        d.id::text || '|' || d.name || '|' || coalesce(d.unit,'') || '|' || coalesce(array_to_string(d.aliases,','),''), 0)), 0)::text
                     FROM catalog.attribute_definitions d)
                    || '|' ||
                    (SELECT count(*)::text || ':' || coalesce(sum(hashtextextended(
                        i.product_id::text || '|' || i.alt, 0)), 0)::text
                     FROM catalog.product_images i) AS "Value"
                """).SingleAsync(ct));
    }

    private sealed record CategoryPath(Category Category, string? SlugWords, string FullPath, string? Ancestors, string? ParentName);

    // Reuse the hierarchy text for every product in a category, scoped to this snapshot.
    private static Dictionary<Guid, CategoryPath> BuildCategoryPaths(IReadOnlyList<Category> categories)
    {
        var byId = categories.ToDictionary(c => c.Id);
        var paths = new Dictionary<Guid, CategoryPath>(categories.Count);
        foreach (var cat in categories)
        {
            var chain = BuildCategoryChain(cat.Id, byId);
            paths.Add(cat.Id, new CategoryPath(
                cat,
                string.IsNullOrWhiteSpace(cat.Slug) ? null : cat.Slug.Replace('-', ' '),
                string.Join(" / ", chain.Select(c => c.Name)),
                chain.Count > 1 ? string.Join(' ', chain.Take(chain.Count - 1).Select(c => c.Name)) : null,
                chain.Count > 1 ? chain[^2].Name : null));
        }

        return paths;
    }

    private static List<Category> BuildCategoryChain(Guid categoryId, IReadOnlyDictionary<Guid, Category> byId)
    {
        var chain = new List<Category>(4);
        var visited = new HashSet<Guid>();
        for (Guid? cur = categoryId; cur is { } id && visited.Add(id) && byId.TryGetValue(id, out var cat) && chain.Count < 16; cur = cat.ParentId)
        {
            chain.Add(cat);
        }

        chain.Reverse();
        return chain;
    }

    private static HashSet<Guid> ExpandSubtreeIds(Guid rootId, ILookup<Guid?, Category> byParent)
    {
        var ids = new HashSet<Guid> { rootId };
        var queue = new Queue<Guid>();
        queue.Enqueue(rootId);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var child in byParent[cur])
            {
                if (ids.Add(child.Id))
                {
                    queue.Enqueue(child.Id);
                }
            }
        }

        return ids;
    }

    private static Guid DeterministicGuid(string key)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return new Guid(hash.AsSpan(0, 16));
    }

    public void Dispose()
    {
        _storefrontLock.Dispose();
        _consoleActiveLock.Dispose();
        _consoleArchivedLock.Dispose();
    }

    private sealed record StorefrontSnapshot(
        ProductIndex Products,
        SearchCorpus<Guid> Categories,
        Dictionary<Guid, CategorySearchHitDto> CategoryMeta,
        SearchCorpus<Guid> Brands,
        Dictionary<Guid, BrandSearchHitDto> BrandMeta);

    private sealed record ConsoleSnapshot(
        ProductIndex Products,
        SearchCorpus<Guid> Categories,
        Dictionary<Guid, CategorySearchHit> CategoryMeta);

    private sealed record ProductRow(
        Guid Id,
        string Sku,
        string NavkoloId,
        string? SourceCode,
        string? NavkoloGroupRef,
        string Name,
        string? DisplayName,
        string Slug,
        Guid CategoryId,
        string? Brand,
        string? VariantGroup,
        string? VariantLabel,
        string? SeoTitle,
        string? SeoDescription,
        string? DescriptionHtml,
        Guid? WarehouseStoreId,
        bool HasImage);

    private sealed record AttrRow(Guid ProductId, string Name, string Value);

    private sealed record SupplierOfferRow(
        Guid ProductId,
        string? SupplierSku,
        string? SupplierName,
        string? Note,
        string? PartnerTitle);

    private sealed record StoreRow(Guid Id, string Title);

    private sealed record ProductEnrichments(
        Dictionary<string, Brand> BrandsByNorm,
        Dictionary<string, AttributeDefinition> AttrDefByNorm,
        Dictionary<Guid, List<AttrRow>> AttributesByProduct,
        Dictionary<Guid, List<string>> LabelsByProduct,
        Dictionary<Guid, List<string>> ImageAltsByProduct,
        Dictionary<Guid, List<SupplierOfferRow>> SupplierOffersByProduct,
        Dictionary<Guid, string> StoreTitlesById);
}
