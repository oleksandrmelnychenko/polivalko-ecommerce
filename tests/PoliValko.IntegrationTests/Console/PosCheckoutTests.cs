using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Console.Features.Accounting;
using PoliValko.Console.Features.Pos;
using PoliValko.Fiscal.Contracts;
using PoliValko.Fiscal.Features.Settings;
using PoliValko.Fiscal.Integrations.Checkbox;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.IntegrationTests;

[Collection("Payment settings")]
public sealed class PosCheckoutTests(ApiFactory api)
{
    private const string AccountingRoot = "/api/v1/console/accounting";
    private const string RegistersRoot = "/api/v1/console/settings/fiscal/registers";
    private const string PosRoot = "/api/v1/console/pos";
    private const string License = "pos-test-license-key";
    private const string Password = "pos-test-cashier-password";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pos_endpoints_require_accounting_permissions()
    {
        using var admin = await Staff.AdminAsync(api);
        using var ordersOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.OrdersView);
        (await ordersOnly.GetAsync($"{PosRoot}/context", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ordersOnly.GetAsync($"{PosRoot}/lookup?q=test", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var viewOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.AccountingView);
        (await viewOnly.GetAsync($"{PosRoot}/context", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var dummySale = new CreatePosSaleRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [new PosSaleLineRequest(Guid.NewGuid(), 1m, 10m)], 10m, 0m);
        (await viewOnly.PostAsJsonAsync($"{PosRoot}/sales", dummySale, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var dummyRegisterId = Guid.NewGuid();
        (await viewOnly.PostAsync($"{PosRoot}/shifts/{dummyRegisterId}/open", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewOnly.PostAsync($"{PosRoot}/shifts/{dummyRegisterId}/close", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Pos_barcode_lookup_cash_and_mixed_checkout_deduct_shared_stock_post_fop_money_and_issue_checkbox_receipts()
    {
        var checkbox = new FakePosCheckbox();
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
            // 1. Setup 2 FOP organizations and 1 shared warehouse ("Головний Буча").
            var fop1Ref = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/organizations",
                new ReferenceRequest($"ФОП Валко Анатолій {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var fop2Ref = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/organizations",
                new ReferenceRequest($"ФОП Валко Віталій {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var storeRef = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/stores",
                new ReferenceRequest($"Головний Буча {suffix}"), Ct)).ReadAsync<RegisterReference>();

            var fop1OrgId = Guid.Parse(fop1Ref.Id);
            var fop2OrgId = Guid.Parse(fop2Ref.Id);
            var storeId = Guid.Parse(storeRef.Id);

            // 2. Setup Cashbox & Bank accounts for both FOPs.
            var openDay = new DateOnly(2025, 1, 1);
            var fop1Cash = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(fop1OrgId, $"Каса ФОП 1 {suffix}", "cash", null, 0m, openDay), Ct)).ReadAsync<MoneyAccountRow>();
            var fop2Cash = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(fop2OrgId, $"Каса ФОП 2 {suffix}", "cash", null, 0m, openDay), Ct)).ReadAsync<MoneyAccountRow>();
            var fop2Bank = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(fop2OrgId, $"IBAN ФОП 2 {suffix}", "bank", "UA213223130000026007233566001", 0m, openDay), Ct)).ReadAsync<MoneyAccountRow>();

            // 3. Configure 2 Checkbox PRROs (one per FOP) and mark both active in POS.
            var initialRegs = await admin.ReadAsync<FiscalRegistersDto>(RegistersRoot);
            var reg1Id = Guid.NewGuid();
            var afterReg1 = await (await admin.PutAsJsonAsync($"{RegistersRoot}/{reg1Id}", new SaveFiscalRegisterRequest(
                initialRegs.Revision, fop1OrgId, $"Каса Анатолій {suffix}", IsEcommerce: true, ActiveInPos: true, Enabled: true,
                License, "anvalko", Password, ClearKeys: false), Ct)).ReadAsync<FiscalRegistersDto>();

            var reg2Id = Guid.NewGuid();
            var afterReg2 = await (await admin.PutAsJsonAsync($"{RegistersRoot}/{reg2Id}", new SaveFiscalRegisterRequest(
                afterReg1.Revision, fop2OrgId, $"Каса Віталій {suffix}", IsEcommerce: false, ActiveInPos: true, Enabled: true,
                License, "vvalko", Password, ClearKeys: false), Ct)).ReadAsync<FiscalRegistersDto>();
            afterReg2.Registers.Count(r => r.ActiveInPos).ShouldBeGreaterThanOrEqualTo(2);

            // 4. Create product with barcode attribute, seed shared warehouse stock under fop1OrgId, and connect shop stock.
            var barcode = $"482000{suffix[..7]}";
            var product = await api.AddProductAsync("ruchnyi-instrument", $"Шланг POS {suffix}", 250m, stock: 10);
            await api.WithDbAsync(async db =>
            {
                db.Set<ProductAttribute>().Add(new ProductAttribute
                {
                    Id = Guid.NewGuid(),
                    ProductId = product.Id,
                    Name = "Штрихкод",
                    Value = barcode,
                    SortOrder = 1,
                });
                await db.SaveChangesAsync(Ct);
                return true;
            });

            (await admin.PostAsJsonAsync($"{AccountingRoot}/warehouse/openings",
                new StockOpening(Guid.NewGuid(), fop1OrgId, storeId, product.Id, 10m, openDay, $"Оп {suffix}"), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PostAsJsonAsync($"{AccountingRoot}/warehouse/shop-source/bulk",
                new ConnectWarehouseBulk(fop1OrgId, storeId, OverwriteExisting: true), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PutAsJsonAsync($"{AccountingRoot}/warehouse/default-shop-source",
                new SetDefaultWarehouseRequest(fop1OrgId, storeId), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // 5. Verify POS Context resolves both registers with their FOP accounts and default shared store.
            var ctx = await admin.ReadAsync<PosContextDto>($"{PosRoot}/context");
            ctx.DefaultStoreId.ShouldBe(storeId);
            var ctxReg1 = ctx.Registers.Single(r => r.Id == reg1Id);
            ctxReg1.OrgId.ShouldBe(fop1OrgId);
            ctxReg1.CashAccountId.ShouldBe(fop1Cash.Id);
            var ctxReg2 = ctx.Registers.Single(r => r.Id == reg2Id);
            ctxReg2.OrgId.ShouldBe(fop2OrgId);
            ctxReg2.CashAccountId.ShouldBe(fop2Cash.Id);
            ctxReg2.BankAccountId.ShouldBe(fop2Bank.Id);

            // 6. Verify barcode exact-match lookup.
            var lookup = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q={Uri.EscapeDataString(barcode)}&storeId={storeId}");
            var found = lookup.ShouldHaveSingleItem();
            found.Id.ShouldBe(product.Id);
            found.Barcode.ShouldBe(barcode);
            found.Price.ShouldBe(250m);
            found.Stock.ShouldBe(10m);
            found.ExactMatch.ShouldBeTrue();

            // 7. Shift status, open, close lifecycle via Checkbox.
            var shiftInitial = await admin.ReadAsync<PosShiftStatus>($"{PosRoot}/shifts/{reg1Id}");
            shiftInitial.Status.ShouldBe("CLOSED");
            var shiftOpened = await (await admin.PostAsync($"{PosRoot}/shifts/{reg1Id}/open", null, Ct)).ReadAsync<PosShiftStatus>();
            shiftOpened.Status.ShouldBe("OPENED");
            shiftOpened.IsStub.ShouldBeFalse();

            // 8. Cash POS sale on FOP 1 (qty 2 x 250 = 500 UAH).
            var cashSaleId = Guid.NewGuid();
            var cashReq = new CreatePosSaleRequest(
                cashSaleId,
                reg1Id,
                storeId,
                [new PosSaleLineRequest(product.Id, 2m, 250m)],
                CashAmount: 500m,
                CardAmount: 0m,
                IssueFiscalReceipt: true);

            var cashResult = await (await admin.PostAsJsonAsync($"{PosRoot}/sales", cashReq, Ct)).ReadAsync<PosSaleResultDto>();
            cashResult.DocumentId.ShouldBe(cashSaleId);
            cashResult.Total.ShouldBe(500m);
            cashResult.CashAmount.ShouldBe(500m);
            cashResult.CardAmount.ShouldBe(0m);
            cashResult.OrgId.ShouldBe(fop1OrgId);
            cashResult.FiscalError.ShouldBeNull();
            cashResult.FiscalReceipt.ShouldNotBeNull();
            cashResult.FiscalReceipt!.IsStub.ShouldBeFalse();
            cashResult.FiscalReceipt.FiscalCode.ShouldStartWith("FC-");
            cashResult.FiscalReceipt.ReceiptUrl.ShouldBe($"https://check.checkbox.ua/{cashSaleId}");

            // Zero-price line is rejected (Checkbox rejects 0.00 UAH lines).
            var zeroPriceReq = new CreatePosSaleRequest(
                Guid.NewGuid(),
                reg1Id,
                storeId,
                [new PosSaleLineRequest(product.Id, 1m, 0m)],
                CashAmount: 0m,
                CardAmount: 0m,
                IssueFiscalReceipt: true);
            (await admin.PostAsJsonAsync($"{PosRoot}/sales", zeroPriceReq, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

            // Idempotent retry returns the same result without duplicating stock or money movements; mismatched retry gets 409 Conflict.
            var cashRetry = await (await admin.PostAsJsonAsync($"{PosRoot}/sales", cashReq, Ct)).ReadAsync<PosSaleResultDto>();
            cashRetry.DocumentId.ShouldBe(cashSaleId);
            cashRetry.IssueFiscalReceipt.ShouldBeTrue();
            cashRetry.FiscalReceipt!.FiscalCode.ShouldBe(cashResult.FiscalReceipt.FiscalCode);

            var mismatchedRetry = cashReq with { CashAmount = 400m, CardAmount = 100m };
            (await admin.PostAsJsonAsync($"{PosRoot}/sales", mismatchedRetry, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            // Verify native document card & invoice operations state.
            var invoiceState = await admin.ReadAsync<InvoiceState>($"{AccountingRoot}/documents/{cashSaleId}/operations");
            invoiceState.Status.ShouldBe("posted");
            invoiceState.Paid.ShouldBe("500.00");
            invoiceState.Due.ShouldBe("0.00");
            invoiceState.Payments.ShouldHaveSingleItem().AccountId.ShouldBe(fop1Cash.Id);

            // Verify stock deducted from 10 -> 8 on warehouse AND synced to catalog shop stock.
            var afterCashStock = (await admin.ReadAsync<RegisterPage<WarehouseBalance>>($"{AccountingRoot}/warehouse?store={storeId}")).Items
                .Single(w => w.ProductId == product.Id);
            afterCashStock.Quantity.ShouldBe(8m);
            afterCashStock.ShopQuantity.ShouldBe(8m);

            // 9. Mixed payment (200 cash + 300 card = 500 UAH) on FOP 2 selling from the SHARED warehouse!
            var mixedSaleId = Guid.NewGuid();
            var mixedReq = new CreatePosSaleRequest(
                mixedSaleId,
                reg2Id,
                storeId,
                [new PosSaleLineRequest(product.Id, 2m, 250m)],
                CashAmount: 200m,
                CardAmount: 300m,
                IssueFiscalReceipt: true);

            var mixedResult = await (await admin.PostAsJsonAsync($"{PosRoot}/sales", mixedReq, Ct)).ReadAsync<PosSaleResultDto>();
            mixedResult.OrgId.ShouldBe(fop2OrgId);
            mixedResult.CashAmount.ShouldBe(200m);
            mixedResult.CardAmount.ShouldBe(300m);
            mixedResult.FiscalError.ShouldBeNull();
            mixedResult.FiscalReceipt.ShouldNotBeNull();

            // Verify Checkbox received BOTH CASH (20000 kop) and CASHLESS (30000 kop) payments!
            var recordedMixedPayload = checkbox.SellRequests[mixedSaleId];
            using (var doc = JsonDocument.Parse(recordedMixedPayload))
            {
                var payments = doc.RootElement.GetProperty("payments").EnumerateArray().ToList();
                payments.Count.ShouldBe(2);
                payments.Single(p => p.GetProperty("type").GetString() == "CASH").GetProperty("value").GetInt64().ShouldBe(20000);
                payments.Single(p => p.GetProperty("type").GetString() == "CASHLESS").GetProperty("value").GetInt64().ShouldBe(30000);
            }

            // Verify shared warehouse stock dropped 8 -> 6 and money went into FOP 1 & FOP 2 accounts accurately.
            var afterMixedStock = (await admin.ReadAsync<RegisterPage<WarehouseBalance>>($"{AccountingRoot}/warehouse?store={storeId}")).Items
                .Single(w => w.ProductId == product.Id);
            afterMixedStock.Quantity.ShouldBe(6m);
            afterMixedStock.ShopQuantity.ShouldBe(6m);

            var accountsAfter = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts");
            accountsAfter.Single(a => a.Id == fop1Cash.Id).Balance.ShouldBe("500.00");
            accountsAfter.Single(a => a.Id == fop2Cash.Id).Balance.ShouldBe("200.00");
            accountsAfter.Single(a => a.Id == fop2Bank.Id).Balance.ShouldBe("300.00");

            // Verify FOP 1's shared-warehouse movement history includes FOP 2's sale.
            var sharedMovements = await admin.ReadAsync<RegisterPage<WarehouseMovement>>(
                $"{AccountingRoot}/warehouse/{product.Id}/movements?org={fop1OrgId}&store={storeId}");
            sharedMovements.Items.ShouldContain(m => m.Id == mixedSaleId && m.Change == -2m);

            // 10. Graceful Checkbox failure: sale STILL commits, then /fiscalize succeeds once Checkbox recovers.
            checkbox.FailNextSell = true;
            var retrySaleId = Guid.NewGuid();
            var retryReq = new CreatePosSaleRequest(
                retrySaleId,
                reg1Id,
                storeId,
                [new PosSaleLineRequest(product.Id, 1m, 250m)],
                CashAmount: 250m,
                CardAmount: 0m,
                IssueFiscalReceipt: true);

            var failedFiscalResult = await (await admin.PostAsJsonAsync($"{PosRoot}/sales", retryReq, Ct)).ReadAsync<PosSaleResultDto>();
            failedFiscalResult.DocumentId.ShouldBe(retrySaleId);
            failedFiscalResult.IssueFiscalReceipt.ShouldBeTrue();
            failedFiscalResult.FiscalReceipt.ShouldBeNull();
            failedFiscalResult.FiscalError.ShouldNotBeNullOrWhiteSpace();

            checkbox.FailNextSell = false;
            var recoveredResult = await (await admin.PostAsync($"{PosRoot}/sales/{retrySaleId}/fiscalize", null, Ct)).ReadAsync<PosSaleResultDto>();
            recoveredResult.FiscalError.ShouldBeNull();
            recoveredResult.FiscalReceipt.ShouldNotBeNull();
            recoveredResult.FiscalReceipt!.FiscalCode.ShouldStartWith("FC-");

            // 11. Deleting payments + unposting FOP 2's shared-warehouse sale restores FOP 1 stock & catalog stock with ZERO phantom stock on FOP 2.
            var mixedOps = await admin.ReadAsync<InvoiceState>($"{AccountingRoot}/documents/{mixedSaleId}/operations");
            mixedOps.Payments.Count.ShouldBe(2);
            foreach (var payment in mixedOps.Payments)
            {
                (await admin.DeleteAsync($"{AccountingRoot}/payments/{payment.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            }

            (await admin.PostAsync($"{AccountingRoot}/documents/{mixedSaleId}/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            var warehouseAfterUnpost = (await admin.ReadAsync<RegisterPage<WarehouseBalance>>($"{AccountingRoot}/warehouse?store={storeId}")).Items
                .Where(w => w.ProductId == product.Id)
                .ToList();
            warehouseAfterUnpost.ShouldHaveSingleItem().OrgId.ShouldBe(fop1OrgId);
            warehouseAfterUnpost.Single().Quantity.ShouldBe(7m);
            warehouseAfterUnpost.Single().ShopQuantity.ShouldBe(7m);

            // Close shift (Z-report).
            var shiftClosed = await (await admin.PostAsync($"{PosRoot}/shifts/{reg1Id}/close", null, Ct)).ReadAsync<PosShiftStatus>();
            shiftClosed.Status.ShouldBe("CLOSED");
        }
        finally
        {
            await api.WithDbAsync(db => db.Set<PlatformSetting>()
                .Where(s => s.Key == "fiscal.checkbox.v1" || s.Key == "fiscal.registers.v1" || s.Key == "catalog.default_warehouse.v1")
                .ExecuteDeleteAsync(Ct));
        }
    }

    [Fact]
    public async Task Pos_stub_register_without_keys_and_org_fallback_work_for_sale_and_return()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        try
        {
            await api.WithDbAsync(db => db.Set<PlatformSetting>()
                .Where(s => s.Key == "fiscal.checkbox.v1" || s.Key == "fiscal.registers.v1" || s.Key == "catalog.default_warehouse.v1")
                .ExecuteDeleteAsync(Ct));

            var orgRef = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/organizations",
                new ReferenceRequest($"ФОП Стаб {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var storeRef = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/stores",
                new ReferenceRequest($"Склад Стаб {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var orgId = Guid.Parse(orgRef.Id);
            var storeId = Guid.Parse(storeRef.Id);

            var openDay = new DateOnly(2025, 1, 1);
            var cashAcc = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"Каса Стаб {suffix}", "cash", null, 0m, openDay), Ct)).ReadAsync<MoneyAccountRow>();
            var bankAcc = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"Банк Стаб {suffix}", "bank", "UA213223130000026007233566009", 0m, openDay), Ct)).ReadAsync<MoneyAccountRow>();

            // Save keyless register with Enabled=true in Stub mode, then activate in POS.
            var initialRegs = await admin.ReadAsync<FiscalRegistersDto>(RegistersRoot);
            var stubRegId = Guid.NewGuid();
            var saved = await (await admin.PutAsJsonAsync($"{RegistersRoot}/{stubRegId}", new SaveFiscalRegisterRequest(
                initialRegs.Revision, orgId, $"Тестова каса {suffix}", IsEcommerce: false, ActiveInPos: false, Enabled: true,
                null, null, null, ClearKeys: false), Ct)).ReadAsync<FiscalRegistersDto>();
            saved.Registers.Single(r => r.Id == stubRegId).Enabled.ShouldBeTrue();

            var activated = await (await admin.PutAsJsonAsync($"{RegistersRoot}/active",
                new SetActivePosRegistersRequest(saved.Revision, [stubRegId]), Ct)).ReadAsync<FiscalRegistersDto>();
            activated.Registers.Single(r => r.Id == stubRegId).ActiveInPos.ShouldBeTrue();

            // Without catalog.default_warehouse.v1, /pos/context still resolves defaultStockOrgId via fallback.
            var ctx = await admin.ReadAsync<PosContextDto>($"{PosRoot}/context");
            ctx.DefaultStockOrgId.ShouldBe(orgId);

            var product = await api.AddProductAsync("ruchnyi-instrument", $"Товар Стаб {suffix}", 150m, stock: 10);
            (await admin.PostAsJsonAsync($"{AccountingRoot}/warehouse/openings",
                new StockOpening(Guid.NewGuid(), orgId, storeId, product.Id, 10m, openDay, $"Оп {suffix}"), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PostAsJsonAsync($"{AccountingRoot}/warehouse/shop-source/bulk",
                new ConnectWarehouseBulk(orgId, storeId, OverwriteExisting: true), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // 1. Non-fiscal sale with registerId=null and orgId=null succeeds via org fallback (no 400).
            var nonFiscalId = Guid.NewGuid();
            var nonFiscalSale = await (await admin.PostAsJsonAsync($"{PosRoot}/sales", new CreatePosSaleRequest(
                nonFiscalId, null, storeId, [new PosSaleLineRequest(product.Id, 1m, 150m)],
                CashAmount: 150m, CardAmount: 0m, IssueFiscalReceipt: false), Ct)).ReadAsync<PosSaleResultDto>();
            nonFiscalSale.OrgId.ShouldBe(orgId);
            nonFiscalSale.FiscalReceipt.ShouldBeNull();

            // 2. Stub fiscal sale (mixed cash + card) issues TEST-* receipt and updates stock + money.
            var saleId = Guid.NewGuid();
            var stubSale = await (await admin.PostAsJsonAsync($"{PosRoot}/sales", new CreatePosSaleRequest(
                saleId, stubRegId, storeId, [new PosSaleLineRequest(product.Id, 2m, 150m)],
                CashAmount: 100m, CardAmount: 200m, IssueFiscalReceipt: true), Ct)).ReadAsync<PosSaleResultDto>();
            stubSale.FiscalError.ShouldBeNull();
            stubSale.FiscalReceipt.ShouldNotBeNull();
            stubSale.FiscalReceipt!.IsStub.ShouldBeTrue();
            stubSale.FiscalReceipt.FiscalCode.ShouldStartWith("TEST-");

            // 3. Stub fiscal return issues TEST-RET-* receipt and restores stock + refunds money.
            var retId = Guid.NewGuid();
            var stubReturn = await (await admin.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return", new CreatePosReturnRequest(
                retId, [new PosReturnLineRequest(product.Id, 1m)],
                CashAmount: 50m, CardAmount: 100m, IssueFiscalReceipt: true, Reason: "Тест повернення"), Ct)).ReadAsync<PosReturnResultDto>();
            stubReturn.FiscalError.ShouldBeNull();
            stubReturn.FiscalReceipt.ShouldNotBeNull();
            stubReturn.FiscalReceipt!.IsStub.ShouldBeTrue();
            stubReturn.FiscalReceipt.FiscalCode.ShouldStartWith("TEST-RET-");

            var afterStock = (await admin.ReadAsync<RegisterPage<WarehouseBalance>>($"{AccountingRoot}/warehouse?store={storeId}")).Items
                .Single(w => w.ProductId == product.Id);
            afterStock.Quantity.ShouldBe(8m); // 10 - 1 - 2 + 1

            var accounts = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts?org={orgId}");
            accounts.Single(a => a.Id == cashAcc.Id).Balance.ShouldBe("200.00"); // 150 + 100 - 50
            accounts.Single(a => a.Id == bankAcc.Id).Balance.ShouldBe("100.00"); // 200 - 100
        }
        finally
        {
            await api.WithDbAsync(db => db.Set<PlatformSetting>()
                .Where(s => s.Key == "fiscal.checkbox.v1" || s.Key == "fiscal.registers.v1" || s.Key == "catalog.default_warehouse.v1")
                .ExecuteDeleteAsync(Ct));
        }
    }

    private sealed class FakePosCheckbox : HttpMessageHandler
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
                    ? JsonOk("""{"access_token":"pos-cashier-token"}""")
                    : JsonResp(HttpStatusCode.Unauthorized, """{"message":"Невірний логін або пароль"}""");
            }

            if (!request.Headers.TryGetValues("X-License-Key", out var keys) || keys.Single() != License)
            {
                return JsonResp(HttpStatusCode.Forbidden, """{"message":"Invalid license key"}""");
            }

            if (path == "/api/v1/cash-registers/info")
            {
                return JsonOk("""{"fiscal_number":"4000999888","address":"Буча"}""");
            }

            if (path == "/api/v1/cashier/shift")
            {
                return _shiftId is { } sid && _shiftStatus != "CLOSED"
                    ? JsonOk($$$"""{"id":"{{{sid}}}","status":"{{{_shiftStatus}}}","opened_at":"{{{_shiftOpenedAt}}}"}""")
                    : JsonResp(HttpStatusCode.NotFound, """{"message":"Shift not found"}""");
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
                return JsonOk($$$"""{"id":"{{{_shiftId ?? Guid.NewGuid()}}}","status":"CLOSED","opened_at":"{{{_shiftOpenedAt}}}"}""");
            }

            if (path.StartsWith("/api/v1/shifts/", StringComparison.Ordinal) && request.Method == HttpMethod.Get)
            {
                var idPart = path["/api/v1/shifts/".Length..];
                return JsonOk($$$"""{"id":"{{{idPart}}}","status":"{{{_shiftStatus}}}","opened_at":"{{{_shiftOpenedAt}}}"}""");
            }

            if (path == "/api/v1/receipts/sell" && request.Method == HttpMethod.Post)
            {
                if (FailNextSell)
                {
                    return JsonResp(HttpStatusCode.ServiceUnavailable, """{"message":"Checkbox temporary outage"}""");
                }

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
