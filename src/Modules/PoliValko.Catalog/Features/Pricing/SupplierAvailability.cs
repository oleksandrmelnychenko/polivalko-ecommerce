using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.Catalog.Features.Pricing;

internal sealed record ProductSupplierSummary(int SupplierAvailableQuantity, int? MinLeadTimeDays);

internal sealed record EffectiveProductAvailability(
    int OwnFreeQuantity,
    int SupplierAvailableQuantity,
    bool InStock,
    string? DeliveryNote,
    string AvailabilityMode);

internal static class SupplierAvailability
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static volatile bool _hasGenerationTable;
    private static volatile CachedEligibleSummaries? _eligibleCache;

    private sealed record CachedEligibleSummaries(
        long Generation,
        bool DisallowUnprofitableOffers,
        long MinuteBucket,
        IReadOnlyDictionary<Guid, ProductSupplierSummary> Value,
        Guid[] Ids);

    public static async Task<SupplierAvailabilitySettings> LoadSettingsAsync(ISettingsStore settings, CancellationToken ct) =>
        Normalize(await settings.GetAsync<SupplierAvailabilitySettings>(SupplierAvailabilitySettings.SettingsKey, ct));

    public static async Task<SupplierAvailabilitySettings> LoadSettingsAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var json = await db.Set<PlatformSetting>()
            .AsNoTracking()
            .Where(s => s.Key == SupplierAvailabilitySettings.SettingsKey)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(ct);

        if (string.IsNullOrWhiteSpace(json))
        {
            return SupplierAvailabilitySettings.Default;
        }

        return Normalize(JsonSerializer.Deserialize<SupplierAvailabilitySettings>(json, JsonOptions));
    }

    public static SupplierAvailabilitySettings Normalize(SupplierAvailabilitySettings? saved)
    {
        if (saved is null)
        {
            return SupplierAvailabilitySettings.Default;
        }

        var defaultNote = string.IsNullOrWhiteSpace(saved.DefaultDeliveryNote)
            ? SupplierAvailabilitySettings.Default.DefaultDeliveryNote
            : saved.DefaultDeliveryNote.Trim();
        var policy = CheckoutShortagePolicies.IsValid(saved.CheckoutPolicyWhenShort)
            ? saved.CheckoutPolicyWhenShort
            : CheckoutShortagePolicies.AwaitingConfirmation;

        return saved with
        {
            DefaultDeliveryNote = defaultNote,
            CheckoutPolicyWhenShort = policy,
        };
    }

    public static async Task<Guid[]> LoadEligibleProductIdsAsync(
        PoliValkoDbContext db,
        SupplierAvailabilitySettings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var (_, ids) = await LoadEligibleAsync(db, settings, now, ct);
        return ids;
    }

    public static async Task<IReadOnlyDictionary<Guid, ProductSupplierSummary>> LoadEligibleSummariesAsync(
        PoliValkoDbContext db,
        SupplierAvailabilitySettings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var (summaries, _) = await LoadEligibleAsync(db, settings, now, ct);
        return summaries;
    }

    public static async Task<(IReadOnlyDictionary<Guid, ProductSupplierSummary> Summaries, Guid[] Ids)> LoadEligibleAsync(
        PoliValkoDbContext db,
        SupplierAvailabilitySettings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!settings.Enabled)
        {
            return (EmptySummaries, []);
        }

        long? generation = null;
        if (!_hasGenerationTable)
        {
            var exists = await db.Database.SqlQuery<bool>($"""
                SELECT (to_regclass('catalog.search_generation') IS NOT NULL) AS "Value"
                """).SingleAsync(ct);
            if (exists)
            {
                _hasGenerationTable = true;
            }
        }

        var minuteBucket = now.UtcTicks / TimeSpan.TicksPerMinute;
        if (_hasGenerationTable)
        {
            generation = await db.Database.SqlQuery<long>($"""
                SELECT generation AS "Value"
                FROM catalog.search_generation
                WHERE scope = 'supplier_availability'
                """).FirstOrDefaultAsync(ct);

            var cached = _eligibleCache;
            if (generation is > 0
                && cached is not null
                && cached.Generation == generation.Value
                && cached.DisallowUnprofitableOffers == settings.DisallowUnprofitableOffers
                && cached.MinuteBucket == minuteBucket)
            {
                return (cached.Value, cached.Ids);
            }
        }

        await _eligibleGate.WaitAsync(ct);
        try
        {
            if (generation is > 0)
            {
                var recheck = _eligibleCache;
                if (recheck is not null
                    && recheck.Generation == generation.Value
                    && recheck.DisallowUnprofitableOffers == settings.DisallowUnprofitableOffers
                    && recheck.MinuteBucket == minuteBucket)
                {
                    return (recheck.Value, recheck.Ids);
                }
            }

            var rows = await db.Database.SqlQuery<SupplierSummaryRow>($"""
                SELECT o.product_id,
                       coalesce(sum(o.stock_quantity), 0) AS total_stock,
                       coalesce(min(nullif(o.lead_time_days, 0)), min(nullif(ss.default_lead_time_days, 0))) AS min_lead_time_days
                FROM accounting.supplier_offers o
                JOIN accounting.supplier_shop_settings ss ON ss.partner_id = o.partner_id AND ss.shop_enabled = true
                JOIN accounting.partners pt ON pt.id = o.partner_id AND pt.merged_into IS NULL
                JOIN catalog.products p ON p.id = o.product_id AND NOT p.is_archived
                JOIN catalog.product_prices pp ON pp.product_id = p.id AND pp.amount > 0
                WHERE NOT o.is_disabled
                  AND o.stock_quantity > 0
                  AND o.stock_quantity >= ss.min_stock_quantity
                  AND (ss.freshness_days IS NULL OR o.updated_at >= {now} - make_interval(days => ss.freshness_days))
                  AND ({!settings.DisallowUnprofitableOffers} OR (o.purchase_price > 0 AND o.purchase_price < pp.amount))
                GROUP BY o.product_id
                """).ToListAsync(ct);

            var dict = rows.ToDictionary(
                r => r.ProductId,
                r => new ProductSupplierSummary(
                    (int)Math.Clamp(Math.Floor(r.TotalStock), 0m, int.MaxValue),
                    r.MinLeadTimeDays));
            Guid[] ids = dict.Count == 0 ? [] : dict.Keys.ToArray();

            if (generation is > 0)
            {
                _eligibleCache = new CachedEligibleSummaries(generation.Value, settings.DisallowUnprofitableOffers, minuteBucket, dict, ids);
            }

            return (dict, ids);
        }
        finally
        {
            _eligibleGate.Release();
        }
    }

    private static readonly SemaphoreSlim _eligibleGate = new(1, 1);

    private static readonly IReadOnlyDictionary<Guid, ProductSupplierSummary> EmptySummaries =
        new Dictionary<Guid, ProductSupplierSummary>();

    public static bool NeedsStorefrontSupplierSummary(
        decimal price,
        bool isVisible,
        decimal freeStock,
        string? availabilityMode) =>
        price > 0m
        && isVisible
        && freeStock < 1m
        && availabilityMode is not (ProductAvailabilityModes.WarehouseOnly or ProductAvailabilityModes.ForceOutOfStock);

    public static async Task<Dictionary<Guid, ProductSupplierSummary>> LoadProductSummariesAsync(
        PoliValkoDbContext db,
        IReadOnlyCollection<Guid> productIds,
        SupplierAvailabilitySettings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!settings.Enabled || productIds.Count == 0)
        {
            return [];
        }

        var ids = productIds.Distinct().ToArray();
        var rows = await db.Database.SqlQuery<SupplierSummaryRow>($"""
            SELECT o.product_id,
                   coalesce(sum(o.stock_quantity), 0) AS total_stock,
                   coalesce(min(nullif(o.lead_time_days, 0)), min(nullif(ss.default_lead_time_days, 0))) AS min_lead_time_days
            FROM accounting.supplier_offers o
            JOIN accounting.supplier_shop_settings ss ON ss.partner_id = o.partner_id AND ss.shop_enabled = true
            JOIN accounting.partners pt ON pt.id = o.partner_id AND pt.merged_into IS NULL
            JOIN catalog.products p ON p.id = o.product_id AND NOT p.is_archived
            JOIN catalog.product_prices pp ON pp.product_id = p.id
            WHERE o.product_id = ANY({ids})
              AND NOT o.is_disabled
              AND o.stock_quantity > 0
              AND o.stock_quantity >= ss.min_stock_quantity
              AND (ss.freshness_days IS NULL OR o.updated_at >= {now} - make_interval(days => ss.freshness_days))
              AND ({!settings.DisallowUnprofitableOffers} OR (o.purchase_price > 0 AND pp.amount > 0 AND o.purchase_price < pp.amount))
            GROUP BY o.product_id
            """).ToListAsync(ct);

        return rows.ToDictionary(
            r => r.ProductId,
            r => new ProductSupplierSummary(
                (int)Math.Clamp(Math.Floor(r.TotalStock), 0m, int.MaxValue),
                r.MinLeadTimeDays));
    }

    public static EffectiveProductAvailability Evaluate(
        decimal price,
        bool isVisible,
        decimal freeStock,
        string? availabilityMode,
        SupplierAvailabilitySettings settings,
        ProductSupplierSummary? supplier)
    {
        var mode = ProductAvailabilityModes.IsValid(availabilityMode) ? availabilityMode! : ProductAvailabilityModes.Auto;
        var canSell = price > 0m && isVisible;
        var ownFree = canSell ? (int)Math.Clamp(Math.Floor(freeStock), 0m, int.MaxValue) : 0;
        var supplierQty = canSell && settings.Enabled && mode == ProductAvailabilityModes.Auto && supplier is not null
            ? supplier.SupplierAvailableQuantity
            : 0;

        var inStock = mode switch
        {
            ProductAvailabilityModes.ForceOutOfStock => false,
            ProductAvailabilityModes.WarehouseOnly => ownFree >= 1,
            ProductAvailabilityModes.ForceInStock => canSell,
            _ => ownFree >= 1 || (canSell && settings.Enabled && supplier is not null),
        };

        string? deliveryNote = null;
        if (inStock && ownFree < 1 && settings.ShowDeliveryNoteOnShop)
        {
            deliveryNote = FormatDeliveryNote(settings, supplier?.MinLeadTimeDays);
        }

        return new EffectiveProductAvailability(ownFree, supplierQty, inStock, deliveryNote, mode);
    }

    public static string FormatDeliveryNote(SupplierAvailabilitySettings settings, int? minLeadTimeDays)
    {
        if (minLeadTimeDays is > 0)
        {
            return minLeadTimeDays == 1
                ? "відправлення за 1 день"
                : $"відправлення 1–{minLeadTimeDays} дн.";
        }

        return string.IsNullOrWhiteSpace(settings.DefaultDeliveryNote)
            ? SupplierAvailabilitySettings.Default.DefaultDeliveryNote
            : settings.DefaultDeliveryNote.Trim();
    }

    private sealed record SupplierSummaryRow(Guid ProductId, decimal TotalStock, int? MinLeadTimeDays);
}
