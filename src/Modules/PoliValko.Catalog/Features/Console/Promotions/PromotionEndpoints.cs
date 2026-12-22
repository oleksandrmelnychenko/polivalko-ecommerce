using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Storefront;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Console.Promotions;

public sealed record PromotionProductSummaryDto(
    Guid Id,
    string Sku,
    string Name,
    Guid? CategoryId,
    string? CategoryName,
    decimal Price,
    decimal? OldPrice,
    decimal? LastPurchasePrice,
    decimal? DiscountPct,
    decimal? MarkupPct,
    decimal? MarginPct,
    DateOnly? SaleUntil,
    bool IsVisible,
    decimal Stock,
    string Source,
    bool HasDiscount);

public sealed record PromotionStatsDto(
    int TotalOnSale,
    int DiscountedCount,
    int WithoutDiscountCount,
    int CuratedCategoryCount,
    int CuratedProductCount,
    int ExcludedProductCount);

public sealed record PromotionCategoryFacetDto(Guid Id, string Name, int Count);

public sealed record PromotionsOverviewDto(
    PromotionsSettingsDto Settings,
    PromotionStatsDto Stats,
    int Page,
    int PageSize,
    int TotalItems,
    IReadOnlyList<PromotionProductSummaryDto> Items,
    IReadOnlyList<PromotionRefProductDto> SelectedProducts,
    IReadOnlyList<PromotionRefProductDto> ExcludedProducts,
    IReadOnlyList<PromotionCategoryFacetDto> Categories);

public sealed record PromotionRefProductDto(Guid Id, string Sku, string Name, decimal Price, decimal? OldPrice);

internal static class PromotionEndpoints
{
    public static RouteGroupBuilder Map(RouteGroupBuilder catalog)
    {
        var group = catalog.MapGroup("/promotions").RequireStaff(PermissionKeys.ProductsView);

        group.MapGet(string.Empty, GetOverviewAsync)
            .WithName("ConsoleGetPromotions")
            .WithSummary("Налаштування розділу «Акції» (/sale) та список товарів, які зараз у ньому показуються");

        group.MapPut(string.Empty, SaveSettingsAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleSavePromotions")
            .WithSummary("Зберегти правила відображення розділу «Акції» на вітрині");

        group.MapPost("/discount-preview", BulkDiscountService.PreviewAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsolePreviewBulkDiscount")
            .WithSummary("Попередній розрахунок масової знижки на групи/підгрупи/товари з контролем маржі або націнки");

        group.MapPost("/discount-apply", BulkDiscountService.ApplyAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleApplyBulkDiscount")
            .WithSummary("Застосувати масову знижку на групи/підгрупи/товари з контролем маржі або націнки");

        group.MapPost("/discount-revert", BulkDiscountService.RevertAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleRevertBulkDiscount")
            .WithSummary("Скасувати акційні знижки та повернути попередню ціну");

        return catalog;
    }

    private static async Task<Ok<PromotionsOverviewDto>> GetOverviewAsync(
        PoliValkoDbContext db,
        ISettingsStore settings,
        TimeProvider time,
        string? search = null,
        string? filter = null,
        Guid? categoryId = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 100);

        var dto = await PromotionsSettingsStore.LoadAsync(settings, ct);
        var scope = await PromotionsSettingsStore.ResolveScopeAsync(db, settings, ct);
        var today = KyivTime.Today(time);

        var baseQuery = PromotionsSettingsStore.ApplySaleFilter(
            await CatalogVisibility.ProductsAsync(db, ct),
            scope);

        var catCountsRaw = await baseQuery
            .GroupBy(p => p.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var scoped = baseQuery;
        if (categoryId.HasValue && categoryId.Value != Guid.Empty)
        {
            var expandedFilterCats = await PromotionsSettingsStore.ExpandCategoriesAsync(
                db,
                [new PromotionCategoryRule(categoryId.Value, true)],
                ct);
            scoped = scoped.Where(p => expandedFilterCats.Contains(p.CategoryId));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var pattern = $"%{term}%";
            scoped = scoped.Where(p =>
                EF.Functions.ILike(p.Name, pattern)
                || (p.DisplayName != null && EF.Functions.ILike(p.DisplayName, pattern))
                || EF.Functions.ILike(p.Sku, pattern));
        }

        var totalOnSale = await scoped.CountAsync(ct);
        var discountedCount = await scoped.Where(PromotionsSettingsStore.HasActiveDiscount()).CountAsync(ct);
        var withoutDiscountCount = totalOnSale - discountedCount;

        var filtered = scoped;

        if (string.Equals(filter, "no_discount", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(p =>
                p.Price.OldAmount == null || p.Price.OldAmount <= p.Price.Amount || (p.Price.SaleUntil != null && p.Price.SaleUntil < StorefrontProduct.Today));
        }
        else if (string.Equals(filter, "discounted", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(PromotionsSettingsStore.HasActiveDiscount());
        }

        var totalItems = await filtered.CountAsync(ct);
        var pageRows = await filtered
            .OrderByDescending(p => p.Price.OldAmount != null && p.Price.OldAmount > p.Price.Amount)
            .ThenBy(p => p.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(p => new
            {
                p.Id,
                p.Sku,
                Name = string.IsNullOrEmpty(p.DisplayName) ? p.Name : p.DisplayName,
                p.CategoryId,
                Price = p.Price.Amount,
                OldPrice = p.Price.OldAmount,
                p.Price.SaleUntil,
                p.IsVisible,
                Stock = p.Stock.Quantity - p.Stock.ReservedQuantity,
            })
            .ToListAsync(ct);

        var catNames = await db.Set<Category>().AsNoTracking()
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        var pageIds = pageRows.Select(r => r.Id).ToArray();
        var costs = pageIds.Length > 0
            ? await db.Database
                .SqlQuery<CostRow>($"SELECT product_id, price FROM accounting.product_last_costs WHERE product_id = ANY({pageIds})")
                .ToDictionaryAsync(c => c.ProductId, c => c.Price, ct)
            : new Dictionary<Guid, decimal>();

        var catSet = scope.ExpandedCategoryIds.ToHashSet();
        var prodSet = scope.ProductIds.ToHashSet();

        var items = pageRows.Select(r =>
        {
            costs.TryGetValue(r.Id, out var rawCost);
            decimal? cost = rawCost > 0m ? rawCost : null;
            var activeOld = r.OldPrice is { } oa && oa > r.Price && (r.SaleUntil is null || r.SaleUntil >= today) ? oa : (decimal?)null;
            var hasDiscount = activeOld is not null && r.Price > 0m;
            decimal? discPct = hasDiscount ? decimal.Round((activeOld!.Value - r.Price) / activeOld.Value * 100m, 1) : null;
            decimal? markupPct = cost is { } c && c > 0m ? decimal.Round((r.Price - c) / c * 100m, 1) : null;
            decimal? marginPct = cost is { } c2 && c2 > 0m && r.Price > 0m ? decimal.Round((r.Price - c2) / r.Price * 100m, 1) : null;
            var source = prodSet.Contains(r.Id)
                ? "product"
                : catSet.Contains(r.CategoryId)
                    ? "category"
                    : "auto";
            return new PromotionProductSummaryDto(
                r.Id, r.Sku, r.Name, r.CategoryId, catNames.GetValueOrDefault(r.CategoryId),
                r.Price, activeOld, cost, discPct, markupPct, marginPct,
                r.SaleUntil, r.IsVisible, r.Stock, source, hasDiscount);
        }).ToList();

        var refIds = dto.ProductIds.Concat(dto.ExcludedProductIds).Distinct().ToArray();
        var refMap = refIds.Length > 0
            ? await db.Set<Product>().AsNoTracking()
                .Where(p => refIds.Contains(p.Id))
                .Select(p => new PromotionRefProductDto(
                    p.Id,
                    p.Sku,
                    string.IsNullOrEmpty(p.DisplayName) ? p.Name : p.DisplayName,
                    p.Price.Amount,
                    p.Price.OldAmount))
                .ToDictionaryAsync(p => p.Id, ct)
            : new Dictionary<Guid, PromotionRefProductDto>();

        var selectedProducts = dto.ProductIds.Where(refMap.ContainsKey).Select(id => refMap[id]).ToList();
        var excludedProducts = dto.ExcludedProductIds.Where(refMap.ContainsKey).Select(id => refMap[id]).ToList();

        var stats = new PromotionStatsDto(
            totalOnSale,
            discountedCount,
            withoutDiscountCount,
            dto.Categories.Count,
            dto.ProductIds.Count,
            dto.ExcludedProductIds.Count);

        var categoryFacets = catCountsRaw
            .Where(x => x.Count > 0 && catNames.ContainsKey(x.CategoryId))
            .Select(x => new PromotionCategoryFacetDto(x.CategoryId, catNames[x.CategoryId], x.Count))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return TypedResults.Ok(new PromotionsOverviewDto(
            dto,
            stats,
            page,
            pageSize,
            totalItems,
            items,
            selectedProducts,
            excludedProducts,
            categoryFacets));
    }

    private static async Task<Results<Ok<PromotionsSettingsDto>, ValidationProblem>> SaveSettingsAsync(
        PromotionsSettingsDto request,
        ClaimsPrincipal user,
        ISettingsStore settings,
        IAuditLog audit,
        IOutbox outbox,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var before = await PromotionsSettingsStore.LoadAsync(settings, ct);
        var normalized = PromotionsSettingsStore.Normalize(request);
        var actor = user.Identity?.Name ?? "console";

        await settings.SaveAsync(PromotionsSettingsStore.SettingsKey, normalized, actor, ct);
        audit.Record("catalog.promotions_settings_updated", "Setting", PromotionsSettingsStore.SettingsKey, new
        {
            before,
            after = normalized,
        });
        outbox.Enqueue(new StockAvailabilityChanged());
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok(normalized);
    }

    private sealed record CostRow(Guid ProductId, decimal Price);
}
