using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Storefront;

internal static class GetMerchantFeed
{
    public static async Task<Ok<List<MerchantFeedItemDto>>> HandleAsync(
        PoliValkoDbContext db,
        ISettingsStore settings,
        TimeProvider time,
        CancellationToken ct)
    {
        var categories = (await CategoryQueries.LoadVisibleCategoriesAsync(db, ct)).ToDictionary(c => c.Id);
        var visibleProducts = CatalogVisibility.Products(db, categories.Keys.ToArray());
        var rows = await visibleProducts
            .AsNoTracking()
            .AsSplitQuery()
            // A shopping service takes a product only with a price and a photo. A sold-out one stays in the feed,
            // marked as such, so the listing keeps its history until the product is back.
            .Where(p => p.IsVisible && p.Price.Amount > 0 && p.Images.Any())
            .OrderBy(p => p.Slug)
            .Select(p => new
            {
                p.Id,
                p.Slug,
                p.Sku, p.NavkoloId, p.SourceCode,
                Name = p.DisplayName ?? p.Name,
                p.Brand,
                p.DescriptionHtml,
                p.CategoryId,
                p.Price.Amount,
                OldAmount = p.Price.SaleUntil < StorefrontProduct.Today ? null : p.Price.OldAmount,
                Quantity = (p.IsBundle ? StorefrontProduct.BundleStock(p.Id) : p.Stock.Quantity - p.Stock.ReservedQuantity),
                AvailabilityMode = p.IsBundle && p.Stock.AvailabilityMode != ProductAvailabilityModes.ForceOutOfStock
                    ? ProductAvailabilityModes.WarehouseOnly : p.Stock.AvailabilityMode,
                p.IsVisible,
                Images = p.Images.OrderBy(i => i.SortOrder).Select(i => i.Url).ToList(),
                Attributes = p.Attributes.OrderBy(a => a.SortOrder).Select(a => new ProductAttributeDto(a.Name, a.Value)).ToList(),
            })
            .ToListAsync(ct);

        var supplierSettings = await SupplierAvailability.LoadSettingsAsync(settings, ct);
        var checkIds = rows
            .Where(r => SupplierAvailability.NeedsStorefrontSupplierSummary(r.Amount, r.IsVisible, r.Quantity, r.AvailabilityMode))
            .Select(r => r.Id)
            .ToArray();
        var summaries = await SupplierAvailability.LoadProductSummariesAsync(
            db,
            checkIds,
            supplierSettings,
            time.GetUtcNow(),
            ct);

        var pathCache = new Dictionary<Guid, List<string>>(categories.Count);
        List<string> CachedPath(Guid categoryId)
        {
            if (!pathCache.TryGetValue(categoryId, out var path))
            {
                path = PathTo(categoryId, categories);
                pathCache[categoryId] = path;
            }

            return path;
        }

        return TypedResults.Ok(rows.Select(r =>
        {
            summaries.TryGetValue(r.Id, out var summary);
            var effective = SupplierAvailability.Evaluate(
                r.Amount,
                r.IsVisible,
                r.Quantity,
                r.AvailabilityMode,
                supplierSettings,
                summary);
            return new MerchantFeedItemDto(
                r.Id,
                r.Slug,
                r.Sku,
                r.Name,
                r.Brand,
                r.DescriptionHtml,
                MoneyDto.Hryvnia(r.Amount),
                ProductListing.OldPrice(r.Amount, r.OldAmount),
                effective.InStock,
                CachedPath(r.CategoryId),
                r.Images,
                r.Attributes,
                effective.DeliveryNote, ProductIdentifiers.Resolve(r.Id, r.NavkoloId, r.SourceCode, r.Sku, null).Code ?? r.Id.ToString());
        }).ToList());
    }

    /// <summary>Category names from the top department down to the product's own category.</summary>
    private static List<string> PathTo(Guid categoryId, Dictionary<Guid, Category> categories)
    {
        var path = new List<string>();
        // The depth limit only guards against a parent loop in the data.
        for (Guid? id = categoryId; id is { } current && path.Count < 16 && categories.TryGetValue(current, out var category); id = category.ParentId)
        {
            path.Insert(0, category.Name);
        }

        return path;
    }
}
