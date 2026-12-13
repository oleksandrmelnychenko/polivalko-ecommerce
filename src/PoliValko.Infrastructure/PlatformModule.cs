using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Idempotency;
using PoliValko.Infrastructure.Media;
using PoliValko.Infrastructure.Organic;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Sync;
using PoliValko.Infrastructure.Text;

namespace PoliValko.Infrastructure;

public static class PlatformModule
{
    public const string ConnectionStringName = "PoliValko";

    public static IServiceCollection AddPlatform(this IServiceCollection services)
    {
        services.AddDbContext<PoliValkoDbContext>((provider, options) =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException($"Не задано рядок підключення ConnectionStrings:{ConnectionStringName}.");

            options
                .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schemas.Integration))
                .UseSnakeCaseNamingConvention();
        });

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IOutbox, EfOutbox>();
        services.AddScoped<OutboxProcessor>();
        services.AddOptions<OutboxOptions>().BindConfiguration("Outbox");
        services.AddOptions<SyncOptions>().BindConfiguration("Sync");
        services.AddOptions<MediaOptions>().BindConfiguration("Media");
        services.AddOptions<SiteOptions>().BindConfiguration("Site");
        services.AddHttpContextAccessor();
        services.AddScoped<ISyncJournal, SyncJournal>();
        services.AddScoped<IAuditLog, EfAuditLog>();
        services.AddSingleton<IMediaStorage, LocalMediaStorage>();
        services.AddSingleton<IRichTextSanitizer, RichTextSanitizer>();
        services.AddSingleton<SettingsCache>();
        services.AddScoped<ISettingsStore, SettingsStore>();
        services.AddOptions<StorefrontOptions>().BindConfiguration("Web");
        services.AddHttpClient<IStorefrontCache, StorefrontCache>(client => client.Timeout = TimeSpan.FromSeconds(5));
        services.AddHostedService<UnifiedLedgerBackfillService>();
        return services;
    }

    public static IServiceCollection AddPlatformJobs(this IServiceCollection services)
    {
        services.AddHostedService<OutboxDispatcherService>();
        services.AddHostedService<IdempotencyCleanupService>();
        OrganicWorker.Register(services);
        return services;
    }

    public static IServiceCollection AddModelConfigurator<TConfigurator>(this IServiceCollection services)
        where TConfigurator : class, IModelConfigurator =>
        services.AddSingleton<IModelConfigurator, TConfigurator>();

    public static IServiceCollection AddOutboxHandler<TMessage, THandler>(this IServiceCollection services)
        where TMessage : IOutboxMessage
        where THandler : class, IOutboxHandler<TMessage>
    {
        services.AddScoped<IOutboxHandler<TMessage>, THandler>();
        services.Configure<OutboxHandlerRegistry>(registry => registry.Register<TMessage>());
        return services;
    }
}
