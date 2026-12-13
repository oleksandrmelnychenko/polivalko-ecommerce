using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Storefront;

namespace PoliValko.Catalog.Features.Pricing;

internal sealed class InvalidateStockAvailability(IStorefrontCache cache) : IOutboxHandler<StockAvailabilityChanged>
{
    // An order changes only what can be bought: the storefront refreshes that data in the background (the "stock"
    // tag is not expired at once), and the category tree, brand pages and the rest of the catalog stay. Checkout
    // checks the stock itself, so a listing a moment behind cannot sell what is gone. Price/stock feeds expire
    // product and collection pages. A full import also expires the catalog tree.
    public async Task HandleAsync(StockAvailabilityChanged message, CancellationToken cancellationToken)
    {
        using (StorefrontCacheScope.RequireDelivery())
        {
            await cache.InvalidateAsync(
                message switch
                {
                    { OrdersOnly: true } => [StorefrontTags.Stock],
                    { PriceStockOnly: true } => [StorefrontTags.Products, StorefrontTags.Collections],
                    _ => [StorefrontTags.Products, StorefrontTags.Catalog, StorefrontTags.Collections],
                },
                cancellationToken);
        }
    }
}
