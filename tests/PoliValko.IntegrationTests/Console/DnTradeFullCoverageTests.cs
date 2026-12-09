using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Accounting;
using PoliValko.Console.Features.Pos;
using PoliValko.Console.Features.Summary;
using PoliValko.Navkolo.Contracts;

namespace PoliValko.IntegrationTests;

public sealed class DnTradeFullCoverageTests(ApiFactory api)
{
    private const string AccountingRoot = "/api/v1/console/accounting";
    private const string PosRoot = "/api/v1/console/pos";
    private const string EmptyJson = "{}";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pos_recent_sales_search_and_cash_operations_include_synced_dntrade_records()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var orgId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var partnerId = Guid.NewGuid();
        var orgExtId = $"dnt-pos-org-{suffix}";
        var storeExtId = $"dnt-pos-store-{suffix}";
        var partnerExtId = $"dnt-pos-pt-{suffix}";
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var dayStr = day.ToString("yyyy-MM-dd");

        var product = await api.AddProductAsync("ruchnyi-instrument", $"DNTrade Товар {suffix}", 250m, stock: 5);
        var prodCode = $"code-{suffix}";
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE catalog.products SET navkolo_id = {$"dntrade-code:{prodCode}"} WHERE id = {product.Id}", Ct));

        var cashRecId = Guid.NewGuid();
        var mixedRecId = Guid.NewGuid();
        var retId = Guid.NewGuid();
        var cashInId = Guid.NewGuid();
        var cashOutId = Guid.NewGuid();

        var cashRecJson = $$"""
            {
                "external_id": "rec-cash-{{suffix}}",
                "type": "cash",
                "status": "active",
                "date": "{{dayStr}} 10:15:00",
                "payment_type": "cash",
                "currency_iso": "980",
                "organization": { "external_id": "{{orgExtId}}", "title": "ФОП POS {{suffix}}" },
                "partner": { "external_id": "{{partnerExtId}}", "title": "Іван Покупець {{suffix}}" },
                "products": [
                    {
                        "product": { "code": "{{prodCode}}", "sku": "SKU-{{suffix}}", "title": "DNTrade Товар {{suffix}}" },
                        "quantity": 2,
                        "price": 225,
                        "total": 450,
                        "discount_total": 50
                    }
                ]
            }
            """;

        var mixedRecJson = $$"""
            {
                "external_id": "rec-mixed-{{suffix}}",
                "type": "cash",
                "status": "active",
                "date": "{{dayStr}} 11:30:00",
                "payment_type": "mixed",
                "cashless": "180.00",
                "currency_iso": "980",
                "organization": { "external_id": "{{orgExtId}}", "title": "ФОП POS {{suffix}}" },
                "products": [
                    {
                        "product": { "code": "{{prodCode}}", "sku": "SKU-{{suffix}}", "title": "DNTrade Товар {{suffix}}" },
                        "quantity": 1,
                        "price": 300,
                        "total": 300
                    }
                ]
            }
            """;

        var retJson = $$"""
            {
                "external_id": "ret-cash-{{suffix}}",
                "type": "back",
                "status": "active",
                "date": "{{dayStr}} 12:00:00",
                "payment_type": "cash",
                "currency_iso": "980",
                "parent_document": { "external_id": "rec-cash-{{suffix}}", "type": "cash" },
                "note": "Не підійшов розмір",
                "products": [
                    {
                        "product": { "code": "{{prodCode}}", "sku": "SKU-{{suffix}}", "title": "DNTrade Товар {{suffix}}" },
                        "quantity": 1,
                        "price": 225,
                        "total": 225
                    }
                ]
            }
            """;

        var cashInJson = $$"""
            {
                "external_id": "co-in-{{suffix}}",
                "type": "in",
                "status": "active",
                "date": "{{dayStr}} 09:05:00",
                "note": "Розмінна монета {{suffix}}",
                "user": { "name": "Ольга" }
            }
            """;

        var cashOutJson = $$"""
            {
                "external_id": "co-out-{{suffix}}",
                "type": "costs_out",
                "status": "active",
                "date": "{{dayStr}} 17:45:00",
                "cost": { "title": "Доставка {{suffix}}" },
                "user": { "name": "Ольга" }
            }
            """;

        try
        {
            await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.references (id, source_account, kind, source_id, title)
                    VALUES
                        ({orgId}, 'valko-dntrade', 'organization', {orgExtId}, {$"ФОП POS {suffix}"}),
                        ({storeId}, 'valko-dntrade', 'store', {storeExtId}, {$"Склад POS {suffix}"});

                    INSERT INTO accounting.partners (id, source_account, source_id, title, kind, phone, phone_digits, details)
                    VALUES
                        ({partnerId}, 'valko-dntrade', {partnerExtId}, {$"Іван Покупець {suffix}"}, 'individual', '+380671112233', '380671112233', {EmptyJson}::jsonb);

                    INSERT INTO accounting.documents (
                        id, source_account, source_id, entity_type, kind, number, day, status,
                        organization_id, organization, store_ids, partner_ref, partner_title, parent_ref, parent_kind, currency, total, details)
                    VALUES
                        ({cashRecId}, 'valko-dntrade', {$"rec-cash-{suffix}"}, 'receipt', 'cash', {$"DNT-C-{suffix}"}, {day}, 'active',
                         {orgExtId}, {$"ФОП POS {suffix}"}, {new[] { storeExtId }}, {partnerExtId}, {$"Іван Покупець {suffix}"}, NULL, NULL, '980', 450.00, {cashRecJson}::jsonb),
                        ({mixedRecId}, 'valko-dntrade', {$"rec-mixed-{suffix}"}, 'receipt', 'cash', {$"DNT-M-{suffix}"}, {day}, 'active',
                         {orgExtId}, {$"ФОП POS {suffix}"}, {new[] { storeExtId }}, NULL, 'Кінцевий споживач', NULL, NULL, '980', 300.00, {mixedRecJson}::jsonb),
                        ({retId}, 'valko-dntrade', {$"ret-cash-{suffix}"}, 'customerReturn', 'back', {$"DNT-R-{suffix}"}, {day}, 'active',
                         {orgExtId}, {$"ФОП POS {suffix}"}, {new[] { storeExtId }}, {partnerExtId}, {$"Іван Покупець {suffix}"}, {$"rec-cash-{suffix}"}, 'cash', '980', 225.00, {retJson}::jsonb),
                        ({cashInId}, 'valko-dntrade', {$"co-in-{suffix}"}, 'cashOrder', 'in', {$"PKO-{suffix}"}, {day}, 'active',
                         {orgExtId}, {$"ФОП POS {suffix}"}, {Array.Empty<string>()}, NULL, NULL, NULL, NULL, '980', 500.00, {cashInJson}::jsonb),
                        ({cashOutId}, 'valko-dntrade', {$"co-out-{suffix}"}, 'cashOrder', 'costs_out', {$"VKO-{suffix}"}, {day}, 'active',
                         {orgExtId}, {$"ФОП POS {suffix}"}, {Array.Empty<string>()}, NULL, NULL, NULL, NULL, '980', 120.00, {cashOutJson}::jsonb);
                    """, Ct));

            // 1. POS recent sales in context include synced DNTrade receipts with lines, discounts, and linked returns.
            var context = await admin.ReadAsync<PosContextDto>($"{PosRoot}/context");
            var cashRec = context.RecentSales.Single(s => s.DocumentId == cashRecId);
            cashRec.SourceAccount.ShouldBe("valko-dntrade");
            cashRec.Total.ShouldBe(450m);
            cashRec.CashAmount.ShouldBe(450m);
            cashRec.CardAmount.ShouldBe(0m);
            cashRec.DiscountAmount.ShouldBe(50m);
            cashRec.Subtotal.ShouldBe(500m);
            cashRec.PartnerId.ShouldBe(partnerId);
            cashRec.PartnerPhone.ShouldBe("+380671112233");
            cashRec.Lines.ShouldHaveSingleItem().ShouldSatisfyAllConditions(l =>
            {
                l.ProductId.ShouldBe(product.Id);
                l.Quantity.ShouldBe(2m);
                l.ReturnedQuantity.ShouldBe(1m);
                l.RemainingQuantity.ShouldBe(1m);
            });
            cashRec.Returns.ShouldHaveSingleItem().Total.ShouldBe(225m);

            var mixedRec = context.RecentSales.Single(s => s.DocumentId == mixedRecId);
            mixedRec.SourceAccount.ShouldBe("valko-dntrade");
            mixedRec.CashAmount.ShouldBe(120m);
            mixedRec.CardAmount.ShouldBe(180m);

            // 2. POS sales search finds DNTrade receipts by query, card filter, and returned filter.
            var cardSearch = await admin.ReadAsync<PosSalesSearchPageDto>($"{PosRoot}/sales?q={Uri.EscapeDataString($"DNT-M-{suffix}")}&filter=card&from={dayStr}&to={dayStr}");
            cardSearch.Items.ShouldHaveSingleItem().DocumentId.ShouldBe(mixedRecId);

            var returnedSearch = await admin.ReadAsync<PosSalesSearchPageDto>($"{PosRoot}/sales?q={Uri.EscapeDataString($"DNT-C-{suffix}")}&filter=returned&from={dayStr}&to={dayStr}");
            returnedSearch.Items.ShouldHaveSingleItem().DocumentId.ShouldBe(cashRecId);

            // 3. POS cash operations endpoint includes DNTrade cash orders.
            var cashOps = await admin.ReadAsync<List<PosCashOperationDto>>($"{PosRoot}/cash-operations?orgId={orgId}");
            cashOps.Count(c => c.SourceAccount == "valko-dntrade").ShouldBe(2);
            cashOps.Single(c => c.Id == cashInId).ShouldSatisfyAllConditions(op =>
            {
                op.Kind.ShouldBe("cash_in");
                op.Amount.ShouldBe(500m);
                op.Reason.ShouldContain($"Розмінна монета {suffix}");
            });
            cashOps.Single(c => c.Id == cashOutId).ShouldSatisfyAllConditions(op =>
            {
                op.Kind.ShouldBe("cash_out");
                op.Amount.ShouldBe(120m);
                op.Reason.ShouldContain($"Доставка {suffix}");
            });
        }
        finally
        {
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.documents WHERE id = ANY({new[] { cashRecId, mixedRecId, retId, cashInId, cashOutId }})", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.partners WHERE id = {partnerId}", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.references WHERE id = ANY({new[] { orgId, storeId }})", Ct);
                return 0;
            });
        }
    }

    [Fact]
    public async Task Warehouse_journals_and_supplier_returns_include_dntrade_document_kinds()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var day = new DateOnly(2028, 6, 15);
        var supRetId = Guid.NewGuid();
        var incomeId = Guid.NewGuid();
        var writeOffId = Guid.NewGuid();
        var recountId = Guid.NewGuid();
        var transferId = Guid.NewGuid();

        try
        {
            await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents (
                    id, source_account, source_id, entity_type, kind, number, day, status, store_ids, currency, total, details)
                VALUES
                    ({supRetId}, 'valko-dntrade', {$"sr-{suffix}"}, 'invoice', 'back_from_provider', {$"SR-{suffix}"}, {day}, 'active', ARRAY[]::text[], '980', 110.00, {EmptyJson}::jsonb),
                    ({incomeId}, 'valko-dntrade', {$"inc-{suffix}"}, 'invoice', 'comming', {$"INC-{suffix}"}, {day}, 'active', ARRAY[]::text[], '980', 220.00, {EmptyJson}::jsonb),
                    ({writeOffId}, 'valko-dntrade', {$"wo-{suffix}"}, 'invoice', 'writeoff', {$"WO-{suffix}"}, {day}, 'active', ARRAY[]::text[], '980', 55.00, {EmptyJson}::jsonb),
                    ({recountId}, 'valko-dntrade', {$"inv-{suffix}"}, 'invoice', 'inventarization', {$"INV-{suffix}"}, {day}, 'active', ARRAY[]::text[], '980', 0.00, {EmptyJson}::jsonb),
                    ({transferId}, 'valko-dntrade', {$"mv-{suffix}"}, 'invoice', 'move', {$"MV-{suffix}"}, {day}, 'active', ARRAY[]::text[], '980', 330.00, {EmptyJson}::jsonb);
                """, Ct));

            // Both non-search (date-filtered) and search (q-filtered) paths return DNTrade documents in each register.
            (await admin.ReadAsync<RegisterPage<DocumentRow>>($"{AccountingRoot}/documents?register=supplierReturn&from=2028-06-15&to=2028-06-15"))
                .Items.ShouldContain(d => d.Id == supRetId);
            (await admin.ReadAsync<RegisterPage<DocumentRow>>($"{AccountingRoot}/documents?register=supplierReturn&q=SR-{suffix}"))
                .Items.ShouldHaveSingleItem().Id.ShouldBe(supRetId);

            (await admin.ReadAsync<RegisterPage<DocumentRow>>($"{AccountingRoot}/documents?register=income&q=INC-{suffix}"))
                .Items.ShouldHaveSingleItem().Id.ShouldBe(incomeId);
            (await admin.ReadAsync<RegisterPage<DocumentRow>>($"{AccountingRoot}/documents?register=writeOff&q=WO-{suffix}"))
                .Items.ShouldHaveSingleItem().Id.ShouldBe(writeOffId);
            (await admin.ReadAsync<RegisterPage<DocumentRow>>($"{AccountingRoot}/documents?register=recount&q=INV-{suffix}"))
                .Items.ShouldHaveSingleItem().Id.ShouldBe(recountId);
            (await admin.ReadAsync<RegisterPage<DocumentRow>>($"{AccountingRoot}/documents?register=transfer&q=MV-{suffix}"))
                .Items.ShouldHaveSingleItem().Id.ShouldBe(transferId);
        }
        finally
        {
            await api.WithDbAsync(db => db.Database.ExecuteSqlAsync(
                $"DELETE FROM accounting.documents WHERE id = ANY({new[] { supRetId, incomeId, writeOffId, recountId, transferId }})", Ct));
        }
    }

    [Fact]
    public async Task Money_accounts_expenses_and_summary_reflect_dntrade_counts_asOf_timestamps_and_nightly_sync()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var orgId = Guid.NewGuid();
        var orgExtId = $"dnt-fin-org-{suffix}";
        var day1 = new DateOnly(2028, 6, 10);
        var day2 = new DateOnly(2028, 6, 11);
        var rec1Id = Guid.NewGuid();
        var rec2Id = Guid.NewGuid();
        var bankExpId = Guid.NewGuid();
        Guid cashAccId = Guid.Empty;
        Guid bankAccId = Guid.Empty;
        Guid catId = Guid.Empty;

        try
        {
            await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.references (id, source_account, kind, source_id, title)
                VALUES ({orgId}, 'valko-dntrade', 'organization', {orgExtId}, {$"ФОП Фін {suffix}"});
                """, Ct));

            // Create cash account with opening_balance = 1500 already incorporating day1 (+200) and day2 (+500) synced deltas,
            // and opening_day = day2 (simulating accounts whose opening_day had previously been bumped).
            var cashAcc = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"Каса {suffix}", "cash", null, 1500m, day2), Ct)).ReadAsync<MoneyAccountRow>();
            cashAccId = cashAcc.Id;

            var bankAcc = await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"Банк {suffix}", "bank", null, 5000m, day1), Ct)).ReadAsync<MoneyAccountRow>();
            bankAccId = bankAcc.Id;

            var customCatName = $"Логістика DNTrade {suffix}";
            var cat = await (await admin.PostAsJsonAsync($"{AccountingRoot}/expense-categories",
                new UpsertExpenseCategoryRequest(customCatName, "Операційні", false, false, 1000m, bankAccId, 500), Ct)).ReadAsync<ExpenseCategoryRow>();
            catId = cat.Id;

            var rec1Json = $$"""{"payment_type":"cash","date":"2028-06-10 14:25:00","organization":{"external_id":"{{orgExtId}}"} }""";
            var rec2Json = $$"""{"payment_type":"cash","date":"2028-06-11 16:00:00","organization":{"external_id":"{{orgExtId}}"} }""";
            var bankExpJson = $$"""{"date":"2028-06-10 15:00:00","cost":{"title":"{{customCatName}}"},"organization":{"external_id":"{{orgExtId}}"} }""";

            await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents (
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    organization_id, organization, store_ids, currency, total, details)
                VALUES
                    ({rec1Id}, 'valko-dntrade', {$"fin-r1-{suffix}"}, 'receipt', 'cash', {$"FIN-1-{suffix}"}, {day1}, 'active',
                     {orgExtId}, {$"ФОП Фін {suffix}"}, ARRAY[]::text[], '980', 200.00, {rec1Json}::jsonb),
                    ({rec2Id}, 'valko-dntrade', {$"fin-r2-{suffix}"}, 'receipt', 'cash', {$"FIN-2-{suffix}"}, {day2}, 'active',
                     {orgExtId}, {$"ФОП Фін {suffix}"}, ARRAY[]::text[], '980', 500.00, {rec2Json}::jsonb),
                    ({bankExpId}, 'valko-dntrade', {$"fin-be-{suffix}"}, 'bankPayment', 'costs_out', {$"BE-{suffix}"}, {day1}, 'active',
                     {orgExtId}, {$"ФОП Фін {suffix}"}, ARRAY[]::text[], '980', 340.00, {bankExpJson}::jsonb);
                """, Ct));

            // 1. Account card counts DNTrade ops, and historical asOf unwinds day2 delta while keeping account visible.
            var currentAccounts = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts?org={orgId}");
            var currentCash = currentAccounts.Single(a => a.Id == cashAccId);
            currentCash.Balance.ShouldBe("1500.00");
            currentCash.TransactionCount.ShouldBe(2);

            var asOfDay1 = await admin.ReadAsync<List<MoneyAccountRow>>($"{AccountingRoot}/accounts?org={orgId}&asOf=2028-06-10");
            var cashOnDay1 = asOfDay1.Single(a => a.Id == cashAccId);
            cashOnDay1.Balance.ShouldBe("1000.00"); // 1500 - 500 from day2
            cashOnDay1.TransactionCount.ShouldBe(1);

            // 2. Space-separated DNTrade timestamp is parsed in Europe/Kyiv instead of falling back to 00:00 UTC.
            var txPage = await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>($"{AccountingRoot}/money-transactions?accountId={cashAccId}");
            var rec1Tx = txPage.Items.Single(t => t.Id == rec1Id);
            rec1Tx.CreatedAt.ToUniversalTime().Hour.ShouldBe(11); // 14:25 EEST (UTC+3 in June) => 11:25 UTC
            rec1Tx.CreatedAt.ToUniversalTime().Minute.ShouldBe(25);

            // 3. Expense report includes bankPayment costs_out, and expense-categories TransactionCount counts it.
            var expenseReport = await admin.ReadAsync<ExpenseReportDto>($"{AccountingRoot}/expenses/report?from=2028-06-01&to=2028-06-30&org={orgId}");
            expenseReport.OperatingTotal.ShouldBe("340.00");
            expenseReport.Rows.Single(r => r.CategoryId == catId).Actual.ShouldBe("340.00");

            var categories = await admin.ReadAsync<List<ExpenseCategoryRow>>($"{AccountingRoot}/expense-categories");
            categories.Single(c => c.Id == catId).TransactionCount.ShouldBe(1);

            // 4. Console summary LastSyncAt includes NavkoloJobs.NightlyStock.
            var futureSyncAt = new DateTimeOffset(2029, 1, 15, 3, 30, 0, TimeSpan.Zero);
            await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
                INSERT INTO integration.sync_states (job, last_success_at, consecutive_failures)
                VALUES ({NavkoloJobs.NightlyStock}, {futureSyncAt}, 0)
                ON CONFLICT (job) DO UPDATE SET last_success_at = EXCLUDED.last_success_at;
                """, Ct));

            var summary = await admin.ReadAsync<ConsoleSummaryDto>("/api/v1/console/summary");
            summary.LastPriceSync.ShouldBe(futureSyncAt);
        }
        finally
        {
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"DELETE FROM integration.sync_states WHERE job = {NavkoloJobs.NightlyStock}", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.documents WHERE id = ANY({new[] { rec1Id, rec2Id, bankExpId }})", Ct);
                if (catId != Guid.Empty) await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.expense_categories WHERE id = {catId}", Ct);
                if (cashAccId != Guid.Empty || bankAccId != Guid.Empty)
                    await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.money_accounts WHERE id = ANY({new[] { cashAccId, bankAccId }})", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.references WHERE id = {orgId}", Ct);
                return 0;
            });
        }
    }

    [Fact]
    public async Task Tax_income_register_includes_dntrade_receipts_returns_and_bank_inflows_with_review_and_close()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var orgId = Guid.NewGuid();
        var orgExtId = $"dnt-tax-org-{suffix}";
        var monthStart = new DateOnly(2028, 7, 1);
        var cashRecId = Guid.NewGuid();
        var mixedRecId = Guid.NewGuid();
        var retId = Guid.NewGuid();
        var bankPartnerId = Guid.NewGuid();
        var bankReviewId = Guid.NewGuid();
        Guid cashAccId = Guid.Empty;
        Guid bankAccId = Guid.Empty;

        try
        {
            await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.references (id, source_account, kind, source_id, title)
                VALUES ({orgId}, 'valko-dntrade', 'organization', {orgExtId}, {$"ФОП Податок {suffix}"});
                """, Ct));

            var orgPath = $"{AccountingRoot}/organizations/{orgId}";
            (await admin.PutAsJsonAsync($"{orgPath}/tax-profiles/{Guid.NewGuid()}",
                new SaveOrganizationTaxProfile(monthStart, "UA", "ФОП", "Єдиний податок, група 3", "unregistered", null), Ct))
                .EnsureSuccessStatusCode();

            cashAccId = (await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"Каса ПД {suffix}", "cash", null, 0m, monthStart), Ct)).ReadAsync<MoneyAccountRow>()).Id;
            bankAccId = (await (await admin.PostAsJsonAsync($"{AccountingRoot}/accounts",
                new CreateMoneyAccountRequest(orgId, $"Банк ПД {suffix}", "bank", null, 0m, monthStart), Ct)).ReadAsync<MoneyAccountRow>()).Id;

            const string cashJson = """{"payment_type":"cash"}""";
            const string mixedJson = """{"payment_type":"mixed","cashless":"250.00"}""";
            const string emptyJson = "{}";

            await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents (
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    organization_id, organization, store_ids, partner_ref, partner_title, currency, total, details)
                VALUES
                    ({cashRecId}, 'valko-dntrade', {$"tx-c-{suffix}"}, 'receipt', 'cash', {$"TXC-{suffix}"}, {new DateOnly(2028, 7, 5)}, 'active',
                     {orgExtId}, {$"ФОП Податок {suffix}"}, ARRAY[]::text[], NULL, NULL, '980', 400.00, {cashJson}::jsonb),
                    ({mixedRecId}, 'valko-dntrade', {$"tx-m-{suffix}"}, 'receipt', 'cash', {$"TXM-{suffix}"}, {new DateOnly(2028, 7, 6)}, 'active',
                     {orgExtId}, {$"ФОП Податок {suffix}"}, ARRAY[]::text[], NULL, NULL, '980', 600.00, {mixedJson}::jsonb),
                    ({retId}, 'valko-dntrade', {$"tx-r-{suffix}"}, 'customerReturn', 'back', {$"TXR-{suffix}"}, {new DateOnly(2028, 7, 7)}, 'active',
                     {orgExtId}, {$"ФОП Податок {suffix}"}, ARRAY[]::text[], NULL, NULL, '980', 100.00, {cashJson}::jsonb),
                    ({bankPartnerId}, 'valko-dntrade', {$"tx-bp-{suffix}"}, 'bankPayment', 'in', {$"TXBP-{suffix}"}, {new DateOnly(2028, 7, 8)}, 'active',
                     {orgExtId}, {$"ФОП Податок {suffix}"}, ARRAY[]::text[], 'pt-b2b', 'ТОВ Покупець', '980', 300.00, {emptyJson}::jsonb),
                    ({bankReviewId}, 'valko-dntrade', {$"tx-br-{suffix}"}, 'bankPayment', 'in', {$"TXBR-{suffix}"}, {new DateOnly(2028, 7, 9)}, 'active',
                     {orgExtId}, {$"ФОП Податок {suffix}"}, ARRAY[]::text[], NULL, NULL, '980', 50.00, {emptyJson}::jsonb);
                """, Ct));

            var registerUrl = $"{orgPath}/tax-income?month=2028-07-01";
            var before = await admin.ReadAsync<TaxIncomeMonth>(registerUrl);
            before.Totals.Receipts.ShouldBe("1300.00"); // 400 + 350 + 250 + 300
            before.Totals.Refunds.ShouldBe("100.00");
            before.Totals.Net.ShouldBe("1200.00");
            before.Totals.Pending.ShouldBe(1);
            before.Totals.Total.ShouldBe(6); // cash + mixed(2 legs) + return + bankPartner + bankReview

            // Cannot close month until pending DNTrade bank inflow is reviewed.
            (await admin.PostAsync($"{orgPath}/tax-income/close?month=2028-07-01", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            // Review the unattributed DNTrade bank inflow as excluded (own funds) and close month.
            var rev = await (await admin.PutAsJsonAsync($"{orgPath}/tax-income/{bankReviewId}/review",
                new ReviewTaxIncome("excluded", "Поповнення власними коштами ФОП", null), Ct)).ReadAsync<Guid>();
            rev.ShouldNotBe(Guid.Empty);

            var afterReview = await admin.ReadAsync<TaxIncomeMonth>(registerUrl);
            afterReview.Totals.Pending.ShouldBe(0);
            afterReview.Totals.Net.ShouldBe("1200.00");

            var closure = await (await admin.PostAsync($"{orgPath}/tax-income/close?month=2028-07-01", null, Ct)).ReadAsync<TaxMonthClosure>();
            closure.ClosedBy.ShouldNotBeNullOrWhiteSpace();

            var afterClose = await admin.ReadAsync<TaxIncomeMonth>(registerUrl);
            afterClose.Closure.ShouldNotBeNull();
            afterClose.Totals.Net.ShouldBe("1200.00");
        }
        finally
        {
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.tax_month_lines WHERE org_id = {orgId}", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.tax_month_closures WHERE org_id = {orgId}", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.documents WHERE id = ANY({new[] { cashRecId, mixedRecId, retId, bankPartnerId, bankReviewId }})", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.money_accounts WHERE id = ANY({new[] { cashAccId, bankAccId }})", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.organization_tax_profiles WHERE org_id = {orgId}", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.tax_period_guards WHERE org_id = {orgId}", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.references WHERE id = {orgId}", Ct);
                return 0;
            });
        }
    }

    [Fact]
    public async Task Partner_balances_payment_queue_and_pos_debtors_include_dntrade_settlements()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var orgId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var orgExtId = $"dnt-bal-org-{suffix}";
        var clientExtId = $"dnt-bal-cli-{suffix}";
        var supplierExtId = $"dnt-bal-sup-{suffix}";
        var outInvId = Guid.NewGuid();
        var bankInId = Guid.NewGuid();
        var inInvId = Guid.NewGuid();
        var day = new DateOnly(2028, 8, 15);

        try
        {
            await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.references (id, source_account, kind, source_id, title)
                VALUES ({orgId}, 'valko-dntrade', 'organization', {orgExtId}, {$"ФОП Баланс {suffix}"});

                INSERT INTO accounting.partners (id, source_account, source_id, title, kind, phone, phone_digits, details)
                VALUES
                    ({clientId}, 'valko-dntrade', {clientExtId}, {$"Клієнт Борг {suffix}"}, 'individual', '+380501234567', '380501234567', {EmptyJson}::jsonb),
                    ({supplierId}, 'valko-dntrade', {supplierExtId}, {$"Постачальник {suffix}"}, 'juridical', NULL, NULL, {EmptyJson}::jsonb);

                INSERT INTO accounting.documents (
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    organization_id, organization, store_ids, partner_ref, partner_title, currency, total, details)
                VALUES
                    ({outInvId}, 'valko-dntrade', {$"bal-out-{suffix}"}, 'invoice', 'out', {$"OUT-{suffix}"}, {day}, 'active',
                     {orgExtId}, {$"ФОП Баланс {suffix}"}, ARRAY[]::text[], {clientExtId}, {$"Клієнт Борг {suffix}"}, '980', 1000.00, {EmptyJson}::jsonb),
                    ({bankInId}, 'valko-dntrade', {$"bal-pay-{suffix}"}, 'bankPayment', 'in', {$"PAY-{suffix}"}, {day}, 'active',
                     {orgExtId}, {$"ФОП Баланс {suffix}"}, ARRAY[]::text[], {clientExtId}, {$"Клієнт Борг {suffix}"}, '980', 350.00, {EmptyJson}::jsonb),
                    ({inInvId}, 'valko-dntrade', {$"bal-in-{suffix}"}, 'invoice', 'in', {$"IN-{suffix}"}, {day}, 'active',
                     {orgExtId}, {$"ФОП Баланс {suffix}"}, ARRAY[]::text[], {supplierExtId}, {$"Постачальник {suffix}"}, '980', 800.00, {EmptyJson}::jsonb);
                """, Ct));

            // 1. Current partner balances & partner positions include net DNTrade receivable (650) and payable (800).
            var balances = await admin.ReadAsync<RegisterPage<CurrentPartnerBalance>>($"{AccountingRoot}/current-balances?org={orgId}");
            balances.Items.Single(b => b.PartnerId == clientId).ShouldSatisfyAllConditions(b =>
            {
                b.Receivable.ShouldBe("650.00");
                b.Payable.ShouldBe("0");
            });
            balances.Items.Single(b => b.PartnerId == supplierId).ShouldSatisfyAllConditions(b =>
            {
                b.Receivable.ShouldBe("0");
                b.Payable.ShouldBe("800.00");
            });

            var clientPos = await admin.ReadAsync<List<PartnerPosition>>($"{AccountingRoot}/partners/{clientId}/positions");
            clientPos.Single().Receivable.ShouldBe("650.00");

            // 2. Payment queue (receivable/payable) and /work counts include open DNTrade invoices.
            var recQueue = await admin.ReadAsync<RegisterPage<DocumentRow>>($"{AccountingRoot}/documents?queue=receivable&partnerId={clientId}");
            recQueue.Items.ShouldHaveSingleItem().Id.ShouldBe(outInvId);
            var payQueue = await admin.ReadAsync<RegisterPage<DocumentRow>>($"{AccountingRoot}/documents?queue=payable&partnerId={supplierId}");
            payQueue.Items.ShouldHaveSingleItem().Id.ShouldBe(inInvId);
            var work = await admin.ReadAsync<WorkCounts>($"{AccountingRoot}/work");
            work.Receivable.ShouldBeGreaterThanOrEqualTo(1);
            work.Payable.ShouldBeGreaterThanOrEqualTo(1);

            // 3. POS debtors, partner debt detail, and client lookup reflect DNTrade receivable.
            var debtors = await admin.ReadAsync<List<PosDebtorDto>>($"{PosRoot}/debts?orgId={orgId}");
            debtors.Single(d => d.PartnerId == clientId).TotalDebt.ShouldBe(650m);

            var detail = await admin.ReadAsync<PosPartnerDebtDetailDto>($"{PosRoot}/debts/{clientId}");
            detail.Client.TotalDebt.ShouldBe(650m);
            detail.OpenItems.ShouldContain(i => i.ItemKind == "dntrade" && i.OrgId == orgId && i.Due == 650m);

            var lookup = await admin.ReadAsync<List<PosClientDto>>($"{PosRoot}/clients/lookup?q={Uri.EscapeDataString($"Клієнт Борг {suffix}")}");
            lookup.Single(c => c.Id == clientId).TotalDebt.ShouldBe(650m);
        }
        finally
        {
            await api.WithDbAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.documents WHERE id = ANY({new[] { outInvId, bankInId, inInvId }})", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.partners WHERE id = ANY({new[] { clientId, supplierId }})", Ct);
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.references WHERE id = {orgId}", Ct);
                return 0;
            });
        }
    }
}
