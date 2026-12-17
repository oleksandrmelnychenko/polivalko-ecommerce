using Microsoft.AspNetCore.Http.HttpResults;
using PoliValko.Catalog.Contracts;
using PoliValko.Console.Features.Dashboard;
using PoliValko.Ordering.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.UnitTests.Console;

public sealed class ConsoleDashboardValidationTests
{
    [Theory]
    [InlineData(1, 1, 1, 1, 1, 1, "yoy")]
    [InlineData(1, 1, 1, 1, 1, 1, "previous")]
    [InlineData(9999, 12, 31, 9999, 12, 31, "previous")]
    [InlineData(1999, 12, 31, 2000, 1, 1, "previous")]
    [InlineData(2100, 12, 31, 2101, 1, 1, "previous")]
    public async Task Rejects_out_of_range_primary_dates_with_validation_problem(
        int fromY, int fromM, int fromD,
        int toY, int toM, int toD,
        string compare)
    {
        var result = await GetConsoleDashboard.HandleAsync(
            days: null,
            from: new DateOnly(fromY, fromM, fromD),
            to: new DateOnly(toY, toM, toD),
            compare: compare,
            compareFrom: null,
            compareTo: null,
            orders: new ThrowingOrderReporting(),
            catalog: new ThrowingCatalogReporting(),
            time: TimeProvider.System,
            ct: TestContext.Current.CancellationToken);

        var validation = result.Result.ShouldBeOfType<ValidationProblem>();
        validation.ProblemDetails.Errors.ShouldContainKey("from");
    }

    [Theory]
    [InlineData(1, 1, 1, 1, 1, 1)]
    [InlineData(9999, 12, 31, 9999, 12, 31)]
    [InlineData(1999, 12, 31, 2000, 1, 1)]
    [InlineData(2100, 12, 31, 2101, 1, 1)]
    public async Task Rejects_out_of_range_custom_compare_dates_with_validation_problem(
        int cmpFromY, int cmpFromM, int cmpFromD,
        int cmpToY, int cmpToM, int cmpToD)
    {
        var result = await GetConsoleDashboard.HandleAsync(
            days: null,
            from: new DateOnly(2026, 1, 1),
            to: new DateOnly(2026, 1, 7),
            compare: "custom",
            compareFrom: new DateOnly(cmpFromY, cmpFromM, cmpFromD),
            compareTo: new DateOnly(cmpToY, cmpToM, cmpToD),
            orders: new ThrowingOrderReporting(),
            catalog: new ThrowingCatalogReporting(),
            time: TimeProvider.System,
            ct: TestContext.Current.CancellationToken);

        var validation = result.Result.ShouldBeOfType<ValidationProblem>();
        validation.ProblemDetails.Errors.ShouldContainKey("compareFrom");
    }

    [Fact]
    public async Task Web_dashboard_uses_storefront_orders_and_refunds_for_both_periods()
    {
        var day = new DateOnly(2026, 11, 26);
        var result = await GetConsoleDashboard.HandleAsync(null, day, day, null, null, null,
            new ThrowingOrderReporting(KyivTime.StartOfDay(day)), new ThrowingCatalogReporting(allowLowStock: true),
            TimeProvider.System, TestContext.Current.CancellationToken);
        var data = result.Result.ShouldBeOfType<Ok<ConsoleDashboardDto>>().Value!;
        data.Current.Orders.ShouldBe(1);
        data.Current.Revenue.ShouldBe(MoneyDto.Hryvnia(1200m));
        data.ByDay.Single().Revenue.ShouldBe(data.Current.Revenue);
        data.Previous.Orders.ShouldBe(0);
        data.Previous.Revenue.ShouldBe(MoneyDto.Hryvnia(0m));
        data.TopProducts.ShouldBeEmpty();
    }

    private sealed class ThrowingOrderReporting(DateTimeOffset? saleDate = null) : IOrderReporting
    {
        public Task<IReadOnlyList<OrderPeriodRow>> ListForPeriodAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
            saleDate is { } day
                ? Task.FromResult<IReadOnlyList<OrderPeriodRow>>([new(day, OrderStatus.Completed, default, "", 1300m, 0m)])
                : throw new InvalidOperationException("Should not query orders on validation error.");
        public Task<IReadOnlyList<RefundPeriodRow>> ListRefundsForPeriodAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
            saleDate is { } day
                ? Task.FromResult<IReadOnlyList<RefundPeriodRow>>([new(day, 100m)])
                : throw new InvalidOperationException("Should not query refunds on validation error.");
        public Task<OrderReportData> GetReportDataAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct, bool includeAllItems = false) =>
            throw new InvalidOperationException("Should not query report data on validation error.");
        public Task<DateTimeOffset?> GetLatestRecognizedOrderAtAsync(DateTimeOffset beforeUtc, CancellationToken ct) =>
            throw new InvalidOperationException("Should not query latest order on validation error.");
        public Task<IReadOnlyList<ProductSalesRow>> TopProductsAsync(DateTimeOffset from, DateTimeOffset to, int take, CancellationToken ct, Guid[]? productIds = null) =>
            saleDate.HasValue ? Task.FromResult<IReadOnlyList<ProductSalesRow>>([])
                : throw new InvalidOperationException("Should not query top products on validation error.");
        public Task<IReadOnlyList<OrderedProductSnapshot>> OrderedProductSnapshotsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct) =>
            throw new InvalidOperationException("Should not query snapshots on validation error.");
        public Task<IReadOnlyList<OrderSearchHit>> SearchOrdersAsync(string term, int limit, CancellationToken ct) =>
            throw new InvalidOperationException("Should not search orders on validation error.");
        public Task<IReadOnlyList<CustomerSearchHit>> SearchCustomersAsync(string term, int limit, CancellationToken ct) =>
            throw new InvalidOperationException("Should not search customers on validation error.");
        public Task<IReadOnlyDictionary<OrderStatus, int>> CountOpenByStatusAsync(CancellationToken ct) =>
            throw new InvalidOperationException("Should not count open orders on validation error.");
        public Task<int> CountPendingRefundsAsync(CancellationToken ct) =>
            throw new InvalidOperationException("Should not count pending refunds on validation error.");
    }

    private sealed class ThrowingCatalogReporting(bool allowLowStock = false) : ICatalogReporting
    {
        public Task<IReadOnlyList<ProductCard>> GetProductCardsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            throw new InvalidOperationException("Should not query catalog on validation error.");
        public Task<IReadOnlyList<LowStockProduct>> GetLowStockAsync(int take, CancellationToken ct, Guid[]? productIds = null) =>
            allowLowStock ? Task.FromResult<IReadOnlyList<LowStockProduct>>([])
                : throw new InvalidOperationException("Should not query low stock on validation error.");
        public Task<CatalogSearchHits> SearchCatalogAsync(string term, bool includeProducts, int limit, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected catalog search.");
        public Task<IReadOnlyList<AnalyticsCatalogProduct>> GetAnalyticsProductsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            throw new InvalidOperationException("Should not query analytics products on validation error.");
        public Task<AnalyticsCatalogInventory> GetSupplierInventoryAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<AnalyticsCatalogInventory> GetAnalyticsInventoryAsync(CancellationToken ct) =>
            throw new InvalidOperationException("Should not query inventory on validation error.");
        public Task<IReadOnlyList<AnalyticsCatalogMatch>> FindAnalyticsProductsAsync(IReadOnlyCollection<string> externalIds, IReadOnlyCollection<string> skus, CancellationToken ct) =>
            throw new InvalidOperationException("Should not query analytics matches on validation error.");
    }
}
