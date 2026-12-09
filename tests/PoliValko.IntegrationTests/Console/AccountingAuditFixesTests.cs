using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Console.Features.Accounting;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.IntegrationTests;

public sealed class AccountingAuditFixesTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/accounting";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Partner_merge_moves_and_unmerge_restores_supplier_offers_shop_settings_and_payment_bills()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var main = new NewPartner(Guid.NewGuid(), $"Основний Постачальник {suffix}", "juridical", "Постачальники");
        var dup = new NewPartner(Guid.NewGuid(), $"Дубль Постачальник {suffix}", "juridical", "Постачальники");
        (await admin.PostAsJsonAsync(Root + "/partners", main, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(Root + "/partners", dup, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest($"ФОП Мерж {suffix}"), Ct)).ReadAsync<RegisterReference>();

        var p1 = await api.AddProductAsync("vse-dlia-polyvu", $"Товар Мерж 1 {suffix}", 50m, stock: 0);
        var p2 = await api.AddProductAsync("vse-dlia-polyvu", $"Товар Мерж 2 {suffix}", 60m, stock: 0);

        // Put offer for p1 on main and offer for p2 on dup + shop settings on dup + payment bill on dup
        (await admin.PutAsJsonAsync($"{Root}/partners/{main.Id}/offers",
            new UpsertSupplierOfferRequest(p1.Id, 20m, 10m, $"M-{suffix}", null, 1), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync($"{Root}/partners/{dup.Id}/offers",
            new UpsertSupplierOfferRequest(p2.Id, 30m, 25m, $"D-{suffix}", null, 2), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync($"{Root}/partners/{dup.Id}/shop-settings",
            new SaveSupplierShopSettingsRequest(true, 3m, 14, 2), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var bill = await (await admin.PostAsJsonAsync(Root + "/payment-bills", new SavePaymentBillRequest(
            Id: null, Number: null, Day: new DateOnly(2026, 12, 9), ValidUntil: new DateOnly(2026, 12, 12),
            OrganizationId: Guid.Parse(org.Id), StoreId: null, PartnerId: dup.Id,
            BuyerName: null, BuyerTaxId: null, BuyerPhone: null, Note: "Рахунок дубля",
            Lines: [new PaymentBillLineInput(p2.Id, null, "Товар", "шт", 2m, 60m)]), Ct))
            .ReadAsync<PaymentBillDetail>(HttpStatusCode.Created);

        // Clashing supplier offer for p1 on dup blocks merge with 409
        var clashOffer = await (await admin.PutAsJsonAsync($"{Root}/partners/{dup.Id}/offers",
            new UpsertSupplierOfferRequest(p1.Id, 21m, 5m, null, null, null), Ct)).ReadAsync<SupplierOfferRow>();
        (await admin.PostAsJsonAsync($"{Root}/partners/{main.Id}/merge", new PartnerMerge([dup.Id]), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.DeleteAsync($"{Root}/partners/{dup.Id}/offers/{clashOffer.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Merge dup into main
        (await admin.PostAsJsonAsync($"{Root}/partners/{main.Id}/merge", new PartnerMerge([dup.Id]), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Main now owns both offers, inherited shop settings, and payment bill is editable under main
        var mainOffers = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{main.Id}/offers");
        mainOffers.TotalCount.ShouldBe(2);
        mainOffers.Items.ShouldContain(o => o.ProductId == p2.Id && o.StockQuantity == 25m);

        var stockLookup = await admin.ReadAsync<List<ProductSupplierStockDto>>($"{Root}/products/supplier-stock?ids={p2.Id}");
        stockLookup.Single().TotalSupplierStock.ShouldBe(25m);

        var mainShop = await admin.ReadAsync<SupplierShopSettingsDto>($"{Root}/partners/{main.Id}/shop-settings");
        mainShop.ShopEnabled.ShouldBeTrue();
        mainShop.MinStockQuantity.ShouldBe(3m);

        var mergedBill = await admin.ReadAsync<PaymentBillDetail>($"{Root}/payment-bills/{bill.Bill.Id}");
        mergedBill.Bill.PartnerId.ShouldBe(main.Id);

        // Unmerge restores dup's offer, shop settings, and payment bill
        (await admin.PostAsync($"{Root}/partners/{dup.Id}/unmerge", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{main.Id}/offers")).TotalCount.ShouldBe(1);
        var dupOffers = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{dup.Id}/offers");
        dupOffers.TotalCount.ShouldBe(1);
        dupOffers.Items.Single().ProductId.ShouldBe(p2.Id);

        (await admin.ReadAsync<SupplierShopSettingsDto>($"{Root}/partners/{main.Id}/shop-settings")).ShopEnabled.ShouldBeFalse();
        (await admin.ReadAsync<SupplierShopSettingsDto>($"{Root}/partners/{dup.Id}/shop-settings")).ShopEnabled.ShouldBeTrue();

        var restoredBill = await admin.ReadAsync<PaymentBillDetail>($"{Root}/payment-bills/{bill.Bill.Id}");
        restoredBill.Bill.PartnerId.ShouldBe(dup.Id);
    }

    [Fact]
    public async Task Document_card_links_pos_sale_and_pos_return_via_parent_kind_invoice()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var saleId = Guid.NewGuid();
        var returnId = Guid.NewGuid();

        await api.WithScopeAsync(async services =>
        {
            var db = services.GetRequiredService<PoliValkoDbContext>();
            var org = Guid.NewGuid();
            var store = Guid.NewGuid();
            var partner = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.references(id, source_account, kind, source_id, title)
                VALUES ({org}, 'polivalko-native', 'organization', {org.ToString()}, {"ФОП ПосЛінк " + suffix}),
                       ({store}, 'polivalko-native', 'store', {store.ToString()}, {"Склад ПосЛінк " + suffix})
                """, Ct);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.partners(id, source_account, source_id, title, kind, discount_percent, details)
                VALUES ({partner}, 'polivalko-native', {partner.ToString()}, {"Роздрібний покупець " + suffix}, 'individual', 0, jsonb_build_object())
                """, Ct);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(id, source_account, source_id, entity_type, kind, number, day, status,
                    organization_id, organization, store_ids, partner_ref, partner_title, currency, total, details,
                    native_partner_id, native_org_id, native_store_id)
                VALUES
                    ({saleId}, 'polivalko-native', {saleId.ToString()}, 'invoice', 'out', {"ЧС-" + suffix}, {new DateOnly(2026, 12, 5)}, 'posted',
                     {org.ToString()}, {"ФОП ПосЛінк " + suffix}, ARRAY[{store.ToString()}], {partner.ToString()}, {"Роздрібний покупець " + suffix}, 'UAH', 500.00,
                     jsonb_build_object('origin', 'pos', 'products', '[]'::jsonb), {partner}, {org}, {store}),
                    ({returnId}, 'polivalko-native', {returnId.ToString()}, 'customerReturn', 'customerReturn', {"ЧП-" + suffix}, {new DateOnly(2026, 12, 6)}, 'posted',
                     {org.ToString()}, {"ФОП ПосЛінк " + suffix}, ARRAY[{store.ToString()}], {partner.ToString()}, {"Роздрібний покупець " + suffix}, 'UAH', 200.00,
                     jsonb_build_object('origin', 'pos', 'products', '[]'::jsonb), {partner}, {org}, {store})
                """, Ct);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.documents
                SET parent_ref = {saleId.ToString()}, parent_kind = 'invoice'
                WHERE id = {returnId}
                """, Ct);
            return true;
        });

        var saleCard = await admin.ReadAsync<DocumentCard>($"{Root}/documents/{saleId}");
        saleCard.Related.ShouldContain(r => r.Id == returnId);

        var returnCard = await admin.ReadAsync<DocumentCard>($"{Root}/documents/{returnId}");
        returnCard.Parents.ShouldContain(p => p.Id == saleId);
    }

    [Fact]
    public async Task Product_history_supports_server_side_filters_search_and_numeric_sorting()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest($"ФОП Історія {suffix}"), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest($"Склад Історія {suffix}"), Ct)).ReadAsync<RegisterReference>();
        var partner = new NewPartner(Guid.NewGuid(), $"Контрагент Історія {suffix}", "juridical");
        (await admin.PostAsJsonAsync(Root + "/partners", partner, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var product = await api.AddProductAsync("vse-dlia-polyvu", $"Товар Історія {suffix}", 100m, stock: 0);

        // Create 3 documents with distinct dates, statuses, quantities (2, 10, 5), and totals (200, 1000, 500)
        var d1 = new NewDraft(Guid.NewGuid(), partner.Id, "in", $"HIST-A-{suffix}", new DateOnly(2026, 1, 10), org.Id, store.Id, [new(product.Id, 2m, 100m)]);
        var d2 = new NewDraft(Guid.NewGuid(), partner.Id, "in", $"HIST-B-{suffix}", new DateOnly(2026, 2, 10), org.Id, store.Id, [new(product.Id, 10m, 100m)]);
        var d3 = new NewDraft(Guid.NewGuid(), partner.Id, "in", $"HIST-C-{suffix}", new DateOnly(2026, 3, 10), org.Id, store.Id, [new(product.Id, 5m, 100m)]);

        foreach (var d in new[] { d1, d2, d3 })
            (await admin.PostAsJsonAsync(Root + "/drafts", d, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Post only d2 so we can test status filtering
        var d2State = await admin.ReadAsync<InvoiceState>($"{Root}/documents/{d2.Id}/operations");
        (await admin.PostAsJsonAsync($"{Root}/documents/{d2.Id}/post", new PostInvoice(d2State.Revision), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var baseUrl = $"{Root}/product-history?account=polivalko-native&productRef={product.Id}";

        // Date filter returns only matching record with exact filtered total
        var byDate = await admin.ReadAsync<RegisterPage<ProductMovement>>($"{baseUrl}&from=2026-01-01&to=2026-01-31&pageSize=1");
        byDate.Total.ShouldBe(1);
        byDate.Items.Single().DocumentId.ShouldBe(d1.Id);

        // Status filter returns only posted record
        var byStatus = await admin.ReadAsync<RegisterPage<ProductMovement>>($"{baseUrl}&status=posted");
        byStatus.Total.ShouldBe(1);
        byStatus.Items.Single().DocumentId.ShouldBe(d2.Id);

        // Search q matches document number
        var byQ = await admin.ReadAsync<RegisterPage<ProductMovement>>($"{baseUrl}&q={Uri.EscapeDataString($"HIST-C-{suffix}")}");
        byQ.Total.ShouldBe(1);
        byQ.Items.Single().DocumentId.ShouldBe(d3.Id);

        // Numeric qty_desc sorts 10 > 5 > 2 (not string "5" > "2" > "10") across pages!
        var byQtyDesc = await admin.ReadAsync<RegisterPage<ProductMovement>>($"{baseUrl}&sort=qty_desc&pageSize=2&page=1");
        byQtyDesc.Total.ShouldBe(3);
        byQtyDesc.Items.Select(x => x.DocumentId).ShouldBe([d2.Id, d3.Id]);

        var byDayAsc = await admin.ReadAsync<RegisterPage<ProductMovement>>($"{baseUrl}&sort=day_asc");
        byDayAsc.Items.Select(x => x.DocumentId).ShouldBe([d1.Id, d2.Id, d3.Id]);
    }

    [Fact]
    public async Task Partner_reconciliation_excludes_drafts_separates_currencies_and_classifies_outgoing_payments_as_debit()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var account = "recon-" + suffix;

        var seed = $$$"""
            {"schemaVersion":1,"source":"dntrade","entityType":"partner","sourceId":"sup-1","raw":{"title":"Постачальник Звірка {{{suffix}}}"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"invoice","sourceId":"inv-1","documentType":"in","sourceDate":"2026-01-10","organizationId":"org-1","total":"1000.00","currency":"980","raw":{"status":"active","partner":{"external_id":"sup-1","title":"Постачальник Звірка {{{suffix}}}"},"organization":{"title":"ФОП Звірка {{{suffix}}}"},"number":"ПН-1"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"bankPayment","sourceId":"pay-1","documentType":"out","sourceDate":"2026-01-15","organizationId":"org-1","total":"400.00","currency":"980","raw":{"status":"active","partner":{"external_id":"sup-1","title":"Постачальник Звірка {{{suffix}}}"},"organization":{"title":"ФОП Звірка {{{suffix}}}"},"number":"БП-1"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"invoice","sourceId":"inv-2","documentType":"in","sourceDate":"2026-02-05","organizationId":"org-1","total":"300.00","currency":"980","raw":{"status":"active","partner":{"external_id":"sup-1","title":"Постачальник Звірка {{{suffix}}}"},"organization":{"title":"ФОП Звірка {{{suffix}}}"},"number":"ПН-2"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"invoice","sourceId":"inv-usd","documentType":"in","sourceDate":"2026-02-06","organizationId":"org-1","total":"50.00","currency":"840","raw":{"status":"active","partner":{"external_id":"sup-1","title":"Постачальник Звірка {{{suffix}}}"},"organization":{"title":"ФОП Звірка {{{suffix}}}"},"number":"USD-1"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"order","sourceId":"ord-1","documentType":"order","sourceDate":"2026-02-07","organizationId":"org-1","total":"9999.00","currency":"980","raw":{"status":"active","partner":{"external_id":"sup-1","title":"Постачальник Звірка {{{suffix}}}"},"organization":{"title":"ФОП Звірка {{{suffix}}}"},"number":"ЗАМ-1"}}
            """;
        await api.SeedDnTradeArchiveAsync(account, seed, Ct);

        var partners = await admin.ReadAsync<RegisterPage<PartnerRow>>($"{Root}/partners?q={Uri.EscapeDataString($"Постачальник Звірка {suffix}")}");
        var partner = partners.Items.Single(p => p.Title == $"Постачальник Звірка {suffix}");

        // Also create a native DRAFT invoice that must be excluded from reconciliation
        var refs = await admin.ReadAsync<References>(Root + "/references");
        var orgRef = refs.Organizations.First(o => o.Title == $"ФОП Звірка {suffix}");
        var storeRef = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest($"Склад Звірка {suffix}"), Ct)).ReadAsync<RegisterReference>();
        var product = await api.AddProductAsync("vse-dlia-polyvu", $"Товар Звірка {suffix}", 50m, stock: 5);
        (await admin.PostAsJsonAsync(Root + "/drafts", new NewDraft(
            Guid.NewGuid(), partner.Id, "in", $"DRAFT-{suffix}", new DateOnly(2026, 2, 10),
            orgRef.Id, storeRef.Id, [new(product.Id, 10m, 50m)]), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var recon = await admin.ReadAsync<PartnerReconciliationDto>($"{Root}/partners/{partner.Id}/reconciliation?from=2026-02-01&to=2026-02-28");
        recon.PartnerId.ShouldBe(partner.Id);
        recon.Sections.Count.ShouldBe(2);

        var uah = recon.Sections.Single(s => s.Currency == "UAH");
        // Jan: -1000 (in) + 400 (bankPayment out -> debit!) = -600 opening balance
        uah.OpeningBalance.ShouldBe("-600.00");
        uah.Rows.Count.ShouldBe(1); // Only ПН-2 (excludes order & native draft!)
        uah.Rows[0].Credit.ShouldBe("300.00");
        uah.TotalDebit.ShouldBe("0.00");
        uah.TotalCredit.ShouldBe("300.00");
        uah.ClosingBalance.ShouldBe("-900.00");

        var usd = recon.Sections.Single(s => s.Currency == "USD");
        usd.OpeningBalance.ShouldBe("0.00");
        usd.ClosingBalance.ShouldBe("-50.00");
    }

    [Fact]
    public async Task Partner_reconciliation_deduplicates_pre_cutover_dntrade_docs_against_openings_and_includes_comming_and_back_from_provider()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var account = "recon-open-" + suffix;
        var partnerName = $"Постачальник Відкриття {suffix}";
        var orgName = $"ФОП Відкриття {suffix}";

        object Row(string section, string? level, params string[] values) =>
            new { section, level, cells = values.Select(value => new { value }) };
        var balanceReport = new
        {
            schemaVersion = 1,
            source = "dntrade",
            entityType = "financialReport",
            sourceId = "recon-open-report-" + suffix,
            sourceDate = "2026-01-31",
            documentType = "Взаєморозрахунки з контрагентами",
            raw = new
            {
                tables = new[]
                {
                    new[]
                    {
                        Row("TBODY", null, partnerName, "", "", "", ""),
                        Row("TBODY", "indent", "Main", "0,00 грн.", "1000,00 грн.", "400,00 грн.", "-600,00 грн."),
                        Row("TFOOT", null, "Разом", "0,00 грн.", "1000,00 грн.", "400,00 грн.", "-600,00 грн."),
                    },
                },
            },
        };

        var seed = $$$"""
            {"schemaVersion":1,"source":"dntrade","entityType":"partner","sourceId":"sup-open","raw":{"title":"{{{partnerName}}}"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"invoice","sourceId":"pre-inv","documentType":"in","sourceDate":"2026-01-10","organizationId":"org-open","total":"1000.00","currency":"980","raw":{"status":"active","partner":{"external_id":"sup-open","title":"{{{partnerName}}}"},"organization":{"title":"{{{orgName}}}"},"number":"ПН-PRE"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"bankPayment","sourceId":"pre-pay","documentType":"out","sourceDate":"2026-01-15","organizationId":"org-open","total":"400.00","currency":"980","raw":{"status":"active","partner":{"external_id":"sup-open","title":"{{{partnerName}}}"},"organization":{"title":"{{{orgName}}}"},"number":"БП-PRE"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"invoice","sourceId":"pre-usd","documentType":"in","sourceDate":"2026-01-20","organizationId":"org-open","total":"50.00","currency":"840","raw":{"status":"active","partner":{"external_id":"sup-open","title":"{{{partnerName}}}"},"organization":{"title":"{{{orgName}}}"},"number":"USD-PRE"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"invoice","sourceId":"post-comming","documentType":"comming","sourceDate":"2026-02-05","organizationId":"org-open","total":"300.00","currency":"980","raw":{"status":"active","partner":{"external_id":"sup-open","title":"{{{partnerName}}}"},"organization":{"title":"{{{orgName}}}"},"number":"ПН-COM"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"invoice","sourceId":"post-ret","documentType":"back_from_provider","sourceDate":"2026-02-08","organizationId":"org-open","total":"100.00","currency":"980","raw":{"status":"active","partner":{"external_id":"sup-open","title":"{{{partnerName}}}"},"organization":{"title":"{{{orgName}}}"},"number":"ПП-POST"}}
            """ + "\n" + JsonSerializer.Serialize(balanceReport);
        await api.SeedDnTradeArchiveAsync(account, seed, Ct);

        var partner = (await admin.ReadAsync<RegisterPage<PartnerRow>>($"{Root}/partners?q={Uri.EscapeDataString(partnerName)}")).Items.Single(p => p.Title == partnerName);
        var refs = await admin.ReadAsync<References>(Root + "/references");
        var orgRef = refs.Organizations.Single(o => o.Title == orgName);

        var reportId = (await admin.ReadAsync<List<BalanceReport>>(Root + "/balance-reports"))
            .Single(r => r.SourceAccount == account).Id;
        (await admin.PostAsync($"{Root}/balance-reports/{reportId}/partner-links", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var balanceRows = await admin.ReadAsync<List<BalanceRow>>($"{Root}/balance-reports/{reportId}");
        var dataRow = balanceRows.Single(r => !r.Footer);
        (await admin.PostAsJsonAsync($"{Root}/balance-reports/{reportId}/openings",
            new ConfirmOpening(dataRow.Position, partner.Id, Guid.Parse(orgRef.Id), "payable", dataRow.Closing!), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Feb window: pre-cutover UAH docs (ПН-PRE / БП-PRE) must NOT double-count with the confirmed 600.00 opening
        var recon = await admin.ReadAsync<PartnerReconciliationDto>($"{Root}/partners/{partner.Id}/reconciliation?from=2026-02-01&to=2026-02-28");
        var uah = recon.Sections.Single(s => s.Currency == "UAH");
        uah.OpeningBalance.ShouldBe("-600.00");
        uah.Rows.Count.ShouldBe(2);
        uah.Rows[0].Credit.ShouldBe("300.00");
        uah.Rows[0].Debit.ShouldBe("0.00");
        uah.Rows[1].Debit.ShouldBe("100.00");
        uah.Rows[1].Credit.ShouldBe("0.00");
        uah.Rows[1].Title.ShouldStartWith("Повернення постачальнику");
        uah.TotalDebit.ShouldBe("100.00");
        uah.TotalCredit.ShouldBe("300.00");
        uah.ClosingBalance.ShouldBe("-800.00");

        // Pre-cutover USD doc is NOT covered by UAH openings and remains intact
        var usd = recon.Sections.Single(s => s.Currency == "USD");
        usd.OpeningBalance.ShouldBe("-50.00");
        usd.ClosingBalance.ShouldBe("-50.00");

        // Full history without date bounds also omits pre-cutover UAH DNTrade docs
        var fullRecon = await admin.ReadAsync<PartnerReconciliationDto>($"{Root}/partners/{partner.Id}/reconciliation");
        var fullUah = fullRecon.Sections.Single(s => s.Currency == "UAH");
        fullUah.Rows.Count.ShouldBe(3); // confirmed opening + comming + back_from_provider
        fullUah.ClosingBalance.ShouldBe("-800.00");
    }

    [Fact]
    public async Task Supplier_offer_import_parses_eu_decimals_and_rejects_negative_values_without_overwriting()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var supplier = new NewPartner(Guid.NewGuid(), $"Постачальник EU {suffix}", "juridical", "Постачальники");
        (await admin.PostAsJsonAsync(Root + "/partners", supplier, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var p1 = await api.AddProductAsync("vse-dlia-polyvu", $"Товар EU 1 {suffix}", 2000m, stock: 0);
        var p2 = await api.AddProductAsync("vse-dlia-polyvu", $"Товар EU 2 {suffix}", 500m, stock: 0);

        // Existing valid offer on p2 must NOT be overwritten to 0 by negative import row
        (await admin.PutAsJsonAsync($"{Root}/partners/{supplier.Id}/offers",
            new UpsertSupplierOfferRequest(p2.Id, 320m, 15m, null, null, null), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var csv = $"Артикул;Назва;Ціна;Залишок\n{p1.Sku};Товар 1;1.234,56;10\n{p2.Sku};Товар 2;-50;20\n";
        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(fileContent, "file", "eu.csv");

        var res = await admin.PostAsync($"{Root}/partners/{supplier.Id}/offers/import-file?dryRun=false", content, Ct);
        res.StatusCode.ShouldBe(HttpStatusCode.OK);
        var importResult = await res.Content.ReadFromJsonAsync<SupplierOfferImportResult>(Ct);
        importResult.ShouldNotBeNull();
        importResult.MatchedCount.ShouldBe(1);
        importResult.UnmatchedCount.ShouldBe(1);

        var offers = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers");
        offers.Items.Single(x => x.ProductId == p1.Id).PurchasePrice.ShouldBe(1234.56m);
        offers.Items.Single(x => x.ProductId == p2.Id).PurchasePrice.ShouldBe(320m);
        offers.Items.Single(x => x.ProductId == p2.Id).StockQuantity.ShouldBe(15m);
    }

    [Fact]
    public async Task Owner_draw_writeoff_uses_dntrade_purchase_cost_instead_of_retail_price()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest($"ФОП Собівартість {suffix}"), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest($"Склад Собівартість {suffix}"), Ct)).ReadAsync<RegisterReference>();
        var product = await api.AddProductAsync("vse-dlia-polyvu", $"Товар ДНТрейд {suffix}", 500m, stock: 10);

        // Set navkolo_id to dntrade-code and insert an active DNTrade purchase at cost 180.00 (retail is 500.00!)
        var dnCode = "dnc-" + suffix;
        await api.WithScopeAsync(async services =>
        {
            var db = services.GetRequiredService<PoliValkoDbContext>();
            await db.Database.ExecuteSqlAsync($"""
                UPDATE catalog.products SET navkolo_id = {"dntrade-code:" + dnCode} WHERE id = {product.Id}
                """, Ct);
            var docId = Guid.NewGuid();
            var detailsJson = $$"""{"products":[{"product":{"code":"{{dnCode}}","title":"Item"},"quantity":"5","price":"180.00","total":"900.00"}]}""";
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(id, source_account, source_id, entity_type, kind, number, day, status, store_ids, currency, total, details)
                VALUES ({docId}, 'valko-dntrade', {docId.ToString()}, 'invoice', 'in', {"DN-" + suffix}, {new DateOnly(2026, 5, 1)}, 'active', ARRAY[]::text[], '980', 900.00, {detailsJson}::jsonb)
                """, Ct);
            return true;
        });

        var day = new DateOnly(2026, 6, 1);
        (await admin.PostAsJsonAsync(Root + "/warehouse/openings",
            new StockOpening(Guid.NewGuid(), Guid.Parse(org.Id), Guid.Parse(store.Id), product.Id, 5m, day, "Залишок"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var writeOffId = Guid.NewGuid();
        var draft = new StockOperationDraft(writeOffId, "writeOff", day, Guid.Parse(org.Id), Guid.Parse(store.Id),
            "owner_draw", "Собі", [new(product.Id, 2m, null)]);
        (await admin.PostAsJsonAsync(Root + "/stock-operations", draft, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var state = await admin.ReadAsync<StockOperationState>($"{Root}/stock-operations/{writeOffId}");
        state.Total.ShouldBe("360.00"); // 2 * 180.00 purchase cost, NOT 2 * 500.00 retail!
    }

    [Fact]
    public async Task Expense_report_includes_dntrade_sales_and_preserves_org_id_when_moving_account_expense_to_direct_cash()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest($"ФОП Витрати {suffix}"), Ct)).ReadAsync<RegisterReference>();
        var orgId = Guid.Parse(org.Id);
        var day = new DateOnly(2029, 3, 1);

        var account = await (await admin.PostAsJsonAsync(Root + "/accounts",
            new CreateMoneyAccountRequest(orgId, $"Каса {suffix}", "cash", null, 50_000m, day), Ct))
            .ReadAsync<MoneyAccountRow>();
        var cat = await (await admin.PostAsJsonAsync(Root + "/expense-categories",
            new UpsertExpenseCategoryRequest($"Категорія {suffix}", "Операційні", false, false, 1000m, account.Id, 10), Ct))
            .ReadAsync<ExpenseCategoryRow>();

        // 1. Move account expense to direct_cash and verify org_id is preserved in ?org= report
        var txId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/money-transactions",
            new CreateMoneyTransactionRequest(txId, account.Id, new DateOnly(2029, 3, 5), "expense", 750m, null, "Перенесення", null, cat.Id), Ct))
            .EnsureSuccessStatusCode();

        var movedId = await (await admin.PutAsJsonAsync($"{Root}/expenses/account/{txId}",
            new UpdateExpenseRequest(new DateOnly(2029, 3, 6), 750m, cat.Id, null, "Пряма готівка", null), Ct))
            .ReadAsync<Guid>();
        movedId.ShouldNotBe(Guid.Empty);

        var afterMove = await admin.ReadAsync<ExpenseReportDto>($"{Root}/expenses/report?from=2029-03-01&to=2029-03-31&org={orgId}");
        afterMove.DirectCashTotal.ShouldBe("750.00");
        afterMove.OperatingTotal.ShouldBe("750.00");

        // 2. Seed active DNTrade invoice (1000), linked receipt (1000 - must NOT double count), standalone receipt (250), and return (150)
        await api.WithScopeAsync(async services =>
        {
            var db = services.GetRequiredService<PoliValkoDbContext>();
            var extOrgSourceId = "dn-org-" + suffix;
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.references SET source_account = 'valko-dntrade', source_id = {extOrgSourceId} WHERE id = {orgId}
                """, Ct);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(id, source_account, source_id, entity_type, kind, number, day, status, organization_id, store_ids, currency, total, parent_ref, details)
                VALUES
                    ({Guid.NewGuid()}, 'valko-dntrade', {"inv-" + suffix}, 'invoice', 'out', 'DN-1', {new DateOnly(2029, 3, 10)}, 'active', {extOrgSourceId}, ARRAY[]::text[], '980', 1000.00, NULL, jsonb_build_object('status', 'active', 'type', 'out')),
                    ({Guid.NewGuid()}, 'valko-dntrade', {"rcpt-dup-" + suffix}, 'receipt', 'cash', 'RC-1', {new DateOnly(2029, 3, 10)}, 'active', {extOrgSourceId}, ARRAY[]::text[], '980', 1000.00, {"inv-" + suffix}, jsonb_build_object('status', 'active', 'type', 'cash')),
                    ({Guid.NewGuid()}, 'valko-dntrade', {"rcpt-only-" + suffix}, 'receipt', 'cash', 'RC-2', {new DateOnly(2029, 3, 11)}, 'active', {extOrgSourceId}, ARRAY[]::text[], '980', 250.00, NULL, jsonb_build_object('status', 'active', 'type', 'cash')),
                    ({Guid.NewGuid()}, 'valko-dntrade', {"ret-" + suffix}, 'customerReturn', 'back', 'RT-1', {new DateOnly(2029, 3, 12)}, 'active', {extOrgSourceId}, ARRAY[]::text[], '980', 150.00, NULL, jsonb_build_object('status', 'active', 'type', 'back'))
                """, Ct);
            return true;
        });

        var withSales = await admin.ReadAsync<ExpenseReportDto>($"{Root}/expenses/report?from=2029-03-01&to=2029-03-31&org={orgId}");
        withSales.SalesRevenue.ShouldBe("1100.00"); // 1000 + 250 - 150 (linked receipt deduplicated!)
    }

    [Fact]
    public async Task Dropship_unpost_restores_only_actually_decremented_supplier_stock()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var day = new DateOnly(2026, 12, 8);

        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest($"ФОП ДропСток {suffix}"), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest($"Склад ДропСток {suffix}"), Ct)).ReadAsync<RegisterReference>();
        var supplier = new NewPartner(Guid.NewGuid(), $"Постачальник ДропСток {suffix}", "juridical", "Постачальники");
        var client = new NewPartner(Guid.NewGuid(), $"Клієнт ДропСток {suffix}", "juridical", "Покупці");
        (await admin.PostAsJsonAsync(Root + "/partners", supplier, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(Root + "/partners", client, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var pZero = await api.AddProductAsync("vse-dlia-polyvu", $"Товар Нуль {suffix}", 100m, stock: 0);
        var pPartial = await api.AddProductAsync("vse-dlia-polyvu", $"Товар Частк {suffix}", 100m, stock: 0);

        // Supplier has 0 of pZero and 3 of pPartial
        (await admin.PutAsJsonAsync($"{Root}/partners/{supplier.Id}/offers",
            new UpsertSupplierOfferRequest(pZero.Id, 60m, 0m, null, null, null), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync($"{Root}/partners/{supplier.Id}/offers",
            new UpsertSupplierOfferRequest(pPartial.Id, 60m, 3m, null, null, null), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var outId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/drafts", new NewDraft(
            outId, client.Id, "out", $"ВД-CLAMP-{suffix}", day, org.Id, store.Id,
            [new(pZero.Id, 5m, 100m), new(pPartial.Id, 10m, 100m)]), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var preview = await admin.ReadAsync<DropshipPreviewDto>($"{Root}/documents/{outId}/dropship-preview");
        (await admin.PostAsJsonAsync($"{Root}/documents/{outId}/dropship-post", new PostDropshipRequest(
            preview.Revision,
            [new(pZero.Id, supplier.Id, 5m, 60m), new(pPartial.Id, supplier.Id, 10m, 60m)]), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Both offers clamped at 0
        var afterPost = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers");
        afterPost.Items.Single(x => x.ProductId == pZero.Id).StockQuantity.ShouldBe(0m);
        afterPost.Items.Single(x => x.ProductId == pPartial.Id).StockQuantity.ShouldBe(0m);

        // Unposting outgoing invoice must restore pZero -> 0 (NOT 5) and pPartial -> 3 (NOT 10)!
        (await admin.PostAsync($"{Root}/documents/{outId}/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var afterUnpost = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers");
        afterUnpost.Items.Single(x => x.ProductId == pZero.Id).StockQuantity.ShouldBe(0m);
        afterUnpost.Items.Single(x => x.ProductId == pPartial.Id).StockQuantity.ShouldBe(3m);
    }

    private sealed record References(List<RegisterReference> Organizations, List<RegisterReference> Stores);
}
