using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Configuration;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Features.Console;
using PoliValko.Catalog.Features.Console.Promotions;
using PoliValko.Catalog.Features.Favorites;
using PoliValko.Catalog.Features.Import;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Catalog.Features.Reporting;
using PoliValko.Catalog.Features.Storefront;
using PoliValko.Catalog.Jobs;
using PoliValko.Catalog.Persistence;
using PoliValko.Customers.Contracts;
using PoliValko.Infrastructure;
using PoliValko.Infrastructure.Media;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog;

public static class CatalogModule
{
    public static IServiceCollection AddCatalogModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<CatalogOptions>().BindConfiguration("Catalog");
        services.AddHttpClient<ProductPhotoStorage>(client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        return services
            .AddMemoryCache()
            .AddSingleton<SeasonalMerchandising>()
            .AddSingleton<CatalogSearchIndex>()
            .AddModelConfigurator<CatalogModelConfigurator>()
            .AddScoped<BulkDiscountExpiry>()
            .AddScoped<ICatalogPricing, CatalogPricing>()
            .AddScoped<ICatalogReservations, CatalogReservations>()
            .AddScoped<ICatalogWarehouseSource, CatalogWarehouseSource>()
            .AddOutboxHandler<StockAvailabilityChanged, InvalidateStockAvailability>()
            .AddScoped<ICatalogImporter, CatalogImporter>()
            .AddScoped<ICatalogReporting, CatalogReporting>()
            .AddScoped<ICatalogBenchmarkProducts, CatalogBenchmarkProducts>()
            .AddSingleton<ICatalogDemoFeed, CatalogDemoFeed>()
            .AddScoped<ICatalogFreshness, AlwaysFreshCatalog>()
            .AddScoped<ICustomerFavoritesCounter, CustomerFavoritesCounter>();
    }

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder api) =>
        CatalogEndpoints.Map(api);

    public static IServiceCollection AddStorefrontSearchWarmup(this IServiceCollection services) =>
        services.AddHostedService<StorefrontSearchWarmup>().AddHostedService<StorefrontSearchRefresh>();

    public static IServiceCollection AddCatalogJobs(this IServiceCollection services) =>
        services.AddHostedService<SupplierOfferFreshnessJob>().AddHostedService<BulkDiscountExpiryJob>();

    public static RouteGroupBuilder MapConsoleCatalogEndpoints(this RouteGroupBuilder console) =>
        ConsoleCatalogEndpoints.Map(console);

    public static IEndpointRouteBuilder MapAccountFavoriteEndpoints(this IEndpointRouteBuilder api) =>
        FavoriteEndpoints.Map(api);

    public static Task SeedDemoDataAsync(IServiceProvider services, CancellationToken ct = default) =>
        CatalogDemoData.SeedAsync(services.GetRequiredService<PoliValkoDbContext>(), services.GetRequiredService<TimeProvider>(), ct);

    public static Task SyncDictionariesAsync(IServiceProvider services, CancellationToken ct = default) =>
        CatalogDictionarySync.SyncAsync(services.GetRequiredService<PoliValkoDbContext>(), ct);
}
