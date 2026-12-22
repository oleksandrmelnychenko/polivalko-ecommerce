using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Import;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Console.Promotions;

public sealed record BulkDiscountRequest(
    IReadOnlyList<PromotionCategoryRule>? Categories,
    IReadOnlyList<Guid>? ProductIds,
    IReadOnlyList<Guid>? ExcludedProductIds,
    decimal DiscountPercent,
    string? BaseMode = "compare_or_current",
    string? FloorMode = "markup",
    decimal? FloorPercent = 25m,
    string? FloorAction = "clamp",
    string? MissingCostAction = "skip",
    string? Rounding = "int",
    DateOnly? SaleUntil = null,
    bool OnlyVisible = true,
    bool OnlyInStock = false,
    Dictionary<Guid, decimal>? CustomPrices = null);

public sealed record BulkDiscountPreviewItemDto(
    Guid ProductId,
    string Sku,
    string Name,
    string? CategoryName,
    decimal CurrentPrice,
    decimal? CurrentOldPrice,
    decimal? LastPurchasePrice,
    decimal ProposedPrice,
    decimal? ProposedOldPrice,
    decimal? EffectiveDiscountPct,
    decimal? ResultMarkupPct,
    decimal? ResultMarginPct,
    string Status,
    string? Warning);

public sealed record BulkDiscountPreviewDto(
    int TotalMatched,
    int WillApplyFull,
    int WillClampToFloor,
    int WillSkipFloor,
    int WillSkipNoCost,
    int WillSkipZeroPrice,
    int WillSkipUnchanged,
    int WillApplyTotal,
    bool Truncated,
    IReadOnlyList<BulkDiscountPreviewItemDto> Items);

public sealed record BulkDiscountApplyResult(int Updated, int Clamped, int Skipped);

public sealed record BulkDiscountRevertRequest(
    IReadOnlyList<PromotionCategoryRule>? Categories,
    IReadOnlyList<Guid>? ProductIds,
    IReadOnlyList<Guid>? ExcludedProductIds,
    bool AllDiscounted = false);

public sealed record BulkDiscountRevertResult(int Reverted);

internal static class BulkDiscountService
{
    public static async Task<Results<Ok<BulkDiscountPreviewDto>, ValidationProblem>> PreviewAsync(
        BulkDiscountRequest request,
        PoliValkoDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var validation = ValidateRequest(request, time);
        if (validation is not null) return validation;

        var evaluated = await EvaluateTargetsAsync(request, db, time, ct);
        var full = evaluated.Count(x => x.Status == "apply");
        var clamped = evaluated.Count(x => x.Status == "clamped");
        var skipFloor = evaluated.Count(x => x.Status == "skipped_floor");
        var skipNoCost = evaluated.Count(x => x.Status == "skipped_no_cost");
        var skipZero = evaluated.Count(x => x.Status == "skipped_zero_price");
        var skipUnchanged = evaluated.Count(x => x.Status == "skipped_unchanged");

        // Show warnings (clamped / skipped_floor / skipped_no_cost) first so manager immediately sees edge cases
        var ordered = evaluated
            .OrderBy(x => x.Status switch
            {
                "clamped" => 0,
                "skipped_floor" => 1,
                "skipped_no_cost" => 2,
                "apply" => 3,
                _ => 4,
            })
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var items = ordered
            .Select(x => new BulkDiscountPreviewItemDto(
                x.ProductId,
                x.Sku,
                x.Name,
                x.CategoryName,
                x.CurrentPrice,
                x.CurrentOldPrice,
                x.LastPurchasePrice,
                x.ProposedPrice,
                x.ProposedOldPrice,
                x.EffectiveDiscountPct,
                x.ResultMarkupPct,
                x.ResultMarginPct,
                x.Status,
                x.Warning))
            .ToList();

        return TypedResults.Ok(new BulkDiscountPreviewDto(
            evaluated.Count,
            full,
            clamped,
            skipFloor,
            skipNoCost,
            skipZero,
            skipUnchanged,
            full + clamped,
            false,
            items));
    }

    public static async Task<Results<Ok<BulkDiscountApplyResult>, ValidationProblem>> ApplyAsync(
        BulkDiscountRequest request,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        BulkDiscountExpiry expiry,
        IAuditLog audit,
        IOutbox outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        var validation = ValidateRequest(request, time);
        if (validation is not null) return validation;

        var ids = request.CustomPrices?.Keys.Order().ToArray() ?? [];
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await BulkDiscountExpiry.LockProductsAsync(db, reservations, ids, ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM accounting.product_last_costs WHERE product_id = ANY({ids}) ORDER BY product_id FOR SHARE", ct);
        var evaluated = await EvaluateTargetsAsync(request, db, time, ct);
        var actionable = evaluated.Where(x => x.Status is "apply" or "clamped").ToList();
        var skipped = evaluated.Count - actionable.Count;

        // The legacy customPrices field is confirmation of the preview, never an override.
        var confirmed = request.CustomPrices;
        if (confirmed is null || confirmed.Count != actionable.Count ||
            actionable.Any(x => !confirmed.TryGetValue(x.ProductId, out var price) || price != x.ProposedPrice))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["preview"] = ["Склад вибірки або ціни змінилися. Перерахуйте знижки та перевірте суми."],
            });
        }

        if (actionable.Count == 0)
        {
            return TypedResults.Ok(new BulkDiscountApplyResult(0, 0, skipped));
        }

        var byId = actionable.ToDictionary(x => x.ProductId);
        var products = await db.Set<Product>()
            .Include(p => p.Price)
            .Where(p => ids.Contains(p.Id) && !p.IsArchived)
            .ToListAsync(ct);

        var now = time.GetUtcNow();
        var changedPrices = new List<ProductPrice>();
        var clampedCount = 0;
        foreach (var product in products)
        {
            if (product.Price is null || !byId.TryGetValue(product.Id, out var plan)) continue;
            var changed = ProductFieldWriter.SetPrice(product, plan.ProposedPrice, plan.ProposedOldPrice, now);
            var endChanged = product.Price.SaleUntil != request.SaleUntil;
            product.Price.SaleUntil = request.SaleUntil;
            if (changed || endChanged)
            {
                product.Price.UpdatedAt = now;
                changedPrices.Add(product.Price);
                if (plan.Status == "clamped") clampedCount++;
            }
        }

        var updated = changedPrices.Count;
        if (updated > 0)
        {
            ProductFieldWriter.AuditPrices(db, audit, "catalog.price_discounted");
            audit.Record("catalog.bulk_discount_applied", "Product", null, new
            {
                discountPercent = request.DiscountPercent,
                floorMode = request.FloorMode,
                floorPercent = request.FloorPercent,
                floorAction = request.FloorAction,
                saleUntil = request.SaleUntil,
                updated,
                clamped = clampedCount,
                skipped,
            });
            outbox.Enqueue(new StockAvailabilityChanged());
            await db.SaveChangesAsync(ct);
            await expiry.RecordAsync(changedPrices, ct);
        }

        await transaction.CommitAsync(ct);
        return TypedResults.Ok(new BulkDiscountApplyResult(updated, clampedCount, skipped));
    }

    public static async Task<Results<Ok<BulkDiscountRevertResult>, ValidationProblem>> RevertAsync(
        BulkDiscountRevertRequest request,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        BulkDiscountExpiry expiry,
        IAuditLog audit,
        IOutbox outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        var expandedCatIds = request.AllDiscounted
            ? []
            : await PromotionsSettingsStore.ExpandCategoriesAsync(db, request.Categories ?? [], ct);
        var prodIds = (request.ProductIds ?? []).Where(id => id != Guid.Empty).Distinct().ToArray();
        var exclIds = (request.ExcludedProductIds ?? []).Where(id => id != Guid.Empty).Distinct().ToArray();

        if (!request.AllDiscounted && expandedCatIds.Length == 0 && prodIds.Length == 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["scope"] = ["Оберіть хоча б одну категорію, товар або опцію «Усі акційні товари»."],
            });
        }

        var query = db.Set<Product>()
            .AsNoTracking()
            .Where(p => !p.IsArchived && !exclIds.Contains(p.Id))
            .Where(PromotionsSettingsStore.HasActiveDiscount());

        if (!request.AllDiscounted)
        {
            query = query.Where(p => expandedCatIds.Contains(p.CategoryId) || prodIds.Contains(p.Id));
        }

        var expected = await query.Select(p => new { p.Id, p.Price.UpdatedAt })
            .ToDictionaryAsync(p => p.Id, p => p.UpdatedAt, ct);
        var ids = expected.Keys.ToArray();
        if (ids.Length == 0)
        {
            return TypedResults.Ok(new BulkDiscountRevertResult(0));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await BulkDiscountExpiry.LockProductsAsync(db, reservations, ids, ct);

        var products = await query.AsTracking().Include(p => p.Price)
            .Where(p => ids.Contains(p.Id)).ToListAsync(ct);

        var now = time.GetUtcNow();
        var changedPrices = new List<ProductPrice>();
        foreach (var product in products)
        {
            if (product.Price?.OldAmount is not { } oldAmount || product.Price.UpdatedAt != expected[product.Id]) continue;
            ProductFieldWriter.SetPrice(product, oldAmount, null, now);
            product.Price.SaleUntil = null;
            product.Price.UpdatedAt = now;
            changedPrices.Add(product.Price);
        }

        var reverted = changedPrices.Count;
        if (reverted > 0)
        {
            ProductFieldWriter.AuditPrices(db, audit, "catalog.price_restored");
            audit.Record("catalog.bulk_discount_reverted", "Product", null, new { reverted, allDiscounted = request.AllDiscounted });
            outbox.Enqueue(new StockAvailabilityChanged());
            await db.SaveChangesAsync(ct);
            await expiry.RecordAsync(changedPrices, ct);
        }

        await transaction.CommitAsync(ct);
        return TypedResults.Ok(new BulkDiscountRevertResult(reverted));
    }

    private static ValidationProblem? ValidateRequest(BulkDiscountRequest request, TimeProvider time)
    {
        var errors = new Dictionary<string, string[]>();
        var hasCategories = (request.Categories ?? []).Any(c => c is not null && c.CategoryId != Guid.Empty);
        var hasProducts = (request.ProductIds ?? []).Any(id => id != Guid.Empty);
        if (!hasCategories && !hasProducts)
        {
            errors["scope"] = ["Оберіть хоча б одну групу/підгрупу або окремі товари."];
        }

        if (request.DiscountPercent is < 0.1m or > 95m)
        {
            errors["discountPercent"] = ["Знижка має бути в межах від 0.1% до 95%."];
        }

        if (request.SaleUntil < KyivTime.Today(time))
        {
            errors["saleUntil"] = ["Дата завершення акції не може бути в минулому."];
        }
        if (request.FloorMode is not ("markup" or "margin" or "none")
            || request.FloorAction is not ("skip" or "clamp")
            || request.BaseMode is not ("compare_or_current" or "current")
            || request.Rounding is not ("none" or "int" or "5" or "10" or "9"))
        {
            errors["options"] = ["Перевірте базу, поріг та округлення знижки."];
        }

        var floorMode = request.FloorMode;
        if (floorMode == "markup" && request.FloorPercent is null or < 0m or > 1000m)
        {
            errors["floorPercent"] = ["Мінімальна націнка має бути від 0% до 1000%."];
        }
        else if (floorMode == "margin" && request.FloorPercent is null or < 0m or > 98.9m)
        {
            errors["floorPercent"] = ["Мінімальна маржа має бути від 0% до 98.9%."];
        }

        return errors.Count > 0 ? TypedResults.ValidationProblem(errors) : null;
    }

    private static async Task<List<EvaluatedItem>> EvaluateTargetsAsync(
        BulkDiscountRequest request,
        PoliValkoDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var expandedCatIds = await PromotionsSettingsStore.ExpandCategoriesAsync(db, request.Categories ?? [], ct);
        var prodIds = (request.ProductIds ?? []).Where(id => id != Guid.Empty).Distinct().ToArray();
        var exclIds = (request.ExcludedProductIds ?? []).Where(id => id != Guid.Empty).Distinct().ToArray();

        var products = request.OnlyVisible
            ? await CatalogVisibility.ProductsAsync(db, ct)
            : db.Set<Product>().AsNoTracking().Where(p => !p.IsArchived);
        var query = products.Where(p => (expandedCatIds.Contains(p.CategoryId) || prodIds.Contains(p.Id))
            && !exclIds.Contains(p.Id));

        if (request.OnlyInStock)
        {
            query = query.Where(p => (p.Stock.Quantity - p.Stock.ReservedQuantity) > 0m);
        }

        var rows = await query
            .Select(p => new TargetProductRow(
                p.Id,
                p.Sku,
                string.IsNullOrEmpty(p.DisplayName) ? p.Name : p.DisplayName,
                p.CategoryId,
                p.Price.Amount,
                p.Price.OldAmount,
                p.Price.SaleUntil))
            .ToListAsync(ct);

        if (rows.Count == 0) return [];

        var catNames = await db.Set<Category>().AsNoTracking()
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        var allIds = rows.Select(r => r.Id).ToArray();
        var costs = await db.Database
            .SqlQuery<CostRow>($"SELECT product_id, price FROM accounting.product_last_costs WHERE product_id = ANY({allIds})")
            .ToDictionaryAsync(c => c.ProductId, c => c.Price, ct);

        var today = KyivTime.Today(time);
        var floorMode = request.FloorMode;
        var floorPct = request.FloorPercent ?? 25m;
        var rounding = request.Rounding!;

        var result = new List<EvaluatedItem>(rows.Count);
        foreach (var row in rows)
        {
            costs.TryGetValue(row.Id, out var rawCost);
            decimal? cost = rawCost > 0m ? rawCost : null;
            var categoryName = catNames.GetValueOrDefault(row.CategoryId);

            var activeOld = row.OldAmount is { } oa && oa > row.Amount && (row.SaleUntil is null || row.SaleUntil >= today)
                ? oa
                : (decimal?)null;
            var basePrice = request.BaseMode == "compare_or_current" && activeOld is { } existingBase
                ? existingBase
                : row.Amount;

            if (row.Amount <= 0m)
            {
                result.Add(new EvaluatedItem(
                    row.Id, row.Sku, row.Name, categoryName,
                    row.Amount, activeOld, cost, row.Amount, activeOld,
                    null, ComputeMarkup(row.Amount, cost), ComputeMargin(row.Amount, cost),
                    "skipped_zero_price", "Нульова ціна — пропущено"));
                continue;
            }

            var rawDiscounted = basePrice * (1m - request.DiscountPercent / 100m);
            var targetPrice = RoundPrice(rawDiscounted, rounding, roundUp: false);

            string? warning = null;
            var status = "apply";
            if (floorMode != "none")
            {
                if (cost is null)
                {
                    result.Add(new EvaluatedItem(
                        row.Id, row.Sku, row.Name, categoryName,
                        row.Amount, activeOld, null, row.Amount, activeOld,
                        null, null, null, "skipped_no_cost", "Немає закупівельної ціни — пропущено"));
                    continue;
                }

                var minAllowedRaw = floorMode == "margin"
                    ? cost.Value / (1m - floorPct / 100m)
                    : cost.Value * (1m + floorPct / 100m);
                var minAllowed = RoundPrice(minAllowedRaw, rounding, roundUp: true);
                if (targetPrice < minAllowed)
                {
                    var floorLabel = floorMode == "margin" ? $"маржі ≥ {floorPct:0.#}%" : $"націнки ≥ {floorPct:0.#}%";
                    if (request.FloorAction == "skip" || minAllowed >= basePrice || minAllowed > row.Amount)
                    {
                        result.Add(new EvaluatedItem(
                            row.Id, row.Sku, row.Name, categoryName,
                            row.Amount, activeOld, cost, row.Amount, activeOld,
                            null, ComputeMarkup(row.Amount, cost), ComputeMargin(row.Amount, cost),
                            "skipped_floor", $"Пропущено. Для {floorLabel} потрібна ціна від {minAllowed:0.##} ₴"));
                        continue;
                    }

                    status = "clamped";
                    targetPrice = minAllowed;
                    warning = $"Знижку обмежено для збереження {floorLabel}";
                }
            }

            var dateOnly = targetPrice == row.Amount && activeOld == basePrice
                && request.SaleUntil.HasValue && request.SaleUntil != row.SaleUntil;
            if (targetPrice <= 0m || targetPrice > row.Amount || (targetPrice == row.Amount && !dateOnly))
            {
                var reason = targetPrice <= 0m ? "Після округлення ціна нульова — пропущено"
                    : targetPrice > row.Amount ? "Знижка підвищила б поточну ціну — пропущено"
                    : "Ціна не змінюється";
                result.Add(new EvaluatedItem(
                    row.Id, row.Sku, row.Name, categoryName,
                    row.Amount, activeOld, cost, row.Amount, activeOld,
                    null, ComputeMarkup(row.Amount, cost), ComputeMargin(row.Amount, cost),
                    targetPrice <= 0m ? "skipped_zero_price" : "skipped_unchanged", reason));
                continue;
            }

            if (dateOnly) warning = $"Зміниться лише дата завершення на {request.SaleUntil:dd.MM.yyyy}";
            var appliedDisc = decimal.Round((basePrice - targetPrice) / basePrice * 100m, 1);
            result.Add(new EvaluatedItem(
                row.Id, row.Sku, row.Name, categoryName,
                row.Amount, activeOld, cost, targetPrice, basePrice,
                appliedDisc, ComputeMarkup(targetPrice, cost), ComputeMargin(targetPrice, cost),
                status, warning));
        }

        return result;
    }

    private static decimal RoundPrice(decimal value, string mode, bool roundUp)
    {
        var clamped = Math.Max(0.01m, value);
        return mode switch
        {
            "int" => roundUp ? Math.Ceiling(clamped) : Math.Round(clamped, 0, MidpointRounding.AwayFromZero),
            "5" => roundUp ? Math.Ceiling(clamped / 5m) * 5m : Math.Max(1m, Math.Round(clamped / 5m, 0, MidpointRounding.AwayFromZero) * 5m),
            "10" => roundUp ? Math.Ceiling(clamped / 10m) * 10m : Math.Max(1m, Math.Round(clamped / 10m, 0, MidpointRounding.AwayFromZero) * 10m),
            "9" => RoundTo9(clamped, roundUp),
            _ => roundUp ? Math.Ceiling(clamped * 100m) / 100m : Math.Round(clamped, 2, MidpointRounding.AwayFromZero),
        };
    }

    private static decimal RoundTo9(decimal value, bool roundUp)
    {
        if (roundUp)
        {
            var ceil10 = Math.Ceiling((value + 1m) / 10m) * 10m - 1m;
            return Math.Max(Math.Ceiling(value), ceil10);
        }
        var rounded10 = Math.Round(value / 10m, 0, MidpointRounding.AwayFromZero) * 10m;
        return rounded10 >= 10m ? rounded10 - 1m : Math.Max(1m, Math.Round(value, 0, MidpointRounding.AwayFromZero));
    }

    private static decimal? ComputeMarkup(decimal price, decimal? cost) =>
        cost is { } c && c > 0m ? decimal.Round((price - c) / c * 100m, 1) : null;

    private static decimal? ComputeMargin(decimal price, decimal? cost) =>
        cost is { } c && c > 0m && price > 0m ? decimal.Round((price - c) / price * 100m, 1) : null;

    private sealed record TargetProductRow(
        Guid Id,
        string Sku,
        string Name,
        Guid CategoryId,
        decimal Amount,
        decimal? OldAmount,
        DateOnly? SaleUntil);

    private sealed record CostRow(Guid ProductId, decimal Price);

    private sealed record EvaluatedItem(
        Guid ProductId,
        string Sku,
        string Name,
        string? CategoryName,
        decimal CurrentPrice,
        decimal? CurrentOldPrice,
        decimal? LastPurchasePrice,
        decimal ProposedPrice,
        decimal? ProposedOldPrice,
        decimal? EffectiveDiscountPct,
        decimal? ResultMarkupPct,
        decimal? ResultMarginPct,
        string Status,
        string? Warning);
}
