using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.Console.Features.Dashboard;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class ConsoleDashboardApiTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly KyivToday => KyivTime.Today(TimeProvider.System);

    [Fact]
    public async Task Dashboard_shows_every_kyiv_day_and_counts_a_confirmed_order_while_excluding_unconfirmed()
    {
        var manager = await Staff.ManagerAsync(api);
        var admin = await Staff.AdminAsync(api);
        var before = await manager.ReadAsync<ConsoleDashboardDto>("/api/v1/console/dashboard");
        var product = await api.AddProductAsync("ruchnyi-instrument", "Мотика для зведення", 731m, stock: 5);

        var placed = await TestOrders.PlaceAsync(api, product.Id, 2, 731m, CheckoutApiTests.UniquePhone());

        // New (unconfirmed) order is shown in ByStatus but excluded from recognized Orders and Revenue.
        var whileNew = await manager.ReadAsync<ConsoleDashboardDto>("/api/v1/console/dashboard");
        whileNew.Current.Orders.ShouldBe(before.Current.Orders);
        Amount(whileNew.Current.Revenue).ShouldBe(Amount(before.Current.Revenue));
        whileNew.ByStatus.ShouldContain(s => s.Status == OrderStatus.New);

        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{placed.Number}/status", new { status = "confirmed" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var after = await manager.ReadAsync<ConsoleDashboardDto>("/api/v1/console/dashboard");
        after.Days.ShouldBe(30);
        after.ByDay.Count.ShouldBe(30);
        after.ByDay[^1].Date.ShouldBe(KyivToday);
        after.ByDay[0].Date.ShouldBe(KyivToday.AddDays(-29));
        after.Current.Orders.ShouldBe(before.Current.Orders + 1);
        Amount(after.Current.Revenue).ShouldBe(Amount(before.Current.Revenue) + 1462m);
        after.ByDay.Sum(d => d.Orders).ShouldBe(after.Current.Orders);
        after.ByStatus.Sum(s => s.Count).ShouldBe(before.ByStatus.Sum(s => s.Count) + 1);
        after.ByDelivery.Sum(d => d.Count).ShouldBe(before.ByDelivery.Sum(d => d.Count) + 1);
        after.ByStatus.Select(s => s.Status).ShouldBeInOrder();
        after.ByDelivery.ShouldContain(d => d.Method == DeliveryCodes.NovaPoshta);
        after.TopProducts.Count.ShouldBeLessThanOrEqualTo(5);
        after.LowStock.Count.ShouldBeLessThanOrEqualTo(8);
        after.LowStock.ShouldAllBe(p => p.Stock <= 3);

        var week = await manager.ReadAsync<ConsoleDashboardDto>("/api/v1/console/dashboard?days=7");
        week.ByDay.Count.ShouldBe(7);
        week.ByDay[^1].Date.ShouldBe(KyivToday);

        var invalid = await manager.GetAsync("/api/v1/console/dashboard?days=5", Ct);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await invalid.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("days");
    }

    [Fact]
    public async Task Cancelled_orders_are_reported_apart_from_orders_buyers_and_deliveries()
    {
        var manager = await Staff.ManagerAsync(api);
        var admin = await Staff.AdminAsync(api);
        var before = await manager.ReadAsync<ConsoleDashboardDto>("/api/v1/console/dashboard");
        var product = await api.AddProductAsync("ruchnyi-instrument", "Сапа для скасування", 500m, stock: 9);
        var kept = await TestOrders.PlaceAsync(api, product.Id, 2, 500m, CheckoutApiTests.UniquePhone());
        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{kept.Number}/status", new { status = "confirmed" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var dropped = await TestOrders.PlaceAsync(api, product.Id, 1, 500m, CheckoutApiTests.UniquePhone());
        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{dropped.Number}/status", new { status = "cancelled" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var after = await manager.ReadAsync<ConsoleDashboardDto>("/api/v1/console/dashboard");
        after.Current.Orders.ShouldBe(before.Current.Orders + 1);
        after.Current.Cancelled.ShouldBe(before.Current.Cancelled + 1);
        after.Current.Customers.ShouldBe(before.Current.Customers + 1);
        Amount(after.Current.Revenue).ShouldBe(Amount(before.Current.Revenue) + 1000m);
        after.ByDay.Sum(d => d.Orders).ShouldBe(after.Current.Orders);
        after.ByDelivery.Sum(d => d.Count).ShouldBe(before.ByDelivery.Sum(d => d.Count) + 1);
        after.ByStatus.Sum(s => s.Count).ShouldBe(before.ByStatus.Sum(s => s.Count) + 2);
        Amount(after.Current.AverageOrder).ShouldBe(Math.Round(Amount(after.Current.Revenue) / after.Current.Orders, 2, MidpointRounding.AwayFromZero));
    }

    [Fact]
    public async Task Unpaid_orders_are_excluded_from_top_products_and_refunds_are_attributed_by_completed_date()
    {
        var manager = await Staff.ManagerAsync(api);
        var product = await api.AddProductAsync("ruchnyi-instrument", "Неоплачений товар дашборду", 1200m, stock: 9);
        var unpaidBody = CheckoutApiTests.Order(product.Id, 2, "2400.00", CheckoutApiTests.UniquePhone()) with
        {
            Payment = new PaymentRequest(PaymentCodes.Card),
        };
        await (await new CheckoutApiTests(api).PostOrderAsync(unpaidBody, Guid.NewGuid().ToString())).ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);

        var top = await api.WithScopeAsync(services => services.GetRequiredService<IOrderReporting>().TopProductsAsync(
            KyivTime.StartOfDay(KyivToday.AddDays(-1)), KyivTime.StartOfDay(KyivToday.AddDays(1)), int.MaxValue, Ct));
        top.ShouldNotContain(p => p.ProductId == product.Id);

        var before = await manager.ReadAsync<ConsoleDashboardDto>("/api/v1/console/dashboard?days=30");
        var olderProduct = await api.AddProductAsync("ruchnyi-instrument", "Товар старого замовлення", 400m, stock: 5);
        var olderOrder = await TestOrders.PlaceAsync(api, olderProduct.Id, 1, 400m, CheckoutApiTests.UniquePhone());
        await api.WithDbAsync(async db =>
        {
            var oldDate = KyivTime.StartOfDay(KyivToday.AddDays(-40));
            await db.Set<Order>().Where(o => o.Number == olderOrder.Number)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, OrderStatus.Completed).SetProperty(o => o.CreatedAt, oldDate), Ct);
            var item = await db.Set<OrderItem>().SingleAsync(i => i.ProductId == olderProduct.Id, Ct);
            var refundId = Guid.NewGuid();
            db.Add(new OrderRefund
            {
                Id = refundId,
                OrderId = item.OrderId,
                Method = RefundMethod.Manual,
                Status = RefundStatus.Succeeded,
                Amount = 400m,
                Reason = "Повернення в поточному періоді",
                RequestedBy = "Тест",
                CreatedAt = KyivTime.StartOfDay(KyivToday),
                CompletedAt = KyivTime.StartOfDay(KyivToday),
                Lines = [new OrderRefundLine { Id = Guid.NewGuid(), RefundId = refundId, OrderItemId = item.Id, Quantity = 1, Amount = 400m }],
            });
            return await db.SaveChangesAsync(Ct);
        });

        var after = await manager.ReadAsync<ConsoleDashboardDto>("/api/v1/console/dashboard?days=30");
        Amount(after.Current.Revenue).ShouldBe(Amount(before.Current.Revenue) - 400m);
        Amount(after.ByDay[^1].Revenue).ShouldBe(Amount(before.ByDay[^1].Revenue) - 400m);
    }

    [Fact]
    public async Task Top_products_show_sales_after_itemized_refunds()
    {
        var manager = await Staff.ManagerAsync(api);
        var admin = await Staff.AdminAsync(api);
        var kept = await api.AddProductAsync("ruchnyi-instrument", "Мотоблок для рейтингу", 49000m, stock: 9);
        var returned = await api.AddProductAsync("ruchnyi-instrument", "Мотоблок повернений", 48000m, stock: 9);
        var first = await TestOrders.PlaceAsync(api, kept.Id, 3, 49000m, CheckoutApiTests.UniquePhone());
        var second = await TestOrders.PlaceAsync(api, returned.Id, 1, 48000m, CheckoutApiTests.UniquePhone());
        var cashAccount = await TestOrders.PayAsync(admin, first.Number, 147000m);
        await TestOrders.PayAsync(admin, second.Number, 48000m, cashAccount);
        foreach (var number in new[] { first.Number, second.Number })
        {
            foreach (var status in new[] { "confirmed", "shipped", "completed" })
            {
                (await admin.PostAsJsonAsync($"/api/v1/console/orders/{number}/status", new { status }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            }
        }

        await (await admin.PostWithKeyAsync($"/api/v1/console/orders/{first.Number}/refunds",
            new CreateRefundRequest([new RefundLineRequest(kept.Id, 2)], "Повернули два з трьох", AccountId: cashAccount))).ReadAsync<ConsoleOrderDto>();
        await (await admin.PostWithKeyAsync($"/api/v1/console/orders/{second.Number}/refunds",
            new CreateRefundRequest([new RefundLineRequest(returned.Id, 1)], "Повернули єдиний", AccountId: cashAccount))).ReadAsync<ConsoleOrderDto>();

        // The card shows five products, and other tests sell in the same period: read the whole ranking it is cut from.
        var top = await api.WithScopeAsync(services => services.GetRequiredService<IOrderReporting>().TopProductsAsync(
            KyivTime.StartOfDay(KyivToday.AddDays(-1)), KyivTime.StartOfDay(KyivToday.AddDays(1)), int.MaxValue, Ct));
        var row = top.Single(p => p.ProductId == kept.Id);
        row.Quantity.ShouldBe(1);
        row.Revenue.ShouldBe(49000m);
        top.ShouldNotContain(p => p.ProductId == returned.Id);
        top.Select(p => p.Revenue).ShouldBeInOrder(SortDirection.Descending);
        (await manager.ReadAsync<ConsoleDashboardDto>("/api/v1/console/dashboard")).TopProducts.ShouldNotContain(p => p.ProductId == returned.Id);
    }

    [Fact]
    public async Task Low_stock_lists_visible_products_with_a_few_units_left_after_reservations()
    {
        var manager = await Staff.ManagerAsync(api);
        var few = await api.AddProductAsync("hospodarchi-tovary", "Лійка, остання", 120m, stock: 1);
        var soldOut = await api.AddProductAsync("hospodarchi-tovary", "Лійка розпродана", 120m, stock: 0);
        var reserved = await api.AddProductAsync("hospodarchi-tovary", "Лійка в резерві", 120m, stock: 5);
        await TestOrders.PlaceAsync(api, reserved.Id, 4, 120m, CheckoutApiTests.UniquePhone());

        // The card shows eight products, and other tests leave low stock too: read the whole list it is cut from.
        var low = await api.WithScopeAsync(services => services.GetRequiredService<ICatalogReporting>().GetLowStockAsync(int.MaxValue, Ct));
        low.ShouldAllBe(p => p.Stock > 0 && p.Stock <= 3);
        low.Single(p => p.Id == few.Id).Stock.ShouldBe(1);
        low.Single(p => p.Id == reserved.Id).Stock.ShouldBe(1);
        low.ShouldNotContain(p => p.Id == soldOut.Id);
        low.Select(p => p.Stock).ShouldBeInOrder();
        (await manager.ReadAsync<ConsoleDashboardDto>("/api/v1/console/dashboard")).LowStock.ShouldAllBe(p => p.Stock > 0 && p.Stock <= 3);

        (await ListProductsAsync(manager, reserved.Sku, "low")).ShouldHaveSingleItem().Id.ShouldBe(reserved.Id);
        (await ListProductsAsync(manager, reserved.Sku, "in")).ShouldHaveSingleItem();
        (await ListProductsAsync(manager, soldOut.Sku, "out")).ShouldHaveSingleItem().Id.ShouldBe(soldOut.Id);
        (await ListProductsAsync(manager, soldOut.Sku, "low")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Boundary_date_inputs_return_bad_request_instead_of_server_error()
    {
        var manager = await Staff.ManagerAsync(api);

        var minDate = await manager.GetAsync("/api/v1/console/dashboard?from=0001-01-01&to=0001-01-01&compare=yoy", Ct);
        minDate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await minDate.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("from");

        var maxDate = await manager.GetAsync("/api/v1/console/dashboard?from=9999-12-31&to=9999-12-31", Ct);
        maxDate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await maxDate.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("from");

        var maxCompare = await manager.GetAsync("/api/v1/console/dashboard?from=2026-01-01&to=2026-01-07&compare=custom&compareFrom=9999-12-31&compareTo=9999-12-31", Ct);
        maxCompare.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await maxCompare.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("compareFrom");
    }

    [Fact]
    public async Task Manual_paid_cod_order_that_is_refunded_and_cancelled_stays_in_order_and_product_reporting()
    {
        var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("ruchnyi-instrument", "Товар COD повернення", 650m, stock: 5);
        var placed = await TestOrders.PlaceAsync(api, product.Id, 2, 650m, CheckoutApiTests.UniquePhone());

        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{placed.Number}/status", new { status = "confirmed" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var cashAccount = await TestOrders.PayAsync(admin, placed.Number, 200m);
        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{placed.Number}/status", new { status = "shipped" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(
            $"/api/v1/console/orders/{placed.Number}/manual-payments",
            new RecordOrderManualPaymentRequest(Guid.NewGuid(), KyivToday, 1100m, "cash", cashAccount, null, "Оплата COD"),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await (await admin.PostWithKeyAsync(
            $"/api/v1/console/orders/{placed.Number}/refunds",
            new CreateRefundRequest([new RefundLineRequest(product.Id, 2)], "Повне повернення COD", AccountId: cashAccount))).ReadAsync<ConsoleOrderDto>();

        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{placed.Number}/status", new { status = "cancelled" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Move order CreatedAt to 10 days earlier while keeping refund CompletedAt today so sale and refund fall in different windows.
        var saleDay = KyivToday.AddDays(-10);
        await api.WithDbAsync(async db =>
        {
            await db.Set<Order>().Where(o => o.Number == placed.Number)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.CreatedAt, KyivTime.StartOfDay(saleDay)), Ct);
            return 0;
        });

        var saleStart = KyivTime.StartOfDay(saleDay);
        var saleEnd = KyivTime.StartOfDay(saleDay.AddDays(1));
        var refundStart = KyivTime.StartOfDay(KyivToday);
        var refundEnd = KyivTime.StartOfDay(KyivToday.AddDays(1));

        await api.WithScopeAsync(async services =>
        {
            var reporting = services.GetRequiredService<IOrderReporting>();
            var webSales = services.GetRequiredService<IWebsiteProductSales>();

            var periodOrders = await reporting.ListForPeriodAsync(saleStart, saleEnd, Ct);
            periodOrders.ShouldContain(o => o.Status == OrderStatus.Cancelled && o.Total == 1300m && o.CountRevenueWhenCancelled);

            var periodRefunds = await reporting.ListRefundsForPeriodAsync(refundStart, refundEnd, Ct);
            periodRefunds.ShouldContain(r => r.Amount == 1300m);

            var saleReport = await reporting.GetReportDataAsync(saleStart, saleEnd, Ct);
            saleReport.Orders.ShouldContain(o => o.Status == OrderStatus.Cancelled && o.Total == 1300m && o.CountRevenueWhenCancelled);
            saleReport.Items.ShouldContain(i => i.ProductId == product.Id && i.Quantity == 2);

            var refundReport = await reporting.GetReportDataAsync(refundStart, refundEnd, Ct);
            refundReport.Refunds.ShouldContain(r => r.Amount == 1300m && r.Lines.Any(l => l.ProductId == product.Id && l.Quantity == 2));

            var top = await reporting.TopProductsAsync(saleStart, saleEnd, int.MaxValue, Ct);
            top.ShouldContain(p => p.ProductId == product.Id && p.Quantity == 2 && p.Revenue == 1300m);

            var webData = await webSales.ReadAsync(saleDay, KyivToday, Ct);
            webData.Rows.ShouldContain(r => r.Day == saleDay && r.CatalogProductId == product.Id && r.SoldUnits == 2m && r.GrossRevenue == 1300m);
            webData.Rows.ShouldContain(r => r.Day == KyivToday && r.CatalogProductId == product.Id && r.ReturnedUnits == 2m && r.ReturnValue == 1300m);
            return 0;
        });
    }

    private static async Task<IReadOnlyList<ConsoleProductListItemDto>> ListProductsAsync(HttpClient client, string sku, string stock) =>
        (await client.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"/api/v1/console/catalog/products?q={sku}&stock={stock}&visible=true")).Items;

    private static decimal Amount(MoneyDto money) => decimal.Parse(money.Value, CultureInfo.InvariantCulture);
}
