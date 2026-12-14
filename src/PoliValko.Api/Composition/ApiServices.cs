using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using PoliValko.Console;
using PoliValko.Catalog;
using PoliValko.Content;
using PoliValko.Customers;
using PoliValko.Delivery;
using PoliValko.Fiscal;
using PoliValko.Identity;
using PoliValko.Infrastructure;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security.DataProtection;
using PoliValko.Infrastructure.Web;
using PoliValko.Navkolo;
using PoliValko.Notifications;
using PoliValko.Ordering;
using PoliValko.Payments;

namespace PoliValko.Api.Composition;

public static class ApiServices
{
    public static IServiceCollection AddPoliValkoApi(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services
            .AddProtectedKeyRing(configuration, environment)
            .AddPlatform()
            .AddCatalogModule(configuration)
            .AddContentModule(configuration)
            .AddDeliveryModule(configuration)
            .AddOrderingModule(configuration)
            .AddOrderingHttp()
            .AddPaymentsModule(configuration)
            .AddFiscalModule(configuration)
            .AddStoreShiftDiagnostics()
            .AddNavkoloModule(configuration)
            .AddIdentityModule(configuration)
            .AddNotificationsModule(configuration)
            .AddConsoleModule(configuration)
            .AddCustomersModule(configuration);

        if (configuration.GetValue<bool>("Catalog:WarmStorefrontSearch"))
        {
            services.AddStorefrontSearchWarmup();
        }

        services.AddApiProblemDetails();
        services.AddApiRateLimiting();
        services.AddApiCors(configuration);
        services.PostConfigure<ForwardedHeadersOptions>(options =>
        {
            var configured = configuration["ForwardedHeaders:KnownNetworks"];
            if (!string.IsNullOrWhiteSpace(configured))
            {
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
                foreach (var cidr in configured.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (System.Net.IPNetwork.TryParse(cidr, out var network))
                    {
                        options.KnownIPNetworks.Add(network);
                    }
                }
            }
            else if (options.KnownIPNetworks.Count == 0 && options.KnownProxies.Count == 0)
            {
                // ASPNETCORE_FORWARDEDHEADERS_ENABLED=true clears KnownIPNetworks/KnownProxies so any client
                // could spoof X-Forwarded-*. Restrict trusted proxies to loopback and private RFC1918 networks.
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("127.0.0.0/8"));
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("::1/128"));
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("10.0.0.0/8"));
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("172.16.0.0/12"));
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("192.168.0.0/16"));
            }
        });
        services.AddResponseCompression(options =>
        {
            // Keep HTTPS compression disabled at the API layer to mitigate BREACH on authenticated JSON/CSRF responses.
            options.EnableForHttps = false;
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/problem+json", "application/xml"]);
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });
        services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        });
        services.AddOpenApi("v1", options =>
        {
            options.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1;
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info ??= new();
                document.Info.Title = "Poli Valko API";
                document.Info.Version = "v1";
                document.Info.Description = "Спільний API інтернет-магазину Poli Valko для вебу та майбутніх мобільних застосунків.";
                return Task.CompletedTask;
            });
        });
        services.AddHealthChecks().AddDbContextCheck<PoliValkoDbContext>("database", tags: ["ready"]);
        return services;
    }
}
