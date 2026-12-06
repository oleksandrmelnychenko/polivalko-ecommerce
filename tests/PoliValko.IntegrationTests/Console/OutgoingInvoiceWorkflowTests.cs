using System.Net;
using System.Net.Http.Json;
using PoliValko.Console.Features.Accounting;

namespace PoliValko.IntegrationTests;

public sealed class OutgoingInvoiceWorkflowTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/accounting";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Outgoing_invoice_auto_numbers_idempotently_and_products_lookup_reports_warehouse_stock()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var day = new DateOnly(2026, 12, 6);

        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest($"ФОП Авто {suffix}", Guid.NewGuid()), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest($"Склад Авто {suffix}", Guid.NewGuid()), Ct)).ReadAsync<RegisterReference>();
        var client = new NewPartner(Guid.NewGuid(), $"Клієнт Авто {suffix}", "juridical", "Покупці");
        (await admin.PostAsJsonAsync(Root + "/partners", client, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var product = await api.AddProductAsync("vse-dlia-polyvu", $"Фітинг Авто {suffix}", 120m, stock: 10);

        // Open 15 units on this warehouse and link storefront stock so reserved quantities are tracked.
        (await admin.PostAsJsonAsync(Root + "/warehouse/openings",
            new StockOpening(Guid.NewGuid(), Guid.Parse(org.Id), Guid.Parse(store.Id), product.Id, 15m, day, "Залишок"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Products lookup without orgId/storeId leaves WarehouseStock null; with orgId+storeId returns exact 15m.
        var plainLookup = await admin.ReadAsync<List<AccountingProductLookupDto>>($"{Root}/products?ids={product.Id}");
        plainLookup.ShouldHaveSingleItem().WarehouseStock.ShouldBeNull();

        var scopedByIds = await admin.ReadAsync<List<AccountingProductLookupDto>>(
            $"{Root}/products?ids={product.Id}&orgId={org.Id}&storeId={store.Id}");
        scopedByIds.ShouldHaveSingleItem().ShouldSatisfyAllConditions(p =>
        {
            p.WarehouseStock.ShouldBe(15m);
            p.ReservedStock.ShouldBe(0m);
        });

        var scopedSearch = await admin.ReadAsync<List<AccountingProductLookupDto>>(
            $"{Root}/products?search={Uri.EscapeDataString(product.Sku)}&orgId={org.Id}&storeId={store.Id}");
        scopedSearch.Single(p => p.Id == product.Id).WarehouseStock.ShouldBe(15m);

        // Create outgoing draft with blank Number -> auto-generates ВН-2026-XXXXXX.
        var draftId = Guid.NewGuid();
        var draft = new NewDraft(draftId, client.Id, "out", "", day, org.Id, store.Id, [new(product.Id, 4m, 120m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", draft, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var card = await admin.ReadAsync<DocumentCard>($"{Root}/documents/{draftId}");
        card.Document.Number.ShouldNotBeNullOrWhiteSpace();
        card.Document.Number!.ShouldStartWith("ВН-2026-");

        // Idempotent retry with same Id and blank Number succeeds and keeps the exact same generated number.
        (await admin.PostAsJsonAsync(Root + "/drafts", draft, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var cardAfterRetry = await admin.ReadAsync<DocumentCard>($"{Root}/documents/{draftId}");
        cardAfterRetry.Document.Number.ShouldBe(card.Document.Number);

        // Conflicting payload with same Id returns 409.
        var conflicting = draft with { Lines = [new(product.Id, 5m, 120m)] };
        (await admin.PostAsJsonAsync(Root + "/drafts", conflicting, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Posting deducts stock 15 -> 11, reflected immediately by scoped product lookup.
        var ops = await admin.ReadAsync<InvoiceState>($"{Root}/documents/{draftId}/operations");
        (await admin.PostAsJsonAsync($"{Root}/documents/{draftId}/post", new PostInvoice(ops.Revision), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var afterPost = await admin.ReadAsync<List<AccountingProductLookupDto>>(
            $"{Root}/products?ids={product.Id}&orgId={org.Id}&storeId={store.Id}");
        afterPost.ShouldHaveSingleItem().WarehouseStock.ShouldBe(11m);
    }

    [Fact]
    public async Task Dropship_unpost_cascades_atomically_and_blocks_inconsistent_partial_reversals()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var day = new DateOnly(2026, 12, 6);

        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest($"ФОП ДропСторно {suffix}", Guid.NewGuid()), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest($"Склад ДропСторно {suffix}", Guid.NewGuid()), Ct)).ReadAsync<RegisterReference>();
        var supplier = new NewPartner(Guid.NewGuid(), $"Постачальник ДС {suffix}", "juridical", "Постачальники");
        (await admin.PostAsJsonAsync(Root + "/partners", supplier, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var client = new NewPartner(Guid.NewGuid(), $"Клієнт ДС {suffix}", "juridical", "Покупці");
        (await admin.PostAsJsonAsync(Root + "/partners", client, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var bankAccount = new CreateMoneyAccountRequest(Guid.NewGuid(), Guid.Parse(org.Id), $"Банк ДС {suffix}", "bank", "UAH", 50000m, day);
        (await admin.PostAsJsonAsync(Root + "/accounts", bankAccount, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var product = await api.AddProductAsync("vse-dlia-polyvu", $"Клапан ДС {suffix}", 50m, stock: 0);
        (await admin.PostAsJsonAsync(Root + "/warehouse/openings",
            new StockOpening(Guid.NewGuid(), Guid.Parse(org.Id), Guid.Parse(store.Id), product.Id, 10m, day, "Залишок"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync($"{Root}/partners/{supplier.Id}/offers",
            new UpsertSupplierOfferRequest(product.Id, 30m, 100m, $"DS-{suffix}", null, 1), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Create outgoing draft for 25 units (10 own + 15 dropship).
        var outId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/drafts",
            new NewDraft(outId, client.Id, "out", "", day, org.Id, store.Id, [new(product.Id, 25m, 50m)]), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var preview = await admin.ReadAsync<DropshipPreviewDto>($"{Root}/documents/{outId}/dropship-preview");
        var posted = await (await admin.PostAsJsonAsync($"{Root}/documents/{outId}/dropship-post",
            new PostDropshipRequest(preview.Revision, [new(product.Id, supplier.Id, 15m, 30m)]), Ct))
            .ReadAsync<PostDropshipResultDto>();
        var pairedInId = posted.IncomingDocuments.Single().Id;

        // State metadata exposes paired dropship link on both sides.
        var outState = await admin.ReadAsync<InvoiceState>($"{Root}/documents/{outId}/operations");
        outState.PairedDropshipCount.ShouldBe(1);
        var inState = await admin.ReadAsync<InvoiceState>($"{Root}/documents/{pairedInId}/operations");
        inState.PairedDropshipOutgoingNumber.ShouldBe(preview.Number);

        // Cannot unpost paired dropship incoming receipt independently while outgoing is still posted.
        (await admin.PostAsync($"{Root}/documents/{pairedInId}/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Record a payment on the paired incoming receipt -> cascading unpost of outgoing must be blocked with 409!
        var payId = Guid.NewGuid();
        (await admin.PostAsJsonAsync($"{Root}/documents/{pairedInId}/payments",
            new InvoicePayment(payId, day, 450m, "bank", bankAccount.Title, "ПП-1", bankAccount.Id), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsync($"{Root}/documents/{outId}/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Delete the payment on paired receipt -> unposting outgoing atomically unposts BOTH documents and restores warehouse & supplier stock.
        (await admin.DeleteAsync($"{Root}/payments/{payId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsync($"{Root}/documents/{outId}/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Both documents are now cancelled, warehouse is back to 10m, supplier offer stock is back to 100m, supplier payable is 0.
        (await admin.ReadAsync<DocumentCard>($"{Root}/documents/{outId}")).Document.Status.ShouldBe("cancelled");
        (await admin.ReadAsync<DocumentCard>($"{Root}/documents/{pairedInId}")).Document.Status.ShouldBe("cancelled");

        var whAfter = await admin.ReadAsync<List<AccountingProductLookupDto>>(
            $"{Root}/products?ids={product.Id}&orgId={org.Id}&storeId={store.Id}");
        whAfter.ShouldHaveSingleItem().WarehouseStock.ShouldBe(10m);

        var offersAfter = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers");
        offersAfter.Items.Single().StockQuantity.ShouldBe(100m);

        var supplierPositions = await admin.ReadAsync<List<PartnerPosition>>($"{Root}/partners/{supplier.Id}/positions");
        supplierPositions.Sum(p => decimal.Parse(p.Payable, System.Globalization.CultureInfo.InvariantCulture)).ShouldBe(0m);

        // Re-calling unpost on the already-cascaded incoming receipt is idempotent (200 OK).
        (await admin.PostAsync($"{Root}/documents/{pairedInId}/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
