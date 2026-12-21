using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Import;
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
    private const int PreviewItemCap = 400;

    public static async Task<Results<Ok<BulkDiscountPreviewDto>, ValidationProblem>> PreviewAsync(
        BulkDiscountRequest request,
        PoliValkoDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var validation = ValidateRequest(request);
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

        var truncated = ordered.Count > PreviewItemCap;
        var items = ordered
            .Take(PreviewItemCap)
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
            truncated,
            items));
    }

    public static async Task<Results<Ok<BulkDiscountApplyResult>, ValidationProblem>> ApplyAsync(
        BulkDiscountRequest request,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        IAuditLog audit,
        IOutbox outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        var validation = ValidateRequest(request);
        if (validation is not null) return validation;

        var evaluated = await EvaluateTargetsAsync(request, db, time, ct);
        var actionable = evaluated.Where(x => x.Status is "apply" or "clamped").ToList();
        var skipped = evaluated.Count - actionable.Count;

        if (actionable.Count == 0)
        {
            return TypedResults.Ok(new BulkDiscountApplyResult(0, 0, skipped));
        }

        var ids = actionable.Select(x => x.ProductId).Distinct().ToArray();
        var byId = actionable.ToDictionary(x => x.ProductId);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"navkolo.inventory-sync"}, 0))", ct);
        await reservations.LockAsync(ids, ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.products WHERE id = ANY({ids}) ORDER BY id FOR UPDATE", ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.product_prices WHERE product_id = ANY({ids}) ORDER BY product_id FOR UPDATE", ct);

        var products = await db.Set<Product>()
            .Include(p => p.Price)
            .Where(p => ids.Contains(p.Id) && !p.IsArchived)
            .ToListAsync(ct);

        var now = time.GetUtcNow();
        var updated = 0;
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
                updated++;
                if (plan.Status == "clamped") clampedCount++;
            }
        }

        if (updated > 0)
        {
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
        }

        await transaction.CommitAsync(ct);
        return TypedResults.Ok(new BulkDiscountApplyResult(updated, clampedCount, skipped));
    }

    public static async Task<Results<Ok<BulkDiscountRevertResult>, ValidationProblem>> RevertAsync(
        BulkDiscountRevertRequest request,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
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
            .Where(p => !p.IsArchived && p.Price.OldAmount != null && p.Price.OldAmount > p.Price.Amount);

        if (!request.AllDiscounted)
        {
            query = query.Where(p =>
                (expandedCatIds.Contains(p.CategoryId) || prodIds.Contains(p.Id))
                && !exclIds.Contains(p.Id));
        }

        var ids = await query.Select(p => p.Id).ToArrayAsync(ct);
        if (ids.Length == 0)
        {
            return TypedResults.Ok(new BulkDiscountRevertResult(0));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"navkolo.inventory-sync"}, 0))", ct);
        await reservations.LockAsync(ids, ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.products WHERE id = ANY({ids}) ORDER BY id FOR UPDATE", ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.product_prices WHERE product_id = ANY({ids}) ORDER BY product_id FOR UPDATE", ct);

        var products = await db.Set<Product>()
            .Include(p => p.Price)
            .Where(p => ids.Contains(p.Id) && !p.IsArchived)
            .ToListAsync(ct);

        var now = time.GetUtcNow();
        var reverted = 0;
        foreach (var product in products)
        {
            if (product.Price?.OldAmount is not { } oldAmount || oldAmount <= product.Price.Amount) continue;
            ProductFieldWriter.SetPrice(product, oldAmount, null, now);
            product.Price.SaleUntil = null;
            product.Price.UpdatedAt = now;
            reverted++;
        }

        if (reverted > 0)
        {
            audit.Record("catalog.bulk_discount_reverted", "Product", null, new { reverted, allDiscounted = request.AllDiscounted });
            outbox.Enqueue(new StockAvailabilityChanged());
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return TypedResults.Ok(new BulkDiscountRevertResult(reverted));
    }

    private static ValidationProblem? ValidateRequest(BulkDiscountRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        var hasCategories = (request.Categories ?? []).Any(c => c is not null && c.CategoryId != Guid.Empty);
        var hasProducts = (request.ProductIds ?? []).Any(id => id != Guid.Empty);
        if (!hasCategories && !hasProducts)
        {
            errors["scope"] = ["Оберіть хоча б одну групу/підгрупу або окремі товари."];
        }

        if (request.DiscountPercent is <= 0m or > 95m)
        {
            errors["discountPercent"] = ["Знижка має бути в межах від 0.1% до 95%."];
        }

        var floorMode = NormalizeFloorMode(request.FloorMode);
        if (floorMode == "markup" && request.FloorPercent is < 0m or > 1000m)
        {
            errors["floorPercent"] = ["Мінімальна націнка має бути від 0% до 1000%."];
        }
        else if (floorMode == "margin" && request.FloorPercent is < 0m or >= 99m)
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

        var query = db.Set<Product>()
            .AsNoTracking()
            .Where(p => !p.IsArchived)
            .Where(p => (expandedCatIds.Contains(p.CategoryId) || prodIds.Contains(p.Id))
                && !exclIds.Contains(p.Id));

        if (request.OnlyVisible)
        {
            query = query.Where(p => p.IsVisible);
        }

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
        var baseMode = (request.BaseMode ?? "compare_or_current").Trim().ToLowerInvariant();
        var floorMode = NormalizeFloorMode(request.FloorMode);
        var floorPct = request.FloorPercent ?? 25m;
        var floorAction = (request.FloorAction ?? "clamp").Trim().ToLowerInvariant();
        var missingCostAction = (request.MissingCostAction ?? "skip").Trim().ToLowerInvariant();
        var rounding = (request.Rounding ?? "int").Trim().ToLowerInvariant();

        var result = new List<EvaluatedItem>(rows.Count);
        foreach (var row in rows)
        {
            costs.TryGetValue(row.Id, out var rawCost);
            decimal? cost = rawCost > 0m ? rawCost : null;
            var categoryName = catNames.GetValueOrDefault(row.CategoryId);

            var activeOld = row.OldAmount is { } oa && oa > row.Amount && (row.SaleUntil is null || row.SaleUntil >= today)
                ? oa
                : (decimal?)null;
            var basePrice = baseMode == "compare_or_current" && activeOld is { } existingBase
                ? existingBase
                : row.Amount;

            if (basePrice <= 0m)
            {
                result.Add(new EvaluatedItem(
                    row.Id, row.Sku, row.Name, categoryName,
                    row.Amount, activeOld, cost, row.Amount, activeOld,
                    null, ComputeMarkup(row.Amount, cost), ComputeMargin(row.Amount, cost),
                    "skipped_zero_price", "Нульова ціна — пропущено"));
                continue;
            }

            // Optional manual override from preview
            if (request.CustomPrices is not null && request.CustomPrices.TryGetValue(row.Id, out var customPrice) && customPrice > 0m && customPrice < basePrice)
            {
                var roundedCustom = decimal.Round(customPrice, 2, MidpointRounding.AwayFromZero);
                var effDisc = decimal.Round((basePrice - roundedCustom) / basePrice * 100m, 1);
                result.Add(new EvaluatedItem(
                    row.Id, row.Sku, row.Name, categoryName,
                    row.Amount, activeOld, cost, roundedCustom, basePrice,
                    effDisc, ComputeMarkup(roundedCustom, cost), ComputeMargin(roundedCustom, cost),
                    "apply", null));
                continue;
            }

            var rawDiscounted = basePrice * (1m - request.DiscountPercent / 100m);
            var targetPrice = RoundPrice(rawDiscounted, rounding, roundUp: false);

            if (floorMode != "none")
            {
                if (cost is null)
                {
                    if (missingCostAction == "skip")
                    {
                        result.Add(new EvaluatedItem(
                            row.Id, row.Sku, row.Name, categoryName,
                            row.Amount, activeOld, null, row.Amount, activeOld,
                            null, null, null,
                            "skipped_no_cost", "Немає закупівельної ціни — пропущено для захисту маржі"));
                        continue;
                    }
                }
                else
                {
                    var minAllowedRaw = floorMode == "margin"
                        ? cost.Value / (1m - floorPct / 100m)
                        : cost.Value * (1m + floorPct / 100m);
                    var minAllowed = RoundPrice(minAllowedRaw, rounding, roundUp: true);
                    var floorLabel = floorMode == "margin" ? $"маржі ≥ {floorPct:0.#}%" : $"націнки ≥ {floorPct:0.#}%";

                    if (targetPrice < minAllowed)
                    {
                        if (floorAction == "skip" || minAllowed >= basePrice)
                        {
                            var reason = minAllowed >= basePrice
                                ? $"Поточна ціна вже на рівні або нижче порогу {floorLabel} (мін. {minAllowed:0.##} ₴ при закупці {cost.Value:0.##} ₴)"
                                : $"Повна знижка -{request.DiscountPercent:0.#}% ({targetPrice:0.##} ₴) пробиває поріг {floorLabel} (мін. {minAllowed:0.##} ₴) — пропущено";
                            result.Add(new EvaluatedItem(
                                row.Id, row.Sku, row.Name, categoryName,
                                row.Amount, activeOld, cost, row.Amount, activeOld,
                                null, ComputeMarkup(row.Amount, cost), ComputeMargin(row.Amount, cost),
                                "skipped_floor", reason));
                            continue;
                        }

                        // Clamp to floor price
                        var clampedDisc = decimal.Round((basePrice - minAllowed) / basePrice * 100m, 1);
                        result.Add(new EvaluatedItem(
                            row.Id, row.Sku, row.Name, categoryName,
                            row.Amount, activeOld, cost, minAllowed, basePrice,
                            clampedDisc, ComputeMarkup(minAllowed, cost), ComputeMargin(minAllowed, cost),
                            "clamped", $"Знижку обмежено до -{clampedDisc:0.#}% ({minAllowed:0.##} ₴), щоб зберегти поріг {floorLabel}"));
                        continue;
                    }
                }
            }

            if (targetPrice >= basePrice || (targetPrice == row.Amount && activeOld == basePrice))
            {
                result.Add(new EvaluatedItem(
                    row.Id, row.Sku, row.Name, categoryName,
                    row.Amount, activeOld, cost, row.Amount, activeOld,
                    activeOld is not null ? decimal.Round((activeOld.Value - row.Amount) / activeOld.Value * 100m, 1) : null,
                    ComputeMarkup(row.Amount, cost), ComputeMargin(row.Amount, cost),
                    "skipped_unchanged", "Ціна не змінюється"));
                continue;
            }

            var appliedDisc = decimal.Round((basePrice - targetPrice) / basePrice * 100m, 1);
            var warning = cost is null && floorMode != "none"
                ? "Закупівельна ціна відсутня — знижку застосовано без перевірки порогу"
                : null;
            result.Add(new EvaluatedItem(
                row.Id, row.Sku, row.Name, categoryName,
                row.Amount, activeOld, cost, targetPrice, basePrice,
                appliedDisc, ComputeMarkup(targetPrice, cost), ComputeMargin(targetPrice, cost),
                "apply", warning));
        }

        return result;
    }

    private static string NormalizeFloorMode(string? mode) =>
        mode?.Trim().ToLowerInvariant() switch
        {
            "margin" => "margin",
            "none" => "none",
            _ => "markup",
        };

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
