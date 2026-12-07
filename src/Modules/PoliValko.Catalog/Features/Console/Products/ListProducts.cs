using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class ListProducts
{
    public static async Task<Results<Ok<PagedResponse<ConsoleProductListItemDto>>, ValidationProblem>> HandleAsync(
        [AsParameters] ConsoleProductQuery query,
        PoliValkoDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var errors = new Dictionary<string, string[]>();
        var products = db.Set<Product>().AsNoTracking().Where(p => p.IsArchived == (query.Archived == true));
        switch (query.Stock?.Trim().ToLowerInvariant())
        {
            case null or "":
                break;
            // What can still be sold: stock on hand minus reservations, as the storefront and the reports count it.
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
                products = products.Where(p => p.Price.OldAmount != null && p.Price.OldAmount > p.Price.Amount);
                break;
            case "below_cost":
            {
                var belowCostIds = await db.Database.SqlQuery<Guid>($"""
                    SELECT pp.product_id AS "Value"
                    FROM catalog.product_prices pp
                    JOIN accounting.product_last_costs lc ON lc.product_id = pp.product_id
                    WHERE pp.amount > 0 AND pp.amount < lc.price
                    """).ToListAsync(ct);
                products = belowCostIds.Count == 0
                    ? products.Where(_ => false)
                    : products.Where(p => belowCostIds.Contains(p.Id));
                break;
            }
            default:
                errors["price"] = ["Допустимі значення: zero, sale, below_cost."];
                break;
        }

        if (products.WithFill(query.Fill) is { } filled)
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

        List<Guid>? rankedIds = null;
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            rankedIds = await ConsoleProductSearch.FindRankedIdsAsync(db, query.Q, query.Archived == true, limit: null, ct);
            if (rankedIds.Count == 0)
            {
                var emptyPage = PageRequest.From(query.Page, query.PageSize);
                return TypedResults.Ok(PagedResponse<ConsoleProductListItemDto>.Create([], emptyPage, 0));
            }

            products = products.Where(p => rankedIds.Contains(p.Id));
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

        var page = PageRequest.From(query.Page, query.PageSize);
        if (rankedIds is not null)
        {
            var allowed = (await products.Select(p => p.Id).ToListAsync(ct)).ToHashSet();
            var ordered = rankedIds.Where(allowed.Contains).ToList();
            var pageIds = ordered.Skip(page.Skip).Take(page.PageSize).ToList();
            if (pageIds.Count == 0)
            {
                return TypedResults.Ok(PagedResponse<ConsoleProductListItemDto>.Create([], page, ordered.Count));
            }

            var projected = await ConsoleProductQueries.ProjectListItemsAsync(
                db,
                db.Set<Product>().AsNoTracking().Where(p => pageIds.Contains(p.Id)),
                now,
                ct);
            var byId = projected.ToDictionary(item => item.Id);
            var rankedItems = pageIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            return TypedResults.Ok(PagedResponse<ConsoleProductListItemDto>.Create(rankedItems, page, ordered.Count));
        }

        var total = await products.CountAsync(ct);
        var items = await ConsoleProductQueries.ProjectListItemsAsync(db, products.OrderBy(p => p.DisplayName ?? p.Name).ThenBy(p => p.Id).Skip(page.Skip).Take(page.PageSize), now, ct);
        return TypedResults.Ok(PagedResponse<ConsoleProductListItemDto>.Create(items, page, total));
    }
}
