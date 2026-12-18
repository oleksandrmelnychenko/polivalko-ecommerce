using PoliValko.Catalog.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Catalog.Features.Pricing;

namespace PoliValko.Catalog.Features.Storefront;

internal static class GetSitemap
{
    internal static bool HasLongDescription(string? html) => SearchTextNormalizer.StripHtml(html).Trim().Length > 300;

    public static async Task<Ok<SitemapDto>> HandleAsync(PoliValkoDbContext db, ISettingsStore settings, TimeProvider time, CancellationToken ct)
    {
        var categories = await CategoryQueries.LoadVisibleCategoriesAsync(db, ct);
        var visibleProducts = CatalogVisibility.Products(db, categories.Select(c => c.Id).ToArray());
        var rows = await visibleProducts.AsNoTracking().Where(p => p.IsVisible)
            .OrderBy(p => p.Slug)
            .Select(p => new
            {
                p.Id, p.Slug, p.Price.Amount, AvailabilityMode = p.IsBundle && p.Stock.AvailabilityMode != ProductAvailabilityModes.ForceOutOfStock
                    ? ProductAvailabilityModes.WarehouseOnly : p.Stock.AvailabilityMode,
                Quantity = (p.IsBundle ? StorefrontProduct.BundleStock(p.Id) : p.Stock.Quantity - p.Stock.ReservedQuantity),
                Description = p.Images.Any() ? null : p.DescriptionHtml,
                HasPhoto = p.Images.Any(),
                Updated = p.UpdatedAt > p.Price.UpdatedAt ? p.UpdatedAt : p.Price.UpdatedAt,
            }).ToListAsync(ct);

        var supplierSettings = await SupplierAvailability.LoadSettingsAsync(settings, ct);
        var checkIds = rows.Where(r => !r.HasPhoto && SupplierAvailability.NeedsStorefrontSupplierSummary(
            r.Amount, true, r.Quantity, r.AvailabilityMode)).Select(r => r.Id).ToArray();
        var summaries = await SupplierAvailability.LoadProductSummariesAsync(db, checkIds, supplierSettings, time.GetUtcNow(), ct);
        var products = rows.Where(r => r.HasPhoto || (HasLongDescription(r.Description) &&
                SupplierAvailability.Evaluate(r.Amount, true, r.Quantity, r.AvailabilityMode, supplierSettings,
                    summaries.GetValueOrDefault(r.Id)).InStock))
            .Select(r => new SitemapEntryDto(r.Slug, r.Updated)).ToList();

        // A category page lists the visible products of the category and of everything under it, with or without a
        // photo, so it changed when the latest of them did. One date for every category would tell search engines
        // nothing; a category with no products at all keeps the catalog-wide date.
        var changes = await visibleProducts
            .AsNoTracking()
            .Where(p => p.IsVisible)
            .GroupBy(p => p.CategoryId)
            .Select(g => new { CategoryId = g.Key, Product = g.Max(p => p.UpdatedAt), Price = g.Max(p => p.Price.UpdatedAt) })
            .ToListAsync(ct);
        var changedIn = changes.ToDictionary(c => c.CategoryId, c => c.Product > c.Price ? c.Product : c.Price);
        var latest = changedIn.Count > 0 ? changedIn.Values.Max() : DateTimeOffset.UnixEpoch;
        var byParent = categories.ToLookup(c => c.ParentId);
        DateTimeOffset ChangedAt(Category category) => CategoryQueries.Descendants(category.Id, byParent).Prepend(category.Id)
            .Where(changedIn.ContainsKey).Select(id => changedIn[id]).DefaultIfEmpty(latest).Max();

        // A brand page lists every visible product of the brand, so it changed when the latest of them did.
        var brands = (await BrandPages.LoadAsync(db, visibleProducts, ct)).Select(b => new SitemapEntryDto(b.Brand.Slug, b.UpdatedAt)).ToList();

        return TypedResults.Ok(new SitemapDto(categories.Select(c => new SitemapEntryDto(c.Slug, ChangedAt(c))).ToList(), products, brands));
    }
}
