using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Accounting;
using PoliValko.Console.Features.Pos;
using PoliValko.Console.Features.Reports;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Reporting;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class ConsoleReportsApiTests(ApiFactory api)
{
    private const string ReportsUrl = "/api/v1/console/reports/sales";
    private const string AccountingRoot = "/api/v1/console/accounting";
    private const string PosRoot = "/api/v1/console/pos";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly KyivToday => KyivTime.Today(TimeProvider.System);

    [Fact]
    public async Task Reports_are_reserved_for_admins_even_with_legacy_dashboard_access()
    {
        using var admin = await Staff.AdminAsync(api);

        using var ordersOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.OrdersView);
        (await ordersOnly.GetAsync(ReportsUrl, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var dashboardOnly = await TestRoles.LoginWithLegacyPermissionsAsync(api, admin, PermissionKeys.DashboardView);
        foreach (var channel in new[] { "all", "online", "pos", "wholesale" })
        {
            (await dashboardOnly.GetAsync($"{ReportsUrl}?preset=today&channel={channel}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        var allResp = await admin.GetAsync($"{ReportsUrl}?preset=today&channel=all", Ct);
        allResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        allResp.Headers.CacheControl?.NoStore.ShouldBeTrue();
        var allDto = await allResp.ReadAsync<SalesReportDto>();
        allDto.IncludesAccounting.ShouldBeTrue();
        var accountingDto = await admin.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&channel=pos");
        accountingDto.IncludesAccounting.ShouldBeTrue();
        accountingDto.Channel.ShouldBe("pos");
    }

    [Fact]
    public async Task Sales_preserve_cancelled_headers_and_keep_refunds_in_their_completion_period()
    {
        var product = await api.AddProductAsync("ruchnyi-instrument", "Звірка повернень", 80m, stock: 20);
        var first = await TestOrders.PlaceAsync(api, product.Id, 2, 80m, CheckoutApiTests.UniquePhone());
        var second = await TestOrders.PlaceAsync(api, product.Id, 2, 80m, CheckoutApiTests.UniquePhone());
        var day = new DateOnly(2018, 10, 28);
        var start = KyivTime.StartOfDay(day);
        var end = KyivTime.StartOfDay(day.AddDays(1));
        await api.WithDbAsync(async db =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            var orderIds = await db.Set<Order>().Where(o => o.Number == first.Number || o.Number == second.Number)
                .ToDictionaryAsync(o => o.Number, o => o.Id, Ct);
            await db.Set<Order>().Where(o => o.Number == first.Number || o.Number == second.Number)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, OrderStatus.Cancelled)
                    .SetProperty(o => o.CreatedAt, start), Ct);
            foreach (var (number, id) in orderIds)
            {
                db.Add(new OrderStatusChange
                {
                    Id = Guid.NewGuid(), OrderId = id, To = OrderStatus.Confirmed, At = start, By = "Тест",
                });
                var item = await db.Set<OrderItem>().SingleAsync(i => i.OrderId == id, Ct);
                var refundId = Guid.NewGuid();
                db.Add(new OrderRefund
                {
                    Id = refundId, OrderId = id, Method = RefundMethod.Manual, Status = RefundStatus.Succeeded,
                    Amount = 80m, Reason = "Тест повернення", RequestedBy = "Тест", CreatedAt = start, CompletedAt = end,
                    Lines = number == first.Number ?
                        [new OrderRefundLine { Id = Guid.NewGuid(), RefundId = refundId, OrderItemId = item.Id, Quantity = 1, Amount = 80m }] : [],
                });
            }
            await db.SaveChangesAsync(Ct);

            var source = new OrderReporting(db);
            var normal = await source.GetReportDataAsync(start, end, Ct);
            var all = await source.GetReportDataAsync(start, end, Ct, includeAllItems: true);
            normal.Orders.Count(o => orderIds.ContainsValue(o.OrderId) && o.CountRevenueWhenCancelled).ShouldBe(2);
            normal.Items.Single(i => i.ProductId == product.Id).OrderId.ShouldBe(orderIds[first.Number]);
            all.Items.Count(i => i.ProductId == product.Id).ShouldBe(2);
            normal.Refunds.ShouldNotContain(r => orderIds.ContainsValue(r.OrderId));
            var later = await source.GetReportDataAsync(end, end.AddDays(1), Ct);
            later.Orders.ShouldNotContain(o => orderIds.ContainsValue(o.OrderId));
            var returned = later.Refunds.Single(r => r.OrderId == orderIds[first.Number]);
            returned.Lines.ShouldHaveSingleItem().ProductId.ShouldBe(product.Id);
            returned.Lines[0].Amount.ShouldBe(80m);
            var amountOnly = later.Refunds.Single(r => r.OrderId == orderIds[second.Number]);
            amountOnly.Lines.ShouldBeEmpty();
            amountOnly.Amount.ShouldBe(80m);
            await tx.RollbackAsync(Ct);
            return true;
        });
    }

    [Fact]
    public async Task Reports_validate_query_parameters()
    {
        using var reportReader = await Staff.AdminAsync(api);

        var badPreset = await reportReader.GetAsync($"{ReportsUrl}?preset=century", Ct);
        badPreset.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await badPreset.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("preset");

        var badCompare = await reportReader.GetAsync($"{ReportsUrl}?preset=today&compare=last_decade", Ct);
        badCompare.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await badCompare.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("compare");

        var badChannel = await reportReader.GetAsync($"{ReportsUrl}?preset=today&channel=marketplace", Ct);
        badChannel.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await badChannel.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("channel");

        var missingDate = await reportReader.GetAsync($"{ReportsUrl}?preset=day", Ct);
        missingDate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await missingDate.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("date");

        var invertedCustom = await reportReader.GetAsync($"{ReportsUrl}?preset=custom&from=2026-05-10&to=2026-05-01", Ct);
        invertedCustom.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await invertedCustom.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("to");

        var tooLong = await reportReader.GetAsync($"{ReportsUrl}?preset=custom&from=2024-01-01&to=2026-01-01", Ct);
        tooLong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await tooLong.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("to");
    }

    [Fact]
    public async Task Reports_aggregate_online_pos_returns_and_deduplicate_pickup_pos_sales()
    {
        using var admin = await Staff.AdminAsync(api);
        using var reportReader = await Staff.AdminAsync(api);

        var beforeAll = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=previous_period&channel=all");
        var beforeOnline = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=none&channel=online");
        var beforePos = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=none&channel=pos");

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var orgRef = await (await admin.PostAsJsonAsync(
            $"{AccountingRoot}/references/organizations",
            new ReferenceRequest($"ФОП Звіт {suffix}"),
            Ct)).ReadAsync<RegisterReference>();
        var storeRef = await (await admin.PostAsJsonAsync(
            $"{AccountingRoot}/references/stores",
            new ReferenceRequest($"Склад Звіт {suffix}"),
            Ct)).ReadAsync<RegisterReference>();
        var orgId = Guid.Parse(orgRef.Id);
        var storeId = Guid.Parse(storeRef.Id);
        var openDay = new DateOnly(2024, 1, 1);

        var cashAccount = await (await admin.PostAsJsonAsync(
            $"{AccountingRoot}/accounts",
            new CreateMoneyAccountRequest(orgId, $"Каса Звіт {suffix}", "cash", null, 0m, openDay),
            Ct)).ReadAsync<MoneyAccountRow>();
        var bankAccount = await (await admin.PostAsJsonAsync(
            $"{AccountingRoot}/accounts",
            new CreateMoneyAccountRequest(orgId, $"Банк Звіт {suffix}", "bank", "UA213223130000026007233566001", 0m, openDay),
            Ct)).ReadAsync<MoneyAccountRow>();

        var productA = await api.AddProductAsync("ruchnyi-instrument", $"Лійка Звіт A {suffix}", 300m, stock: 20);
        var productB = await api.AddProductAsync("ruchnyi-instrument", $"Лійка Звіт B {suffix}", 500m, stock: 20);

        (await admin.PostAsJsonAsync(
            $"{AccountingRoot}/warehouse/openings",
            new StockOpening(Guid.NewGuid(), orgId, storeId, productA.Id, 20m, openDay, $"Оп A {suffix}"),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(
            $"{AccountingRoot}/warehouse/openings",
            new StockOpening(Guid.NewGuid(), orgId, storeId, productB.Id, 20m, openDay, $"Оп B {suffix}"),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // 1. Online confirmed order (2 x 300 = 600 UAH, COD)
        var onlineOrder = await TestOrders.PlaceAsync(api, productA.Id, 2, 300m, CheckoutApiTests.UniquePhone());
        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{onlineOrder.Number}/status", new { status = "confirmed" }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // 2. Online pickup order (1 x 500 = 500 UAH) handed off & paid at POS (must NOT double count!)
        var pickupBody = CheckoutApiTests.Order(productB.Id, 1, "500.00", CheckoutApiTests.UniquePhone()) with
        {
            Delivery = new DeliveryRequest(DeliveryCodes.Pickup, null, null),
            Payment = new PaymentRequest(PaymentCodes.PayOnPickup),
        };
        var pickupOrder = await (await new CheckoutApiTests(api).PostOrderAsync(pickupBody, Guid.NewGuid().ToString()))
            .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
        var pickupPosSaleId = Guid.NewGuid();
        var pickupPosReq = new CreatePosSaleRequest(
            pickupPosSaleId,
            RegisterId: null,
            StoreId: storeId,
            Lines: [new PosSaleLineRequest(productB.Id, 1m, 500m)],
            CashAmount: 200m,
            CardAmount: 300m,
            IssueFiscalReceipt: false,
            OrgId: orgId,
            CashAccountId: cashAccount.Id,
            BankAccountId: bankAccount.Id,
            OrderNumber: pickupOrder.Number);
        (await admin.PostAsJsonAsync($"{PosRoot}/sales", pickupPosReq, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // 3. Direct POS sale (3 x 300 = 900 UAH, 10% discount -> 810 UAH, cash) + partial POS return (1 x 270 = 270 UAH)
        var directPosSaleId = Guid.NewGuid();
        var directPosReq = new CreatePosSaleRequest(
            directPosSaleId,
            RegisterId: null,
            StoreId: storeId,
            Lines: [new PosSaleLineRequest(productA.Id, 3m, 300m)],
            CashAmount: 810m,
            CardAmount: 0m,
            IssueFiscalReceipt: false,
            OrgId: orgId,
            CashAccountId: cashAccount.Id,
            DiscountPercent: 10m);
        (await admin.PostAsJsonAsync($"{PosRoot}/sales", directPosReq, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var posReturnId = Guid.NewGuid();
        var posReturnReq = new CreatePosReturnRequest(
            posReturnId,
            Lines: [new PosReturnLineRequest(productA.Id, 1m)],
            CashAmount: 270m,
            CardAmount: 0m,
            IssueFiscalReceipt: false,
            Reason: "Тестове повернення");
        (await admin.PostAsJsonAsync($"{PosRoot}/sales/{directPosSaleId}/return", posReturnReq, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var afterAll = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=previous_period&channel=all");
        var afterOnline = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=none&channel=online");
        var afterPos = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=none&channel=pos");

        // Online delta: +1 order (pickupOrder excluded because handed off to POS!), +600 UAH, +2 items
        (afterOnline.Current.Orders - beforeOnline.Current.Orders).ShouldBe(1);
        (Amount(afterOnline.Current.NetRevenue) - Amount(beforeOnline.Current.NetRevenue)).ShouldBe(600m);
        (afterOnline.Current.ItemsSold - beforeOnline.Current.ItemsSold).ShouldBe(2m);
        afterOnline.Previous.ShouldBeNull();

        // POS delta: +2 sales (pickup 500 + direct 810 = 1310 gross), -270 return = +1040 net, +90 discount, +3 items net (1+3-1)
        (afterPos.Current.Orders - beforePos.Current.Orders).ShouldBe(2);
        (Amount(afterPos.Current.GrossRevenue) - Amount(beforePos.Current.GrossRevenue)).ShouldBe(1310m);
        (Amount(afterPos.Current.Refunds) - Amount(beforePos.Current.Refunds)).ShouldBe(270m);
        (Amount(afterPos.Current.NetRevenue) - Amount(beforePos.Current.NetRevenue)).ShouldBe(1040m);
        (Amount(afterPos.Current.Discounts) - Amount(beforePos.Current.Discounts)).ShouldBe(90m);
        (afterPos.Current.RefundCount - beforePos.Current.RefundCount).ShouldBe(1);
        (afterPos.Current.ItemsSold - beforePos.Current.ItemsSold).ShouldBe(3m);
        (afterPos.PosLinkedPickupOrders - beforePos.PosLinkedPickupOrders).ShouldBe(1);
        (Amount(afterPos.PosLinkedPickupRevenue) - Amount(beforePos.PosLinkedPickupRevenue)).ShouldBe(500m);

        // Combined ALL delta: exact sum Online (+600, +1) + POS (+1040, +2) = +1640 UAH, +3 orders (ZERO double count!)
        (afterAll.Current.Orders - beforeAll.Current.Orders).ShouldBe(3);
        (Amount(afterAll.Current.NetRevenue) - Amount(beforeAll.Current.NetRevenue)).ShouldBe(1640m);
        (afterAll.PosLinkedPickupOrders - beforeAll.PosLinkedPickupOrders).ShouldBe(1);
        (Amount(afterAll.PosLinkedPickupRevenue) - Amount(beforeAll.PosLinkedPickupRevenue)).ShouldBe(500m);

        // Single-day response exposes 24 Kyiv hours summing to Current
        afterAll.Days.ShouldBe(1);
        afterAll.ByDay.Count.ShouldBe(1);
        afterAll.ByDay[0].Date.ShouldBe(KyivToday);
        afterAll.ByHour.Count.ShouldBe(24);
        afterAll.ByHour.Sum(h => h.Orders).ShouldBe(afterAll.Current.Orders);
        afterAll.ByHour.Sum(h => Amount(h.NetRevenue)).ShouldBe(Amount(afterAll.Current.NetRevenue));

        // Channel breakdown sums match Current
        afterAll.ByChannel.Sum(c => c.Orders).ShouldBe(afterAll.Current.Orders);
        afterAll.ByChannel.Sum(c => Amount(c.NetRevenue)).ShouldBe(Amount(afterAll.Current.NetRevenue));

        // Payment breakdown sums match Current net revenue (COD +600, Cash +200+810-270=+740, CardPOS +300)
        afterAll.ByPaymentMethod.Sum(p => Amount(p.Amount)).ShouldBe(Amount(afterAll.Current.NetRevenue));
        afterAll.ByPaymentMethod.ShouldContain(p => p.Method == "cash");
        afterAll.ByPaymentMethod.ShouldContain(p => p.Method == "card_pos");
        afterAll.ByPaymentMethod.ShouldContain(p => p.Method == "cod");

        // Top products include both sold items
        afterAll.TopProducts.ShouldContain(p => p.ProductId == productA.Id);
        afterPos.TopProducts.ShouldContain(p => p.ProductId == productB.Id);
    }

    [Fact]
    public async Task Reports_support_day_custom_week_and_comparison_modes()
    {
        using var admin = await Staff.AdminAsync(api);
        using var reportReader = await Staff.AdminAsync(api);

        // Use isolated historical dates with zero cross-test interference:
        // Target day: 2024-06-12 (Wednesday), Previous day: 2024-06-11 (Tuesday), Previous week: 2024-06-05 (Wednesday)
        var targetDay = new DateOnly(2024, 6, 12);
        var prevDay = targetDay.AddDays(-1);
        var prevWeekDay = targetDay.AddDays(-7);

        var product = await api.AddProductAsync("ruchnyi-instrument", $"Товар Порівняння {Guid.NewGuid():N}"[..36], 1000m, stock: 20);
        var orderTarget = await TestOrders.PlaceAsync(api, product.Id, 2, 1000m, CheckoutApiTests.UniquePhone()); // 2000
        var orderPrevDay = await TestOrders.PlaceAsync(api, product.Id, 1, 1000m, CheckoutApiTests.UniquePhone()); // 1000
        var orderPrevWeek = await TestOrders.PlaceAsync(api, product.Id, 3, 1000m, CheckoutApiTests.UniquePhone()); // 3000

        await api.WithDbAsync(async db =>
        {
            await db.Set<Order>().Where(o => o.Number == orderTarget.Number)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, OrderStatus.Completed)
                    .SetProperty(o => o.CreatedAt, KyivTime.StartOfDay(targetDay).AddHours(10)), Ct);
            await db.Set<Order>().Where(o => o.Number == orderPrevDay.Number)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, OrderStatus.Completed)
                    .SetProperty(o => o.CreatedAt, KyivTime.StartOfDay(prevDay).AddHours(11)), Ct);
            await db.Set<Order>().Where(o => o.Number == orderPrevWeek.Number)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, OrderStatus.Completed)
                    .SetProperty(o => o.CreatedAt, KyivTime.StartOfDay(prevWeekDay).AddHours(14)), Ct);
            return true;
        });

        // 1. Implicit day preset (date without preset) + previous_period
        var dayPrev = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?date=2024-06-12&compare=previous_period");
        dayPrev.Preset.ShouldBe("day");
        dayPrev.From.ShouldBe(targetDay);
        dayPrev.To.ShouldBe(targetDay);
        dayPrev.CompareFrom.ShouldBe(prevDay);
        dayPrev.CompareTo.ShouldBe(prevDay);
        Amount(dayPrev.Current.NetRevenue).ShouldBe(2000m);
        dayPrev.Current.Orders.ShouldBe(1);
        dayPrev.Previous.ShouldNotBeNull();
        Amount(dayPrev.Previous!.NetRevenue).ShouldBe(1000m);
        dayPrev.Previous.Orders.ShouldBe(1);
        dayPrev.ByHour.Count.ShouldBe(24);
        Amount(dayPrev.ByHour[10].NetRevenue).ShouldBe(2000m);
        Amount(dayPrev.ByHour[11].CompareNetRevenue!).ShouldBe(1000m);

        // 2. Same day with compare=previous_week
        var dayPrevWeek = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=day&date=2024-06-12&compare=previous_week");
        dayPrevWeek.CompareFrom.ShouldBe(prevWeekDay);
        dayPrevWeek.CompareTo.ShouldBe(prevWeekDay);
        Amount(dayPrevWeek.Previous!.NetRevenue).ShouldBe(3000m);
        Amount(dayPrevWeek.ByHour[14].CompareNetRevenue!).ShouldBe(3000m);

        // 3. Multi-day custom period (2024-06-10..2024-06-12) -> ByHour is empty, ByDay has 3 rows
        var multiDay = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=custom&from=2024-06-10&to=2024-06-12&compare=previous_week");
        multiDay.Days.ShouldBe(3);
        multiDay.ByHour.ShouldBeEmpty();
        multiDay.ByDay.Count.ShouldBe(3);
        Amount(multiDay.Current.NetRevenue).ShouldBe(3000m); // 1000 (Jun 11) + 2000 (Jun 12)
        Amount(multiDay.Previous!.NetRevenue).ShouldBe(3000m); // 3000 (Jun 5)
        multiDay.ByDay[2].Date.ShouldBe(targetDay);
        multiDay.ByDay[2].CompareDate.ShouldBe(prevWeekDay);
        Amount(multiDay.ByDay[2].NetRevenue).ShouldBe(2000m);
        Amount(multiDay.ByDay[2].CompareNetRevenue!).ShouldBe(3000m);

        // 4. Week & last_week presets return valid Monday-anchored ranges
        var week = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=week&compare=previous_week");
        week.From.DayOfWeek.ShouldBe(DayOfWeek.Monday);
        week.To.ShouldBe(KyivToday);
        week.CompareFrom.ShouldBe(week.From.AddDays(-7));
        week.CompareTo.ShouldBe(KyivToday.AddDays(-7));

        var lastWeek = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=last_week&compare=none");
        lastWeek.Days.ShouldBe(7);
        lastWeek.From.DayOfWeek.ShouldBe(DayOfWeek.Monday);
        lastWeek.To.DayOfWeek.ShouldBe(DayOfWeek.Sunday);
        lastWeek.Previous.ShouldBeNull();
        lastWeek.ByDay.ShouldAllBe(d => d.CompareDate == null && d.CompareNetRevenue == null);
    }

    [Fact]
    public async Task Reports_include_pulled_accounting_invoices_receipts_and_returns_without_double_counting()
    {
        using var reportReader = await Staff.AdminAsync(api);

        var targetDay = new DateOnly(2024, 7, 15);
        var prevDay = targetDay.AddDays(-1);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var dntradeCode = $"DN{suffix}";

        var catalogProduct = await api.AddProductAsync("ruchnyi-instrument", $"Шланг Стягнутий {suffix}", 600m, stock: 10);

        await api.WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE catalog.products
                SET navkolo_id = {"dntrade-code:" + dntradeCode}
                WHERE id = {catalogProduct.Id}
                """, Ct);

            var invId = Guid.NewGuid();
            var linkedReceiptByColId = Guid.NewGuid();
            var linkedReceiptByJsonId = Guid.NewGuid();
            var independentReceiptId = Guid.NewGuid();
            var returnId = Guid.NewGuid();
            var draftInvId = Guid.NewGuid();
            var bodyDeletedInvId = Guid.NewGuid();
            var incomingInvId = Guid.NewGuid();
            var usdInvId = Guid.NewGuid();
            var prevReceiptId = Guid.NewGuid();

            var invSourceId = $"inv-{suffix}";
            var posReceiptSourceId = $"rec-pos-{suffix}";

            var invDetails = $$"""
                {
                  "type": "3",
                  "status": "active",
                  "currency_iso": "UAH",
                  "date": "2024-07-15 10:15:00",
                  "payment_type": "iban",
                  "products": [
                    {
                      "product": { "code": "{{dntradeCode}}", "sku": "SKU-INV-{{suffix}}", "title": "Шланг Стягнутий" },
                      "quantity": 2,
                      "price": 600,
                      "total": 1200
                    }
                  ]
                }
                """;

            var linkedReceiptJsonDetails = $$"""
                {
                  "type": "6",
                  "status": "active",
                  "currency_iso": "UAH",
                  "date": "2024-07-15 10:16:00",
                  "parent_document": { "id": "{{invSourceId}}", "type": "3" },
                  "products": [
                    {
                      "product": { "code": "{{dntradeCode}}", "title": "Шланг Стягнутий" },
                      "quantity": 2,
                      "total": 1200
                    }
                  ]
                }
                """;

            var independentReceiptDetails = $$"""
                {
                  "type": "6",
                  "status": "active",
                  "currency_iso": "980",
                  "date": "2024-07-15T15:40:00Z",
                  "cash_sum": 500,
                  "card_sum": 350,
                  "products": [
                    {
                      "product": { "code": "{{dntradeCode}}", "title": "Шланг Стягнутий" },
                      "quantity": 1,
                      "total": 600
                    },
                    {
                      "product": { "code": "EXT-{{suffix}}", "sku": "SKU-EXT-{{suffix}}", "title": "Обприскувач ручний" },
                      "quantity": 1,
                      "total": 250
                    }
                  ]
                }
                """;

            var returnDetails = $$"""
                {
                  "type": "7",
                  "status": "активна",
                  "currency_iso": "UAH",
                  "date": "2024-07-15 16:05:00",
                  "cash_sum": 250,
                  "products": [
                    {
                      "product": { "code": "EXT-{{suffix}}", "sku": "SKU-EXT-{{suffix}}", "title": "Обприскувач ручний" },
                      "quantity": -1,
                      "total": -250
                    }
                  ]
                }
                """;

            var prevReceiptDetails = $$"""
                {
                  "type": "6",
                  "status": "active",
                  "currency_iso": "UAH",
                  "date": "2024-07-14 11:20:00",
                  "payment_type": "cash",
                  "products": [
                    {
                      "product": { "code": "{{dntradeCode}}", "title": "Шланг Стягнутий" },
                      "quantity": 1,
                      "total": 400
                    }
                  ]
                }
                """;

            // 1. Active pulled outgoing invoice (wholesale, 1200 UAH, hour 10, bank_transfer)
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    store_ids, partner_ref, partner_title, currency, total, details)
                VALUES (
                    {invId}, 'valko-dntrade', {invSourceId}, 'invoice', 'out', {"ВН-" + suffix}, {targetDay}, 'active',
                    ARRAY[]::text[], {"partner-" + suffix}, 'ТОВ Садівник', 'UAH', 1200, {invDetails}::jsonb)
                """, Ct);

            // 2a. Receipt linked via parent_ref column -> MUST NOT double-count
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    store_ids, parent_ref, currency, total, details)
                VALUES (
                    {linkedReceiptByColId}, 'valko-dntrade', {"rec-col-" + suffix}, 'receipt', 'cash', {"ЧК-1-" + suffix}, {targetDay}, 'active',
                    ARRAY[]::text[], {invSourceId}, 'UAH', 1200, {invDetails}::jsonb)
                """, Ct);

            // 2b. Receipt linked via details.parent_document.id -> MUST NOT double-count
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    store_ids, currency, total, details)
                VALUES (
                    {linkedReceiptByJsonId}, 'valko-dntrade', {"rec-json-" + suffix}, 'receipt', 'cash', {"ЧК-2-" + suffix}, {targetDay}, 'active',
                    ARRAY[]::text[], 'UAH', 1200, {linkedReceiptJsonDetails}::jsonb)
                """, Ct);

            // 3. Independent retail receipt (pos, 850 UAH, hour 15, cash 500 + card_pos 350)
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    store_ids, currency, total, details)
                VALUES (
                    {independentReceiptId}, 'valko-dntrade', {posReceiptSourceId}, 'receipt', 'cash', {"ЧК-POS-" + suffix}, {targetDay}, 'active',
                    ARRAY[]::text[], '980', 850, {independentReceiptDetails}::jsonb)
                """, Ct);

            // 4. Customer return tied to the POS receipt (-250 UAH, hour 16, cash refund 250)
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    store_ids, parent_ref, currency, total, details)
                VALUES (
                    {returnId}, 'valko-dntrade', {"ret-" + suffix}, 'customerReturn', '7', {"ПТ-" + suffix}, {targetDay}, 'активна',
                    ARRAY[]::text[], {posReceiptSourceId}, 'UAH', -250, {returnDetails}::jsonb)
                """, Ct);

            // 5. Excluded documents on targetDay (draft, body-deleted, incoming purchase, foreign currency)
            const string emptyJson = "{}";
            const string deletedJson = """{"status":"deleted"}""";
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    store_ids, currency, total, details)
                VALUES
                    ({draftInvId}, 'valko-dntrade', {"draft-" + suffix}, 'invoice', 'out', 'D1', {targetDay}, 'draft', ARRAY[]::text[], 'UAH', 9999, {emptyJson}::jsonb),
                    ({bodyDeletedInvId}, 'valko-dntrade', {"del-" + suffix}, 'invoice', 'out', 'D2', {targetDay}, 'active', ARRAY[]::text[], 'UAH', 8888, {deletedJson}::jsonb),
                    ({incomingInvId}, 'valko-dntrade', {"in-" + suffix}, 'invoice', 'in', 'D3', {targetDay}, 'active', ARRAY[]::text[], 'UAH', 7777, {emptyJson}::jsonb),
                    ({usdInvId}, 'valko-dntrade', {"usd-" + suffix}, 'invoice', 'out', 'D4', {targetDay}, 'active', ARRAY[]::text[], 'USD', 6666, {emptyJson}::jsonb)
                """, Ct);

            // 6. Previous day comparison receipt (400 UAH, hour 11, cash)
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    store_ids, currency, total, details)
                VALUES (
                    {prevReceiptId}, 'valko-dntrade', {"prev-" + suffix}, 'receipt', 'cash', {"ЧК-PREV-" + suffix}, {prevDay}, 'active',
                    ARRAY[]::text[], 'UAH', 400, {prevReceiptDetails}::jsonb)
                """, Ct);

            return true;
        });

        var report = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=day&date=2024-07-15&compare=previous_period&channel=all");

        // KPIs: Gross 2050 (1200 wholesale + 850 pos), Refunds 250, Net 1800, Orders 2, Items 3 (2+2-1), Customers 2
        Amount(report.Current.GrossRevenue).ShouldBe(2050m);
        Amount(report.Current.Refunds).ShouldBe(250m);
        report.Current.RefundCount.ShouldBe(1);
        Amount(report.Current.NetRevenue).ShouldBe(1800m);
        report.Current.Orders.ShouldBe(2);
        report.Current.ItemsSold.ShouldBe(3m);
        report.Current.UniqueCustomers.ShouldBe(2);

        report.Previous.ShouldNotBeNull();
        Amount(report.Previous!.NetRevenue).ShouldBe(400m);
        report.Previous.Orders.ShouldBe(1);

        // Daily row breakdown
        report.ByDay.Count.ShouldBe(1);
        Amount(report.ByDay[0].WholesaleRevenue).ShouldBe(1200m);
        report.ByDay[0].WholesaleOrders.ShouldBe(1);
        Amount(report.ByDay[0].PosRevenue).ShouldBe(600m);
        report.ByDay[0].PosOrders.ShouldBe(1);
        Amount(report.ByDay[0].CompareNetRevenue!).ShouldBe(400m);

        // Hourly breakdown (Kyiv wall clock hours 10, 15, 16; compare hour 11)
        report.ByHour.Count.ShouldBe(24);
        Amount(report.ByHour[10].NetRevenue).ShouldBe(1200m);
        report.ByHour[10].Orders.ShouldBe(1);
        Amount(report.ByHour[15].NetRevenue).ShouldBe(850m);
        report.ByHour[15].Orders.ShouldBe(1);
        Amount(report.ByHour[16].NetRevenue).ShouldBe(-250m);
        report.ByHour[16].Orders.ShouldBe(0);
        Amount(report.ByHour[11].CompareNetRevenue!).ShouldBe(400m);
        report.ByHour.Sum(h => Amount(h.NetRevenue)).ShouldBe(1800m);

        // Channel breakdown
        var posChannel = report.ByChannel.Single(c => c.Channel == "pos");
        Amount(posChannel.NetRevenue).ShouldBe(600m);
        posChannel.Orders.ShouldBe(1);
        var wholesaleChannel = report.ByChannel.Single(c => c.Channel == "wholesale");
        Amount(wholesaleChannel.NetRevenue).ShouldBe(1200m);
        wholesaleChannel.Orders.ShouldBe(1);

        // Payment breakdown: bank_transfer 1200, card_pos 350, cash 250 (500 - 250)
        report.ByPaymentMethod.Sum(p => Amount(p.Amount)).ShouldBe(1800m);
        Amount(report.ByPaymentMethod.Single(p => p.Method == "bank_transfer").Amount).ShouldBe(1200m);
        Amount(report.ByPaymentMethod.Single(p => p.Method == "card_pos").Amount).ShouldBe(350m);
        Amount(report.ByPaymentMethod.Single(p => p.Method == "cash").Amount).ShouldBe(250m);

        // Top products resolve dntrade-code -> canonical catalog product ID and match compare period
        report.TopProducts.Count.ShouldBe(1);
        var topProduct = report.TopProducts[0];
        topProduct.ProductId.ShouldBe(catalogProduct.Id);
        topProduct.Quantity.ShouldBe(3m);
        Amount(topProduct.Revenue).ShouldBe(1800m);
        topProduct.CompareQuantity.ShouldBe(1m);
        Amount(topProduct.CompareRevenue!).ShouldBe(400m);

        // Channel-filtered queries return isolated slices
        var posOnly = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=day&date=2024-07-15&compare=none&channel=pos");
        Amount(posOnly.Current.NetRevenue).ShouldBe(600m);
        posOnly.Current.Orders.ShouldBe(1);

        var wholesaleOnly = await reportReader.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=day&date=2024-07-15&compare=none&channel=wholesale");
        Amount(wholesaleOnly.Current.NetRevenue).ShouldBe(1200m);
        wholesaleOnly.Current.Orders.ShouldBe(1);

        // Freshness & pending-work diagnostics: draft outgoing invoice on 2024-07-15 and latest sale date >= 2024-07-15
        report.DraftOutgoingInvoices.ShouldBeGreaterThanOrEqualTo(1);
        report.LatestSaleDate.ShouldNotBeNull();
        report.LatestSaleDate!.Value.ShouldBeGreaterThanOrEqualTo(targetDay);
        posOnly.DraftOutgoingInvoices.ShouldBe(0);
        wholesaleOnly.DraftOutgoingInvoices.ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Reports_expose_unconfirmed_online_orders_and_gate_draft_diagnostics_by_accounting_permission()
    {
        using var admin = await Staff.AdminAsync(api);
        using var dashboardOnly = await TestRoles.LoginWithLegacyPermissionsAsync(api, admin, PermissionKeys.DashboardView);

        var targetDay = new DateOnly(2024, 8, 20);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var product = await api.AddProductAsync("ruchnyi-instrument", $"Лійка Діаг {suffix}", 250m, stock: 10);
        var newOrder = await TestOrders.PlaceAsync(api, product.Id, 1, 250m, CheckoutApiTests.UniquePhone());

        await api.WithDbAsync(async db =>
        {
            await db.Set<Order>().Where(o => o.Number == newOrder.Number)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, OrderStatus.New)
                    .SetProperty(o => o.CreatedAt, KyivTime.StartOfDay(targetDay).AddHours(12)), Ct);

            const string emptyJson = "{}";
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    store_ids, currency, total, details)
                VALUES (
                    {Guid.NewGuid()}, 'polivalko-native', {"draft-diag-" + suffix}, 'invoice', 'out', {"ВН-Ч-" + suffix},
                    {targetDay}, 'draft', ARRAY[]::text[], 'UAH', 900, {emptyJson}::jsonb)
                """, Ct);
            return true;
        });

        var accountingReport = await admin.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=day&date=2024-08-20&compare=none&channel=all");
        accountingReport.Current.Orders.ShouldBe(0);
        accountingReport.UnconfirmedOnlineOrders.ShouldBeGreaterThanOrEqualTo(1);
        accountingReport.DraftOutgoingInvoices.ShouldBeGreaterThanOrEqualTo(1);

        (await dashboardOnly.GetAsync($"{ReportsUrl}?preset=day&date=2024-08-20&compare=none&channel=all", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private static decimal Amount(MoneyDto money) => decimal.Parse(money.Value, CultureInfo.InvariantCulture);
}
