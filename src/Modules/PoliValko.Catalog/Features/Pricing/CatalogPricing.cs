using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.Catalog.Features.Pricing;

internal sealed class CatalogPricing(PoliValkoDbContext db, ISettingsStore settings, TimeProvider time) : ICatalogPricing
{
    public async Task<IReadOnlyDictionary<Guid, string>> NavkoloIdsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct) =>
        productIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NavkoloId, ct);

    public Task<SupplierAvailabilitySettings> GetSupplierAvailabilitySettingsAsync(CancellationToken ct) =>
        SupplierAvailability.LoadSettingsAsync(settings, ct);

    public async Task<IReadOnlyDictionary<Guid, ProductPricing>> GetAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        var visibleProducts = await CatalogVisibility.ProductsAsync(db, ct);
        return await LoadPricingAsync(visibleProducts, productIds, requireVisible: true, ct);
    }

    public Task<IReadOnlyDictionary<Guid, ProductPricing>> GetForConsoleAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct) =>
        LoadPricingAsync(db.Set<Product>().AsNoTracking().Where(p => !p.IsArchived), productIds, requireVisible: false, ct);

    private async Task<IReadOnlyDictionary<Guid, ProductPricing>> LoadPricingAsync(
        IQueryable<Product> scope,
        IReadOnlyCollection<Guid> productIds,
        bool requireVisible,
        CancellationToken ct)
    {
        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, ProductPricing>();
        }

        var rows = await scope
            .AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.Slug,
                p.Sku,
                Codes = ProductIdentifiers.Resolve(p.Id, p.NavkoloId, p.SourceCode, p.Sku,
                    p.Attributes.Where(a => a.Name.Trim().ToLower() == "артикул dntrade" && a.Value.Trim() != "")
                        .OrderBy(a => a.SortOrder).ThenBy(a => a.Id)
                        .Select(a => a.Value).FirstOrDefault()),
                Name = p.DisplayName ?? p.Name,
                ImageUrl = p.Images.OrderBy(i => i.SortOrder).Select(i => i.Url).FirstOrDefault(),
                p.Price.Amount,
                OldPrice = p.Price.SaleUntil < StorefrontProduct.Today ? null : p.Price.OldAmount,
                Unit = p.Attributes.Where(a => a.Name.Trim().ToLower() == "одиниця виміру" || a.Name.Trim().ToLower() == "од. виміру" || a.Name.Trim().ToLower() == "unit")
                .OrderBy(a => a.SortOrder).ThenBy(a => a.Id).Select(a => a.Value).FirstOrDefault(),
                FreeStock = (p.IsBundle ? StorefrontProduct.BundleStock(p.Id) : p.Stock.Quantity - p.Stock.ReservedQuantity),
                AvailabilityMode = p.IsBundle && p.Stock.AvailabilityMode != ProductAvailabilityModes.ForceOutOfStock
                    ? ProductAvailabilityModes.WarehouseOnly : p.Stock.AvailabilityMode,
                p.DeliveryRestriction,
                p.IsBundle,
                p.IsVisible,
            })
            .ToListAsync(ct);

        if (rows.Count == 0)
        {
            return new Dictionary<Guid, ProductPricing>();
        }

        // A kit inherits the strictest rule of the items actually shipped.
        var bundleIds = rows.Where(r => r.IsBundle).Select(r => r.Id).ToArray();
        var parts = bundleIds.Length == 0 ? [] : await db.Database.SqlQuery<PartDelivery>($"""
            SELECT bp.bundle_id, p.delivery_restriction
            FROM catalog.bundle_parts bp JOIN catalog.products p ON p.id = bp.part_id
            WHERE bp.bundle_id = ANY({bundleIds}) AND p.delivery_restriction <> 'standard'
            """).ToListAsync(ct);
        var restrictions = parts.ToLookup(p => p.BundleId, p => p.DeliveryRestriction);

        var availabilitySettings = await SupplierAvailability.LoadSettingsAsync(settings, ct);
        var now = time.GetUtcNow();
        var supplierCheckIds = rows
            .Where(r => r.Amount > 0m
                && (!requireVisible || r.IsVisible)
                && (!ProductAvailabilityModes.IsValid(r.AvailabilityMode) || r.AvailabilityMode == ProductAvailabilityModes.Auto))
            .Select(r => r.Id)
            .ToArray();
        var summaries = await SupplierAvailability.LoadProductSummariesAsync(
            db,
            supplierCheckIds,
            availabilitySettings,
            now,
            ct);

        return rows.ToDictionary(
            r => r.Id,
            r =>
            {
                summaries.TryGetValue(r.Id, out var summary);
                var effective = SupplierAvailability.Evaluate(
                    r.Amount,
                    requireVisible ? r.IsVisible : true,
                    r.FreeStock,
                    r.AvailabilityMode,
                    availabilitySettings,
                    summary);
                return new ProductPricing(
                    r.Id,
                    r.Slug,
                    r.Sku,
                    r.Name,
                    r.ImageUrl,
                    r.Amount,
                    r.FreeStock,
                    r.IsVisible,
                    effective.OwnFreeQuantity,
                    effective.SupplierAvailableQuantity,
                    effective.InStock,
                    effective.DeliveryNote,
                    effective.AvailabilityMode, r.Codes.Code, r.Codes.Article, StorefrontProduct.ByMetre(r.Unit),
                    r.OldPrice > r.Amount ? r.OldPrice : null,
                    r.IsBundle ? DeliveryRestrictions.Strictest(restrictions[r.Id].Append(r.DeliveryRestriction)) : r.DeliveryRestriction);
            });
    }

    private sealed record PartDelivery(Guid BundleId, string DeliveryRestriction);
}
