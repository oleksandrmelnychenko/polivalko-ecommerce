using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class ListProducts
{
    public static async Task<Results<Ok<PagedResponse<ConsoleProductListItemDto>>, ValidationProblem>> HandleAsync(
        [AsParameters] ConsoleProductQuery query,
        PoliValkoDbContext db,
        HttpContext http,
        CatalogSearchIndex searchIndex,
        TimeProvider time,
        CancellationToken ct)
    {
        var showCost = await http.IsStaffAdminAsync(ct);
        var now = time.GetUtcNow();
        var archived = query.Archived == true;
        var hasQuery = !string.IsNullOrWhiteSpace(query.Q);
        var errors = new Dictionary<string, string[]>();

        if (!ConsoleProductSort.TryResolve(query.Sort, query.SortDir, hasQuery, out var sort, out var sortErrorField))
        {
            errors[sortErrorField!] = sortErrorField == "sortDir"
                ? ["Допустимі значення: asc, desc."]
                : [$"Допустимі значення: {string.Join(", ", ConsoleProductSort.All)}."];
        }

        if (query.PriceMin is < 0m)
        {
            errors["priceMin"] = ["Мінімальна ціна не може бути від'ємною."];
        }

        if (query.PriceMax is < 0m)
        {
            errors["priceMax"] = ["Максимальна ціна не може бути від'ємною."];
        }

        var catalog = db.Set<Product>().AsNoTracking().Where(p => p.IsArchived == archived);
        var products = catalog;
        switch (query.Stock?.Trim().ToLowerInvariant())
        {
            case null or "":
                break;
            case ProductStockFilters.In:
                products = products.Where(p => p.Stock.Quantity - p.Stock.ReservedQuantity > 0);
                break;
            case ProductStockFilters.Low:
                products = products.Where(p => p.Stock.Quantity - p.Stock.ReservedQuantity > 0
                    && p.Stock.Quantity - p.Stock.ReservedQuantity <= ProductStockFilters.LowStockThreshold);
                break;
            case ProductStockFilters.Out:
                products = products.Where(p => p.Stock.Quantity - p.Stock.ReservedQuantity <= 0);
                break;
            default:
                errors["stock"] = [$"Допустимі значення: {string.Join(", ", ProductStockFilters.All)}."];
                break;
        }

        switch (query.Price?.Trim().ToLowerInvariant())
        {
            case null or "":
                break;
            case "zero":
                products = products.Where(p => p.Price.Amount <= 0);
                break;
            case "sale":
                products = products.Where(p => p.Price.Amount > 0m && p.Price.OldAmount != null && p.Price.OldAmount > p.Price.Amount);
                break;
            case "below_cost" when showCost:
            {
                var belowCostIds = db.Database.SqlQuery<Guid>($"""
                    SELECT pp.product_id AS "Value"
                    FROM catalog.product_prices pp
                    JOIN accounting.product_last_costs lc ON lc.product_id = pp.product_id
                    WHERE pp.amount > 0 AND pp.amount < lc.price
                    """);
                products = products.Where(p => belowCostIds.Contains(p.Id));
                break;
            }
            default:
                errors["price"] = ["Допустимі значення: zero, sale, below_cost."];
                break;
        }

        if (products.WithFill(db, archived, query.Fill) is { } filled)
        {
            products = filled;
        }
        else
        {
            errors["fill"] = [$"Допустимі значення: {string.Join(", ", ProductFillFilters.All)}."];
        }

        if (query.NewDays is { } days)
        {
            if (days is < 1 or > 3650)
            {
                errors["newDays"] = ["Від 1 до 3650 днів."];
            }
            else
            {
                products = products.CreatedSince(now, days);
            }
        }

        if (query.LabelId is { } labelId)
        {
            var label = await db.Set<ProductLabel>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == labelId, ct);
            if (label is null)
            {
                errors["labelId"] = ["Мітку не знайдено."];
            }
            else
            {
                products = products.WithLabel(db, label, now);
            }
        }

        if (!string.IsNullOrWhiteSpace(query.AvailabilityMode))
        {
            var mode = query.AvailabilityMode.Trim().ToLowerInvariant();
            if (!ProductAvailabilityModes.IsValid(mode))
            {
                errors["availabilityMode"] = [$"Допустимі значення: {string.Join(", ", ProductAvailabilityModes.All)}."];
            }
            else
            {
                products = products.Where(p => p.Stock.AvailabilityMode == mode);
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var priceMin = query.PriceMin;
        var priceMax = query.PriceMax;
        if (priceMin is { } pMin && priceMax is { } pMax && pMin > pMax)
        {
            (priceMin, priceMax) = (pMax, pMin);
        }

        if (priceMin is { } min)
        {
            products = products.Where(p => p.Price.Amount >= min);
        }

        if (priceMax is { } max)
        {
            products = products.Where(p => p.Price.Amount <= max);
        }

        if (query.WarehouseStoreId is { } storeId)
        {
            products = products.Where(p => p.Stock.WarehouseStoreId == storeId);
        }

        if (query.CategoryId is { } categoryId)
        {
            var categoryLinks = await db.Set<Category>().AsNoTracking()
                .Select(c => new { c.Id, c.ParentId })
                .ToListAsync(ct);
            var categoryIds = ConsoleProductFilter.ExpandCategoryIds(
                categoryId,
                categoryLinks.Select(c => (c.Id, c.ParentId)));
            products = categoryIds.Count == 1
                ? products.Where(p => p.CategoryId == categoryId)
                : products.Where(p => categoryIds.Contains(p.CategoryId));
        }

        if (query.Visible is { } visible)
        {
            products = products.Where(p => p.IsVisible == visible);
        }

        if (!string.IsNullOrWhiteSpace(query.Brand))
        {
            products = products.WithBrand(query.Brand);
        }

        if (query.HiddenWithStock == true)
        {
            products = products.HiddenWithStock();
        }

        if (query.Edited is { } edited)
        {
            products = edited
                ? products.Where(p => p.EditedAt != null)
                : products.Where(p => p.EditedAt == null);
        }

        var page = PageRequest.From(query.Page, query.PageSize);
        List<Guid>? rankedIds = null;

        if (hasQuery)
        {
            // The search index already separates archived and active products. Only additional
            // filters require a database allow-list. Every Where above creates a new query.
            var allowedIds = ReferenceEquals(products, catalog)
                ? null
                : await products.Select(p => p.Id).ToHashSetAsync(ct);
            if (allowedIds is { Count: 0 })
            {
                return TypedResults.Ok(PagedResponse<ConsoleProductListItemDto>.Create([], page, 0));
            }

            rankedIds = await ConsoleProductSearch.FindRankedIdsAsync(db, searchIndex, query.Q!, archived, allowedIds, limit: null, ct);
            if (rankedIds.Count == 0)
            {
                return TypedResults.Ok(PagedResponse<ConsoleProductListItemDto>.Create([], page, 0));
            }

            products = products.Where(p => rankedIds.Contains(p.Id));
        }

        // Relevance sort when search is active
        if (sort == ConsoleProductSort.Relevance && rankedIds is not null)
        {
            var pageIds = rankedIds.Skip(page.Skip).Take(page.PageSize).ToList();
            return TypedResults.Ok(await LoadOrderedPageAsync(db, pageIds, rankedIds.Count, page, now, showCost, ct));
        }

        if (sort is ConsoleProductSort.CodeAsc or ConsoleProductSort.CodeDesc
            or ConsoleProductSort.SkuAsc or ConsoleProductSort.SkuDesc)
        {
            var identifiers = await ConsoleProductQueries.LoadIdentifiersAsync(products, ct);
            var byCode = sort is ConsoleProductSort.CodeAsc or ConsoleProductSort.CodeDesc;
            var keys = identifiers.Select(i => new { i.Id, Value = (byCode ? i.Code : i.Article) ?? "" })
                .OrderBy(k => k.Value.Length == 0);
            var ordered = sort is ConsoleProductSort.CodeDesc or ConsoleProductSort.SkuDesc
                ? keys.ThenByDescending(k => k.Value, UkrainianSort.NaturalIgnoreCase)
                : keys.ThenBy(k => k.Value, UkrainianSort.NaturalIgnoreCase);
            var pageIds = ordered.ThenBy(k => k.Id).Skip(page.Skip).Take(page.PageSize).Select(k => k.Id).ToList();
            return TypedResults.Ok(await LoadOrderedPageAsync(db, pageIds, identifiers.Count, page, now, showCost, ct));
        }

        // Ukrainian natural collation sorts (Name, Category, Visible)
        if (sort is ConsoleProductSort.NameAsc or ConsoleProductSort.NameDesc
            or ConsoleProductSort.CategoryAsc or ConsoleProductSort.CategoryDesc
            or ConsoleProductSort.VisibleAsc or ConsoleProductSort.VisibleDesc
            or ConsoleProductSort.Relevance)
        {
            var keys = await products
                .Join(db.Set<Category>(), p => p.CategoryId, c => c.Id, (p, c) => new
                {
                    p.Id,
                    p.DisplayName,
                    p.Name,
                    p.IsVisible,
                    CategoryName = c.Name,
                })
                .ToListAsync(ct);

            IEnumerable<Guid> orderedIds = sort switch
            {
                ConsoleProductSort.NameDesc => keys
                    .OrderByDescending(k => UkrainianSort.EffectiveTitle(k.DisplayName, k.Name), UkrainianSort.NaturalIgnoreCase)
                    .ThenBy(k => k.Id)
                    .Select(k => k.Id),
                ConsoleProductSort.CategoryAsc => keys
                    .OrderBy(k => k.CategoryName, UkrainianSort.NaturalIgnoreCase)
                    .ThenBy(k => UkrainianSort.EffectiveTitle(k.DisplayName, k.Name), UkrainianSort.NaturalIgnoreCase)
                    .ThenBy(k => k.Id)
                    .Select(k => k.Id),
                ConsoleProductSort.CategoryDesc => keys
                    .OrderByDescending(k => k.CategoryName, UkrainianSort.NaturalIgnoreCase)
                    .ThenBy(k => UkrainianSort.EffectiveTitle(k.DisplayName, k.Name), UkrainianSort.NaturalIgnoreCase)
                    .ThenBy(k => k.Id)
                    .Select(k => k.Id),
                ConsoleProductSort.VisibleAsc => keys
                    .OrderBy(k => k.IsVisible)
                    .ThenBy(k => UkrainianSort.EffectiveTitle(k.DisplayName, k.Name), UkrainianSort.NaturalIgnoreCase)
                    .ThenBy(k => k.Id)
                    .Select(k => k.Id),
                ConsoleProductSort.VisibleDesc => keys
                    .OrderByDescending(k => k.IsVisible)
                    .ThenBy(k => UkrainianSort.EffectiveTitle(k.DisplayName, k.Name), UkrainianSort.NaturalIgnoreCase)
                    .ThenBy(k => k.Id)
                    .Select(k => k.Id),
                _ => keys
                    .OrderBy(k => UkrainianSort.EffectiveTitle(k.DisplayName, k.Name), UkrainianSort.NaturalIgnoreCase)
                    .ThenBy(k => k.Id)
                    .Select(k => k.Id),
            };

            var pageIds = orderedIds.Skip(page.Skip).Take(page.PageSize).ToList();
            return TypedResults.Ok(await LoadOrderedPageAsync(db, pageIds, keys.Count, page, now, showCost, ct));
        }

        // Database numeric / timestamp sorts — all with deterministic Id tie-breaker
        var total = await products.CountAsync(ct);
        if (total == 0)
        {
            return TypedResults.Ok(PagedResponse<ConsoleProductListItemDto>.Create([], page, 0));
        }

        IOrderedQueryable<Product> orderedQuery = sort switch
        {
            ConsoleProductSort.PriceAsc => products.OrderBy(p => p.Price.Amount).ThenBy(p => p.Id),
            ConsoleProductSort.PriceDesc => products.OrderByDescending(p => p.Price.Amount).ThenBy(p => p.Id),
            ConsoleProductSort.StockAsc => products.OrderBy(p => p.Stock.Quantity - p.Stock.ReservedQuantity).ThenBy(p => p.Id),
            ConsoleProductSort.StockDesc => products.OrderByDescending(p => p.Stock.Quantity - p.Stock.ReservedQuantity).ThenBy(p => p.Id),
            ConsoleProductSort.TotalStockAsc => products.OrderBy(p => p.Stock.Quantity).ThenBy(p => p.Id),
            ConsoleProductSort.TotalStockDesc => products.OrderByDescending(p => p.Stock.Quantity).ThenBy(p => p.Id),
            ConsoleProductSort.UpdatedAsc => products.OrderBy(p => p.UpdatedAt).ThenBy(p => p.Id),
            ConsoleProductSort.UpdatedDesc => products.OrderByDescending(p => p.UpdatedAt).ThenBy(p => p.Id),
            ConsoleProductSort.EditedAsc => products.OrderBy(p => p.EditedAt != null).ThenBy(p => p.EditedAt).ThenBy(p => p.Id),
            ConsoleProductSort.EditedDesc => products.OrderByDescending(p => p.EditedAt != null).ThenByDescending(p => p.EditedAt).ThenBy(p => p.Id),
            ConsoleProductSort.CreatedAsc => products.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id),
            ConsoleProductSort.CreatedDesc => products.OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id),
            _ => products.OrderBy(p => p.DisplayName ?? p.Name).ThenBy(p => p.Id),
        };

        var sqlPageIds = await orderedQuery.Skip(page.Skip).Take(page.PageSize).Select(p => p.Id).ToListAsync(ct);
        return TypedResults.Ok(await LoadOrderedPageAsync(db, sqlPageIds, total, page, now, showCost, ct));
    }

    private static async Task<PagedResponse<ConsoleProductListItemDto>> LoadOrderedPageAsync(
        PoliValkoDbContext db,
        List<Guid> pageIds,
        int total,
        PageRequest page,
        DateTimeOffset now,
        bool showCost,
        CancellationToken ct)
    {
        if (pageIds.Count == 0)
        {
            return PagedResponse<ConsoleProductListItemDto>.Create([], page, total);
        }

        var projected = await ConsoleProductQueries.ProjectListItemsAsync(
            db,
            db.Set<Product>().AsNoTracking().Where(p => pageIds.Contains(p.Id)),
            now,
            ct, showCost);
        var byId = projected.ToDictionary(item => item.Id);
        var orderedItems = pageIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
        return PagedResponse<ConsoleProductListItemDto>.Create(orderedItems, page, total);
    }
}
