using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.Catalog.Features.Storefront;

/// <param name="DeliveryNote">Optional lead-time hint when fulfilled via supplier or order-to-stock.</param>
public sealed record ProductAvailabilityDto(Guid ProductId, bool InStock, string? DeliveryNote = null);

/// <summary>
/// What can be bought right now, for the products a page shows. Pages are cached (the CDN keeps a copy for minutes),
/// so the browser asks this after loading and shows the live answer without exposing internal stock quantities.
/// </summary>
internal static class GetAvailability
{
    public const int MaxProducts = 100;

    private sealed record StockRow(Guid Id, decimal Amount, decimal Free, string AvailabilityMode);

    public static async Task<Results<Ok<List<ProductAvailabilityDto>>, ValidationProblem>> HandleAsync(
        string? ids,
        HttpResponse response,
        PoliValkoDbContext db,
        ISettingsStore settings,
        TimeProvider time,
        CancellationToken ct)
    {
        var parsed = new List<Guid>();
        foreach (var part in (ids ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Guid.TryParse(part, out var id))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["ids"] = ["Ідентифікатори товарів через кому."] });
            }

            parsed.Add(id);
        }

        var wanted = parsed.Distinct().ToArray();
        if (wanted.Length > MaxProducts)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["ids"] = [$"Не більше {MaxProducts} товарів."] });
        }

        response.Headers.CacheControl = "no-store";
        if (wanted.Length == 0) return TypedResults.Ok(new List<ProductAvailabilityDto>());

        // A visible leaf must reach a visible root. UNION also terminates a malformed cycle.
        // Only follow the requested paths, using a primary-key lookup for each parent.
        var rows = await db.Database.SqlQuery<StockRow>($"""
            WITH RECURSIVE requested AS (
                SELECT id, category_id, is_bundle FROM catalog.products
                WHERE id = ANY({wanted}) AND is_visible AND NOT is_archived
            ), ancestors(leaf, id) AS (
                SELECT DISTINCT category_id, category_id FROM requested
                UNION
                SELECT a.leaf, c.parent_id
                FROM ancestors a
                CROSS JOIN LATERAL (
                    SELECT parent_id FROM catalog.categories WHERE id = a.id AND is_visible LIMIT 1
                ) c
            )
            SELECT p.id, pp.amount,
                CASE WHEN p.is_bundle THEN catalog.bundle_stock(p.id) ELSE s.quantity - s.reserved_quantity END AS free,
                CASE WHEN p.is_bundle AND s.availability_mode <> 'force_out_of_stock' THEN 'warehouse_only'
                     ELSE s.availability_mode END AS availability_mode
            FROM requested p
            JOIN catalog.product_prices pp ON pp.product_id = p.id
            JOIN catalog.product_stock s ON s.product_id = p.id
            WHERE EXISTS (SELECT 1 FROM ancestors a WHERE a.leaf = p.category_id AND a.id IS NULL)
            """).ToListAsync(ct);

        var checkIds = rows
            .Where(r => SupplierAvailability.NeedsStorefrontSupplierSummary(r.Amount, true, r.Free, r.AvailabilityMode))
            .Select(r => r.Id)
            .ToArray();
        if (checkIds.Length == 0)
        {
            return TypedResults.Ok(rows.Select(r => new ProductAvailabilityDto(
                r.Id, ProductListing.IsPurchasable(r.Free, r.Amount, r.AvailabilityMode))).ToList());
        }

        var availabilitySettings = await SupplierAvailability.LoadSettingsAsync(settings, ct);
        var summaries = await SupplierAvailability.LoadProductSummariesAsync(
            db,
            checkIds,
            availabilitySettings,
            time.GetUtcNow(),
            ct);

        return TypedResults.Ok(rows
            .Select(r =>
            {
                summaries.TryGetValue(r.Id, out var summary);
                var effective = SupplierAvailability.Evaluate(
                    r.Amount,
                    isVisible: true,
                    r.Free,
                    r.AvailabilityMode,
                    availabilitySettings,
                    summary);
                return new ProductAvailabilityDto(r.Id, effective.InStock, effective.DeliveryNote);
            })
            .ToList());
    }
}
