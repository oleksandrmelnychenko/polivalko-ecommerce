using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using PoliValko.Console.Features.Accounting;

namespace PoliValko.IntegrationTests;

public sealed class DropshipAndSupplierOffersTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/accounting";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SupplierOffers_crud_and_csv_xlsx_xml_imports_work_end_to_end()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var supplier = new NewPartner(Guid.NewGuid(), $"Постачальник Прайс {suffix}", "juridical", "Постачальники");
        (await admin.PostAsJsonAsync(Root + "/partners", supplier, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var p1 = await api.AddProductAsync("vse-dlia-polyvu", $"Кабель ПВ-{suffix}", 25m, stock: 100);
        var p2 = await api.AddProductAsync("vse-dlia-polyvu", $"Труба ПЕ-{suffix}", 40m, stock: 50);

        // Manual upsert
        var upsertRes = await admin.PutAsJsonAsync(
            $"{Root}/partners/{supplier.Id}/offers",
            new UpsertSupplierOfferRequest(p1.Id, 18.50m, 5000m, $"SUP-{suffix}", "Кабель від постачальника", 1, "Бухти по 100м"),
            Ct);
        upsertRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        var created = await upsertRes.Content.ReadFromJsonAsync<SupplierOfferRow>(Ct);
        created.ShouldNotBeNull();
        created.PurchasePrice.ShouldBe(18.50m);
        created.StockQuantity.ShouldBe(5000m);
        created.SupplierSku.ShouldBe($"SUP-{suffix}");

        // List partner offers
        var list = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers");
        list.TotalCount.ShouldBe(1);
        list.InStockCount.ShouldBe(1);
        list.Items.Single().ProductId.ShouldBe(p1.Id);

        // Batch product supplier-stock lookup
        var batch = await admin.ReadAsync<List<ProductSupplierStockDto>>($"{Root}/products/supplier-stock?ids={p1.Id},{p2.Id}");
        batch.Count.ShouldBe(1);
        batch[0].ProductId.ShouldBe(p1.Id);
        batch[0].TotalSupplierStock.ShouldBe(5000m);

        // CSV import dryRun (matches p1 by remembered supplier_sku and p2 by catalog SKU)
        var csv = $"Артикул;Назва;Ціна;Залишок\nSUP-{suffix};Кабель оновлений;19,20;4800\n{p2.Sku};Труба 32;29.50;1200\nUNKNOWN-999;Невідомий;10;5\n";
        var dry = await PostFileAsync(admin, $"{Root}/partners/{supplier.Id}/offers/import-file?dryRun=true", "price.csv", Encoding.UTF8.GetBytes(csv));
        dry.DryRun.ShouldBeTrue();
        dry.MatchedCount.ShouldBe(2);
        dry.UnmatchedCount.ShouldBe(1);
        dry.CreatedCount.ShouldBe(1);
        dry.UpdatedCount.ShouldBe(1);

        // Verify dryRun did not mutate DB
        (await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers")).TotalCount.ShouldBe(1);

        // Commit CSV import
        var committed = await PostFileAsync(admin, $"{Root}/partners/{supplier.Id}/offers/import-file?dryRun=false&defaultLeadTimeDays=2", "price.csv", Encoding.UTF8.GetBytes(csv));
        committed.DryRun.ShouldBeFalse();
        committed.MatchedCount.ShouldBe(2);
        committed.CreatedCount.ShouldBe(1);
        committed.UpdatedCount.ShouldBe(1);

        var afterCsv = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers");
        afterCsv.TotalCount.ShouldBe(2);
        afterCsv.Items.Single(x => x.ProductId == p1.Id).PurchasePrice.ShouldBe(19.20m);
        afterCsv.Items.Single(x => x.ProductId == p2.Id).StockQuantity.ShouldBe(1200m);
        afterCsv.Items.Single(x => x.ProductId == p2.Id).LeadTimeDays.ShouldBe(2);

        // XLSX import with zeroMissing=true (only p1 included -> p2 gets zeroed!)
        var xlsxBytes = BuildMinimalXlsx(
        [
            ["SKU", "Price", "Stock"],
            [$"SUP-{suffix}", "17.75", "3300"],
        ]);
        var xlsxRes = await PostFileAsync(admin, $"{Root}/partners/{supplier.Id}/offers/import-file?dryRun=false&zeroMissing=true", "price.xlsx", xlsxBytes);
        xlsxRes.MatchedCount.ShouldBe(1);
        xlsxRes.ZeroedCount.ShouldBe(1);

        var afterXlsx = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers");
        afterXlsx.InStockCount.ShouldBe(1);
        afterXlsx.Items.Single(x => x.ProductId == p1.Id).StockQuantity.ShouldBe(3300m);
        afterXlsx.Items.Single(x => x.ProductId == p1.Id).PurchasePrice.ShouldBe(17.75m);
        afterXlsx.Items.Single(x => x.ProductId == p2.Id).StockQuantity.ShouldBe(0m);

        // XML/YML import
        var xml = $"""
            <yml_catalog><shop><offers>
              <offer id="1" available="true">
                <vendorCode>{p2.Sku}</vendorCode>
                <name>Труба YML</name>
                <price>31.00</price>
                <quantity_in_stock>750</quantity_in_stock>
              </offer>
            </offers></shop></yml_catalog>
            """;
        var xmlRes = await PostFileAsync(admin, $"{Root}/partners/{supplier.Id}/offers/import-file?dryRun=false", "feed.yml", Encoding.UTF8.GetBytes(xml));
        xmlRes.MatchedCount.ShouldBe(1);
        var afterXml = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers");
        afterXml.Items.Single(x => x.ProductId == p2.Id).StockQuantity.ShouldBe(750m);
        afterXml.Items.Single(x => x.ProductId == p2.Id).PurchasePrice.ShouldBe(31.00m);

        // Delete one offer
        var offerId = afterXml.Items.Single(x => x.ProductId == p2.Id).Id;
        (await admin.DeleteAsync($"{Root}/partners/{supplier.Id}/offers/{offerId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers")).TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task Dropship_handles_mixed_shortage_and_full_direct_supplier_fulfillment_atomically()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var day = new DateOnly(2026, 12, 5);

        // Create Org, Store, Supplier, Client, Product
        var orgRes = await admin.PostAsJsonAsync(Root + "/references/organizations", new ReferenceRequest($"ФОП Дроп {suffix}", Guid.NewGuid()), Ct);
        orgRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        var org = await orgRes.Content.ReadFromJsonAsync<RegisterReference>(Ct);
        org.ShouldNotBeNull();

        var storeRes = await admin.PostAsJsonAsync(Root + "/references/stores", new ReferenceRequest($"Склад Дроп {suffix}", Guid.NewGuid()), Ct);
        storeRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        var store = await storeRes.Content.ReadFromJsonAsync<RegisterReference>(Ct);
        store.ShouldNotBeNull();

        var supplier = new NewPartner(Guid.NewGuid(), $"Постачальник Кабель {suffix}", "juridical", "Постачальники");
        (await admin.PostAsJsonAsync(Root + "/partners", supplier, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var client = new NewPartner(Guid.NewGuid(), $"Клієнт Об’єкт {suffix}", "juridical", "Покупці");
        (await admin.PostAsJsonAsync(Root + "/partners", client, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var cable = await api.AddProductAsync("vse-dlia-polyvu", $"Кабель 5х1.5 {suffix}", 30m, stock: 0);

        // Put 420m in our warehouse and 5000m in supplier's pricelist
        (await admin.PostAsJsonAsync(Root + "/warehouse/openings", new StockOpening(Guid.NewGuid(), Guid.Parse(org.Id), Guid.Parse(store.Id), cable.Id, 420m, day, "Залишок"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync($"{Root}/partners/{supplier.Id}/offers", new UpsertSupplierOfferRequest(cable.Id, 18.00m, 5000m, $"CAB-{suffix}", null, 1), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        async Task<decimal> WarehouseQty()
        {
            var page = await admin.ReadAsync<RegisterPage<WarehouseBalance>>($"{Root}/warehouse?store={store.Id}&q={cable.Sku}");
            return page.Items.Single(x => x.ProductId == cable.Id).Quantity;
        }

        // Case 1: Full Dropship of 500m (warehouse 420m stays completely untouched!)
        var fullOutId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/drafts", new NewDraft(fullOutId, client.Id, "out", $"ВД-FULL-{suffix}", day, org.Id, store.Id, [new(cable.Id, 500m, 30m)]), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var preview1 = await admin.ReadAsync<DropshipPreviewDto>($"{Root}/documents/{fullOutId}/dropship-preview");
        preview1.Lines.Single().ShouldSatisfyAllConditions(l =>
        {
            l.RequestedQty.ShouldBe(500m);
            l.WarehouseAvailable.ShouldBe(420m);
            l.ShortageQty.ShouldBe(80m);
            l.SuggestedSupplierId.ShouldBe(supplier.Id);
            l.SuggestedPurchasePrice.ShouldBe(18.00m);
        });

        // Reject insufficient dropship (only 50m dropship when shortage is 80m -> 409)
        var badShort = await admin.PostAsJsonAsync($"{Root}/documents/{fullOutId}/dropship-post",
            new PostDropshipRequest(preview1.Revision, [new(cable.Id, supplier.Id, 50m, 18.00m)]), Ct);
        badShort.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Execute FULL dropship (500m from supplier -> Bucha stays 420m!)
        var fullPostRes = await admin.PostAsJsonAsync($"{Root}/documents/{fullOutId}/dropship-post",
            new PostDropshipRequest(preview1.Revision, [new(cable.Id, supplier.Id, 500m, 18.00m)], "20450999888777", "Пряма відправка клієнту"), Ct);
        fullPostRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        var fullResult = await fullPostRes.Content.ReadFromJsonAsync<PostDropshipResultDto>(Ct);
        fullResult.ShouldNotBeNull();
        fullResult.TotalDropshipCost.ShouldBe(9000m);
        fullResult.IncomingDocuments.Count.ShouldBe(1);

        // Warehouse untouched at 420m; supplier pricelist decremented to 4500m; documents linked!
        (await WarehouseQty()).ShouldBe(420m);
        var offersAfterFull = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers");
        offersAfterFull.Items.Single().StockQuantity.ShouldBe(4500m);

        var outCard = await admin.ReadAsync<DocumentCard>($"{Root}/documents/{fullOutId}");
        outCard.Document.Status.ShouldBe("posted");
        outCard.Related.ShouldContain(r => r.Id == fullResult.IncomingDocuments[0].Id);

        // Case 2: Mixed Dropship (client wants 500m -> 420m from Bucha + 80m from supplier -> Bucha becomes 0m!)
        var mixedOutId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/drafts", new NewDraft(mixedOutId, client.Id, "out", $"ВД-MIX-{suffix}", day, org.Id, store.Id, [new(cable.Id, 500m, 30m)]), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var preview2 = await admin.ReadAsync<DropshipPreviewDto>($"{Root}/documents/{mixedOutId}/dropship-preview");
        preview2.Lines.Single().ShortageQty.ShouldBe(80m);

        var mixedRes = await admin.PostAsJsonAsync($"{Root}/documents/{mixedOutId}/dropship-post",
            new PostDropshipRequest(preview2.Revision, [new(cable.Id, supplier.Id, 80m, 18.50m)]), Ct);
        mixedRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        var mixedResult = await mixedRes.Content.ReadFromJsonAsync<PostDropshipResultDto>(Ct);
        mixedResult.ShouldNotBeNull();
        mixedResult.TotalDropshipCost.ShouldBe(1480m);

        (await WarehouseQty()).ShouldBe(0m);
        var offersAfterMixed = await admin.ReadAsync<SupplierOffersListDto>($"{Root}/partners/{supplier.Id}/offers");
        offersAfterMixed.Items.Single().StockQuantity.ShouldBe(4420m);

        // Verify supplier payable balance reflects both dropship purchases (9000 + 1480 = 10480)
        var supplierPositions = await admin.ReadAsync<List<PartnerPosition>>($"{Root}/partners/{supplier.Id}/positions");
        supplierPositions.Single().Payable.ShouldBe("10480.00");

        // Clean reversal: unpost outgoing first, then incoming -> warehouse returns to 420m!
        (await admin.PostAsync($"{Root}/documents/{mixedOutId}/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsync($"{Root}/documents/{mixedResult.IncomingDocuments[0].Id}/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await WarehouseQty()).ShouldBe(420m);
    }

    private static async Task<SupplierOfferImportResult> PostFileAsync(HttpClient client, string url, string fileName, byte[] bytes)
    {
        using var content = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(fileContent, "file", fileName);
        var res = await client.PostAsync(url, content, Ct);
        res.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<SupplierOfferImportResult>(Ct))!;
    }

    private static byte[] BuildMinimalXlsx(IReadOnlyList<string[]> rows)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var sb = new StringBuilder();
            sb.Append("""<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
            for (var r = 0; r < rows.Count; r++)
            {
                sb.Append($"""<row r="{r + 1}">""");
                for (var c = 0; c < rows[r].Length; c++)
                {
                    var col = ((char)('A' + c)).ToString();
                    var val = System.Security.SecurityElement.Escape(rows[r][c]);
                    sb.Append($"""<c r="{col}{r + 1}" t="inlineStr"><is><t>{val}</t></is></c>""");
                }
                sb.Append("</row>");
            }
            sb.Append("</sheetData></worksheet>");
            var entry = zip.CreateEntry("xl/worksheets/sheet1.xml");
            using var w = new StreamWriter(entry.Open(), Encoding.UTF8);
            w.Write(sb.ToString());
        }
        return ms.ToArray();
    }
}
