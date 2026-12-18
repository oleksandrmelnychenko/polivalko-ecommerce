using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Contracts;
using PoliValko.Customers.Contracts;
using PoliValko.Delivery.Contracts;
using PoliValko.Infrastructure;
using PoliValko.Ordering.Configuration;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Features.Account;
using PoliValko.Ordering.Features.Console.Customers;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.Ordering.Features.Console.Refunds;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Export;
using PoliValko.Ordering.Features.Notifications;
using PoliValko.Ordering.Features.PaymentState;
using PoliValko.Ordering.Features.Receipts;
using PoliValko.Ordering.Features.Reporting;
using PoliValko.Ordering.Features.Shop;
using PoliValko.Ordering.Persistence;

namespace PoliValko.Ordering;

public static class OrderingModule
{
    public static IServiceCollection AddOrderingModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient<NovaWaybillClient>(http =>
        {
            http.BaseAddress = new Uri("https://api.novaposhta.ua/v2.0/json/");
            http.Timeout = TimeSpan.FromSeconds(20);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient(nameof(SendMetaPurchase), client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.Configure<SellerOptions>(configuration.GetSection("Seller"));
        services.Configure<OrderingOptions>(configuration.GetSection("Ordering"));
        return services
            .AddSingleton<Features.Activity.ShopActivityHub>()
            .AddModelConfigurator<OrderingModelConfigurator>()
            .AddScoped<CheckoutCalculator>()
            .AddScoped<IDeliveryCheckout, DeliveryCheckout>()
            .AddScoped<IOrderPayments, OrderPayments>()
            .AddScoped<IOrderReceiptSource, OrderReceiptSource>()
            .AddScoped<IOrderExportSource, OrderExportSource>()
            .AddScoped<IOrderStateSync, Features.Synchronization.OrderStateSync>()
            .AddScoped<IExternalOrderSyncStatus, Features.Cancellation.ConfigurationOrderSyncStatus>()
            .AddScoped<IOrderReporting, OrderReporting>()
            .AddScoped<IProductSalesSource, ProductSalesSource>()
            .AddScoped<IWebsiteProductSales, WebsiteProductSales>()
            .AddScoped<ICustomerEmailConfirmedHandler, LinkGuestOrders>()
            .AddScoped<ICustomerOrderHistory, CustomerOrderHistory>()
            .AddOutboxHandler<MetaPurchase, SendMetaPurchase>()
            .AddOutboxHandler<OrderPlaced, NotifyManagerOnOrderPlaced>()
            .AddOutboxHandler<PaymentSucceeded, NotifyManagerOnPaymentSucceeded>()
            .AddOutboxHandler<OrderPaidAfterCancel, NotifyManagerOnOrderPaidAfterCancel>();
    }

    public static IServiceCollection AddOrderingJobs(this IServiceCollection services) =>
        services.AddHostedService<Jobs.UnpaidOrderExpiryJob>();

    public static IServiceCollection AddOrderingHttp(this IServiceCollection services) => services
        .AddScoped<NovaSettings>()
        .AddScoped<INovaRegistryKey>(sp => sp.GetRequiredService<NovaSettings>())
        .AddHostedService<NovaSenderCheck>()
        .AddScoped<OrderWriter>()
        .AddScoped<OrderMail>()
        .AddScoped<Features.Cart.ServerCartStore>();

    public static IEndpointRouteBuilder MapCheckoutEndpoints(this IEndpointRouteBuilder api) =>
        CheckoutEndpoints.Map(api);

    public static RouteGroupBuilder MapConsoleOrderEndpoints(this RouteGroupBuilder console)
    {
        BankTransferSettingsStore.Map(console);
        return ConsoleOrderEndpoints.Map(console);
    }

    public static RouteGroupBuilder MapConsoleCustomerEndpoints(this RouteGroupBuilder console) =>
        ConsoleCustomerEndpoints.Map(console);

    public static RouteGroupBuilder MapConsoleRefundEndpoints(this RouteGroupBuilder console) =>
        ConsoleRefundEndpoints.Map(console);

    public static RouteGroupBuilder MapConsoleShopSettingsEndpoints(this RouteGroupBuilder console) =>
        ShopSettingsEndpoints.Map(console);

    public static IEndpointRouteBuilder MapAccountOrderEndpoints(this IEndpointRouteBuilder api) =>
        AccountOrderEndpoints.Map(api);
}
