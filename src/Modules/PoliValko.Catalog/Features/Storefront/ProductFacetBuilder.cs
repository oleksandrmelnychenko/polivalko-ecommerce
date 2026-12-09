using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Storefront;

/// <summary>Active sidebar filter criteria used to compute disjunctive (cross-filtered) facets.</summary>
internal sealed record ActiveFacetFilters(
    IReadOnlySet<string> NormalizedBrands,
    bool InStockOnly,
    bool OnSaleOnly,
    decimal? PriceMin,
    decimal? PriceMax,
    IReadOnlyDictionary<string, HashSet<string>> NormalizedAttributes,
    bool IncludeCategoryFacet,
    IReadOnlySet<Guid>? CategoryIds = null);

internal static class ProductFacetBuilder
{
    public static async Task<(ProductFacets Facets, Guid[] HiddenPackVariantIds)> BuildFacetsAsync(
        PoliValkoDbContext db,
        IQueryable<Product> baseScope,
        IReadOnlyList<string> filterNames,
        IReadOnlyList<Category> visibleCategories,
        ActiveFacetFilters active,
        Guid[] supplierEligibleIds,
        IReadOnlyDictionary<Guid, double>? searchScores,
        CancellationToken ct)
    {
        var supplierSet = supplierEligibleIds.Length > 0 ? supplierEligibleIds.ToHashSet() : null;
        var brandList = await db.Set<Brand>().AsNoTracking()
            .OrderBy(b => b.Id)
            .Select(b => new { b.NormalizedName, b.Name })
            .ToListAsync(ct);
        var brandByNormalized = new Dictionary<string, string>(brandList.Count, StringComparer.Ordinal);
        foreach (var b in brandList)
        {
            brandByNormalized.TryAdd(b.NormalizedName, b.Name);
        }

        var rawRows = await baseScope
            .Select(p => new
            {
                p.Id,
                p.CategoryId,
                p.Brand,
                p.Price.Amount,
                p.Price.OldAmount,
                FreeStock = p.Stock.Quantity - p.Stock.ReservedQuantity,
                p.Stock.AvailabilityMode,
                p.VariantGroup,
                p.VariantLabel,
            })
            .ToListAsync(ct);

        var rows = new List<FacetProductRow>(rawRows.Count);
        foreach (var p in rawRows)
        {
            string? canonicalBrand = null;
            if (!string.IsNullOrWhiteSpace(p.Brand))
            {
                brandByNormalized.TryGetValue(Brand.Normalize(p.Brand), out canonicalBrand);
            }

            rows.Add(new FacetProductRow(
                p.Id,
                p.CategoryId,
                p.Brand,
                canonicalBrand,
                p.Amount,
                p.OldAmount,
                p.FreeStock,
                p.AvailabilityMode,
                p.VariantGroup,
                p.VariantLabel));
        }

        if (rows.Count == 0)
        {
            return (new ProductFacets([], null, null, 0, [], 0, active.IncludeCategoryFacet ? [] : null), []);
        }

        // Load attributes only when category defines filter attributes OR user actively filtered by attributes.
        var neededAttrNames = filterNames
            .Select(AttributeDefinition.Normalize)
            .Concat(active.NormalizedAttributes.Keys)
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);

        var attrsByProduct = new Dictionary<Guid, List<(string NormName, string Value)>>();
        if (neededAttrNames.Count > 0)
        {
            var productIds = rows.Select(r => r.Id).ToArray();
            var neededLowerNames = neededAttrNames.Select(n => n.ToLowerInvariant()).ToArray();
            var rawAttrs = await db.Database.SqlQuery<FacetAttrRow>($"""
                SELECT a.product_id, a.name, a.value
                FROM catalog.product_attributes a
                WHERE a.product_id = ANY({productIds})
                  AND lower(btrim(a.name)) = ANY({neededLowerNames})
                """).ToListAsync(ct);

            foreach (var attr in rawAttrs)
            {
                var norm = AttributeDefinition.Normalize(attr.Name);
                if (!neededAttrNames.Contains(norm))
                {
                    continue;
                }

                var trimmedVal = attr.Value.Trim();
                if (trimmedVal.Length == 0)
                {
                    continue;
                }

                if (!attrsByProduct.TryGetValue(attr.ProductId, out var list))
                {
                    list = [];
                    attrsByProduct[attr.ProductId] = list;
                }

                list.Add((norm, trimmedVal));
            }
        }

        // Precompute per-row derived flags once.
        var items = new EvaluatedRow[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var cardKey = r.VariantGroup is not null && r.VariantLabel is not null
                ? "g:" + r.VariantGroup
                : "p:" + r.Id.ToString("N");
            var normBrand = string.IsNullOrWhiteSpace(r.Brand) ? null : Brand.Normalize(r.Brand);
            var purchasable = ProductListing.IsPurchasable(r.FreeStock, r.Amount, r.AvailabilityMode, supplierSet?.Contains(r.Id) == true);
            var onSale = r.Amount > 0m && r.OldAmount is { } old && old > r.Amount;
            attrsByProduct.TryGetValue(r.Id, out var prodAttrs);
            items[i] = new EvaluatedRow(r, cardKey, normBrand, purchasable, onSale, prodAttrs);
        }

        bool MatchesCategory(EvaluatedRow e) =>
            active.CategoryIds is null || active.CategoryIds.Contains(e.Row.CategoryId);

        bool MatchesBrands(EvaluatedRow e) =>
            active.NormalizedBrands.Count == 0 || (e.NormBrand is not null && active.NormalizedBrands.Contains(e.NormBrand));

        bool MatchesInStock(EvaluatedRow e) => !active.InStockOnly || e.Purchasable;

        bool MatchesOnSale(EvaluatedRow e) => !active.OnSaleOnly || e.OnSale;

        bool MatchesPrice(EvaluatedRow e)
        {
            if (active.PriceMin is null && active.PriceMax is null)
            {
                return true;
            }

            if (e.Row.Amount <= 0m)
            {
                return false;
            }

            if (active.PriceMin is { } min && e.Row.Amount < min)
            {
                return false;
            }

            if (active.PriceMax is { } max && e.Row.Amount > max)
            {
                return false;
            }

            return true;
        }

        bool MatchesAttributes(EvaluatedRow e, string? excludeNormAttr)
        {
            if (active.NormalizedAttributes.Count == 0)
            {
                return true;
            }

            foreach (var (normAttr, allowedValues) in active.NormalizedAttributes)
            {
                if (excludeNormAttr is not null && string.Equals(normAttr, excludeNormAttr, StringComparison.Ordinal))
                {
                    continue;
                }

                if (e.Attributes is null)
                {
                    return false;
                }

                var matched = false;
                foreach (var (aName, aVal) in e.Attributes)
                {
                    if (string.Equals(aName, normAttr, StringComparison.Ordinal) && allowedValues.Contains(aVal))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                {
                    return false;
                }
            }

            return true;
        }

        // 1. Disjunctive Brand facet (apply all filters EXCEPT brand; count distinct pack-group cards)
        var brandCards = new Dictionary<string, (string DisplayName, HashSet<string> Cards)>(StringComparer.Ordinal);
        foreach (var e in items)
        {
            if (e.NormBrand is null || !MatchesCategory(e) || !MatchesInStock(e) || !MatchesOnSale(e) || !MatchesPrice(e) || !MatchesAttributes(e, null))
            {
                continue;
            }

            if (!brandCards.TryGetValue(e.NormBrand, out var entry))
            {
                var display = e.Row.CanonicalBrand ?? e.Row.Brand!.Trim();
                entry = (display, new HashSet<string>(StringComparer.Ordinal));
                brandCards[e.NormBrand] = entry;
            }

            entry.Cards.Add(e.CardKey);
        }

        var brands = brandCards.Values
            .Select(v => new BrandFacet(v.DisplayName, v.Cards.Count))
            .OrderByDescending(b => b.Count)
            .ThenBy(b => b.Name, UkrainianSort.NaturalIgnoreCase)
            .ToList();

        // 2. Disjunctive Price range (apply all filters EXCEPT price; ignore "price on request" Amount <= 0)
        decimal? priceMin = null;
        decimal? priceMax = null;
        foreach (var e in items)
        {
            if (e.Row.Amount <= 0m || !MatchesCategory(e) || !MatchesBrands(e) || !MatchesInStock(e) || !MatchesOnSale(e) || !MatchesAttributes(e, null))
            {
                continue;
            }

            if (priceMin is null || e.Row.Amount < priceMin.Value) priceMin = e.Row.Amount;
            if (priceMax is null || e.Row.Amount > priceMax.Value) priceMax = e.Row.Amount;
        }

        // 3. Disjunctive InStockCount (apply all filters EXCEPT inStock; count distinct pack-group cards)
        var inStockCards = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in items)
        {
            if (!e.Purchasable || !MatchesCategory(e) || !MatchesBrands(e) || !MatchesOnSale(e) || !MatchesPrice(e) || !MatchesAttributes(e, null))
            {
                continue;
            }

            inStockCards.Add(e.CardKey);
        }

        // 4. Disjunctive OnSaleCount (apply all filters EXCEPT onSale; count distinct pack-group cards)
        var onSaleCards = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in items)
        {
            if (!e.OnSale || !MatchesCategory(e) || !MatchesBrands(e) || !MatchesInStock(e) || !MatchesPrice(e) || !MatchesAttributes(e, null))
            {
                continue;
            }

            onSaleCards.Add(e.CardKey);
        }

        // 5. Disjunctive Attribute facets (for each attribute group, apply all filters EXCEPT that attribute group)
        var attributes = new List<AttributeFacet>(filterNames.Count);
        foreach (var displayName in filterNames)
        {
            var normName = AttributeDefinition.Normalize(displayName);
            var valueCards = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var e in items)
            {
                if (e.Attributes is null || !MatchesCategory(e) || !MatchesBrands(e) || !MatchesInStock(e) || !MatchesOnSale(e) || !MatchesPrice(e) || !MatchesAttributes(e, normName))
                {
                    continue;
                }

                foreach (var (aName, aVal) in e.Attributes)
                {
                    if (!string.Equals(aName, normName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!valueCards.TryGetValue(aVal, out var cards))
                    {
                        cards = new HashSet<string>(StringComparer.Ordinal);
                        valueCards[aVal] = cards;
                    }

                    cards.Add(e.CardKey);
                }
            }

            if (valueCards.Count > 0)
            {
                var values = valueCards
                    .OrderBy(kv => kv.Key, CategoryQueries.NaturalOrder)
                    .Select(kv => new AttributeValueFacet(kv.Key, kv.Value.Count))
                    .ToList();
                attributes.Add(new AttributeFacet(displayName, values));
            }
        }

        // 6. Category facets (for /search, /catalog, /brands, /sale when no single category is locked)
        IReadOnlyList<CategoryFacet>? categoryFacets = null;
        if (active.IncludeCategoryFacet)
        {
            var catById = visibleCategories.ToDictionary(c => c.Id);
            var catCards = new Dictionary<Guid, HashSet<string>>();
            foreach (var e in items)
            {
                if (!MatchesBrands(e) || !MatchesInStock(e) || !MatchesOnSale(e) || !MatchesPrice(e) || !MatchesAttributes(e, null))
                {
                    continue;
                }

                if (!catById.ContainsKey(e.Row.CategoryId))
                {
                    continue;
                }

                if (!catCards.TryGetValue(e.Row.CategoryId, out var cards))
                {
                    cards = new HashSet<string>(StringComparer.Ordinal);
                    catCards[e.Row.CategoryId] = cards;
                }

                cards.Add(e.CardKey);
            }

            categoryFacets = catCards
                .Select(kv => new CategoryFacet(catById[kv.Key].Slug, catById[kv.Key].Name, kv.Value.Count))
                .OrderByDescending(c => c.Count)
                .ThenBy(c => c.Name, UkrainianSort.NaturalIgnoreCase)
                .ThenBy(c => c.Slug, StringComparer.Ordinal)
                .ToList();
        }

        // 7. Compute hidden non-winning pack-group variant IDs from the already-loaded rows (avoids a duplicate SQL round-trip).
        var matchingPackMembers = new List<PackGroups.PackMember>();
        foreach (var e in items)
        {
            if (e.Row.VariantGroup is not null
                && e.Row.VariantLabel is not null
                && MatchesCategory(e)
                && MatchesBrands(e)
                && MatchesInStock(e)
                && MatchesOnSale(e)
                && MatchesPrice(e)
                && MatchesAttributes(e, null))
            {
                matchingPackMembers.Add(new PackGroups.PackMember(
                    e.Row.Id,
                    e.Row.VariantGroup,
                    e.Row.FreeStock,
                    e.Row.AvailabilityMode,
                    e.Row.Amount));
            }
        }

        Guid[] hiddenPackIds = matchingPackMembers.Count > 1
            ? PackGroups.SelectHiddenVariantIds(matchingPackMembers, supplierEligibleIds, searchScores)
            : [];

        var facets = new ProductFacets(
            brands,
            priceMin is { } minPrice ? MoneyDto.Hryvnia(minPrice) : null,
            priceMax is { } maxPrice ? MoneyDto.Hryvnia(maxPrice) : null,
            inStockCards.Count,
            attributes,
            onSaleCards.Count,
            categoryFacets);

        return (facets, hiddenPackIds);
    }

    public static Dictionary<string, List<string>>? ParseAttributeFilters(string[]? filters)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var filter in filters ?? [])
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                return null;
            }

            var separator = filter.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0 || separator == filter.Length - 1)
            {
                return null;
            }

            var name = filter[..separator].Trim();
            var value = filter[(separator + 1)..].Trim();
            if (name.Length == 0 || value.Length == 0)
            {
                return null;
            }

            var normalizedKey = AttributeDefinition.Normalize(name);
            if (!result.TryGetValue(normalizedKey, out var values))
            {
                result[normalizedKey] = values = [];
            }

            if (!values.Contains(value, StringComparer.Ordinal))
            {
                values.Add(value);
            }
        }

        return result;
    }

    public static IReadOnlyList<string> FilterAttributesOf(Category category, IReadOnlyDictionary<Guid, Category> byId)
    {
        var visited = new HashSet<Guid>();
        for (var current = category; current is not null && visited.Add(current.Id); current = current.ParentId is { } parent ? byId.GetValueOrDefault(parent) : null)
        {
            if (current.FilterAttributes is { Count: > 0 })
            {
                return current.FilterAttributes;
            }
        }

        return [];
    }

    private sealed record FacetProductRow(
        Guid Id,
        Guid CategoryId,
        string? Brand,
        string? CanonicalBrand,
        decimal Amount,
        decimal? OldAmount,
        decimal FreeStock,
        string AvailabilityMode,
        string? VariantGroup,
        string? VariantLabel);

    private sealed record FacetAttrRow(
        Guid ProductId,
        string Name,
        string Value);

    private sealed record EvaluatedRow(
        FacetProductRow Row,
        string CardKey,
        string? NormBrand,
        bool Purchasable,
        bool OnSale,
        List<(string NormName, string Value)>? Attributes);
}
