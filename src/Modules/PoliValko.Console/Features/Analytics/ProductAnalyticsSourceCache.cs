using System.Runtime.CompilerServices;
using Microsoft.Extensions.Caching.Memory;
using PoliValko.Catalog.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Analytics;

internal sealed class ProductAnalyticsSourceCache(IMemoryCache cache) : IDisposable
{
    private static readonly TimeSpan Expiration = TimeSpan.FromMinutes(2);
    private sealed class VersionToken(long value)
    {
        public long Value { get; } = value;
    }

    private readonly SemaphoreSlim _website = new(1);
    private readonly SemaphoreSlim _archive = new(1);
    private readonly SemaphoreSlim _catalog = new(1);
    private readonly ConditionalWeakTable<ProductSalesData, VersionToken> _versions = new();
    private long _nextVersion;

    public async Task<ProductSalesData> ReadAsync(string source, DateOnly from, DateOnly to,
        Func<DateOnly, DateOnly, CancellationToken, Task<ProductSalesData>> read, CancellationToken ct)
    {
        var key = (typeof(ProductAnalyticsSourceCache), source, from, to);
        if (cache.TryGetValue<ProductSalesData>(key, out var cached) && cached is not null)
        {
            return cached;
        }

        var gate = source == "web" ? _website : _archive;
        await gate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue<ProductSalesData>(key, out cached) && cached is not null)
            {
                return cached;
            }

            var sales = await read(from, to, ct);
            VersionOf(sales);
            cache.Set(key, sales, Expiration);
            return sales;
        }
        finally
        {
            gate.Release();
        }
    }

    public bool TryGetReport(
        ProductSalesData sales,
        string source,
        DateOnly from,
        DateOnly to,
        bool currentEnd,
        string? product,
        string? search,
        int page,
        string? sort,
        int? pageSize,
        string? category,
        out ProductAnalyticsDto? report)
    {
        var key = ReportKey(sales, source, from, to, currentEnd, product, search, page, sort, pageSize, category);
        return cache.TryGetValue(key, out report) && report is not null;
    }

    public void SetReport(
        ProductSalesData sales,
        string source,
        DateOnly from,
        DateOnly to,
        bool currentEnd,
        string? product,
        string? search,
        int page,
        string? sort,
        int? pageSize,
        string? category,
        ProductAnalyticsDto report)
    {
        var key = ReportKey(sales, source, from, to, currentEnd, product, search, page, sort, pageSize, category);
        cache.Set(key, report, Expiration);
    }

    public async Task<(IReadOnlyList<AnalyticsCatalogProduct> Products, AnalyticsCatalogInventory Inventory)> ReadCatalogSnapshotAsync(
        ProductSalesData sales,
        Guid extraProductId,
        Func<CancellationToken, Task<IReadOnlyList<AnalyticsCatalogProduct>>> loadProducts,
        Func<CancellationToken, Task<AnalyticsCatalogInventory>> loadInventory,
        CancellationToken ct)
    {
        var version = VersionOf(sales);
        var baseKey = (typeof(ProductAnalyticsSourceCache), "catalog", version, Guid.Empty);
        if (cache.TryGetValue<(IReadOnlyList<AnalyticsCatalogProduct> Products, AnalyticsCatalogInventory Inventory)>(baseKey, out var baseCached)
            && (extraProductId == Guid.Empty || baseCached.Products.Any(p => p.Id == extraProductId)))
        {
            return baseCached;
        }

        var key = (typeof(ProductAnalyticsSourceCache), "catalog", version, extraProductId);
        if (extraProductId != Guid.Empty
            && cache.TryGetValue<(IReadOnlyList<AnalyticsCatalogProduct>, AnalyticsCatalogInventory)>(key, out var cached))
        {
            return cached;
        }

        await _catalog.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue<(IReadOnlyList<AnalyticsCatalogProduct> Products, AnalyticsCatalogInventory Inventory)>(baseKey, out baseCached)
                && (extraProductId == Guid.Empty || baseCached.Products.Any(p => p.Id == extraProductId)))
            {
                return baseCached;
            }

            if (extraProductId != Guid.Empty
                && cache.TryGetValue<(IReadOnlyList<AnalyticsCatalogProduct>, AnalyticsCatalogInventory)>(key, out cached))
            {
                return cached;
            }

            var products = await loadProducts(ct);
            var inventory = baseCached.Inventory is not null ? baseCached.Inventory : await loadInventory(ct);
            var snapshot = (products, inventory);
            cache.Set(key, snapshot, Expiration);
            if (extraProductId == Guid.Empty)
            {
                cache.Set(baseKey, snapshot, Expiration);
            }
            return snapshot;
        }
        finally
        {
            _catalog.Release();
        }
    }

    private long VersionOf(ProductSalesData sales) =>
        _versions.GetValue(sales, _ => new VersionToken(Interlocked.Increment(ref _nextVersion))).Value;

    private object ReportKey(
        ProductSalesData sales,
        string source,
        DateOnly from,
        DateOnly to,
        bool currentEnd,
        string? product,
        string? search,
        int page,
        string? sort,
        int? pageSize,
        string? category) =>
        (typeof(ProductAnalyticsSourceCache), "report", VersionOf(sales), source, from, to, currentEnd,
            product ?? string.Empty, search ?? string.Empty, page, sort ?? string.Empty, pageSize ?? 0, category ?? string.Empty);

    public void Dispose()
    {
        _website.Dispose();
        _archive.Dispose();
        _catalog.Dispose();
    }
}
