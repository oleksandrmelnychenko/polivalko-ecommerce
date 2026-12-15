using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Reporting;

internal sealed class CatalogBenchmarkProducts(PoliValkoDbContext db, CatalogSearchIndex searchIndex) : ICatalogBenchmarkProducts
{
    private static readonly string[] BarcodeAttributeNames = SearchBarcodeParser.BarcodeAttributeNames;

    public async Task<IReadOnlyList<CatalogBenchmarkProductRow>> QueryProductsAsync(
        CatalogBenchmarkFilter filter,
        CancellationToken ct = default)
    {
        var categories = await LoadCategoriesAsync(ct);
        var brands = await LoadBrandsAsync(ct);

        Guid[]? allowedCategoryIds = null;
        if (filter.CategoryId is { } rootCategoryId && rootCategoryId != Guid.Empty)
        {
            allowedCategoryIds = ResolveCategoryIds(rootCategoryId, filter.IncludeSubcategories, categories);
        }

        string[]? allowedBrandNormalizedNames = null;
        if (filter.BrandIds is { Count: > 0 })
        {
            var requestedBrandIds = filter.BrandIds.Where(id => id != Guid.Empty).ToHashSet();
            if (requestedBrandIds.Count > 0)
            {
                allowedBrandNormalizedNames = brands.Values
                    .Where(b => requestedBrandIds.Contains(b.Id))
                    .Select(b => b.NormalizedName)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
            }
        }

        var includedIds = filter.IncludedProductIds?
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray() ?? [];

        var excludedIds = filter.ExcludedProductIds?
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray() ?? [];

        var query = db.Set<Product>().AsNoTracking().Where(p => !p.IsArchived);

        if (excludedIds.Length > 0)
        {
            query = query.Where(p => !excludedIds.Contains(p.Id));
        }

        var hasCategoryFilter = allowedCategoryIds is not null;
        var hasBrandFilter = allowedBrandNormalizedNames is not null;

        if (includedIds.Length == 0)
        {
            if (hasCategoryFilter)
            {
                query = query.Where(p => allowedCategoryIds!.Contains(p.CategoryId));
            }

            if (hasBrandFilter)
            {
                query = query.Where(p => p.Brand != null && allowedBrandNormalizedNames!.Contains(p.Brand.Trim().ToUpper()));
            }

            if (filter.OnlyInStock)
            {
                query = query.Where(p => p.Stock.Quantity - p.Stock.ReservedQuantity > 0);
            }

            if (filter.OnlyVisible)
            {
                query = query.Where(p => p.IsVisible);
            }
        }
        else if (!hasCategoryFilter && !hasBrandFilter)
        {
            query = query.Where(p => includedIds.Contains(p.Id));
            if (filter.OnlyInStock)
            {
                query = query.Where(p => p.Stock.Quantity - p.Stock.ReservedQuantity > 0);
            }

            if (filter.OnlyVisible)
            {
                query = query.Where(p => p.IsVisible);
            }
        }
        else
        {
            var onlyInStock = filter.OnlyInStock;
            var onlyVisible = filter.OnlyVisible;
            var catIds = allowedCategoryIds;
            var brandNames = allowedBrandNormalizedNames;

            query = query.Where(p =>
                includedIds.Contains(p.Id)
                || ((catIds == null || catIds.Contains(p.CategoryId))
                    && (brandNames == null || (p.Brand != null && brandNames.Contains(p.Brand.Trim().ToUpper())))
                    && (!onlyInStock || p.Stock.Quantity - p.Stock.ReservedQuantity > 0)
                    && (!onlyVisible || p.IsVisible)));
        }

        Dictionary<Guid, int>? searchOrder = null;
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var allowedIds = (await query.Select(p => p.Id).ToListAsync(ct)).ToHashSet();
            if (allowedIds.Count == 0)
            {
                return [];
            }

            var searchResult = await searchIndex.SearchConsoleProductsAsync(db, filter.Search, archived: false, allowedIds, limit: null, ct);
            if (searchResult.Hits.Count == 0)
            {
                return [];
            }

            var rankedIds = searchResult.Hits.Select(static h => h.Key).ToArray();
            searchOrder = rankedIds.Select((id, idx) => (id, idx)).ToDictionary(x => x.id, x => x.idx);
            query = query.Where(p => rankedIds.Contains(p.Id));
        }

        var rows = await MaterializeRowsAsync(query, categories, brands, ct);
        if (searchOrder is not null)
        {
            return rows
                .OrderBy(r => searchOrder.GetValueOrDefault(r.ProductId, int.MaxValue))
                .ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase)
                .ThenBy(r => r.ProductId)
                .ToList();
        }

        return rows;
    }

    public async Task<IReadOnlyList<CatalogBenchmarkProductRow>> GetProductsByIdsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct = default)
    {
        var ids = productIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var categories = await LoadCategoriesAsync(ct);
        var brands = await LoadBrandsAsync(ct);
        var query = db.Set<Product>().AsNoTracking()
            .Where(p => !p.IsArchived && ids.Contains(p.Id));

        return await MaterializeRowsAsync(query, categories, brands, ct);
    }

    private async Task<IReadOnlyList<CatalogBenchmarkProductRow>> MaterializeRowsAsync(
        IQueryable<Product> query,
        IReadOnlyDictionary<Guid, CategoryNode> categories,
        IReadOnlyDictionary<string, BrandNode> brandsByNormalizedName,
        CancellationToken ct)
    {
        var projected = await query
            .OrderBy(p => p.DisplayName ?? p.Name)
            .ThenBy(p => p.Id)
            .Select(p => new ProductProjection(
                p.Id,
                p.Sku,
                p.NavkoloId,
                p.SourceCode,
                p.Name,
                p.DisplayName,
                p.Slug,
                p.Images.OrderBy(i => i.SortOrder).Select(i => i.Url).FirstOrDefault(),
                p.CategoryId,
                p.Brand,
                p.Stock.Quantity,
                p.Stock.ReservedQuantity,
                p.IsVisible,
                p.Price.Amount,
                p.Price.OldAmount,
                p.Price.UpdatedAt))
            .ToListAsync(ct);

        if (projected.Count == 0)
        {
            return [];
        }

        var productIds = projected.Select(p => p.Id).ToArray();
        var rawBarcodeAttributes = await db.Set<ProductAttribute>().AsNoTracking()
            .Where(a => productIds.Contains(a.ProductId) && BarcodeAttributeNames.Contains(a.Name.Trim().ToLower()))
            .OrderBy(a => a.SortOrder)
            .ThenBy(a => a.Id)
            .Select(a => new { a.ProductId, a.Value })
            .ToListAsync(ct);

        var barcodesByProduct = rawBarcodeAttributes
            .GroupBy(a => a.ProductId)
            .ToDictionary(
                g => g.Key,
                g => g.SelectMany(x => SplitBarcodes(x.Value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList());

        var rows = new List<CatalogBenchmarkProductRow>(projected.Count);
        foreach (var item in projected)
        {
            categories.TryGetValue(item.CategoryId, out var category);
            CategoryNode? parentCategory = null;
            if (category?.ParentId is { } parentId)
            {
                categories.TryGetValue(parentId, out parentCategory);
            }

            BrandNode? brandNode = null;
            string? brandName = string.IsNullOrWhiteSpace(item.Brand) ? null : item.Brand.Trim();
            if (brandName is not null && brandsByNormalizedName.TryGetValue(Brand.Normalize(brandName), out var matchedBrand))
            {
                brandNode = matchedBrand;
                brandName = matchedBrand.Name;
            }

            var barcodes = barcodesByProduct.TryGetValue(item.Id, out var attrBarcodes)
                ? new List<string>(attrBarcodes)
                : [];
            if (LooksLikeBarcode(item.NavkoloId) && !barcodes.Contains(item.NavkoloId.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                barcodes.Add(item.NavkoloId.Trim());
            }

            var displayTitle = !string.IsNullOrWhiteSpace(item.DisplayName) ? item.DisplayName.Trim() : item.Name;
            var availableStock = Math.Max(0m, item.Quantity - item.ReservedQuantity);

            rows.Add(new CatalogBenchmarkProductRow(
                item.Id,
                item.Sku,
                item.NavkoloId,
                displayTitle,
                item.Slug,
                item.ImageUrl,
                item.CategoryId,
                category?.Name ?? string.Empty,
                category?.ParentId,
                parentCategory?.Name,
                brandNode?.Id,
                brandName,
                availableStock,
                item.IsVisible,
                item.Price,
                item.OldPrice,
                item.PriceUpdatedAt,
                barcodes,
                ProductIdentifiers.Resolve(item.Id, item.NavkoloId, item.SourceCode, item.Sku, null).Code));
        }

        return rows
            .OrderBy(r => r.Name, UkrainianSort.NaturalIgnoreCase)
            .ThenBy(r => r.ProductId)
            .ToList();
    }

    private async Task<Dictionary<Guid, CategoryNode>> LoadCategoriesAsync(CancellationToken ct)
    {
        var list = await db.Set<Category>().AsNoTracking()
            .Select(c => new CategoryNode(c.Id, c.Name, c.ParentId))
            .ToListAsync(ct);
        return list.ToDictionary(c => c.Id);
    }

    private async Task<Dictionary<string, BrandNode>> LoadBrandsAsync(CancellationToken ct)
    {
        var list = await db.Set<Brand>().AsNoTracking()
            .Select(b => new BrandNode(b.Id, b.Name, b.NormalizedName))
            .ToListAsync(ct);
        var map = new Dictionary<string, BrandNode>(list.Count, StringComparer.Ordinal);
        foreach (var brand in list)
        {
            map.TryAdd(brand.NormalizedName, brand);
        }

        return map;
    }

    private static Guid[] ResolveCategoryIds(
        Guid rootCategoryId,
        bool includeSubcategories,
        IReadOnlyDictionary<Guid, CategoryNode> categories)
    {
        if (!includeSubcategories || !categories.ContainsKey(rootCategoryId))
        {
            return [rootCategoryId];
        }

        var childrenByParent = categories.Values
            .Where(c => c.ParentId.HasValue)
            .GroupBy(c => c.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Id).ToArray());

        var visited = new HashSet<Guid> { rootCategoryId };
        var queue = new Queue<Guid>();
        queue.Enqueue(rootCategoryId);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!childrenByParent.TryGetValue(current, out var children))
            {
                continue;
            }

            foreach (var childId in children)
            {
                if (visited.Add(childId))
                {
                    queue.Enqueue(childId);
                }
            }
        }

        return visited.ToArray();
    }

    private static IEnumerable<string> SplitBarcodes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            yield break;
        }

        foreach (var token in raw.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.Length is >= 4 and <= 64)
            {
                yield return token;
            }
        }
    }

    private static bool LooksLikeBarcode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return trimmed.Length is >= 8 and <= 14 && trimmed.All(char.IsAsciiDigit);
    }

    private sealed record CategoryNode(Guid Id, string Name, Guid? ParentId);

    private sealed record BrandNode(Guid Id, string Name, string NormalizedName);

    private sealed record ProductProjection(
        Guid Id,
        string Sku,
        string NavkoloId,
        string? SourceCode,
        string Name,
        string? DisplayName,
        string Slug,
        string? ImageUrl,
        Guid CategoryId,
        string? Brand,
        decimal Quantity,
        decimal ReservedQuantity,
        bool IsVisible,
        decimal Price,
        decimal? OldPrice,
        DateTimeOffset PriceUpdatedAt);
}
