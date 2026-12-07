using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Catalog.Persistence;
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

        var rows = await (await CatalogVisibility.ProductsAsync(db, ct))
            .Where(p => wanted.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.Price.Amount,
                p.IsVisible,
                Free = p.Stock.Quantity - p.Stock.ReservedQuantity,
                p.Stock.AvailabilityMode,
            })
            .ToListAsync(ct);

        if (rows.Count == 0) return TypedResults.Ok(new List<ProductAvailabilityDto>());

        var availabilitySettings = await SupplierAvailability.LoadSettingsAsync(settings, ct);
        var checkIds = rows
            .Where(r => SupplierAvailability.NeedsStorefrontSupplierSummary(r.Amount, r.IsVisible, r.Free, r.AvailabilityMode))
            .Select(r => r.Id)
            .ToArray();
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
                    r.IsVisible,
                    r.Free,
                    r.AvailabilityMode,
                    availabilitySettings,
                    summary);
                return new ProductAvailabilityDto(r.Id, effective.InStock, effective.DeliveryNote);
            })
            .ToList());
    }
}
