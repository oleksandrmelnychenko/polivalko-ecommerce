using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PoliValko.Console.Features.Accounting;

namespace PoliValko.IntegrationTests;

public sealed class DuplicatePurchaseReceiptTests(ApiFactory api)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_invoice_updates_price_and_debt_once_on_the_existing_receipt(bool identifyExisting)
    {
        const string root = "/api/v1/console/accounting";
        var ct = TestContext.Current.CancellationToken;
        using var admin = await Staff.AdminAsync(api);
        var key = Guid.NewGuid().ToString("N");
        var org = await (await admin.PostAsJsonAsync(root + "/references/organizations", new ReferenceRequest(key), ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(root + "/references/stores", new ReferenceRequest(key), ct)).ReadAsync<RegisterReference>();
        var partner = await (await admin.PostAsJsonAsync(root + "/partners", new NewPartner(Guid.NewGuid(),key,"juridical"),ct)).ReadAsync<Guid>();
        var product = await api.AddProductAsync("ruchnyi-instrument","Партія " + key,75m,stock:0);
        var draft = new NewDraft(Guid.NewGuid(),partner,"in",key,new DateOnly(2026,12,1),org.Id,store.Id,[new(product.Id,5,30)],true);
        var url = root + "/documents/" + draft.Id;
        if (identifyExisting)
        {
            var stock = root + "/stock-operations/" + draft.Id;
            var received = new StockOperationDraft(draft.Id,"income",draft.Day,Guid.Parse(org.Id),Guid.Parse(store.Id),null,null,[new(product.Id,5,30)]);
            (await admin.PostAsJsonAsync(root + "/stock-operations",received,ct)).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync(stock + "/post",new PostStockOperation((await admin.ReadAsync<StockOperationState>(stock)).Revision),ct)).EnsureSuccessStatusCode();
            var identify = new IdentifyStockPurchase(partner,(await admin.ReadAsync<StockOperationState>(stock)).Revision);
            for (var i=0;i<2;i++) (await admin.PostAsJsonAsync(stock + "/identify-purchase",identify,ct)).EnsureSuccessStatusCode();
        }
        else
        {
            (await admin.PostAsJsonAsync(root + "/drafts",draft,ct)).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync(url + "/post",new PostInvoice((await admin.ReadAsync<InvoiceState>(url + "/operations")).Revision),ct)).EnsureSuccessStatusCode();
        }
        var first = await admin.ReadAsync<InvoiceState>(url + "/operations");
        first.Due.ShouldBe("150.00");
        var paper = new SupplierPaper("Н-" + key,draft.Day.AddDays(2),first.Revision,[new(product.Id,5,34)]);
        var separate = draft with { Id=Guid.NewGuid(), Number=paper.Number, Day=paper.Day, AwaitingSupplierInvoice=false, Lines=paper.Lines };
        (await admin.PostAsJsonAsync(root + "/drafts",separate,ct)).EnsureSuccessStatusCode();
        var other = root + "/documents/" + separate.Id;
        var post = new PostInvoice((await admin.ReadAsync<InvoiceState>(other + "/operations")).Revision);
        (await admin.PostAsJsonAsync(other + "/post",post,ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(url + "/supplier-invoice",paper with { Lines=[new(product.Id,6,34)] },ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        foreach (var response in await Task.WhenAll(admin.PostAsJsonAsync(url + "/supplier-invoice",paper,ct),admin.PostAsJsonAsync(url + "/supplier-invoice",paper,ct)))
            response.EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync(url + "/supplier-invoice",paper with { Lines=[new(product.Id,5,35)] },ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(other + "/post",post,ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var final = await admin.ReadAsync<InvoiceState>(url + "/operations");
        final.Due.ShouldBe("170.00");
        final.SupplierInvoiceNumber.ShouldBe(paper.Number);
        (await admin.ReadAsync<RegisterPage<DocumentRow>>(root + "/documents?register=in&status=posted&q=" + Uri.EscapeDataString(paper.Number)))
            .Items.Single().Id.ShouldBe(draft.Id);
        (await admin.ReadAsync<RegisterPage<WarehouseBalance>>(root + "/warehouse?store=" + store.Id)).Items.Single().Quantity.ShouldBe(5);
    }

    [Fact]
    public async Task Separate_drafts_of_one_receipt_require_review_of_every_active_duplicate()
    {
        const string root = "/api/v1/console/accounting";
        var ct = TestContext.Current.CancellationToken;
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N");
        var org = await (await admin.PostAsJsonAsync(root + "/references/organizations",
            new ReferenceRequest("Організація " + suffix), ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(root + "/references/stores",
            new ReferenceRequest("Склад " + suffix), ct)).ReadAsync<RegisterReference>();
        var partner = await (await admin.PostAsJsonAsync(root + "/partners",
            new NewPartner(Guid.NewGuid(), "Постачальник " + suffix, "juridical"), ct)).ReadAsync<Guid>();
        var a = await api.AddProductAsync("ruchnyi-instrument", "Перша позиція накладної", 10m, stock: 0);
        var b = await api.AddProductAsync("ruchnyi-instrument", "Друга позиція накладної", 10m, stock: 0);
        var first = new NewDraft(Guid.NewGuid(), partner, "in", suffix, new DateOnly(2026, 11, 20),
            org.Id, store.Id, [new(a.Id, 2m, 4m), new(b.Id, 1m, 3m)]);
        var drafts = new[] { first, first with { Id = Guid.NewGuid(), Number = suffix.ToUpperInvariant(),
            Lines = [new(b.Id, 1m, 3m), new(a.Id, 1.5m, 4m), new(a.Id, .5m, 4m)] }, first with { Id = Guid.NewGuid() } };
        var revisions = new List<string>();
        string Doc(int index) => root + "/documents/" + drafts[index].Id;
        for (var i = 0; i < drafts.Length; i++)
        {
            (await (await admin.PostAsJsonAsync(root + "/drafts", drafts[i], ct)).ReadAsync<Guid>()).ShouldBe(drafts[i].Id);
            revisions.Add((await admin.ReadAsync<InvoiceState>(Doc(i) + "/operations")).Revision);
        }
        Task<HttpResponseMessage> Post(int i, string? token = null) =>
            admin.PostAsJsonAsync(Doc(i) + "/post", new PostInvoice(revisions[i], ReviewedDuplicateToken: token), ct);
        async Task<string> Review(HttpResponseMessage response, params Guid[] expected)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            body.GetProperty("code").GetString().ShouldBe("accounting.duplicate_purchase_receipt");
            var receipts = body.GetProperty("duplicateInvoices").EnumerateArray().ToList();
            receipts.Select(r => r.GetProperty("id").GetGuid()).Order().ShouldBe(expected.Order());
            receipts.ShouldAllBe(r => r.GetProperty("number").GetString()!.ToLowerInvariant() == suffix);
            return body.GetProperty("duplicateToken").GetString()!;
        }

        var concurrent = await Task.WhenAll(Post(0), Post(1));
        var winner = Array.FindIndex(concurrent, r => r.StatusCode == HttpStatusCode.OK);
        winner.ShouldBeInRange(0, 1);
        var second = 1 - winner;
        var token = await Review(concurrent[second], drafts[winner].Id);
        var thirdToken = await Review(await Post(2, token), drafts[winner].Id);
        thirdToken.ShouldNotBe(token);
        (await Post(second, token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Post(second)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var updated = await Review(await Post(2, thirdToken), drafts[winner].Id, drafts[second].Id);
        updated.ShouldNotBe(thirdToken);
        (await Post(2, updated)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var balances = (await admin.ReadAsync<RegisterPage<WarehouseBalance>>(root + "/warehouse?store=" + store.Id)).Items;
        balances.Single(x => x.ProductId == a.Id).Quantity.ShouldBe(6m);
        balances.Single(x => x.ProductId == b.Id).Quantity.ShouldBe(3m);
        var position = (await admin.ReadAsync<List<PartnerPosition>>(root + "/partners/" + partner + "/positions")).Single();
        decimal.Parse(position.Payable, CultureInfo.InvariantCulture).ShouldBe(33m);
    }
}
