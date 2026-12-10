using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Storefront;

internal static class SearchProducts
{
    private const int MaxAttributeFilters = 20;
    private const int MaxFilterValues = 50;
    private const int MaxBrands = 50;
    private const int MatchedCategoriesLimit = 6;
    private const int MatchedBrandsLimit = 6;

    public static async Task<Results<Ok<ProductSearchResponse>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        [AsParameters] ProductSearchQuery query,
        PoliValkoDbContext db,
        CatalogSearchIndex searchIndex,
        SeasonalMerchandising merchandising,
        ISettingsStore settings,
        TimeProvider time,
        CancellationToken ct)
    {
        var today = KyivTime.Today(time);
        var errors = new Dictionary<string, string[]>();

        var requestedSort = string.IsNullOrWhiteSpace(query.Sort) ? null : query.Sort.Trim().ToLowerInvariant();
        var setting = requestedSort is null || requestedSort == ProductSort.Relevance
            ? await StorefrontMode.ForListingAsync(settings, today, ct)
            : null;
        var sort = requestedSort ?? setting!.Mode;
        if (!ProductSort.All.Contains(sort))
        {
            errors["sort"] = [$"Допустимі значення: {string.Join(", ", ProductSort.All)}."];
        }

        if (query.PriceMin is < 0m)
        {
            errors["priceMin"] = ["Мінімальна ціна не може бути від'ємною."];
        }

        if (query.PriceMax is < 0m)
        {
            errors["priceMax"] = ["Максимальна ціна не може бути від'ємною."];
        }

        var attributeFilters = ProductFacetBuilder.ParseAttributeFilters(query.F);
        if (attributeFilters is null)
        {
            errors["f"] = ["Фільтр характеристики має формат Назва:Значення."];
        }
        else if (attributeFilters.Count > MaxAttributeFilters || attributeFilters.Values.Any(values => values.Count > MaxFilterValues))
        {
            errors["f"] = [$"Не більше {MaxAttributeFilters} характеристик і {MaxFilterValues} значень для кожної."];
        }

        var parsedBrands = await ParseBrandsAsync(db, query.Brand, ct);
        if (parsedBrands.Count > MaxBrands)
        {
            errors["brand"] = [$"Не більше {MaxBrands} брендів у фільтрі."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // Gracefully normalize reversed price bounds (min > max -> swap).
        var priceMin = query.PriceMin;
        var priceMax = query.PriceMax;
        if (priceMin is { } pMin && priceMax is { } pMax && pMin > pMax)
        {
            (priceMin, priceMax) = (pMax, pMin);
        }

        var categories = await CategoryQueries.LoadVisibleCategoriesAsync(db, ct);
        var visibleProducts = CatalogVisibility.Products(db, categories.Select(c => c.Id).ToArray());
        var preCategoryScope = visibleProducts;
        IReadOnlyList<string> filterNames = [];
        HashSet<Guid>? selectedCategoryIds = null;
        var hasCategoryScope = false;

        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            var slug = query.Category.Trim().ToLowerInvariant();
            var root = categories.FirstOrDefault(c => string.Equals(c.Slug, slug, StringComparison.OrdinalIgnoreCase));
            if (root is null)
            {
                return CategoryQueries.CategoryNotFound(query.Category.Trim());
            }

            hasCategoryScope = true;
            selectedCategoryIds = CategoryQueries.Descendants(root.Id, categories.ToLookup(c => c.ParentId)).Append(root.Id).ToHashSet();
            filterNames = ProductFacetBuilder.FilterAttributesOf(root, categories.ToDictionary(c => c.Id));
        }

        var hasBrandPageScope = !string.IsNullOrWhiteSpace(query.BrandPage);
        if (hasBrandPageScope)
        {
            var brandSlug = query.BrandPage!.Trim().ToLowerInvariant();
            var names = await BrandPages.NamesAsync(db, visibleProducts, brandSlug, ct);
            if (names is null)
            {
                return BrandPages.NotFound(query.BrandPage.Trim());
            }

            preCategoryScope = preCategoryScope.Where(p => p.Brand != null && names.Contains(p.Brand));
        }

        var trimmedQ = string.IsNullOrWhiteSpace(query.Q) ? null : query.Q.Trim();
        var approximate = false;
        string? correctedQuery = null;
        IReadOnlyList<Guid[]>? relevance = null;
        Guid[]? about = null;
        IReadOnlyDictionary<Guid, double>? searchScores = null;
        IReadOnlyDictionary<Guid, int>? searchOrderIndex = null;
        IReadOnlyList<CategorySearchHitDto>? matchedCategories = null;
        IReadOnlyList<BrandSearchHitDto>? matchedBrands = null;

        if (trimmedQ is not null)
        {
            // Keep category disjunctive during search so /search?q=...&category=... can still display and switch categories.
            IReadOnlySet<Guid>? allowedInScope = hasBrandPageScope
                ? (await preCategoryScope.Select(p => p.Id).ToListAsync(ct)).ToHashSet()
                : null;
            var searchOutcome = await searchIndex.SearchStorefrontAsync(
                db, trimmedQ, allowedInScope, MatchedCategoriesLimit, MatchedBrandsLimit, ct);
            var ranking = SearchRanking.FromResult(searchOutcome.Products);
            var ids = ranking.Ids.ToArray();
            approximate = ranking.Approximate;
            correctedQuery = ranking.CorrectedQuery;
            relevance = ranking.Better;
            about = ranking.About.ToArray();
            searchScores = ranking.Scores;
            searchOrderIndex = ids.Select((id, idx) => (id, idx)).ToDictionary(x => x.id, x => x.idx);

            preCategoryScope = ids.Length == 0
                ? preCategoryScope.Where(_ => false)
                : preCategoryScope.Where(p => ids.Contains(p.Id));

            matchedCategories = searchOutcome.Categories;
            matchedBrands = searchOutcome.Brands;
        }

        var baseScope = selectedCategoryIds is not null
            ? preCategoryScope.Where(p => selectedCategoryIds.Contains(p.CategoryId))
            : preCategoryScope;

        var supplierSettings = await SupplierAvailability.LoadSettingsAsync(settings, ct);
        var (supplierSummaries, supplierEligibleIds) = await SupplierAvailability.LoadEligibleAsync(db, supplierSettings, time.GetUtcNow(), ct);

        var normalizedAttrFilters = attributeFilters!
            .ToDictionary(kv => kv.Key, kv => kv.Value.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

        // Include disjunctive category facet whenever browsing without a locked category OR searching with ?q= (even when a category filter is selected).
        var includeCategoryFacet = !hasCategoryScope || trimmedQ is not null;
        var facetSourceScope = includeCategoryFacet && hasCategoryScope ? preCategoryScope : baseScope;
        var facetCategoryFilter = includeCategoryFacet && hasCategoryScope ? selectedCategoryIds : null;

        ProductFacets facets;
        Guid[]? hiddenPackIds;
        if (query.IncludeFacets is false)
        {
            facets = new ProductFacets([], null, null, 0, [], 0, null);
            hiddenPackIds = null;
        }
        else
        {
            (facets, hiddenPackIds) = await ProductFacetBuilder.BuildFacetsAsync(
                db,
                facetSourceScope,
                filterNames,
                categories,
                new ActiveFacetFilters(
                    parsedBrands,
                    query.InStock == true,
                    query.OnSale == true,
                    priceMin,
                    priceMax,
                    normalizedAttrFilters,
                    IncludeCategoryFacet: includeCategoryFacet,
                    CategoryIds: facetCategoryFilter),
                supplierEligibleIds,
                searchScores,
                ct);
        }

        var products = baseScope;

        if (query.OnSale == true)
        {
            products = products.Where(p => p.Price.Amount > 0m && p.Price.OldAmount != null && p.Price.OldAmount > p.Price.Amount);
        }

        if (parsedBrands.Count > 0)
        {
            var normalizedBrandArray = parsedBrands.ToArray();
            products = products.Where(p => p.Brand != null && normalizedBrandArray.Contains(p.Brand.Trim().ToUpper()));
        }

        if (query.InStock == true)
        {
            products = products.Where(ProductListing.PurchasableFor(supplierEligibleIds));
        }

        foreach (var (normAttrName, values) in attributeFilters!)
        {
            var normAttrNameLower = normAttrName.ToLowerInvariant();
            var valArray = values.ToArray();
            products = products.Where(p => p.Attributes.Any(a => a.Name.Trim().ToLower() == normAttrNameLower && valArray.Contains(a.Value.Trim())));
        }

        if (priceMin is { } min)
        {
            // "Price on request" (0) is never inside a numeric price filter range.
            products = products.Where(p => p.Price.Amount > 0m && p.Price.Amount >= min);
        }

        if (priceMax is { } max)
        {
            products = products.Where(p => p.Price.Amount > 0m && p.Price.Amount <= max);
        }

        products = hiddenPackIds is { } hidden
            ? (hidden.Length == 0 ? products : products.Where(p => !hidden.Contains(p.Id)))
            : await PackGroups.OneCardEachAsync(products, ct, supplierEligibleIds, searchScores);

        var page = PageRequest.From(query.Page, query.PageSize);
        List<ProductListing.ListItemRow> rows;
        int total;

        if (sort is ProductSort.NameAsc or ProductSort.NameDesc)
        {
            // Sort by Ukrainian locale natural alphabetical order with deterministic Id tie-breaker.
            var titleRows = await products
                .Select(p => new { p.Id, p.DisplayName, p.Name })
                .ToListAsync(ct);
            total = titleRows.Count;
            var orderedIds = (sort == ProductSort.NameDesc
                    ? titleRows.OrderByDescending(r => UkrainianSort.EffectiveTitle(r.DisplayName, r.Name), UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.Id)
                    : titleRows.OrderBy(r => UkrainianSort.EffectiveTitle(r.DisplayName, r.Name), UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.Id))
                .Skip(page.Skip)
                .Take(page.PageSize)
                .Select(r => r.Id)
                .ToList();
            rows = await LoadOrderedRowsAsync(products, orderedIds, ct);
        }
        else if (sort == ProductSort.Relevance && searchOrderIndex is not null)
        {
            var supplierSet = supplierEligibleIds.Length > 0 ? supplierEligibleIds.ToHashSet() : null;
            var candidates = await products
                .Select(p => new
                {
                    p.Id,
                    p.DisplayName,
                    p.Name,
                    p.Price.Amount,
                    Free = p.Stock.Quantity - p.Stock.ReservedQuantity,
                    p.Stock.AvailabilityMode,
                    HasImage = p.Images.Any(),
                })
                .ToListAsync(ct);
            total = candidates.Count;
            var orderedIds = candidates
                .OrderBy(c => searchOrderIndex.GetValueOrDefault(c.Id, int.MaxValue))
                .ThenByDescending(c => ProductListing.IsPurchasable(c.Free, c.Amount, c.AvailabilityMode, supplierSet?.Contains(c.Id) == true))
                .ThenByDescending(c => c.HasImage)
                .ThenBy(c => UkrainianSort.EffectiveTitle(c.DisplayName, c.Name), UkrainianSort.NaturalIgnoreCase)
                .ThenBy(c => c.Id)
                .Skip(page.Skip)
                .Take(page.PageSize)
                .Select(c => c.Id)
                .ToList();
            rows = await LoadOrderedRowsAsync(products, orderedIds, ct);
        }
        else
        {
            var effectiveSort = sort == ProductSort.Relevance ? setting!.Mode : sort;
            var filteredCards = products;
            var ordered = effectiveSort switch
            {
                ProductSort.Seasonal or ProductSort.StockCover =>
                    await merchandising.SortAsync(products, categories, trimmedQ, db, today, ct, effectiveSort,
                        acrossCategories: !hasCategoryScope,
                        pinned: trimmedQ is null && !hasCategoryScope ? setting?.PinnedProductIds : null,
                        relevance: relevance, about: about, supplierEligibleIds: supplierEligibleIds),
                ProductSort.PriceAsc => products.OrderByDescending(p => p.Price.Amount > 0m).ThenBy(p => p.Price.Amount).ThenBy(p => p.Id),
                ProductSort.PriceDesc => products.OrderByDescending(p => p.Price.Amount > 0m).ThenByDescending(p => p.Price.Amount).ThenBy(p => p.Id),
                _ => products.OrderBy(p => p.DisplayName ?? p.Name).ThenBy(p => p.Id),
            };

            var paged = await ProductListing.ListItems(ordered.Skip(page.Skip).Take(page.PageSize))
                .Select(item => new { Item = item, Total = filteredCards.Count() })
                .ToListAsync(ct);
            total = paged.Count > 0 ? paged[0].Total : 0;
            if (paged.Count == 0 && page.Skip > 0)
            {
                total = await filteredCards.CountAsync(ct);
            }

            rows = paged.Select(r => r.Item).ToList();
        }

        var items = await ProductListing.ToListItemsAsync(db, visibleProducts, rows, time, ct, supplierSettings, supplierSummaries);
        var totalPages = total == 0 ? 0 : (int)Math.Ceiling(total / (double)page.PageSize);
        return TypedResults.Ok(new ProductSearchResponse(
            items,
            page.Page,
            page.PageSize,
            total,
            totalPages,
            facets,
            approximate && total > 0,
            matchedCategories,
            matchedBrands,
            total > 0 ? correctedQuery : null));
    }

    private static async Task<HashSet<string>> ParseBrandsAsync(PoliValkoDbContext db, string[]? rawValues, CancellationToken ct)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (rawValues is null || rawValues.Length == 0)
        {
            return result;
        }

        HashSet<string>? knownBrands = null;
        foreach (var raw in rawValues)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var trimmed = raw.Trim();
            if (!trimmed.Contains(','))
            {
                result.Add(Brand.Normalize(trimmed));
                continue;
            }

            // Support brand names that legitimately contain a comma if passed as a single repeated param,
            // while still splitting comma-joined lists like "?brand=Hunter,Cellfast".
            knownBrands ??= (await db.Set<Brand>().AsNoTracking().Select(b => b.NormalizedName).ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);
            var wholeNorm = Brand.Normalize(trimmed);
            if (knownBrands.Contains(wholeNorm))
            {
                result.Add(wholeNorm);
                continue;
            }

            foreach (var part in trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Length > 0)
                {
                    result.Add(Brand.Normalize(part));
                }
            }
        }

        return result;
    }

    private static async Task<List<ProductListing.ListItemRow>> LoadOrderedRowsAsync(
        IQueryable<Product> products,
        List<Guid> orderedIds,
        CancellationToken ct)
    {
        if (orderedIds.Count == 0)
        {
            return [];
        }

        var fetched = await ProductListing.ListItems(products.Where(p => orderedIds.Contains(p.Id))).ToListAsync(ct);
        var byId = fetched.ToDictionary(r => r.Id);
        return orderedIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
    }
}
