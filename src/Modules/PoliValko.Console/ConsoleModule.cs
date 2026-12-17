using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Console.Features.Analytics;
using PoliValko.Console.Features.Dashboard;
using PoliValko.Console.Features.Accounting;
using PoliValko.Console.Features.Integration;
using PoliValko.Console.Features.Media;
using PoliValko.Console.Features.Pos;
using PoliValko.Console.Features.PriceBenchmarks;
using PoliValko.Console.Features.PriceBenchmarks.Parsing;
using PoliValko.Console.Features.Reports;
using PoliValko.Console.Features.Search;
using PoliValko.Console.Features.Settings;
using PoliValko.Console.Features.Summary;
using PoliValko.Console.Persistence.PriceBenchmarks;
using PoliValko.Infrastructure;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console;

public static class ConsoleModule
{
    public static void MapConsoleAccountingEndpoints(this RouteGroupBuilder console)
    {
        AccountingRegisters.MapAccountingRegisters(console);
        PosEndpoints.Map(console);
    }

    public static IServiceCollection AddConsoleModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMemoryCache().AddSingleton<ProductAnalyticsSourceCache>();
        services.AddScoped<PoliValko.Ordering.Contracts.IWaybillRegistry>(sp => sp.GetRequiredService<BusinessAnalyticsClient>());
        services.AddHttpClient<BusinessAnalyticsClient>(http =>
        {
            if (Uri.TryCreate(configuration["BusinessAnalytics:BaseUrl"], UriKind.Absolute, out var uri) &&
                (uri.Scheme == "https" || uri.Scheme == "http"))
                http.BaseAddress = uri;
            var authSecret = (configuration["BusinessAnalytics:AuthSecret"] ?? configuration["BUSINESS_ANALYTICS_AUTH_SECRET"])?.Trim();
            if (!string.IsNullOrEmpty(authSecret))
                http.DefaultRequestHeaders.TryAddWithoutValidation("X-Internal-Auth", authSecret);
            http.Timeout = TimeSpan.FromSeconds(180);
            http.MaxResponseContentBufferSize = 8 * 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        });
        services.AddHttpClient<ProductAnalyticsClient>(http =>
        {
            var authSecret = (configuration["ProductAnalytics:AuthSecret"] ?? configuration["PRODUCT_ANALYTICS_AUTH_SECRET"])?.Trim();
            if (!string.IsNullOrEmpty(authSecret))
                http.DefaultRequestHeaders.TryAddWithoutValidation("X-Internal-Auth", authSecret);
            http.Timeout = TimeSpan.FromSeconds(20);
            http.MaxResponseContentBufferSize = 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
        });
        services.AddModelConfigurator<PriceBenchmarksModelConfigurator>();
        services.AddSingleton<SafePriceHttpFetcher>();
        services.AddSingleton<HtmlOfferParser>();
        services.AddSingleton<CatalogFeedParser>();
        services.AddSingleton<SmartProductMatcher>();
        services.AddScoped<IPriceBenchmarkParserService, DefaultPriceBenchmarkParserService>();
        return services;
    }

    public static RouteGroupBuilder MapConsoleSummaryEndpoints(this RouteGroupBuilder console)
    {
        console.MapGroup("/summary").WithTags("Console").RequireStaff(PermissionKeys.DashboardView)
            .MapGet(string.Empty, GetConsoleSummary.HandleAsync)
            .WithName("ConsoleSummary")
            .WithSummary("Нові замовлення, очікують оплати чи підтвердження, заявки, повернення, збої інтеграцій");
        return console;
    }

    public static RouteGroupBuilder MapConsoleDashboardEndpoints(this RouteGroupBuilder console)
    {
        console.MapGroup("/dashboard").WithTags("Console").RequireStaff(PermissionKeys.DashboardView)
            .MapGet(string.Empty, GetConsoleDashboard.HandleAsync)
            .AddEndpointFilter(BusinessAnalyticsClient.RequireSupplierAccess)
            .WithName("ConsoleDashboard")
            .WithSummary("Виручка, замовлення, середній чек і покупці за 7, 30 чи 90 днів із порівнянням, динаміка по днях, топ товарів, залишки");
        return console;
    }

    public static RouteGroupBuilder MapConsoleReportEndpoints(this RouteGroupBuilder console)
    {
        console.MapGroup("/reports").WithTags("Console").RequireStaff(PermissionKeys.DashboardView)
            .MapGet("/sales", GetSalesReport.HandleAsync)
            .AddEndpointFilter(BusinessAnalyticsClient.RequireSupplierAccess)
            .WithName("ConsoleSalesReport")
            .WithSummary("Звіт продажів за день, сьогодні, вчора, тиждень або довільний період із порівнянням, розбивкою по днях/годинах, каналах, оплатах і топ товарах");
        return console;
    }

    public static RouteGroupBuilder MapConsoleProductAnalyticsEndpoints(this RouteGroupBuilder console)
    {
        BusinessAnalyticsClient.Map(console);
        console.MapGroup("/product-analytics").WithTags("Console").RequireStaff(PermissionKeys.ProductAnalyticsView)
            .MapGet(string.Empty, GetProductAnalytics.HandleAsync)
            .AddEndpointFilter(BusinessAnalyticsClient.RequireSupplierAccess)
            .WithName("ConsoleProductAnalytics")
            .WithSummary("Попит, оборот, повернення, сезонність, прогноз попиту та покриття запасом за товарами")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return console;
    }

    public static RouteGroupBuilder MapConsoleSearchEndpoints(this RouteGroupBuilder console)
    {
        console.MapGroup("/search").WithTags("Console").RequireStaff()
            .MapGet(string.Empty, SearchConsole.HandleAsync)
            .WithName("ConsoleSearch")
            .WithSummary("Пошук по замовленнях (номер, телефон, ім'я покупця), товарах (назва, артикул) і покупцях (ім'я, телефон); від 2 символів");
        return console;
    }

    public static RouteGroupBuilder MapConsoleIntegrationEndpoints(this RouteGroupBuilder console) =>
        IntegrationEndpoints.Map(console);

    public static RouteGroupBuilder MapConsolePriceBenchmarkEndpoints(this RouteGroupBuilder console) =>
        PriceBenchmarkEndpoints.Map(console);

    public static RouteGroupBuilder MapConsoleMediaEndpoints(this RouteGroupBuilder console)
    {
        console.MapGroup("/media").WithTags("Console").RequireStaff(
                PermissionKeys.SiteHomeManage,
                PermissionKeys.SiteContentManage,
                PermissionKeys.CategoriesManage,
                PermissionKeys.BrandsManage)
            .MapPost("/images", UploadContentImage.HandleAsync)
            .DisableAntiforgery()
            .WithName("ConsoleUploadContentImage")
            .WithSummary("Завантаження фото для банерів, сторінок, категорій і брендів (JPEG, PNG або WebP, до 10 МБ); повертає адресу");
        return console;
    }

    public static RouteGroupBuilder MapConsolePaymentSettingsEndpoints(this RouteGroupBuilder console)
    {
        console.MapGroup("/settings/payments").WithTags("Console").RequireStaff(PermissionKeys.IntegrationStatusView)
            .MapGet(string.Empty, GetPaymentSettings.HandleAsync)
            .WithName("ConsoleGetPaymentSettings")
            .WithSummary("Оплата й чеки лише для перегляду: платіжний провайдер і режим, остання звірка, ПРРО і коли видається чек");
        PosTerminalsEndpoints.Map(console);
        return console;
    }
}
