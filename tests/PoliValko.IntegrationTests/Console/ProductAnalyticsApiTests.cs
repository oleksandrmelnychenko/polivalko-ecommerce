using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Analytics;
using PoliValko.Identity.Features.Auth;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Reporting;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class ProductAnalyticsApiTests(ApiFactory api)
{
    private const string Url = "/api/v1/console/product-analytics";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("stock-turnover")]
    [InlineData("customer-recommendations")]
    [InlineData("recommendation-results")]
    public async Task Reports_with_stock_require_catalog_read_access_in_addition_to_document_analytics(string analysis)
    {
        using var admin = await Staff.AdminAsync(api);
        using var reader = await TestRoles.LoginWithLegacyPermissionsAsync(api, admin, PermissionKeys.ProductAnalyticsView, PermissionKeys.AccountingView);
        using var response = await reader.GetAsync($"/api/v1/console/business-analytics/documents?analysis={analysis}&days=30", Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("/api/v1/console/business-analytics/yoy")]
    [InlineData("/api/v1/console/business-analytics/yoy-products?category=c1")]
    [InlineData("/api/v1/console/business-analytics/yoy-product-months?product=p1")]
    [InlineData("/api/v1/console/business-analytics/yoy-category-months?category=c1")]
    public async Task Yoy_analytics_require_both_accounting_and_catalog_read_permissions(string route)
    {
        using var admin = await Staff.AdminAsync(api);
        using var analyticsOnly = await TestRoles.LoginWithLegacyPermissionsAsync(api, admin, PermissionKeys.ProductAnalyticsView);
        using var noProducts = await TestRoles.LoginWithLegacyPermissionsAsync(api, admin, PermissionKeys.ProductAnalyticsView, PermissionKeys.AccountingView);
        using var noAccounting = await TestRoles.LoginWithLegacyPermissionsAsync(api, admin, PermissionKeys.ProductAnalyticsView, PermissionKeys.ProductsView);

        (await analyticsOnly.GetAsync(route, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await noProducts.GetAsync(route, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await noAccounting.GetAsync(route, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Get_refresh_query_parameter_requires_accounting_edit_permission()
    {
        using var admin = await Staff.AdminAsync(api);
        using var reader = await TestRoles.LoginWithLegacyPermissionsAsync(
            api,
            admin,
            PermissionKeys.ProductAnalyticsView,
            PermissionKeys.AccountingView,
            PermissionKeys.ProductsView);

        (await reader.GetAsync("/api/v1/console/business-analytics/report?refresh=1", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await reader.GetAsync("/api/v1/console/business-analytics/yoy?refresh=true", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Analytics_without_a_service_reports_unavailable_while_the_console_stays_available()
    {
        await using var host = api.WithWebHostBuilder(builder => builder.UseSetting("ProductAnalytics:BaseUrl", string.Empty));
        using var client = host.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/v1/console/auth/login",
            new LoginRequest(ApiFactory.AdminEmail, ApiFactory.TestPassword), Ct);
        login.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var response = await client.GetAsync(Url, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await response.ProblemCodeAsync()).ShouldBe("analytics.unavailable");
        (await client.GetAsync("/api/v1/console/summary", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Only_authorized_staff_see_product_sales_and_itemized_returns()
    {
        using var guest = api.CreateClient();
        using var admin = await Staff.AdminAsync(api);
        using var ordersOnly = await TestRoles.LoginWithLegacyPermissionsAsync(api, admin, PermissionKeys.OrdersView);
        (await guest.GetAsync(Url, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ordersOnly.GetAsync(Url, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var invalid = await admin.GetAsync($"{Url}?days=5&source=all", Ct);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await invalid.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.Keys.ShouldBe(["source", "days"], ignoreOrder: true);

        const decimal unitPrice = 120.35m;
        var product = await api.AddProductAsync("ruchnyi-instrument", "Товар для аналітики", unitPrice, stock: 10);
        var order = await TestOrders.PlaceAsync(api, product.Id, 3, unitPrice, CheckoutApiTests.UniquePhone());
        var day = new DateOnly(2019, 7, 1);
        await api.WithDbAsync(async db =>
        {
            var date = KyivTime.StartOfDay(day);
            await db.Set<Order>().Where(value => value.Number == order.Number)
                .ExecuteUpdateAsync(update => update.SetProperty(value => value.Status, OrderStatus.Completed)
                    .SetProperty(value => value.CreatedAt, date), Ct);
            var item = await db.Set<OrderItem>().SingleAsync(value => value.ProductId == product.Id, Ct);
            var refundId = Guid.NewGuid();
            db.Add(new OrderRefund
            {
                Id = refundId, OrderId = item.OrderId, Method = RefundMethod.Manual, Status = RefundStatus.Succeeded, Amount = item.UnitPrice,
                Reason = "Тестове повернення", RequestedBy = "Тест", CreatedAt = date.AddDays(1), CompletedAt = date.AddDays(1),
                Lines = [new OrderRefundLine { Id = Guid.NewGuid(), RefundId = refundId, OrderItemId = item.Id, Quantity = 1, Amount = item.UnitPrice }],
            });
            return await db.SaveChangesAsync(Ct);
        });

        var report = await admin.ReadAsync<ProductAnalyticsDto>($"{Url}?days=30&end=2019-07-02&product={product.Id}");
        report.Source.ShouldBe("web");
        report.Inventory.HealthyProducts.ShouldBeGreaterThan(0);
        report.Inventory.LowStockThreshold.ShouldBe(3m);
        report.Metrics.GrossRevenue.ShouldBe(361.05m);
        report.Metrics.ReturnValue.ShouldBe(120.35m);
        report.Metrics.NetRevenue.ShouldBe(240.70m);
        report.Metrics.PreviousNetRevenue.ShouldBeNull();
        report.Trend.Select(value => value.SoldUnits).ShouldBe([3m, 0m]);
        report.Trend.Select(value => value.ReturnedUnits).ShouldBe([0m, 1m]);
        var selected = report.SelectedProduct.ShouldNotBeNull();
        selected.CatalogProductId.ShouldBe(product.Id);
        selected.StockDays.ShouldBeNull();
    }

    [Fact]
    public async Task Cancelled_sale_and_refunds_share_a_day_and_preserve_coverage_outside_the_window()
    {
        var product = await api.AddProductAsync("ruchnyi-instrument", "Продаж із поверненням", 75.25m, stock: 10);
        var order = await TestOrders.PlaceAsync(api, product.Id, 3, 75.25m, CheckoutApiTests.UniquePhone());
        var day = new DateOnly(2017, 3, 26);
        var midnight = KyivTime.StartOfDay(day);
        var nextDay = KyivTime.StartOfDay(day.AddDays(1));
        await api.WithDbAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await db.Set<Order>().Where(o => o.Number == order.Number)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, OrderStatus.Cancelled)
                    .SetProperty(o => o.CreatedAt, midnight), Ct);
            var item = await db.Set<OrderItem>().SingleAsync(i => i.ProductId == product.Id, Ct);
            db.Add(new OrderStatusChange
            {
                Id = Guid.NewGuid(), OrderId = item.OrderId, To = OrderStatus.Confirmed, At = midnight, By = "Тест",
            });
            foreach (var instant in new[] { nextDay.AddMinutes(-1), nextDay, nextDay.AddHours(1) })
            {
                var id = Guid.NewGuid();
                db.Add(new OrderRefund
                {
                    Id = id, OrderId = item.OrderId, Method = RefundMethod.Manual, Status = RefundStatus.Succeeded,
                    Amount = item.UnitPrice, Reason = "Повернення", RequestedBy = "Тест", CreatedAt = instant, CompletedAt = instant,
                    Lines = instant > nextDay ? [] :
                        [new OrderRefundLine { Id = Guid.NewGuid(), RefundId = id, OrderItemId = item.Id, Quantity = 1, Amount = item.UnitPrice }],
                });
            }
            await db.SaveChangesAsync(Ct);
            var source = new WebsiteProductSales(db);
            var first = await source.ReadAsync(day, day, Ct);
            var line = first.Rows.Single(r => r.CatalogProductId == product.Id);
            line.SoldUnits.ShouldBe(3m);
            line.GrossRevenue.ShouldBe(225.75m);
            line.ReturnedUnits.ShouldBe(1m);
            line.ReturnValue.ShouldBe(75.25m);
            first.IgnoredDocuments.ShouldBe(0);
            var second = await source.ReadAsync(day.AddDays(1), day.AddDays(1), Ct);
            var returned = second.Rows.Single(r => r.CatalogProductId == product.Id);
            returned.SoldUnits.ShouldBe(0m);
            returned.ReturnedUnits.ShouldBe(1m);
            second.FirstSourceDay.ShouldBe(first.FirstSourceDay);
            second.LastSourceDay.ShouldBe(day.AddDays(1));
            second.IgnoredDocuments.ShouldBe(1);
            await transaction.RollbackAsync(Ct);
            return 0;
        });
    }

    [Fact]
    public async Task Thirty_day_analytics_loads_catalog_stock_for_older_products_so_slow_stock_insight_fires()
    {
        using var admin = await Staff.AdminAsync(api);
        var yesterday = KyivTime.Today(TimeProvider.System).AddDays(-1);
        var oldSaleDay = yesterday.AddDays(-90);

        var slowProduct = await api.AddProductAsync("ruchnyi-instrument", "Залежалий товар для 30 днів", 150m, stock: 500);
        var recentProduct = await api.AddProductAsync("ruchnyi-instrument", "Свіжий товар для покриття", 100m, stock: 10);
        var oldOrder = await TestOrders.PlaceAsync(api, slowProduct.Id, 1, 150m, CheckoutApiTests.UniquePhone());
        var recentOrder = await TestOrders.PlaceAsync(api, recentProduct.Id, 1, 100m, CheckoutApiTests.UniquePhone());

        await api.WithDbAsync(async db =>
        {
            await db.Set<Order>().Where(o => o.Number == oldOrder.Number)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, OrderStatus.Completed)
                    .SetProperty(o => o.CreatedAt, KyivTime.StartOfDay(oldSaleDay)), Ct);
            await db.Set<Order>().Where(o => o.Number == recentOrder.Number)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, OrderStatus.Completed)
                    .SetProperty(o => o.CreatedAt, KyivTime.StartOfDay(yesterday)), Ct);
            return 0;
        });

        var report = await admin.ReadAsync<ProductAnalyticsDto>($"{Url}?days=30&source=web");
        report.Insights.ShouldContain(i => i.Kind == "slow-stock");
    }
}
