using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Accounting;
using PoliValko.Console.Features.Pos;
using PoliValko.Fiscal.Features.Settings;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.IntegrationTests;

[Collection("Payment settings")]
public sealed class PosOperationsAndLoyaltyTests(ApiFactory api)
{
    private const string AccountingRoot = "/api/v1/console/accounting";
    private const string RegistersRoot = "/api/v1/console/settings/fiscal/registers";
    private const string PosRoot = "/api/v1/console/pos";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Full_pos_lifecycle_clients_debt_reminders_shift_xreport_cash_ops_and_gift_certificates()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        try
        {
            // 1. Setup FOP, Warehouse, Cash/Bank accounts, and a Stub Checkbox register.
            var orgRef = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/organizations",
                new ReferenceRequest($"ФОП Каса Плюс {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var storeRef = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/stores",
                new ReferenceRequest($"Магазин Буча {suffix}"), Ct)).ReadAsync<RegisterReference>();

            var orgId = Guid.Parse(orgRef.Id);
            var storeId = Guid.Parse(storeRef.Id);
            var openDay = new DateOnly(2025, 1, 1);

            var cashAcc = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"Каса готівка {suffix}", "cash", null, 1000m, openDay), Ct)).ReadAsync<MoneyAccountRow>();
            var bankAcc = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"IBAN {suffix}", "bank", "UA213223130000026007233566001", 0m, openDay), Ct)).ReadAsync<MoneyAccountRow>();
            var safeAcc = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"Сейф {suffix}", "cash", null, 0m, openDay), Ct)).ReadAsync<MoneyAccountRow>();

            var initialRegs = await admin.ReadAsync<FiscalRegistersDto>(RegistersRoot);
            var regId = Guid.NewGuid();
            await (await admin.PutAsJsonAsync($"{RegistersRoot}/{regId}", new SaveFiscalRegisterRequest(
                initialRegs.Revision, orgId, $"ПРРО Тест {suffix}", IsEcommerce: false, ActiveInPos: true, Enabled: true,
                LicenseKey: null, CashierLogin: null, CashierPassword: null, ClearKeys: false), Ct)).ReadAsync<FiscalRegistersDto>();

            var product = await api.AddProductAsync("ruchnyi-instrument", $"Добриво Газон {suffix}", 500m, stock: 20);
            (await admin.PostAsJsonAsync($"{AccountingRoot}/warehouse/openings",
                new StockOpening(Guid.NewGuid(), orgId, storeId, product.Id, 20m, openDay, $"Оп {suffix}"), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // 2. Open POS Store Shift with 500 UAH opening float.
            var shiftId = Guid.NewGuid();
            var openedShiftState = await (await admin.PostAsJsonAsync($"{PosRoot}/store-shift/open",
                new OpenPosStoreShiftRequest(shiftId, orgId, storeId, regId, OpeningCash: 500m, OpeningNote: "Розмінна каса", OpenCheckboxShift: true, ServiceDepositInCheckbox: false), Ct))
                .ReadAsync<PosStoreShiftStateDto>();

            openedShiftState.CurrentShift.ShouldNotBeNull();
            openedShiftState.CurrentShift!.Id.ShouldBe(shiftId);
            openedShiftState.CurrentShift.Status.ShouldBe("open");
            openedShiftState.CurrentShift.OpeningCash.ShouldBe(500m);
            openedShiftState.LiveReport.ShouldNotBeNull().ExpectedCashInDrawer.ShouldBe(500m);
            using var manager = await Staff.ManagerAsync(api);
            var stateUrl = $"{PosRoot}/store-shift?orgId={orgId}&storeId={storeId}&registerId={regId}";
            var restricted = await manager.ReadAsync<PosStoreShiftStateDto>(stateUrl);
            restricted.CurrentShift.ShouldNotBeNull().Id.ShouldBe(shiftId);
            restricted.CurrentShift.OpeningCash.ShouldBeNull();
            restricted.LiveReport.ShouldBeNull();
            restricted.CashAccountCurrentBalance.ShouldBeNull();
            restricted.SuggestedOpeningCash.ShouldBeNull();
            restricted.RecentClosedShifts.ShouldBeEmpty();
            restricted.OrgAccounts.ShouldBeEmpty();
            restricted.CurrentShift.CashAccountId.ShouldBeNull();
            restricted.CurrentShift.BankAccountId.ShouldBeNull();
            var context = await manager.ReadAsync<PosContextDto>($"{PosRoot}/context");
            context.Registers.ShouldNotBeEmpty();
            foreach (var register in context.Registers)
            {
                register.CashAccountId.ShouldBeNull();
                register.CashAccountTitle.ShouldBeNull();
                register.BankAccountId.ShouldBeNull();
                register.BankAccountTitle.ShouldBeNull();
            }
            (await manager.PostAsJsonAsync($"{PosRoot}/cash-operations", new { }, Ct))
                .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await manager.PostAsJsonAsync($"{PosRoot}/store-shift/open",
                new OpenPosStoreShiftRequest(Guid.NewGuid(), orgId, storeId, regId, OpeningCash: 100m,
                    OpenCheckboxShift: true, ServiceDepositInCheckbox: true), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

            // Duplicate open shift on same register/store returns 409 Conflict.
            var dupShiftResp = await admin.PostAsJsonAsync($"{PosRoot}/store-shift/open",
                new OpenPosStoreShiftRequest(Guid.NewGuid(), orgId, storeId, regId, OpeningCash: 200m), Ct);
            dupShiftResp.StatusCode.ShouldBe(HttpStatusCode.Conflict);

            // 3. Create Client with phone and fixed 10% discount, verify phone lookup & profile update.
            var phoneDigits = $"38067{Random.Shared.Next(1000000, 9999999)}";
            var clientId = Guid.NewGuid();
            var createdClient = await (await admin.PostAsJsonAsync($"{PosRoot}/clients",
                new CreatePosClientRequest(clientId, $"Іваненко Сад {suffix}", $"+{phoneDigits}", DiscountPercent: 10m, Kind: "individual", Note: "Постійний"), Ct))
                .ReadAsync<PosClientDto>();

            createdClient.Id.ShouldBe(clientId);
            createdClient.Phone.ShouldBe($"+{phoneDigits}");
            createdClient.DiscountPercent.ShouldBe(10m);

            var lookupByLastDigits = await admin.ReadAsync<List<PosClientDto>>($"{PosRoot}/clients/lookup?q={phoneDigits[^7..]}");
            lookupByLastDigits.ShouldContain(c => c.Id == clientId && c.DiscountPercent == 10m);

            var updatedClient = await (await admin.PutAsJsonAsync($"{PosRoot}/clients/{clientId}",
                new UpdatePosClientRequest($"+{phoneDigits}", DiscountPercent: 7m, Note: "Оновлено"), Ct))
                .ReadAsync<PosClientDto>();
            updatedClient.DiscountPercent.ShouldBe(7m);

            // 4. Credit/debt sale rejected when no partner selected (walk-in).
            var walkInDebtResp = await admin.PostAsJsonAsync($"{PosRoot}/sales",
                new CreatePosSaleRequest(
                    Guid.NewGuid(), regId, storeId,
                    [new PosSaleLineRequest(product.Id, 1m, 500m)],
                    CashAmount: 0m, CardAmount: 0m, IssueFiscalReceipt: false,
                    PartnerId: null, DebtAmount: 500m), Ct);
            walkInDebtResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

            // 5. Credit/debt sale for registered client: 2 x 500 = 1000, 10% discount => 900 total; 200 cash prepay + 700 debt, NO fiscal receipt.
            var debtSaleId = Guid.NewGuid();
            var debtSale = await (await manager.PostAsJsonAsync($"{PosRoot}/sales",
                new CreatePosSaleRequest(
                    debtSaleId, regId, storeId,
                    [new PosSaleLineRequest(product.Id, 2m, 500m)],
                    CashAmount: 200m, CardAmount: 0m,
                    IssueFiscalReceipt: false,
                    PartnerId: clientId,
                    DiscountPercent: 10m,
                    DebtAmount: 700m,
                    ShiftId: shiftId), Ct))
                .ReadAsync<PosSaleResultDto>();

            debtSale.Total.ShouldBe(900m);
            debtSale.CashAmount.ShouldBe(200m);
            debtSale.DebtAmount.ShouldBe(700m);
            debtSale.PartnerId.ShouldBe(clientId);
            debtSale.FiscalReceipt.ShouldBeNull();

            // Verify debtor appears in /pos/debts and /pos/debts/{clientId}.
            (await manager.ReadAsync<List<PosDebtorDto>>($"{PosRoot}/debts")).ShouldBeEmpty();
            var debtors = await manager.ReadAsync<List<PosDebtorDto>>($"{PosRoot}/debts?q={Uri.EscapeDataString(suffix)}");
            var debtor = debtors.ShouldHaveSingleItem();
            debtor.PartnerId.ShouldBe(clientId);
            debtor.TotalDebt.ShouldBe(700m);

            var debtDetail = await admin.ReadAsync<PosPartnerDebtDetailDto>($"{PosRoot}/debts/{clientId}");
            debtDetail.OpenItems.ShouldHaveSingleItem().Due.ShouldBe(700m);

            // 6. Repay 700 UAH debt (300 cash + 400 card) WITH Checkbox fiscal receipt (stub).
            var repayId = Guid.NewGuid();
            var repayment = await (await admin.PostAsJsonAsync($"{PosRoot}/debts/{clientId}/repay",
                new RepayPosDebtRequest(
                    repayId, orgId, storeId, regId,
                    CashAmount: 300m, CardAmount: 400m,
                    IssueFiscalReceipt: true,
                    Note: "Повне погашення боргу"), Ct))
                .ReadAsync<PosDebtRepaymentDto>();

            repayment.TotalAmount.ShouldBe(700m);
            repayment.CashAmount.ShouldBe(300m);
            repayment.CardAmount.ShouldBe(400m);
            repayment.FiscalError.ShouldBeNull();
            repayment.FiscalReceipt.ShouldNotBeNull();
            repayment.FiscalReceipt!.FiscalCode.ShouldStartWith("TEST-");
            repayment.Allocations.ShouldHaveSingleItem().Amount.ShouldBe(700m);

            var afterRepayDetail = await admin.ReadAsync<PosPartnerDebtDetailDto>($"{PosRoot}/debts/{clientId}");
            afterRepayDetail.OpenItems.ShouldBeEmpty();
            afterRepayDetail.RecentRepayments.ShouldContain(r => r.Id == repayId);

            // 7. Gift Certificate: Sell 1000 UAH certificate (600 cash + 400 card), lookup, then redeem 500 UAH in POS sale.
            var certId = Guid.NewGuid();
            var certCode = $"PV-TEST-{suffix.ToUpperInvariant()}";
            var soldCert = await (await admin.PostAsJsonAsync($"{PosRoot}/certificates",
                new CreatePosGiftCertificateRequest(
                    certId, certCode, NominalAmount: 1000m, orgId, storeId, regId,
                    CashAmount: 600m, CardAmount: 400m, IssueFiscalReceipt: true,
                    BuyerPartnerId: clientId, BuyerName: createdClient.Title, BuyerPhone: createdClient.Phone,
                    RecipientName: "Отримувач Тест", ExpiresOn: DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(6))), Ct))
                .ReadAsync<PosGiftCertificateDto>();

            soldCert.Code.ShouldBe(certCode);
            soldCert.RemainingAmount.ShouldBe(1000m);
            soldCert.Status.ShouldBe("active");
            soldCert.FiscalReceipt.ShouldNotBeNull();

            var certLookup = await admin.ReadAsync<PosGiftCertificateLookupDto>($"{PosRoot}/certificates/lookup?code={Uri.EscapeDataString(certCode)}");
            certLookup.Usable.ShouldBeTrue();
            certLookup.Certificate.RemainingAmount.ShouldBe(1000m);

            // Redeem 500 UAH of the 1000 UAH certificate on a 1000 UAH sale (500 cert + 500 card).
            var certSaleId = Guid.NewGuid();
            var certSale = await (await admin.PostAsJsonAsync($"{PosRoot}/sales",
                new CreatePosSaleRequest(
                    certSaleId, regId, storeId,
                    [new PosSaleLineRequest(product.Id, 2m, 500m)],
                    CashAmount: 0m, CardAmount: 500m,
                    IssueFiscalReceipt: true,
                    PartnerId: clientId,
                    GiftCertificateCode: certCode,
                    GiftCertificateAmount: 500m,
                    ShiftId: shiftId), Ct))
                .ReadAsync<PosSaleResultDto>();

            certSale.GiftCertificateCode.ShouldBe(certCode);
            certSale.GiftCertificateAmount.ShouldBe(500m);
            certSale.CardAmount.ShouldBe(500m);
            certSale.FiscalReceipt.ShouldNotBeNull();

            // Verify certificate remaining balance dropped to 500 and invoice_operations has 0 due (no phantom debt).
            var certAfter = await admin.ReadAsync<PosGiftCertificateLookupDto>($"{PosRoot}/certificates/lookup?code={Uri.EscapeDataString(certCode)}");
            certAfter.Certificate.RemainingAmount.ShouldBe(500m);
            certAfter.Certificate.Status.ShouldBe("active");

            var clientDebtAfterCert = await admin.ReadAsync<PosPartnerDebtDetailDto>($"{PosRoot}/debts/{clientId}");
            clientDebtAfterCert.OpenItems.ShouldBeEmpty();

            // 8. Cash Operations: Cash In (+150 UAH) and Cash Out (-250 UAH encashment to safe).
            var cashInOp = await (await admin.PostAsJsonAsync($"{PosRoot}/cash-operations",
                new CreatePosCashOperationRequest(
                    Guid.NewGuid(), orgId, storeId, regId, "cash_in", 150m, "Розмінна монета",
                    CashAccountId: cashAcc.Id, CounterpartyAccountId: null, IssueFiscalReceipt: true), Ct))
                .ReadAsync<PosCashOperationDto>();
            cashInOp.Kind.ShouldBe("cash_in");
            cashInOp.FiscalCode.ShouldStartWith("TEST-IN-");

            var cashOutOp = await (await admin.PostAsJsonAsync($"{PosRoot}/cash-operations",
                new CreatePosCashOperationRequest(
                    Guid.NewGuid(), orgId, storeId, regId, "cash_out", 250m, "Інкасація в сейф",
                    CashAccountId: cashAcc.Id, CounterpartyAccountId: safeAcc.Id, IssueFiscalReceipt: true), Ct))
                .ReadAsync<PosCashOperationDto>();
            cashOutOp.Kind.ShouldBe("cash_out");
            cashOutOp.CounterpartyAccountId.ShouldBe(safeAcc.Id);
            cashOutOp.FiscalCode.ShouldStartWith("TEST-OUT-");

            // 9. Client Treatment Reminders: create due today, list, complete + auto-create next, snooze next.
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
            var remId = Guid.NewGuid();
            var createdRem = await (await admin.PostAsJsonAsync($"{PosRoot}/reminders",
                new CreatePosReminderRequest(
                    remId, clientId, createdClient.Title, createdClient.Phone,
                    "Повторне внесення добрив для газону",
                    RemindOn: today, IntervalDays: 14,
                    Note: "25 г/м² після покосу",
                    SaleDocumentId: debtSaleId, SaleNumber: debtSale.Number), Ct))
                .ReadAsync<PosClientReminderDto>();

            createdRem.Status.ShouldBe("pending");
            createdRem.DaysUntil.ShouldBe(0);

            var dueReminders = await admin.ReadAsync<PosRemindersSummaryDto>($"{PosRoot}/reminders?scope=due&q={Uri.EscapeDataString(suffix)}");
            dueReminders.TodayCount.ShouldBeGreaterThanOrEqualTo(1);
            dueReminders.Items.ShouldContain(r => r.Id == remId);

            var completedRem = await (await admin.PostAsJsonAsync($"{PosRoot}/reminders/{remId}/complete",
                new CompletePosReminderRequest(CreateNext: true, NextIntervalDays: 14), Ct))
                .ReadAsync<CompletePosReminderResultDto>();

            completedRem.Completed.Status.ShouldBe("done");
            completedRem.NextReminder.ShouldNotBeNull();
            completedRem.NextReminder!.RemindOn.ShouldBe(today.AddDays(14));

            var snoozed = await (await admin.PostAsJsonAsync($"{PosRoot}/reminders/{completedRem.NextReminder.Id}/snooze",
                new SnoozePosReminderRequest(AddDays: 3), Ct))
                .ReadAsync<PosClientReminderDto>();
            snoozed.RemindOn.ShouldBe(today.AddDays(17));

            // 10. X-Report & Full Sales History Search.
            var xReport = await admin.ReadAsync<PosXReportDto>($"{PosRoot}/x-report?orgId={orgId}&storeId={storeId}&registerId={regId}&includeCheckbox=true");
            // Expected cash in drawer:
            // Opening (500) + SalesCash (200) + DebtRepayCash (300) + CertSaleCash (600) + CashIn (150) - CashOut (250) = 1500
            xReport.OpeningCash.ShouldBe(500m);
            xReport.SalesCount.ShouldBe(2);
            xReport.SalesCash.ShouldBe(200m);
            xReport.SalesCard.ShouldBe(500m);
            xReport.SalesDebt.ShouldBe(700m);
            xReport.SalesCertificate.ShouldBe(500m);
            xReport.DebtRepaymentsCash.ShouldBe(300m);
            xReport.DebtRepaymentsCard.ShouldBe(400m);
            xReport.CertificateSalesCash.ShouldBe(600m);
            xReport.CertificateSalesCard.ShouldBe(400m);
            xReport.CashInTotal.ShouldBe(150m);
            xReport.CashOutTotal.ShouldBe(250m);
            xReport.ExpectedCashInDrawer.ShouldBe(1500m);
            xReport.NetCardReceipts.ShouldBe(1300m); // 500 + 400 + 400
            xReport.CheckboxReportText.ShouldNotBeNullOrWhiteSpace();

            var debtSalesSearch = await admin.ReadAsync<PosSalesSearchPageDto>($"{PosRoot}/sales?filter=debt&q={Uri.EscapeDataString(phoneDigits[^7..])}");
            debtSalesSearch.Items.ShouldContain(s => s.DocumentId == debtSaleId && s.DebtAmount == 700m);

            var certSalesSearch = await admin.ReadAsync<PosSalesSearchPageDto>($"{PosRoot}/sales?filter=certificate&q={Uri.EscapeDataString(suffix)}");
            certSalesSearch.Items.ShouldContain(s => s.DocumentId == certSaleId && s.GiftCertificateAmount == 500m);

            using var cashier = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionCatalog.CashierDefaults.ToArray());
            foreach (var employee in new[] { manager, cashier })
            {
                (await employee.ReadAsync<PosContextDto>($"{PosRoot}/context")).RecentSales.ShouldBeEmpty();
                var number = Uri.EscapeDataString(debtSale.Number);
                foreach (var query in new[]
                {
                    "", "?q=%25", $"?q={phoneDigits[^7..]}", $"?q={number[..^1]}",
                    $"?q={number}&from=2025-01-01", $"?q={number}&to=2099-12-31",
                    $"?q={number}&filter=debt", $"?q={number}&page=2",
                })
                {
                    var history = await employee.ReadAsync<PosSalesSearchPageDto>($"{PosRoot}/sales{query}");
                    history.Items.ShouldBeEmpty();
                    history.Total.ShouldBe(0);
                }

                var single = await employee.ReadAsync<PosSalesSearchPageDto>($"{PosRoot}/sales?q=%20{number}%20");
                single.Total.ShouldBe(1);
                single.Items.Single().DocumentId.ShouldBe(debtSaleId);
                single.Items.Single().Lines.ShouldContain(line => line.ProductId == product.Id);

                var fiscalCode = Uri.EscapeDataString(certSale.FiscalReceipt!.FiscalCode!);
                var fiscal = await employee.ReadAsync<PosSalesSearchPageDto>($"{PosRoot}/sales?q={fiscalCode}");
                fiscal.Items.Single().DocumentId.ShouldBe(certSaleId);
            }

            // 11. Close Store Shift with actual cash 1495 UAH (-5 UAH shortage) and verify closing snapshot.
            var close = new ClosePosStoreShiftRequest(shiftId, ClosingCash: 1495m, ClosingNote: "Нестача 5 грн", CloseCheckboxShift: true);
            var closedForManager = await (await manager.PostAsJsonAsync($"{PosRoot}/store-shift/close", close, Ct))
                .ReadAsync<PosStoreShiftDto>();
            closedForManager.Status.ShouldBe("closed");
            closedForManager.OpeningCash.ShouldBeNull();
            closedForManager.ClosingCash.ShouldBeNull();
            closedForManager.ExpectedClosingCash.ShouldBeNull();
            closedForManager.CashDifference.ShouldBeNull();
            closedForManager.ClosingReport.ShouldBeNull();
            var closedShift = await (await admin.PostAsJsonAsync($"{PosRoot}/store-shift/close", close, Ct))
                .ReadAsync<PosStoreShiftDto>();

            closedShift.Status.ShouldBe("closed");
            closedShift.ExpectedClosingCash.ShouldBe(1500m);
            closedShift.ClosingCash.ShouldBe(1495m);
            closedShift.CashDifference.ShouldBe(-5m);
            closedShift.ClosingReport.ShouldNotBeNull();

            var historyUrl = $"{PosRoot}/store-shift/history?storeId={storeId}&orgId={orgId}";
            foreach (var employee in new[] { manager, cashier })
            {
                using var denied = await employee.GetAsync(historyUrl, Ct);
                denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }
            var archive = await admin.ReadAsync<PosShiftHistoryPageDto>($"{historyUrl}&differencesOnly=true");
            var archived = archive.Items.Single(x => x.Id == shiftId);
            archived.ClosingCash.ShouldBe(1495m);
            archived.ExpectedClosingCash.ShouldBe(1500m);
            archived.CashDifference.ShouldBe(-5m);
            archived.ClosingNote.ShouldBe("Нестача 5 грн");
            archived.ClosingReport.ShouldNotBeNull().DebtRepaymentsCard.ShouldBe(400m);
            archived.ClosingReport!.SalesCount.ShouldBe(2);

            // Verify next suggested opening cash equals previous closing cash (1495).
            var afterCloseState = await admin.ReadAsync<PosStoreShiftStateDto>(stateUrl);
            (await manager.ReadAsync<PosStoreShiftStateDto>(stateUrl)).RecentClosedShifts.ShouldBeEmpty();
            afterCloseState.CurrentShift.ShouldBeNull();
            afterCloseState.SuggestedOpeningCash.ShouldBe(1495m);
            afterCloseState.RecentClosedShifts.ShouldContain(s => s.Id == shiftId);

            // 12. Verify fiscalized POS debt repayment (PAY-*) cannot be deleted from Accounting UI.
            var debtPayId = await api.WithDbAsync(db => db.Database.SqlQuery<Guid>(
                $"SELECT id AS \"Value\" FROM accounting.invoice_payments WHERE document_id = {debtSaleId} AND reference LIKE 'PAY-%' LIMIT 1").SingleAsync(Ct));
            var delDebtPayResp = await admin.DeleteAsync($"{AccountingRoot}/payments/{debtPayId}", Ct);
            delDebtPayResp.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
        finally
        {
            await api.WithDbAsync(db => db.Set<PlatformSetting>()
                .Where(s => s.Key == "fiscal.checkbox.v1" || s.Key == "fiscal.registers.v1" || s.Key == "catalog.default_warehouse.v1")
                .ExecuteDeleteAsync(Ct));
        }
    }

    [Fact]
    public async Task Debt_sale_return_offsets_open_debt_blocks_cash_overrefund_and_cert_cancel_reconciles_cashbox()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        try
        {
            var orgRef = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/organizations",
                new ReferenceRequest($"ФОП Повернення Борг {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var storeRef = await (await admin.PostAsJsonAsync($"{AccountingRoot}/references/stores",
                new ReferenceRequest($"Склад Борг {suffix}"), Ct)).ReadAsync<RegisterReference>();
            var orgId = Guid.Parse(orgRef.Id);
            var storeId = Guid.Parse(storeRef.Id);
            var openDay = new DateOnly(2025, 1, 1);

            var cashAcc = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"Каса {suffix}", "cash", null, 1000m, openDay), Ct)).ReadAsync<MoneyAccountRow>();
            var initialRegs = await admin.ReadAsync<FiscalRegistersDto>(RegistersRoot);
            var regId = Guid.NewGuid();
            await (await admin.PutAsJsonAsync($"{RegistersRoot}/{regId}", new SaveFiscalRegisterRequest(
                initialRegs.Revision, orgId, $"ПРРО {suffix}", false, true, true, null, null, null, false), Ct)).ReadAsync<FiscalRegistersDto>();

            var product = await api.AddProductAsync("ruchnyi-instrument", $"Насіння {suffix}", 500m, stock: 10);
            (await admin.PostAsJsonAsync($"{AccountingRoot}/warehouse/openings",
                new StockOpening(Guid.NewGuid(), orgId, storeId, product.Id, 10m, openDay, $"Оп {suffix}"), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            var client = await (await admin.PostAsJsonAsync($"{PosRoot}/clients",
                new CreatePosClientRequest(Guid.NewGuid(), $"Клієнт Борг {suffix}", $"+38050{Random.Shared.Next(1000000, 9999999)}", 0m), Ct))
                .ReadAsync<PosClientDto>();

            // Sell 2 x 500 = 1000: 200 cash prepay + 800 debt.
            var saleId = Guid.NewGuid();
            await (await admin.PostAsJsonAsync($"{PosRoot}/sales",
                new CreatePosSaleRequest(
                    saleId, regId, storeId,
                    [new PosSaleLineRequest(product.Id, 2m, 500m)],
                    CashAmount: 200m, CardAmount: 0m,
                    IssueFiscalReceipt: false,
                    PartnerId: client.Id,
                    DebtAmount: 800m), Ct)).ReadAsync<PosSaleResultDto>();

            // Attempting to refund 500 UAH cash when only 200 UAH was paid MUST be rejected (409 Conflict).
            var overCashReturnResp = await admin.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return",
                new CreatePosReturnRequest(
                    Guid.NewGuid(), [new PosReturnLineRequest(product.Id, 1m)],
                    CashAmount: 500m, CardAmount: 0m, IssueFiscalReceipt: false, DebtOffsetAmount: 0m), Ct);
            overCashReturnResp.StatusCode.ShouldBe(HttpStatusCode.Conflict);

            // Return 1 item (500 UAH) offsetting debt (500 debt offset, 0 cash).
            var ret1 = await (await admin.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return",
                new CreatePosReturnRequest(
                    Guid.NewGuid(), [new PosReturnLineRequest(product.Id, 1m)],
                    CashAmount: 0m, CardAmount: 0m, IssueFiscalReceipt: false, Reason: "Списання з боргу", DebtOffsetAmount: 500m), Ct))
                .ReadAsync<PosReturnResultDto>();
            ret1.DebtOffsetAmount.ShouldBe(500m);

            var debtAfterRet1 = await admin.ReadAsync<PosPartnerDebtDetailDto>($"{PosRoot}/debts/{client.Id}");
            debtAfterRet1.OpenItems.ShouldHaveSingleItem().Due.ShouldBe(300m);

            var accountsAfterRet1 = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts?org={orgId}");
            accountsAfterRet1.Single(a => a.Id == cashAcc.Id).Balance.ShouldBe("1200.00"); // 1000 opening + 200 prepay

            // Return 2nd item (500 UAH): 300 remaining debt offset + 200 cash prepay refund.
            var ret2 = await (await admin.PostAsJsonAsync($"{PosRoot}/sales/{saleId}/return",
                new CreatePosReturnRequest(
                    Guid.NewGuid(), [new PosReturnLineRequest(product.Id, 1m)],
                    CashAmount: 200m, CardAmount: 0m, IssueFiscalReceipt: false, Reason: "Повне повернення", DebtOffsetAmount: 300m), Ct))
                .ReadAsync<PosReturnResultDto>();
            ret2.DebtOffsetAmount.ShouldBe(300m);
            ret2.CashAmount.ShouldBe(200m);

            var debtAfterRet2 = await admin.ReadAsync<PosPartnerDebtDetailDto>($"{PosRoot}/debts/{client.Id}");
            debtAfterRet2.OpenItems.ShouldBeEmpty();

            var accountsAfterRet2 = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts?org={orgId}");
            accountsAfterRet2.Single(a => a.Id == cashAcc.Id).Balance.ShouldBe("1000.00"); // back to exact opening 1000

            // Gift certificate cancel reconciles cashbox balance back to exact 1000.00.
            var certId = Guid.NewGuid();
            await (await admin.PostAsJsonAsync($"{PosRoot}/certificates",
                new CreatePosGiftCertificateRequest(
                    certId, $"PV-CXL-{suffix.ToUpperInvariant()}", 500m, orgId, storeId, regId,
                    CashAmount: 500m, CardAmount: 0m, IssueFiscalReceipt: false), Ct)).ReadAsync<PosGiftCertificateDto>();

            var accountsAfterCertSell = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts?org={orgId}");
            accountsAfterCertSell.Single(a => a.Id == cashAcc.Id).Balance.ShouldBe("1500.00");

            var cancelledCert = await (await admin.PostAsync($"{PosRoot}/certificates/{certId}/cancel", null, Ct))
                .ReadAsync<PosGiftCertificateDto>();
            cancelledCert.Status.ShouldBe("cancelled");
            cancelledCert.RemainingAmount.ShouldBe(0m);

            var accountsAfterCertCancel = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts?org={orgId}");
            accountsAfterCertCancel.Single(a => a.Id == cashAcc.Id).Balance.ShouldBe("1000.00");
        }
        finally
        {
            await api.WithDbAsync(db => db.Set<PlatformSetting>()
                .Where(s => s.Key == "fiscal.checkbox.v1" || s.Key == "fiscal.registers.v1" || s.Key == "catalog.default_warehouse.v1")
                .ExecuteDeleteAsync(Ct));
        }
    }

    [Fact]
    public async Task Pos_new_endpoints_enforce_permissions_and_partner_merge_preserves_pos_records()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        // 1. AccountingView-only user cannot mutate clients, reminders, store shifts, cash ops, debts, or certificates.
        using var viewOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.AccountingView);
        (await viewOnly.GetAsync($"{PosRoot}/clients/lookup?q=test", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewOnly.GetAsync($"{PosRoot}/debts", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewOnly.GetAsync($"{PosRoot}/reminders", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewOnly.GetAsync($"{PosRoot}/certificates", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await viewOnly.PostAsJsonAsync($"{PosRoot}/clients",
            new CreatePosClientRequest(Guid.NewGuid(), "Blocked", null, 0m), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewOnly.PostAsJsonAsync($"{PosRoot}/reminders",
            new CreatePosReminderRequest(Guid.NewGuid(), null, "Blocked", null, "Test"), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewOnly.PostAsJsonAsync($"{PosRoot}/store-shift/open",
            new OpenPosStoreShiftRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, 0m), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewOnly.PostAsJsonAsync($"{PosRoot}/cash-operations",
            new CreatePosCashOperationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, "cash_in", 10m, "Test"), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewOnly.PostAsJsonAsync($"{PosRoot}/debts/{Guid.NewGuid()}/repay",
            new RepayPosDebtRequest(Guid.NewGuid(), Guid.NewGuid(), null, null, 10m, 0m), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewOnly.PostAsJsonAsync($"{PosRoot}/certificates",
            new CreatePosGiftCertificateRequest(Guid.NewGuid(), null, 100m, Guid.NewGuid(), Guid.NewGuid(), null, 100m, 0m), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // 2. Partner merge moves POS reminders and unmerge restores them cleanly.
        var mainClient = await (await admin.PostAsJsonAsync($"{PosRoot}/clients",
            new CreatePosClientRequest(Guid.NewGuid(), $"Основний Клієнт {suffix}", null, 5m), Ct)).ReadAsync<PosClientDto>();
        var dupClient = await (await admin.PostAsJsonAsync($"{PosRoot}/clients",
            new CreatePosClientRequest(Guid.NewGuid(), $"Дубль Клієнт {suffix}", null, 0m), Ct)).ReadAsync<PosClientDto>();

        var remId = Guid.NewGuid();
        await (await admin.PostAsJsonAsync($"{PosRoot}/reminders",
            new CreatePosReminderRequest(remId, dupClient.Id, dupClient.Title, null, $"Обробка {suffix}"), Ct))
            .ReadAsync<PosClientReminderDto>();

        (await admin.PostAsJsonAsync($"{AccountingRoot}/partners/{mainClient.Id}/merge",
            new PartnerMerge([dupClient.Id]), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var movedOwner = await api.WithDbAsync(db => db.Database.SqlQuery<Guid?>(
            $"SELECT partner_id AS \"Value\" FROM accounting.pos_client_reminders WHERE id = {remId}").SingleAsync(Ct));
        movedOwner.ShouldBe(mainClient.Id);

        (await admin.PostAsync($"{AccountingRoot}/partners/{dupClient.Id}/unmerge", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var restoredOwner = await api.WithDbAsync(db => db.Database.SqlQuery<Guid?>(
            $"SELECT partner_id AS \"Value\" FROM accounting.pos_client_reminders WHERE id = {remId}").SingleAsync(Ct));
        restoredOwner.ShouldBe(dupClient.Id);
    }

    [Fact]
    public async Task Pos_daily_x_report_includes_synced_dntrade_receipts_returns_and_cash_orders()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var orgId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var orgExtId = $"dnt-org-{suffix}";
        var storeExtId = $"dnt-store-{suffix}";
        var orgName = $"ФОП DNTrade {suffix}";
        var storeName = $"Склад DNTrade {suffix}";
        var targetDay = new DateOnly(2026, 1, 15);
        var otherDay = targetDay.AddDays(-1);

        var rCashId = Guid.NewGuid();
        var rCardId = Guid.NewGuid();
        var rMixedId = Guid.NewGuid();
        var rOtherDayId = Guid.NewGuid();
        var retId = Guid.NewGuid();
        var pkoId = Guid.NewGuid();
        var vkoId = Guid.NewGuid();
        var otherCostId = Guid.NewGuid();
        Guid[] insertedDocIds = [rCashId, rCardId, rMixedId, rOtherDayId, retId, pkoId, vkoId, otherCostId];

        try
        {
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.references (id, source_account, kind, source_id, title)
                    VALUES
                        ({orgId}, 'valko-dntrade', 'organization', {orgExtId}, {orgName}),
                        ({storeId}, 'valko-dntrade', 'store', {storeExtId}, {storeName})
                    """, Ct);

                var mixedJson = """{"payment_type":"mixed","cashless":300,"products":[{"discount_total":50}]}""";
                var cashJson = """{"payment_type":"cash","products":[{"discount_total":25}]}""";
                var cardJson = """{"payment_type":"cashless"}""";
                var retJson = """{"payment_type":"cash"}""";
                var pkoJson = """{"date":"2026-01-15 10:15:00","note":"На решту","user":{"name":"Іван"}}""";
                var vkoJson = """{"date":"2026-01-15 18:05:00","cost":{"title":"Інкасація"},"note":"У сейф"}""";
                var otherCostJson = """{"date":"2026-01-15 18:10:00","note":"Оренда (не каса)"}""";

                var rcSrc = $"rc-{suffix}";
                var rkSrc = $"rk-{suffix}";
                var rmSrc = $"rm-{suffix}";
                var roSrc = $"ro-{suffix}";
                var rtSrc = $"rt-{suffix}";
                var pkoSrc = $"pko-{suffix}";
                var vkoSrc = $"vko-{suffix}";
                var ocSrc = $"oc-{suffix}";

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.documents (
                        id, source_account, source_id, entity_type, kind, number, day, status,
                        organization_id, organization, store_ids, currency, total, details)
                    VALUES
                        ({rCashId}, 'valko-dntrade', {rcSrc}, 'receipt', 'cash', 'CH-1', {targetDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[{storeExtId}], 'UAH', 400.00, {cashJson}::jsonb),
                        ({rCardId}, 'valko-dntrade', {rkSrc}, 'receipt', 'cash', 'CH-2', {targetDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[{storeExtId}], 'UAH', 250.00, {cardJson}::jsonb),
                        ({rMixedId}, 'valko-dntrade', {rmSrc}, 'receipt', 'cash', 'CH-3', {targetDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[{storeExtId}], 'UAH', 500.00, {mixedJson}::jsonb),
                        ({rOtherDayId}, 'valko-dntrade', {roSrc}, 'receipt', 'cash', 'CH-4', {otherDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[{storeExtId}], 'UAH', 999.00, {cashJson}::jsonb),
                        ({retId}, 'valko-dntrade', {rtSrc}, 'customerReturn', 'back', 'RT-1', {targetDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[{storeExtId}], 'UAH', 100.00, {retJson}::jsonb),
                        ({pkoId}, 'valko-dntrade', {pkoSrc}, 'cashOrder', 'in', 'PKO-1', {targetDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[]::text[], 'UAH', 150.00, {pkoJson}::jsonb),
                        ({vkoId}, 'valko-dntrade', {vkoSrc}, 'cashOrder', 'correct', 'VKO-1', {targetDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[]::text[], 'UAH', 200.00, {vkoJson}::jsonb),
                        ({otherCostId}, 'valko-dntrade', {ocSrc}, 'cashOrder', 'other_cost', 'OC-1', {targetDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[]::text[], 'UAH', 777.00, {otherCostJson}::jsonb)
                    """, Ct);
                return 0;
            });

            var report = await admin.ReadAsync<PosXReportDto>(
                $"{PosRoot}/x-report?orgId={orgId}&storeId={storeId}&day={targetDay:yyyy-MM-dd}");

            report.CashMovementOnly.ShouldBeTrue();
            report.OpeningCashUnknown.ShouldBeTrue();
            report.SalesCount.ShouldBe(3);
            report.SalesTotal.ShouldBe(1150m);          // 400 + 250 + 500
            report.DiscountsTotal.ShouldBe(75m);        // 25 + 50
            report.SalesGross.ShouldBe(1225m);          // 1150 + 75
            report.SalesCash.ShouldBe(600m);            // 400 + 200 (mixed cash part)
            report.SalesCard.ShouldBe(550m);            // 250 + 300 (mixed cashless part)
            report.ReturnsCount.ShouldBe(1);
            report.ReturnsTotal.ShouldBe(100m);
            report.ReturnsCash.ShouldBe(100m);
            report.ReturnsCard.ShouldBe(0m);
            report.CashInCount.ShouldBe(1);
            report.CashInTotal.ShouldBe(150m);
            report.CashOutCount.ShouldBe(1);
            report.CashOutTotal.ShouldBe(200m);
            report.NetCashReceipts.ShouldBe(500m);      // 600 - 100
            report.NetCardReceipts.ShouldBe(550m);
            report.ExpectedCashInDrawer.ShouldBe(450m); // 500 + 150 - 200 (other_cost 777 excluded)
            report.CashOperations.Count.ShouldBe(2);

            // Only a marked incoming DNTrade order is a repayment. Keep regular cash
            // deposits and outgoing orders, even if they refer to the same debt.
            var repaymentJson = """{"note":"Закриття боргу"}""";
            var repaymentSrc = $"debt-{suffix}";
            var repaymentId = Guid.NewGuid();
            insertedDocIds = [.. insertedDocIds, repaymentId];
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.documents (id, source_account, source_id, entity_type, kind, number,
                        day, status, organization_id, organization, store_ids, currency, total, details)
                    VALUES ({repaymentId}, 'valko-dntrade', {repaymentSrc}, 'cashOrder', 'in', 'PKO-8',
                        {targetDay}, 'active', {orgExtId}, {orgName}, ARRAY[{storeExtId}], 'UAH', 2799.99, {repaymentJson}::jsonb);
                    UPDATE accounting.documents SET details = {repaymentJson}::jsonb WHERE id = {vkoId};
                    """, Ct);
                return 0;
            });
            var paid = await admin.ReadAsync<PosXReportDto>($"{PosRoot}/x-report?orgId={orgId}&storeId={storeId}&day={targetDay:yyyy-MM-dd}");
            paid.DebtRepaymentsCount.ShouldBe(1);
            paid.DebtRepaymentsCash.ShouldBe(2799.99m);
            paid.DebtRepaymentsTotal.ShouldBe(2799.99m);
            paid.ImportedDebtRepayments.ShouldNotBeNull().Single().Id.ShouldBe(repaymentId);
            paid.NetCashReceipts.ShouldBe(3299.99m);
            paid.CashInCount.ShouldBe(1);
            paid.CashInTotal.ShouldBe(150m);
            paid.CashOutTotal.ShouldBe(200m);
            paid.CashOperations.Count.ShouldBe(2);
            paid.ExpectedCashInDrawer.ShouldBe(3249.99m);
        }
        finally
        {
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.documents WHERE id = ANY({insertedDocIds})", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.references WHERE id IN ({orgId}, {storeId})", Ct);
                return 0;
            });
        }
    }

    [Fact]
    public async Task Pos_reports_carry_overnight_cash_and_use_one_window_for_all_organizations()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var org = Guid.NewGuid();
        var second = Guid.NewGuid();
        var store = Guid.NewGuid();
        var shift = Guid.NewGuid();
        var orgKey = $"x1-{suffix}";
        var secondKey = $"x2-{suffix}";
        var storeKey = $"xs-{suffix}";
        var opened = new DateTimeOffset(2026, 1, 9, 9, 52, 0, TimeSpan.Zero);
        var url = $"{PosRoot}/x-report?orgId={org}&storeId={store}";
        var partner = Guid.NewGuid();
        // The org with an active shift, cash orders and repayments is not the first in the selector.
        var all = $"{PosRoot}/x-report?orgId={second}&storeId={store}&orgIds={second}&orgIds={org}&orgIds={org}";

        try
        {
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.references (id, source_account, kind, source_id, title) VALUES
                        ({org}, 'valko-dntrade', 'organization', {orgKey}, {orgKey}),
                        ({second}, 'valko-dntrade', 'organization', {secondKey}, {secondKey}),
                        ({store}, 'valko-dntrade', 'store', {storeKey}, {storeKey});
                    INSERT INTO accounting.pos_shifts (id, org_id, store_id, status, opened_at, opened_by, opening_cash)
                        VALUES ({shift}, {org}, {store}, 'open', {opened}, 'test', 15075.34);
                    INSERT INTO accounting.partners (id, source_account, source_id, title, kind, details)
                        VALUES ({partner}, 'valko-dntrade', {orgKey}, {orgKey}, 'individual', jsonb_build_object());
                    INSERT INTO accounting.pos_debt_repayments (id, number, shift_id, partner_id, partner_title,
                        org_id, organization, store_id, day, total_amount, card_amount, created_by, created_at)
                        VALUES ({Guid.NewGuid()}, {orgKey}, {shift}, {partner}, {orgKey}, {org}, {orgKey},
                            {store}, '2026-01-10', 70, 70, 'test', {opened.AddDays(1)});
                    INSERT INTO accounting.gift_certificates (id, code, nominal_amount, remaining_amount,
                        org_id, store_id, shift_id, card_amount, issued_day, created_by, created_at)
                        VALUES ({Guid.NewGuid()}, {orgKey}, 100, 100, {org}, {store}, {shift}, 100,
                            '2026-01-10', 'test', {opened.AddDays(1)});
                    """, Ct);
                async Task InsertAsync(string key, string type, string kind, string stamp, decimal amount, string payment = "cash")
                {
                    var data = $$"""{"date":"{{stamp}}","payment_type":"{{payment}}"}""";
                    var id = Guid.NewGuid();
                    var number = id.ToString("N")[..12];
                    var day = DateOnly.ParseExact(stamp[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                    await db.Database.ExecuteSqlAsync($"""
                        INSERT INTO accounting.documents (id, source_account, source_id, entity_type, kind, number,
                            day, status, organization_id, organization, store_ids, currency, total, details)
                        VALUES ({id}, 'valko-dntrade', {number}, {type}, {kind}, {number}, {day}, 'active',
                            {key}, {key}, ARRAY[{storeKey}], 'UAH', {amount}, {data}::jsonb)
                        """, Ct);
                }
                await InsertAsync(orgKey, "receipt", "cash", "2026-01-09 11:51:59", 1685m);
                await InsertAsync(orgKey, "receipt", "cash", "2026-01-09 11:52:00", 18095m);
                await InsertAsync(orgKey, "cashOrder", "correct", "2026-01-09 23:59:59", 16305m);
                await InsertAsync(orgKey, "receipt", "cash", "2026-01-10 00:00:00", 1890m);
                await InsertAsync(orgKey, "cashOrder", "correct", "2026-01-10 12:00:00", 6195m);
                await InsertAsync(secondKey, "receipt", "cash", "2026-01-09 10:00:00", 50m, "cashless");
                await InsertAsync(secondKey, "receipt", "cash", "2026-01-10 16:09:00", 14875m, "cashless");
                return 0;
            });

            var firstDay = await admin.ReadAsync<PosXReportDto>($"{url}&day=2026-01-09");
            firstDay.OpeningCashUnknown.ShouldBeTrue();
            firstDay.CashMovementOnly.ShouldBeFalse();
            firstDay.SalesCash.ShouldBe(19780m);
            firstDay.ExpectedCashInDrawer.ShouldBe(16865.34m);
            var nextDay = await admin.ReadAsync<PosXReportDto>($"{url}&day=2026-01-10");
            nextDay.CashMovementOnly.ShouldBeFalse();
            nextDay.OpeningCashUnknown.ShouldBeFalse();
            nextDay.OpeningCash.ShouldBe(firstDay.ExpectedCashInDrawer);
            nextDay.NetCashReceipts.ShouldBe(1890m);
            nextDay.CashOutTotal.ShouldBe(6195m);
            nextDay.ExpectedCashInDrawer.ShouldBe(12560.34m);
            var quietDay = await admin.ReadAsync<PosXReportDto>($"{url}&day=2026-01-11");
            quietDay.SalesCount.ShouldBe(0);
            quietDay.OpeningCash.ShouldBe(nextDay.ExpectedCashInDrawer);
            quietDay.ExpectedCashInDrawer.ShouldBe(quietDay.OpeningCash);

            var combined = await admin.ReadAsync<PosXReportDto>(all);
            combined.PeriodFrom.ShouldBe(opened);
            combined.SalesCount.ShouldBe(3);
            combined.SalesCard.ShouldBe(14875m);
            combined.SalesCash.ShouldBe(19985m);
            combined.OpeningCash.ShouldBe(15075.34m);
            combined.CashOutCount.ShouldBe(2);
            combined.CashOutTotal.ShouldBe(22500m);
            combined.DebtRepaymentsCard.ShouldBe(70m);
            combined.CertificateSalesCard.ShouldBe(100m);
            combined.NetCardReceipts.ShouldBe(15045m);
            combined.ExpectedCashInDrawer.ShouldBe(12560.34m);
            var combinedDay = await admin.ReadAsync<PosXReportDto>($"{all}&day=2026-01-10");
            combinedDay.SalesCount.ShouldBe(2);
            combinedDay.SalesCard.ShouldBe(14875m);
            combinedDay.OpeningCash.ShouldBe(nextDay.OpeningCash);
            combinedDay.CashOutTotal.ShouldBe(6195m);
            combinedDay.NetCardReceipts.ShouldBe(15045m);
            combinedDay.ExpectedCashInDrawer.ShouldBe(nextDay.ExpectedCashInDrawer);
            await api.WithDbAsync(async db =>
            {
                var closed = opened.AddDays(2);
                await db.Database.ExecuteSqlAsync(
                    $"UPDATE accounting.pos_shifts SET status = 'closed', closed_at = {closed} WHERE id = {shift}", Ct);
                return 0;
            });
            var afterClose = await admin.ReadAsync<PosXReportDto>($"{url}&day=2026-01-12");
            afterClose.OpeningCash.ShouldBe(0m);
            var historical = await admin.ReadAsync<PosXReportDto>($"{url}&day=2026-01-10");
            historical.OpeningCash.ShouldBe(16865.34m);
            historical.ExpectedCashInDrawer.ShouldBe(12560.34m);
            var historyUrl = $"{PosRoot}/store-shift/history?storeId={store}";
            var matched = await admin.ReadAsync<PosShiftHistoryPageDto>($"{historyUrl}&from=2026-01-11&to=2026-01-11&cashier=TEST");
            matched.Total.ShouldBe(1);
            matched.Items.Single().ClosingReport.ShouldBeNull();
            (await admin.ReadAsync<PosShiftHistoryPageDto>($"{historyUrl}&orgId={second}")).Total.ShouldBe(0);
            (await admin.ReadAsync<PosShiftHistoryPageDto>($"{historyUrl}&to=2026-01-10")).Total.ShouldBe(0);
            (await admin.ReadAsync<PosShiftHistoryPageDto>($"{historyUrl}&page=2")).Items.ShouldBeEmpty();
            using var wrongPeriod = await admin.GetAsync($"{historyUrl}&from=2026-01-11&to=2026-01-10", Ct);
            wrongPeriod.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

            using var invalid = await admin.GetAsync($"{all}&includeCheckbox=true", Ct);
            invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
        finally
        {
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"""
                    DELETE FROM accounting.documents WHERE organization_id IN ({orgKey}, {secondKey});
                    DELETE FROM accounting.pos_debt_repayments WHERE shift_id = {shift};
                    DELETE FROM accounting.gift_certificates WHERE shift_id = {shift};
                    DELETE FROM accounting.partners WHERE id = {partner};
                    DELETE FROM accounting.pos_shifts WHERE id = {shift};
                    DELETE FROM accounting.references WHERE id IN ({org}, {second}, {store});
                    """, Ct);
                return 0;
            });
        }
    }

    [Fact]
    public async Task Pos_open_shift_live_x_report_includes_dntrade_operations_after_shift_open_only()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var orgId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var shiftId = Guid.NewGuid();
        var orgExtId = $"dnt-sh-org-{suffix}";
        var storeExtId = $"dnt-sh-store-{suffix}";
        var orgName = $"ФОП Гібрид {suffix}";
        var storeName = $"Склад Гібрид {suffix}";

        var kyivNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));
        var openAtKyiv = kyivNow.AddMinutes(-10);
        var beforeOpenAt = openAtKyiv.AddMinutes(-15);
        var afterOpenSaleAt = openAtKyiv.AddMinutes(2);
        var afterOpenCashInAt = openAtKyiv.AddMinutes(4);
        var beforeOpenDay = DateOnly.FromDateTime(beforeOpenAt.DateTime);
        var afterOpenSaleDay = DateOnly.FromDateTime(afterOpenSaleAt.DateTime);
        var afterOpenCashInDay = DateOnly.FromDateTime(afterOpenCashInAt.DateTime);
        var beforeOpenStr = beforeOpenAt.ToString("yyyy-MM-dd HH:mm:ss");
        var afterOpenSaleStr = afterOpenSaleAt.ToString("yyyy-MM-dd HH:mm:ss");
        var afterOpenCashInStr = afterOpenCashInAt.ToString("yyyy-MM-dd HH:mm:ss");

        var preShiftRecId = Guid.NewGuid();
        var postShiftRecId = Guid.NewGuid();
        var postShiftCashInId = Guid.NewGuid();
        Guid[] insertedDocIds = [preShiftRecId, postShiftRecId, postShiftCashInId];

        try
        {
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.references (id, source_account, kind, source_id, title)
                    VALUES
                        ({orgId}, 'valko-dntrade', 'organization', {orgExtId}, {orgName}),
                        ({storeId}, 'valko-dntrade', 'store', {storeExtId}, {storeName})
                    """, Ct);
                return 0;
            });

            var openShift = await (await admin.PostAsJsonAsync($"{PosRoot}/store-shift/open",
                new OpenPosStoreShiftRequest(shiftId, orgId, storeId, RegisterId: null, OpeningCash: 1000m, OpeningNote: "Гібрид", OpenCheckboxShift: false), Ct))
                .ReadAsync<PosStoreShiftStateDto>();
            openShift.CurrentShift.ShouldNotBeNull();

            // Pin shift opened_at to 10 minutes ago so we can test both pre-shift and post-shift imported operations.
            var shiftOpenedUtc = openAtKyiv.ToUniversalTime();
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync(
                    $"UPDATE accounting.pos_shifts SET opened_at = {shiftOpenedUtc} WHERE id = {shiftId}", Ct);

                var preJson = $$"""{"payment_type":"cash","date":"{{beforeOpenStr}}"}""";
                var postSaleJson = $$"""{"payment_type":"mixed","cashless":200,"date":"{{afterOpenSaleStr}}"}""";
                var postCashInJson = $$"""{"date":"{{afterOpenCashInStr}}","note":"Розмін під час зміни"}""";

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.documents (
                        id, source_account, source_id, entity_type, kind, number, day, status,
                        organization_id, organization, store_ids, currency, total, details)
                    VALUES
                        ({preShiftRecId}, 'valko-dntrade', {$"pre-{suffix}"}, 'receipt', 'cash', 'PRE-1', {beforeOpenDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[{storeExtId}], 'UAH', 999.00, {preJson}::jsonb),
                        ({postShiftRecId}, 'valko-dntrade', {$"post-{suffix}"}, 'receipt', 'cash', 'POST-1', {afterOpenSaleDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[{storeExtId}], 'UAH', 500.00, {postSaleJson}::jsonb),
                        ({postShiftCashInId}, 'valko-dntrade', {$"pko-{suffix}"}, 'cashOrder', 'in', 'PKO-POST', {afterOpenCashInDay}, 'active',
                         {orgExtId}, {orgName}, ARRAY[]::text[], 'UAH', 150.00, {postCashInJson}::jsonb)
                    """, Ct);
                return 0;
            });

            var state = await admin.ReadAsync<PosStoreShiftStateDto>($"{PosRoot}/store-shift?orgId={orgId}&storeId={storeId}");
            state.CurrentShift.ShouldNotBeNull();
            var live = state.LiveReport.ShouldNotBeNull();
            live.ShiftId.ShouldBe(shiftId);
            live.OpeningCash.ShouldBe(1000m);
            live.SalesCount.ShouldBe(1);             // excludes preShiftRecId (999), includes postShiftRecId (500)
            live.SalesTotal.ShouldBe(500m);
            live.SalesCash.ShouldBe(300m);
            live.SalesCard.ShouldBe(200m);
            live.CashInCount.ShouldBe(1);
            live.CashInTotal.ShouldBe(150m);
            live.ExpectedCashInDrawer.ShouldBe(1450m); // 1000 + 300 + 150
        }
        finally
        {
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.documents WHERE id = ANY({insertedDocIds})", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.pos_shifts WHERE id = {shiftId}", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.references WHERE id IN ({orgId}, {storeId})", Ct);
                return 0;
            });
        }
    }
}
