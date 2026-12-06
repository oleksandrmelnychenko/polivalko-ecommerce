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
    public async Task Reports_require_dashboard_view_and_gate_accounting_channels_by_accounting_view()
    {
        using var admin = await Staff.AdminAsync(api);

        using var ordersOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.OrdersView);
        (await ordersOnly.GetAsync(ReportsUrl, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var dashboardOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.DashboardView);
        var allResp = await dashboardOnly.GetAsync($"{ReportsUrl}?preset=today&channel=all", Ct);
        allResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        allResp.Headers.CacheControl?.NoStore.ShouldBeTrue();
        var allDto = await allResp.ReadAsync<SalesReportDto>();
        allDto.IncludesAccounting.ShouldBeFalse();
        allDto.ByChannel.ShouldAllBe(c => c.Channel == "online");

        var onlineDto = await dashboardOnly.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&channel=online");
        onlineDto.IncludesAccounting.ShouldBeFalse();

        (await dashboardOnly.GetAsync($"{ReportsUrl}?preset=today&channel=pos", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await dashboardOnly.GetAsync($"{ReportsUrl}?preset=today&channel=wholesale", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var withAccounting = await TestRoles.LoginWithPermissionsAsync(
            api,
            admin,
            PermissionKeys.DashboardView,
            PermissionKeys.AccountingView);
        var accountingDto = await withAccounting.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&channel=pos");
        accountingDto.IncludesAccounting.ShouldBeTrue();
        accountingDto.Channel.ShouldBe("pos");
    }

    [Fact]
    public async Task Reports_validate_query_parameters()
    {
        using var manager = await Staff.ManagerAsync(api);

        var badPreset = await manager.GetAsync($"{ReportsUrl}?preset=century", Ct);
        badPreset.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await badPreset.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("preset");

        var badCompare = await manager.GetAsync($"{ReportsUrl}?preset=today&compare=last_decade", Ct);
        badCompare.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await badCompare.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("compare");

        var badChannel = await manager.GetAsync($"{ReportsUrl}?preset=today&channel=marketplace", Ct);
        badChannel.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await badChannel.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("channel");

        var missingDate = await manager.GetAsync($"{ReportsUrl}?preset=day", Ct);
        missingDate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await missingDate.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("date");

        var invertedCustom = await manager.GetAsync($"{ReportsUrl}?preset=custom&from=2026-05-10&to=2026-05-01", Ct);
        invertedCustom.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await invertedCustom.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("to");

        var tooLong = await manager.GetAsync($"{ReportsUrl}?preset=custom&from=2024-01-01&to=2026-01-01", Ct);
        tooLong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await tooLong.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("to");
    }

    [Fact]
    public async Task Reports_aggregate_online_pos_returns_and_deduplicate_pickup_pos_sales()
    {
        using var admin = await Staff.AdminAsync(api);
        using var manager = await Staff.ManagerAsync(api);

        var beforeAll = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=previous_period&channel=all");
        var beforeOnline = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=none&channel=online");
        var beforePos = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=none&channel=pos");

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
        var pickupOrder = await TestOrders.PlaceAsync(api, productB.Id, 1, 500m, CheckoutApiTests.UniquePhone());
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

        var afterAll = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=previous_period&channel=all");
        var afterOnline = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=none&channel=online");
        var afterPos = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=today&compare=none&channel=pos");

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
        afterAll.TopProducts.ShouldContain(p => p.ProductId == productB.Id);
    }

    [Fact]
    public async Task Reports_support_day_custom_week_and_comparison_modes()
    {
        using var admin = await Staff.AdminAsync(api);
        using var manager = await Staff.ManagerAsync(api);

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
        var dayPrev = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?date=2024-06-12&compare=previous_period");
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
        var dayPrevWeek = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=day&date=2024-06-12&compare=previous_week");
        dayPrevWeek.CompareFrom.ShouldBe(prevWeekDay);
        dayPrevWeek.CompareTo.ShouldBe(prevWeekDay);
        Amount(dayPrevWeek.Previous!.NetRevenue).ShouldBe(3000m);
        Amount(dayPrevWeek.ByHour[14].CompareNetRevenue!).ShouldBe(3000m);

        // 3. Multi-day custom period (2024-06-10..2024-06-12) -> ByHour is empty, ByDay has 3 rows
        var multiDay = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=custom&from=2024-06-10&to=2024-06-12&compare=previous_week");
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
        var week = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=week&compare=previous_week");
        week.From.DayOfWeek.ShouldBe(DayOfWeek.Monday);
        week.To.ShouldBe(KyivToday);
        week.CompareFrom.ShouldBe(week.From.AddDays(-7));
        week.CompareTo.ShouldBe(KyivToday.AddDays(-7));

        var lastWeek = await manager.ReadAsync<SalesReportDto>($"{ReportsUrl}?preset=last_week&compare=none");
        lastWeek.Days.ShouldBe(7);
        lastWeek.From.DayOfWeek.ShouldBe(DayOfWeek.Monday);
        lastWeek.To.DayOfWeek.ShouldBe(DayOfWeek.Sunday);
        lastWeek.Previous.ShouldBeNull();
        lastWeek.ByDay.ShouldAllBe(d => d.CompareDate == null && d.CompareNetRevenue == null);
    }

    private static decimal Amount(MoneyDto money) => decimal.Parse(money.Value, CultureInfo.InvariantCulture);
}
