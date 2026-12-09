using Microsoft.Extensions.Caching.Memory;
using PoliValko.Catalog.Contracts;
using PoliValko.Console.Features.Analytics;
using PoliValko.SharedKernel;

namespace PoliValko.UnitTests.Console;

public sealed class ProductAnalyticsSourceCacheTests
{
    private static ProductAnalyticsDto MakeDto(string source, DateOnly from, DateOnly to, decimal netRevenue) =>
        new(
            source,
            from,
            to,
            from.AddDays(-30),
            from.AddDays(-1),
            new ProductAnalyticsCoverageDto(from, to, 0, 0, true),
            new ProductAnalyticsInventoryDto(1, 0, 0, 3m),
            new ProductAnalyticsMetricsDto(1m, 0m, netRevenue, 0m, netRevenue, 1, null, null),
            [],
            null,
            null,
            new ProductAnalyticsPageDto([], 1, 20, 0),
            null,
            []);

    [Fact]
    public async Task Different_date_ranges_for_the_same_source_do_not_evict_each_other()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        using var cache = new ProductAnalyticsSourceCache(memory);
        var calls = 0;

        Task<ProductSalesData> Read(DateOnly from, DateOnly to, CancellationToken _)
        {
            calls++;
            return Task.FromResult(new ProductSalesData([], from, to, 0, 0, true));
        }

        var rangeA = (From: new DateOnly(2023, 1, 1), To: new DateOnly(2026, 1, 10));
        var rangeB = (From: new DateOnly(2023, 2, 1), To: new DateOnly(2026, 2, 10));

        await cache.ReadAsync("web", rangeA.From, rangeA.To, Read, TestContext.Current.CancellationToken);
        await cache.ReadAsync("web", rangeB.From, rangeB.To, Read, TestContext.Current.CancellationToken);
        await cache.ReadAsync("web", rangeA.From, rangeA.To, Read, TestContext.Current.CancellationToken);
        await cache.ReadAsync("web", rangeB.From, rangeB.To, Read, TestContext.Current.CancellationToken);

        calls.ShouldBe(2);
    }

    [Fact]
    public void Report_cache_distinguishes_currentEnd_flag_and_distinct_sales_instances()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        using var cache = new ProductAnalyticsSourceCache(memory);
        var from = new DateOnly(2026, 11, 1);
        var to = new DateOnly(2026, 11, 30);
        var sales1 = new ProductSalesData([], from, to, 0, 0, true);
        var sales2 = new ProductSalesData([], from, to, 0, 0, true);
        var currentDto = MakeDto("web", from, to, 100m);
        var historicalDto = MakeDto("web", from, to, 200m);

        cache.SetReport(sales1, "web", from, to, currentEnd: true, null, null, 1, null, null, null, currentDto);

        cache.TryGetReport(sales1, "web", from, to, currentEnd: true, null, null, 1, null, null, null, out var hitCurrent).ShouldBeTrue();
        hitCurrent!.Metrics.NetRevenue.ShouldBe(100m);

        cache.TryGetReport(sales1, "web", from, to, currentEnd: false, null, null, 1, null, null, null, out var missHistorical).ShouldBeFalse();
        missHistorical.ShouldBeNull();

        cache.SetReport(sales1, "web", from, to, currentEnd: false, null, null, 1, null, null, null, historicalDto);
        cache.TryGetReport(sales1, "web", from, to, currentEnd: false, null, null, 1, null, null, null, out var hitHistorical).ShouldBeTrue();
        hitHistorical!.Metrics.NetRevenue.ShouldBe(200m);

        cache.TryGetReport(sales2, "web", from, to, currentEnd: true, null, null, 1, null, null, null, out var missOtherSnapshot).ShouldBeFalse();
        missOtherSnapshot.ShouldBeNull();
    }

    [Fact]
    public async Task ReadCatalogSnapshotAsync_serializes_concurrent_cold_loads()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        using var cache = new ProductAnalyticsSourceCache(memory);
        var sales = new ProductSalesData([], new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), 0, 0, true);
        var productCalls = 0;
        var inventoryCalls = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<IReadOnlyList<AnalyticsCatalogProduct>> LoadProducts(CancellationToken ct)
        {
            Interlocked.Increment(ref productCalls);
            await gate.Task.WaitAsync(ct);
            return [new AnalyticsCatalogProduct(Guid.NewGuid(), "Товар", "SKU-1", 5m)];
        }

        Task<AnalyticsCatalogInventory> LoadInventory(CancellationToken _)
        {
            Interlocked.Increment(ref inventoryCalls);
            return Task.FromResult(new AnalyticsCatalogInventory(1, 0, 0, 3m));
        }

        var ct = TestContext.Current.CancellationToken;
        var task1 = cache.ReadCatalogSnapshotAsync(sales, Guid.Empty, LoadProducts, LoadInventory, ct);
        var task2 = cache.ReadCatalogSnapshotAsync(sales, Guid.Empty, LoadProducts, LoadInventory, ct);
        gate.SetResult();
        var results = await Task.WhenAll(task1, task2);

        productCalls.ShouldBe(1);
        inventoryCalls.ShouldBe(1);
        results[0].Products.Count.ShouldBe(1);
        results[1].Products.Count.ShouldBe(1);
    }
}
