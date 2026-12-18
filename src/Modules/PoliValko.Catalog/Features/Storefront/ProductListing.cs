using System.Linq.Expressions;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Storefront;

internal static class ProductListing
{
    internal sealed record ListItemRow(
        Guid Id,
        Guid CategoryId,
        string Slug,
        string Sku,
        string Name,
        string? Brand,
        decimal Amount,
        decimal? OldAmount,
        decimal Quantity,
        string AvailabilityMode,
        bool IsVisible,
        string? ImageUrl,
        DateTimeOffset CreatedAt,
        ProductIdentifiers Codes, string? Unit = null);

    /// <summary>
    /// «В наявності» на вітрині з урахуванням режиму товару та активних прайсів постачальників.
    /// </summary>
    public static Expression<Func<Product, bool>> PurchasableFor(Guid[] supplierEligibleIds) =>
        p => p.Price.Amount > 0
             && p.Stock.AvailabilityMode != ProductAvailabilityModes.ForceOutOfStock
             && (!p.IsBundle && p.Stock.AvailabilityMode == ProductAvailabilityModes.ForceInStock
                 || ((p.IsBundle ? StorefrontProduct.BundleStock(p.Id) : p.Stock.Quantity - p.Stock.ReservedQuantity)) >= 1
                 || (!p.IsBundle && p.Stock.AvailabilityMode == ProductAvailabilityModes.Auto && supplierEligibleIds.Contains(p.Id)));

    public static readonly Expression<Func<Product, bool>> Purchasable = PurchasableFor([]);

    public static bool IsPurchasable(decimal quantity, decimal amount, string? availabilityMode = null, bool hasSupplierOffer = false)
    {
        if (amount <= 0) return false;
        var mode = ProductAvailabilityModes.IsValid(availabilityMode) ? availabilityMode! : ProductAvailabilityModes.Auto;
        return mode switch
        {
            ProductAvailabilityModes.ForceOutOfStock => false,
            ProductAvailabilityModes.WarehouseOnly => quantity >= 1,
            ProductAvailabilityModes.ForceInStock => true,
            _ => quantity >= 1 || hasSupplierOffer,
        };
    }

    public static IQueryable<ListItemRow> ListItems(IQueryable<Product> products) =>
        products.Select(p => new ListItemRow(
            p.Id,
            p.CategoryId,
            p.Slug,
            p.Sku,
            p.DisplayName != null && p.DisplayName.Trim() != "" ? p.DisplayName : p.Name,
            p.Brand,
            p.Price.Amount,
            p.Price.SaleUntil < StorefrontProduct.Today ? null : p.Price.OldAmount,
            ((p.IsBundle ? StorefrontProduct.BundleStock(p.Id) : p.Stock.Quantity - p.Stock.ReservedQuantity)),
            p.IsBundle && p.Stock.AvailabilityMode != ProductAvailabilityModes.ForceOutOfStock
                    ? ProductAvailabilityModes.WarehouseOnly : p.Stock.AvailabilityMode,
            p.IsVisible,
            p.Images.OrderBy(i => i.SortOrder).Select(i => i.Url).FirstOrDefault(),
            p.CreatedAt,
            ProductIdentifiers.Resolve(p.Id, p.NavkoloId, p.SourceCode, p.Sku,
                p.Attributes.Where(a => a.Name.Trim().ToLower() == "артикул dntrade" && a.Value.Trim() != "")
                    .OrderBy(a => a.SortOrder).ThenBy(a => a.Id)
                    .Select(a => a.Value).FirstOrDefault()),
            p.Attributes.Where(a => a.Name.Trim().ToLower() == "одиниця виміру" || a.Name.Trim().ToLower() == "од. виміру" || a.Name.Trim().ToLower() == "unit")
                .OrderBy(a => a.SortOrder).ThenBy(a => a.Id).Select(a => a.Value).FirstOrDefault()));

    /// <param name="visibleProducts">
    /// The visible catalog the caller already has (<see cref="CatalogVisibility.Products"/>): the pack sizes of a card
    /// count only visible products, and loading the tree again here would cost another round trip.
    /// </param>
    public static async Task<List<ProductListItemDto>> ToListItemsAsync(
        PoliValkoDbContext db,
        IQueryable<Product> visibleProducts,
        IReadOnlyList<ListItemRow> rows,
        TimeProvider time,
        CancellationToken ct,
        SupplierAvailabilitySettings? supplierSettings = null,
        IReadOnlyDictionary<Guid, ProductSupplierSummary>? preloadedSummaries = null)
    {
        if (rows.Count == 0) return [];
        var now = time.GetUtcNow();
        var ids = rows.Select(r => r.Id).ToList();
        var settings = supplierSettings ?? await SupplierAvailability.LoadSettingsAsync(db, ct);
        IReadOnlyDictionary<Guid, ProductSupplierSummary> summaries;
        if (preloadedSummaries is not null)
        {
            summaries = preloadedSummaries;
        }
        else
        {
            var checkIds = rows
                .Where(r => SupplierAvailability.NeedsStorefrontSupplierSummary(r.Amount, r.IsVisible, r.Quantity, r.AvailabilityMode))
                .Select(r => r.Id)
                .ToArray();
            summaries = await SupplierAvailability.LoadProductSummariesAsync(db, checkIds, settings, now, ct);
        }
        var labels = await ProductLabelSet.LoadAsync(db, ids, now, ct);
        var sizes = await PackGroups.SizesAsync(visibleProducts, ids, ct);
        return rows.Select(r =>
        {
            summaries.TryGetValue(r.Id, out var summary);
            var effective = SupplierAvailability.Evaluate(
                r.Amount,
                r.IsVisible,
                r.Quantity,
                r.AvailabilityMode,
                settings,
                summary);
            return ToListItem(r, labels, sizes.GetValueOrDefault(r.Id), effective.InStock, effective.DeliveryNote);
        }).ToList();
    }

    public static ProductListItemDto ToListItem(
        ListItemRow r,
        ProductLabelSet labels,
        (int Count, decimal? PriceFrom, IReadOnlyList<Guid>? PackIds) sizes = default,
        bool? inStock = null,
        string? deliveryNote = null) => new(
        r.Id,
        r.CategoryId,
        r.Slug,
        r.Codes.Article ?? string.Empty,
        r.Name,
        r.Brand,
        MoneyDto.Hryvnia(r.Amount),
        OldPrice(r.Amount, r.OldAmount),
        inStock ?? IsPurchasable(r.Quantity, r.Amount, r.AvailabilityMode),
        r.ImageUrl,
        Badges(labels.For(r.Id, r.Amount, r.OldAmount, r.CreatedAt)),
        sizes.Count,
        sizes.PriceFrom is { } from ? MoneyDto.Hryvnia(from) : null,
        deliveryNote,
        sizes.PackIds, r.Codes.Code, r.Codes.Article, StorefrontProduct.ByMetre(r.Unit));

    public static IReadOnlyList<ProductLabelBadgeDto> Badges(IReadOnlyList<ProductLabel> labels) =>
        labels.Select(l => new ProductLabelBadgeDto(l.Name, l.Tone, l.Kind)).ToList();

    public static MoneyDto? OldPrice(decimal amount, decimal? oldAmount) =>
        oldAmount is { } old && old > amount ? MoneyDto.Hryvnia(old) : null;
}
