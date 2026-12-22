using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Import;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Console.Promotions;

// Only explicit, dated bulk discounts create entries. Never infer a restore price from legacy sales.
// The inventory lock serializes changes to this schedule and to the corresponding prices.
internal sealed class BulkDiscountExpiry(
    PoliValkoDbContext db,
    ISettingsStore settings,
    ICatalogReservations reservations,
    IAuditLog audit,
    IOutbox outbox,
    TimeProvider time)
{
    private const string ScheduleKey = "catalog.bulk-discount-expiry.v1";
    private sealed record Entry(decimal Amount, decimal RestorePrice, DateOnly Until, DateTimeOffset SetAt);

    private async Task<Dictionary<Guid, Entry>> LoadAsync(CancellationToken ct) =>
        await settings.GetAsync<Dictionary<Guid, Entry>>(ScheduleKey, ct, useCache: false) ?? [];

    public static async Task LockProductsAsync(
        PoliValkoDbContext db, ICatalogReservations reservations, Guid[] ids, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"navkolo.inventory-sync"}, 0))", ct);
        await reservations.LockAsync(ids, ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.products WHERE id = ANY({ids}) ORDER BY id FOR UPDATE", ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.product_prices WHERE product_id = ANY({ids}) ORDER BY product_id FOR UPDATE", ct);
    }

    public async Task RecordAsync(IEnumerable<ProductPrice> changed, CancellationToken ct)
    {
        var schedule = await LoadAsync(ct);
        var dirty = false;
        foreach (var price in changed)
        {
            if (price.SaleUntil is { } until && price.OldAmount is { } restore && restore > price.Amount)
            {
                // PostgreSQL timestamps have microsecond precision.
                var setAt = price.UpdatedAt.AddTicks(-(price.UpdatedAt.Ticks % 10));
                schedule[price.ProductId] = new Entry(price.Amount, restore, until, setAt);
                dirty = true;
            }
            else
            {
                dirty |= schedule.Remove(price.ProductId);
            }
        }

        if (dirty) await settings.SaveAsync(ScheduleKey, schedule, "catalog.bulk-discount", ct);
    }

    public async Task<int> ExpireAsync(DateOnly today, CancellationToken ct)
    {
        var pending = await LoadAsync(ct);
        var ids = pending.Where(x => x.Value.Until < today).Select(x => x.Key).ToArray();
        if (ids.Length == 0) return 0;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockProductsAsync(db, reservations, ids, ct);
        var schedule = await LoadAsync(ct);
        var products = await db.Set<Product>().Include(p => p.Price)
            .Where(p => ids.Contains(p.Id) && !p.IsArchived).ToDictionaryAsync(p => p.Id, ct);

        var now = time.GetUtcNow();
        var restored = 0;
        var processed = 0;
        foreach (var id in ids)
        {
            if (!schedule.TryGetValue(id, out var entry) || entry.Until >= today) continue;
            schedule.Remove(id);
            processed++;
            if (!products.TryGetValue(id, out var product) || product.Price is not { } price
                || price.Amount != entry.Amount || price.OldAmount != entry.RestorePrice
                || price.SaleUntil != entry.Until || price.UpdatedAt != entry.SetAt) continue;

            ProductFieldWriter.SetPrice(product, entry.RestorePrice, null, now);
            restored++;
        }

        if (processed > 0)
        {
            ProductFieldWriter.AuditPrices(db, audit, "catalog.price_expired");
            audit.Record("catalog.bulk_discount_expired", "Product", null, new { restored, skipped = processed - restored });
            if (restored > 0) outbox.Enqueue(new StockAvailabilityChanged());
            await settings.SaveAsync(ScheduleKey, schedule, "catalog.bulk-discount-expiry", ct);
        }
        await transaction.CommitAsync(ct);
        return restored;
    }
}
