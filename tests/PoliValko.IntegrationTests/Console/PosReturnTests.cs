using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Domain;
using PoliValko.Console.Features.Accounting;
using PoliValko.Console.Features.Pos;
using PoliValko.Fiscal.Features.Settings;
using PoliValko.Fiscal.Integrations.Checkbox;
using PoliValko.Infrastructure.Idempotency;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Console.Orders;

namespace PoliValko.IntegrationTests;

[Collection("Payment settings")]
public sealed class PosReturnTests(ApiFactory api)
{
    private const string AccountingRoot = "/api/v1/console/accounting";
    private const string RegistersRoot = "/api/v1/console/settings/fiscal/registers";
    private const string PosRoot = "/api/v1/console/pos";
    private const string OrdersRoot = "/api/v1/console/orders";
    private const string License = "pos-return-license-key";
    private const string Password = "pos-return-cashier-password";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pos_return_endpoints_require_accounting_edit_post_and_pay_permissions()
    {
        using var admin = await Staff.AdminAsync(api);
        var saleId = Guid.NewGuid();
        var retId = Guid.NewGuid();
        var dummyReturn = new CreatePosReturnRequest(retId, [new PosReturnLineRequest(Guid.NewGuid(), 1m)], 10m, 0m);

        using var ordersOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.OrdersView);
        (await ordersOnly.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return", dummyReturn, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ordersOnly.PostAsync($"{PosRoot}/returns/{retId}/fiscalize", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var viewOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.AccountingView);
        (await viewOnly.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return", dummyReturn, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewOnly.PostAsync($"{PosRoot}/returns/{retId}/fiscalize", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var editOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.AccountingView, PermissionKeys.AccountingEdit);
        (await editOnly.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return", dummyReturn, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await editOnly.PostAsync($"{PosRoot}/returns/{retId}/fiscalize", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Pos_discount_and_partial_full_returns_restore_exact_stock_refund_fop_money_and_issue_checkbox_return_receipts()
    {
        var checkbox = new FakePosReturnCheckbox();
        await using var host = api.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddHttpClient(FiscalSettingsEndpoints.CheckClient).ConfigurePrimaryHttpMessageHandler(() => checkbox);
            services.AddHttpClient<CheckboxFiscalProvider>().ConfigurePrimaryHttpMessageHandler(() => checkbox);
        }));

        using var admin = host.CreateClient();
        (await admin.PostAsJsonAsync("/api/v1/console/auth/login", new { email = ApiFactory.AdminEmail, password = ApiFactory.TestPassword }, Ct)).EnsureSuccessStatusCode();
        var csrf = await admin.GetFromJsonAsync<CsrfTokenDto>("/api/v1/console/auth/csrf", Ct);
        admin.DefaultRequestHeaders.Add(CsrfHeaders.Token, csrf!.Token);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        try
        {
            // 1. Setup FOP 1 (owns shared warehouse stock) & FOP 2 (sells on POS + issues return receipts).
            var fop1Ref = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/organizations",
                new ReferenceRequest($"ФОП Склад {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var fop2Ref = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/organizations",
                new ReferenceRequest($"ФОП Каса {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var storeRef = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/stores",
                new ReferenceRequest($"Буча Склад {suffix}"), Ct)).ReadAsync<RegisterReference>();

            var fop1OrgId = Guid.Parse(fop1Ref.Id);
            var fop2OrgId = Guid.Parse(fop2Ref.Id);
            var storeId = Guid.Parse(storeRef.Id);

            // Save FOP 2 requisites with TaxId to verify thermal receipt context carries ІПН.
            (await admin.PutAsJsonAsync($"{AccountingRoot}/organizations/{fop2OrgId}/requisites",
                new SaveOrganizationRequisitesRequest($"ФОП Каса {suffix}", "3012345678", null, null, null, null, null, null, "Без ПДВ"), Ct))
                .StatusCode.ShouldBe(HttpStatusCode.OK);

            var openDay = new DateOnly(2025, 1, 1);
            var fop2Cash = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(fop2OrgId, $"Каса ФОП 2 {suffix}", "cash", null, 0m, openDay), Ct)).ReadAsync<MoneyAccountRow>();
            var fop2Bank = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(fop2OrgId, $"IBAN ФОП 2 {suffix}", "bank", "UA213223130000026007233566001", 0m, openDay), Ct)).ReadAsync<MoneyAccountRow>();

            var initialRegs = await admin.ReadAsync<FiscalRegistersDto>(RegistersRoot);
            var reg2Id = Guid.NewGuid();
            (await admin.PutAsJsonAsync($"{RegistersRoot}/{reg2Id}", new SaveFiscalRegisterRequest(
                initialRegs.Revision, fop2OrgId, $"ПРРО Каса {suffix}", IsEcommerce: false, ActiveInPos: true, Enabled: true,
                License, "posret", Password, ClearKeys: false), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // 2. Seed product stock = 10 on FOP 1's shared warehouse and connect shop stock.
            var product = await api.AddProductAsync("ruchnyi-instrument", $"Насадка POS {suffix}", 250m, stock: 10);
            (await admin.PostAsJsonAsync($"{AccountingRoot}/warehouse/openings",
                new StockOpening(Guid.NewGuid(), fop1OrgId, storeId, product.Id, 10m, openDay, $"Оп {suffix}"), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PostAsJsonAsync($"{AccountingRoot}/warehouse/shop-source/bulk",
                new ConnectWarehouseBulk(fop1OrgId, storeId, OverwriteExisting: true), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PutAsJsonAsync($"{AccountingRoot}/warehouse/default-shop-source",
                new SetDefaultWarehouseRequest(fop1OrgId, storeId), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // 3. Reject invalid DiscountPercent values.
            var negDisc = new CreatePosSaleRequest(Guid.NewGuid(), reg2Id, storeId, [new PosSaleLineRequest(product.Id, 1m, 250m)], 250m, 0m, DiscountPercent: -1m);
            (await admin.PostAsJsonAsync($"{PosRoot}/sales", negDisc, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            var overDisc = new CreatePosSaleRequest(Guid.NewGuid(), reg2Id, storeId, [new PosSaleLineRequest(product.Id, 1m, 250m)], 100m, 0m, DiscountPercent: 50.01m);
            (await admin.PostAsJsonAsync($"{PosRoot}/sales", overDisc, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            var extraDecDisc = new CreatePosSaleRequest(Guid.NewGuid(), reg2Id, storeId, [new PosSaleLineRequest(product.Id, 1m, 250m)], 225m, 0m, DiscountPercent: 10.123m);
            (await admin.PostAsJsonAsync($"{PosRoot}/sales", extraDecDisc, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

            // 4. Discounted POS Sale (3 x 250 = 750 -> 10% discount -> net unit price 225.00, total 675.00 = 275 cash + 400 card).
            var saleId = Guid.NewGuid();
            var saleReq = new CreatePosSaleRequest(
                saleId,
                reg2Id,
                storeId,
                [new PosSaleLineRequest(product.Id, 3m, 250m)],
                CashAmount: 275m,
                CardAmount: 400m,
                IssueFiscalReceipt: true,
                DiscountPercent: 10m);

            var saleResult = await (await admin.PostAsJsonAsync($"{PosRoot}/sales", saleReq, Ct)).ReadAsync<PosSaleResultDto>();
            saleResult.Subtotal.ShouldBe(750m);
            saleResult.DiscountPercent.ShouldBe(10m);
            saleResult.DiscountAmount.ShouldBe(75m);
            saleResult.Total.ShouldBe(675m);
            saleResult.OrganizationTaxId.ShouldBe("3012345678");
            saleResult.FiscalError.ShouldBeNull();
            saleResult.FiscalReceipt.ShouldNotBeNull();
            saleResult.FiscalReceipt!.FiscalCode.ShouldStartWith("FC-");

            // Verify Checkbox received net discounted price (22500 kop) and exact cash+card payments (27500 + 40000 = 67500 kop).
            using (var doc = JsonDocument.Parse(checkbox.SellRequests[saleId]))
            {
                var goodLine = doc.RootElement.GetProperty("goods").EnumerateArray().ShouldHaveSingleItem();
                goodLine.GetProperty("good").GetProperty("price").GetInt64().ShouldBe(22500);
                goodLine.GetProperty("quantity").GetInt64().ShouldBe(3000);
                (goodLine.TryGetProperty("is_return", out var ir) && ir.GetBoolean()).ShouldBeFalse();
                var payments = doc.RootElement.GetProperty("payments").EnumerateArray().ToList();
                payments.Single(p => p.GetProperty("type").GetString() == "CASH").GetProperty("value").GetInt64().ShouldBe(27500);
                payments.Single(p => p.GetProperty("type").GetString() == "CASHLESS").GetProperty("value").GetInt64().ShouldBe(40000);
            }

            // Stock dropped 10 -> 7 on FOP 1's shared warehouse.
            var afterSaleStock = (await admin.ReadAsync<RegisterPage<WarehouseBalance>>($"{AccountingRoot}/warehouse?store={storeId}")).Items
                .Single(w => w.ProductId == product.Id);
            afterSaleStock.OrgId.ShouldBe(fop1OrgId);
            afterSaleStock.Quantity.ShouldBe(7m);
            afterSaleStock.ShopQuantity.ShouldBe(7m);

            // 5. Partial Return #1: 1 unit @ 225.00 UAH refunded in Cash, with Checkbox RETURN receipt (is_return: true).
            var ret1Id = Guid.NewGuid();
            var ret1Req = new CreatePosReturnRequest(
                ret1Id,
                [new PosReturnLineRequest(product.Id, 1m)],
                CashAmount: 225m,
                CardAmount: 0m,
                IssueFiscalReceipt: true,
                Reason: "Не підійшов розмір");

            var ret1 = await (await admin.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return", ret1Req, Ct)).ReadAsync<PosReturnResultDto>();
            ret1.DocumentId.ShouldBe(ret1Id);
            ret1.SaleDocumentId.ShouldBe(saleId);
            ret1.SaleNumber.ShouldBe(saleResult.Number);
            ret1.Total.ShouldBe(225m);
            ret1.CashAmount.ShouldBe(225m);
            ret1.CardAmount.ShouldBe(0m);
            ret1.OrganizationTaxId.ShouldBe("3012345678");
            ret1.FiscalError.ShouldBeNull();
            ret1.FiscalReceipt.ShouldNotBeNull();
            ret1.FiscalReceipt!.FiscalCode.ShouldStartWith("FC-");

            // Verify Checkbox RETURN receipt payload has is_return: true and exact refunded amount.
            using (var doc = JsonDocument.Parse(checkbox.SellRequests[ret1Id]))
            {
                var goodLine = doc.RootElement.GetProperty("goods").EnumerateArray().ShouldHaveSingleItem();
                goodLine.GetProperty("good").GetProperty("price").GetInt64().ShouldBe(22500);
                goodLine.GetProperty("quantity").GetInt64().ShouldBe(1000);
                goodLine.GetProperty("is_return").GetBoolean().ShouldBeTrue();
                var payment = doc.RootElement.GetProperty("payments").EnumerateArray().ShouldHaveSingleItem();
                payment.GetProperty("type").GetString().ShouldBe("CASH");
                payment.GetProperty("value").GetInt64().ShouldBe(22500);
            }

            // Idempotent retry returns the same result without duplicating stock/money; mismatched retry gets 409.
            var ret1Retry = await (await admin.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return", ret1Req, Ct)).ReadAsync<PosReturnResultDto>();
            ret1Retry.DocumentId.ShouldBe(ret1Id);
            ret1Retry.FiscalReceipt!.FiscalCode.ShouldBe(ret1.FiscalReceipt.FiscalCode);
            (await admin.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return", ret1Req with { CashAmount = 0m, CardAmount = 225m }, Ct))
                .StatusCode.ShouldBe(HttpStatusCode.Conflict);

            // Stock restored 7 -> 8 strictly on FOP 1's shared warehouse (ZERO phantom stock row on FOP 2).
            var afterRet1Balances = (await admin.ReadAsync<RegisterPage<WarehouseBalance>>($"{AccountingRoot}/warehouse?store={storeId}")).Items
                .Where(w => w.ProductId == product.Id)
                .ToList();
            afterRet1Balances.ShouldHaveSingleItem().OrgId.ShouldBe(fop1OrgId);
            afterRet1Balances.Single().Quantity.ShouldBe(8m);
            afterRet1Balances.Single().ShopQuantity.ShouldBe(8m);

            // FOP 2 cash dropped 275 -> 50, bank stayed 400; return document has due = 0.00.
            var accountsAfterRet1 = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts");
            accountsAfterRet1.Single(a => a.Id == fop2Cash.Id).Balance.ShouldBe("50.00");
            accountsAfterRet1.Single(a => a.Id == fop2Bank.Id).Balance.ShouldBe("400.00");

            var ret1Ops = await admin.ReadAsync<InvoiceState>($"{AccountingRoot}/documents/{ret1Id}/operations");
            ret1Ops.Status.ShouldBe("posted");
            ret1Ops.Paid.ShouldBe("225.00");
            ret1Ops.Due.ShouldBe("0.00");

            // 6. Over-return (3 units when only 2 remain) MUST be rejected with 409 Conflict!
            var overReturnReq = new CreatePosReturnRequest(
                Guid.NewGuid(),
                [new PosReturnLineRequest(product.Id, 3m)],
                CashAmount: 675m,
                CardAmount: 0m,
                IssueFiscalReceipt: true);
            (await admin.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return", overReturnReq, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            // 7. Partial Return #2: remaining 2 units (450.00 = 50 cash + 400 card) during Checkbox outage, then /returns/{id}/fiscalize recovers!
            checkbox.FailNextSell = true;
            var ret2Id = Guid.NewGuid();
            var ret2Req = new CreatePosReturnRequest(
                ret2Id,
                [new PosReturnLineRequest(product.Id, 2m)],
                CashAmount: 50m,
                CardAmount: 400m,
                IssueFiscalReceipt: true,
                Reason: "Повне повернення решти");

            var ret2Failed = await (await admin.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return", ret2Req, Ct)).ReadAsync<PosReturnResultDto>();
            ret2Failed.Total.ShouldBe(450m);
            ret2Failed.FiscalReceipt.ShouldBeNull();
            ret2Failed.FiscalError.ShouldNotBeNullOrWhiteSpace();

            checkbox.FailNextSell = false;
            var ret2Recovered = await (await admin.PostAsync($"{PosRoot}/returns/{ret2Id}/fiscalize", null, Ct)).ReadAsync<PosReturnResultDto>();
            ret2Recovered.FiscalError.ShouldBeNull();
            ret2Recovered.FiscalReceipt.ShouldNotBeNull();
            ret2Recovered.FiscalReceipt!.FiscalCode.ShouldStartWith("FC-");

            using (var doc = JsonDocument.Parse(checkbox.SellRequests[ret2Id]))
            {
                var goodLine = doc.RootElement.GetProperty("goods").EnumerateArray().ShouldHaveSingleItem();
                goodLine.GetProperty("is_return").GetBoolean().ShouldBeTrue();
                goodLine.GetProperty("quantity").GetInt64().ShouldBe(2000);
                var payments = doc.RootElement.GetProperty("payments").EnumerateArray().ToList();
                payments.Single(p => p.GetProperty("type").GetString() == "CASH").GetProperty("value").GetInt64().ShouldBe(5000);
                payments.Single(p => p.GetProperty("type").GetString() == "CASHLESS").GetProperty("value").GetInt64().ShouldBe(40000);
            }

            // Full stock restored 8 -> 10 on FOP 1, both FOP 2 money accounts back to 0.00!
            var afterRet2Balances = (await admin.ReadAsync<RegisterPage<WarehouseBalance>>($"{AccountingRoot}/warehouse?store={storeId}")).Items
                .Where(w => w.ProductId == product.Id)
                .ToList();
            afterRet2Balances.ShouldHaveSingleItem().OrgId.ShouldBe(fop1OrgId);
            afterRet2Balances.Single().Quantity.ShouldBe(10m);
            afterRet2Balances.Single().ShopQuantity.ShouldBe(10m);

            var accountsAfterRet2 = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts");
            accountsAfterRet2.Single(a => a.Id == fop2Cash.Id).Balance.ShouldBe("0.00");
            accountsAfterRet2.Single(a => a.Id == fop2Bank.Id).Balance.ShouldBe("0.00");

            // Any further return after full return is rejected with 409 Conflict!
            var extraRetReq = new CreatePosReturnRequest(Guid.NewGuid(), [new PosReturnLineRequest(product.Id, 1m)], 225m, 0m);
            (await admin.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return", extraRetReq, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            // 8. Verify GET /pos/context includes our recent sale with discount, remaining=0, and both returns.
            var ctx = await admin.ReadAsync<PosContextDto>($"{PosRoot}/context");
            var recent = ctx.RecentSales.Single(s => s.DocumentId == saleId);
            recent.DiscountPercent.ShouldBe(10m);
            recent.Subtotal.ShouldBe(750m);
            recent.DiscountAmount.ShouldBe(75m);
            recent.OrganizationTaxId.ShouldBe("3012345678");
            var recentLine = recent.Lines.ShouldHaveSingleItem();
            recentLine.Quantity.ShouldBe(3m);
            recentLine.ReturnedQuantity.ShouldBe(3m);
            recentLine.RemainingQuantity.ShouldBe(0m);
            recent.Returns.Count.ShouldBe(2);
            recent.Returns.All(r => r.FiscalReceipt?.FiscalCode is not null).ShouldBeTrue();
        }
        finally
        {
            await api.WithDbAsync(db => db.Set<PlatformSetting>()
                .Where(s => s.Key == "fiscal.checkbox.v1"
                    || s.Key == "fiscal.registers.v1"
                    || s.Key == "catalog.default_warehouse.v1"
                    || s.Key == "accounting.organization_requisites.v1")
                .ExecuteDeleteAsync(Ct));
        }
    }

    [Fact]
    public async Task Pos_pickup_order_handoff_releases_reservation_and_deducts_stock_once_without_double_deduction()
    {
        var checkbox = new FakePosReturnCheckbox();
        await using var host = api.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddHttpClient(FiscalSettingsEndpoints.CheckClient).ConfigurePrimaryHttpMessageHandler(() => checkbox);
            services.AddHttpClient<CheckboxFiscalProvider>().ConfigurePrimaryHttpMessageHandler(() => checkbox);
        }));

        using var admin = host.CreateClient();
        (await admin.PostAsJsonAsync("/api/v1/console/auth/login", new { email = ApiFactory.AdminEmail, password = ApiFactory.TestPassword }, Ct)).EnsureSuccessStatusCode();
        var csrf = await admin.GetFromJsonAsync<CsrfTokenDto>("/api/v1/console/auth/csrf", Ct);
        admin.DefaultRequestHeaders.Add(CsrfHeaders.Token, csrf!.Token);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        try
        {
            var orgRef = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/organizations",
                new ReferenceRequest($"ФОП Самовивіз {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var storeRef = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/stores",
                new ReferenceRequest($"Склад Самовивіз {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var orgId = Guid.Parse(orgRef.Id);
            var storeId = Guid.Parse(storeRef.Id);

            var openDay = new DateOnly(2025, 1, 1);
            var cashAcc = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"Каса Самовивіз {suffix}", "cash", null, 0m, openDay), Ct)).ReadAsync<MoneyAccountRow>();

            var initialRegs = await admin.ReadAsync<FiscalRegistersDto>(RegistersRoot);
            var regId = Guid.NewGuid();
            (await admin.PutAsJsonAsync($"{RegistersRoot}/{regId}", new SaveFiscalRegisterRequest(
                initialRegs.Revision, orgId, $"ПРРО Самовивіз {suffix}", IsEcommerce: true, ActiveInPos: true, Enabled: true,
                License, "pickup", Password, ClearKeys: false), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // Seed product with EXACT stock = 3 linked to warehouse.
            var product = await api.AddProductAsync("ruchnyi-instrument", $"Секатор Самовивіз {suffix}", 300m, stock: 3);
            (await admin.PostAsJsonAsync($"{AccountingRoot}/warehouse/openings",
                new StockOpening(Guid.NewGuid(), orgId, storeId, product.Id, 3m, openDay, $"Оп {suffix}"), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PostAsJsonAsync($"{AccountingRoot}/warehouse/shop-source/bulk",
                new ConnectWarehouseBulk(orgId, storeId, OverwriteExisting: true), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PutAsJsonAsync($"{AccountingRoot}/warehouse/default-shop-source",
                new SetDefaultWarehouseRequest(orgId, storeId), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // Create an online Pickup order reserving ALL 3 units (so free available stock = 0!).
            using var createOrderMsg = new HttpRequestMessage(HttpMethod.Post, OrdersRoot)
            {
                Content = JsonContent.Create(new ConsoleCreateOrderRequest(
                    [new CartLineRequest(product.Id, 3)],
                    "Іван Самовивіз",
                    "+380671234567",
                    null,
                    new DeliveryRequest(DeliveryCodes.Pickup, null, null),
                    PaymentCodes.PayOnPickup)),
            };
            createOrderMsg.Headers.Add(IdempotencyHeaders.Key, Guid.NewGuid().ToString("N"));
            var orderResp = await admin.SendAsync(createOrderMsg, Ct);
            orderResp.StatusCode.ShouldBe(HttpStatusCode.Created);
            var createdOrder = await orderResp.ReadAsync<ConsoleOrderDto>(HttpStatusCode.Created);
            createdOrder.DeliveryMethod.ShouldBe(DeliveryCodes.Pickup);

            // Verify all 3 units are currently reserved in catalog.product_stock.
            var beforeStock = await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == product.Id, Ct));
            beforeStock.Quantity.ShouldBe(3m);
            beforeStock.ReservedQuantity.ShouldBe(3m);

            // Checkout pickup order via POS — MUST release reservation and deduct stock ONCE (3 -> 0)!
            var saleId = Guid.NewGuid();
            var saleReq = new CreatePosSaleRequest(
                saleId,
                regId,
                storeId,
                [new PosSaleLineRequest(product.Id, 3m, 300m)],
                CashAmount: 900m,
                CardAmount: 0m,
                IssueFiscalReceipt: true,
                OrderNumber: createdOrder.Number);

            var saleResult = await (await admin.PostAsJsonAsync($"{PosRoot}/sales", saleReq, Ct)).ReadAsync<PosSaleResultDto>();
            saleResult.OrderNumber.ShouldBe(createdOrder.Number);
            saleResult.Total.ShouldBe(900m);
            saleResult.FiscalReceipt.ShouldNotBeNull();

            // Verify stock was deducted ONCE (quantity = 0, reserved = 0), reservation is consumed & released!
            var afterCatalogStock = await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == product.Id, Ct));
            afterCatalogStock.Quantity.ShouldBe(0m);
            afterCatalogStock.ReservedQuantity.ShouldBe(0m);

            var afterWh = (await admin.ReadAsync<RegisterPage<WarehouseBalance>>($"{AccountingRoot}/warehouse?store={storeId}")).Items
                .Single(w => w.ProductId == product.Id);
            afterWh.Quantity.ShouldBe(0m);
            afterWh.ShopQuantity.ShouldBe(0m);

            var orderAfter = await api.WithDbAsync(db => db.Set<Order>().AsNoTracking().SingleAsync(o => o.Number == createdOrder.Number, Ct));
            orderAfter.Status.ShouldBe(OrderStatus.Completed);
            orderAfter.PaymentStatus.ShouldBe(PaymentStatus.Succeeded);

            var resRow = await api.WithDbAsync(db => db.Set<StockReservation>().AsNoTracking().SingleAsync(r => r.OrderId == orderAfter.Id && r.ProductId == product.Id, Ct));
            resRow.Released.ShouldBeTrue();
            resRow.Consumed.ShouldBeTrue();

            var accounts = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts");
            accounts.Single(a => a.Id == cashAcc.Id).Balance.ShouldBe("900.00");

            // Attempting to checkout the same completed pickup order again returns 409 Conflict.
            var duplicateOrderSale = saleReq with { Id = Guid.NewGuid() };
            (await admin.PostAsJsonAsync($"{PosRoot}/sales", duplicateOrderSale, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            // Idempotent retry of the SAME saleId still returns 200 OK.
            var idempotentRetry = await (await admin.PostAsJsonAsync($"{PosRoot}/sales", saleReq, Ct)).ReadAsync<PosSaleResultDto>();
            idempotentRetry.DocumentId.ShouldBe(saleId);
            idempotentRetry.OrderNumber.ShouldBe(createdOrder.Number);
        }
        finally
        {
            await api.WithDbAsync(db => db.Set<PlatformSetting>()
                .Where(s => s.Key == "fiscal.checkbox.v1" || s.Key == "fiscal.registers.v1" || s.Key == "catalog.default_warehouse.v1")
                .ExecuteDeleteAsync(Ct));
        }
    }

    private sealed class FakePosReturnCheckbox : HttpMessageHandler
    {
        private Guid? _shiftId;
        private string _shiftStatus = "CLOSED";
        private string _shiftOpenedAt = DateTimeOffset.UtcNow.ToString("O");

        public bool FailNextSell { get; set; }

        public ConcurrentDictionary<Guid, string> SellRequests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var bodyText = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);

            if (path == "/api/v1/cashier/signin")
            {
                return bodyText.Contains(Password, StringComparison.Ordinal)
                    ? JsonOk("""{"access_token":"pos-ret-token"}""")
                    : JsonResp(HttpStatusCode.Unauthorized, """{"message":"Unauthorized"}""");
            }

            if (!request.Headers.TryGetValues("X-License-Key", out var keys) || keys.Single() != License)
                return JsonResp(HttpStatusCode.Forbidden, """{"message":"Invalid license"}""");

            if (path == "/api/v1/cash-registers/info")
                return JsonOk("""{"fiscal_number":"4000777666","address":"Буча"}""");

            if (path == "/api/v1/cashier/shift")
            {
                return _shiftId is { } sid && _shiftStatus != "CLOSED"
                    ? JsonOk($$$"""{"id":"{{{sid}}}","status":"{{{_shiftStatus}}}","opened_at":"{{{_shiftOpenedAt}}}"}""")
                    : JsonResp(HttpStatusCode.NotFound, """{"message":"No shift"}""");
            }

            if (path == "/api/v1/shifts" && request.Method == HttpMethod.Post)
            {
                _shiftId = Guid.NewGuid();
                _shiftStatus = "OPENED";
                _shiftOpenedAt = DateTimeOffset.UtcNow.ToString("O");
                return JsonOk($$$"""{"id":"{{{_shiftId}}}","status":"OPENED","opened_at":"{{{_shiftOpenedAt}}}"}""");
            }

            if (path == "/api/v1/shifts/close" && request.Method == HttpMethod.Post)
            {
                _shiftStatus = "CLOSED";
                return JsonOk($$$"""{"id":"{{{_shiftId}}}","status":"CLOSED","opened_at":"{{{_shiftOpenedAt}}}"}""");
            }

            if (path.StartsWith("/api/v1/shifts/", StringComparison.Ordinal) && request.Method == HttpMethod.Get)
            {
                var idPart = path["/api/v1/shifts/".Length..];
                return JsonOk($$$"""{"id":"{{{idPart}}}","status":"{{{_shiftStatus}}}","opened_at":"{{{_shiftOpenedAt}}}"}""");
            }

            if (path == "/api/v1/receipts/sell" && request.Method == HttpMethod.Post)
            {
                if (FailNextSell)
                    return JsonResp(HttpStatusCode.ServiceUnavailable, """{"message":"Checkbox temporary outage"}""");

                using var parsed = JsonDocument.Parse(bodyText);
                var receiptId = parsed.RootElement.GetProperty("id").GetGuid();
                SellRequests[receiptId] = bodyText;
                return JsonOk($$$"""{"id":"{{{receiptId}}}","status":"CREATED"}""");
            }

            if (path.StartsWith("/api/v1/receipts/", StringComparison.Ordinal) && request.Method == HttpMethod.Get)
            {
                var idPart = path["/api/v1/receipts/".Length..];
                var shortCode = idPart.Replace("-", "")[..8].ToUpperInvariant();
                return JsonOk($$$"""{"id":"{{{idPart}}}","status":"DONE","fiscal_code":"FC-{{{shortCode}}}"}""");
            }

            return JsonResp(HttpStatusCode.NotFound, """{"message":"Unknown endpoint"}""");
        }

        private static HttpResponseMessage JsonOk(string json) => JsonResp(HttpStatusCode.OK, json);

        private static HttpResponseMessage JsonResp(HttpStatusCode status, string json) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
