using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Sync;

namespace PoliValko.Catalog.Jobs;

internal sealed class SupplierOfferFreshnessJob(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<SupplierOfferFreshnessJob> logger)
    : ScheduledJobService(scopes, time, logger)
{
    protected override string Job => CatalogJobs.SupplierFreshness;

    protected override TimeSpan Interval(IServiceProvider services) => TimeSpan.FromMinutes(15);

    protected override bool IsEnabled(IServiceProvider services) => true;

    protected override async Task<SyncResult> RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<PoliValkoDbContext>();
        var settingsStore = services.GetRequiredService<ISettingsStore>();
        var outbox = services.GetRequiredService<IOutbox>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();

        var settings = await SupplierAvailability.LoadSettingsAsync(settingsStore, ct);
        if (!settings.Enabled)
        {
            return new SyncResult("Вітринна наявність постачальників вимкнена.", []);
        }

        var lastSuccessAt = await db.Set<SyncState>()
            .AsNoTracking()
            .Where(s => s.Job == Job)
            .Select(s => s.LastSuccessAt)
            .FirstOrDefaultAsync(ct);

        var since = lastSuccessAt ?? now.AddHours(-24);

        var expiredCount = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM accounting.supplier_offers o
            JOIN accounting.supplier_shop_settings ss ON ss.partner_id = o.partner_id
            JOIN accounting.partners pt ON pt.id = o.partner_id AND pt.merged_into IS NULL
            JOIN catalog.products p ON p.id = o.product_id AND NOT p.is_archived
            WHERE ss.shop_enabled = true
              AND ss.freshness_days IS NOT NULL
              AND NOT o.is_disabled
              AND o.stock_quantity > 0
              AND o.stock_quantity >= ss.min_stock_quantity
              AND (o.updated_at + make_interval(days => ss.freshness_days)) > {since}
              AND (o.updated_at + make_interval(days => ss.freshness_days)) <= {now}
            """).SingleAsync(ct);

        if (expiredCount > 0)
        {
            outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });
            await db.SaveChangesAsync(ct);
        }

        return new SyncResult($"Прострочених пропозицій постачальників за період: {expiredCount}.", []);
    }
}
