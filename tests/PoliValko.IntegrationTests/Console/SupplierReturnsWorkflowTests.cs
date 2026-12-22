using System.Net;
using System.Net.Http.Json;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Domain;
using PoliValko.Console.Features.Accounting;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class SupplierReturnsWorkflowTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/accounting";
    private const string Returns = Root + "/supplier-returns";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Doc(Guid id) => Root + "/documents/" + id;
    private static readonly DateOnly Day = new(2026, 11, 20);

    private async Task<NewDraft> Receipt(HttpClient admin, params NewLine[] lines)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("Організація ПП " + suffix),Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest("Склад ПП " + suffix),Ct)).ReadAsync<RegisterReference>();
        var partner = await (await admin.PostAsJsonAsync(Root + "/partners",
            new NewPartner(Guid.NewGuid(),"Постачальник " + suffix,"juridical"),Ct)).ReadAsync<Guid>();
        var invoice = new NewDraft(Guid.NewGuid(),partner,"in",suffix,Day,org.Id,store.Id,lines.ToList());
        (await (await admin.PostAsJsonAsync(Root + "/drafts",invoice,Ct)).ReadAsync<Guid>()).ShouldBe(invoice.Id);
        var revision = (await admin.ReadAsync<InvoiceState>(Doc(invoice.Id) + "/operations")).Revision;
        (await admin.PostAsJsonAsync(Doc(invoice.Id) + "/post",new PostInvoice(revision,true),Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return invoice;
    }

    private static SupplierReturnDraft Draft(NewDraft receipt, params SupplierReturnSelection[] lines) =>
        new(Guid.NewGuid(),receipt.Id,Day,"Передано постачальнику",lines.ToList());
    private static Task<SupplierReturnState> State(HttpClient admin, Guid id) => admin.ReadAsync<SupplierReturnState>(Returns + "/" + id);
    private static Task<SupplierReturnSource> Source(HttpClient admin, Guid id) => admin.ReadAsync<SupplierReturnSource>(Doc(id) + "/supplier-returns");
    private static async Task<SupplierReturnState> Create(HttpClient admin, SupplierReturnDraft draft)
    {
        (await (await admin.PostAsJsonAsync(Returns,draft,Ct)).ReadAsync<Guid>()).ShouldBe(draft.Id);
        return await State(admin,draft.Id);
    }
    private static Task<HttpResponseMessage> Post(HttpClient admin, SupplierReturnState state) =>
        admin.PostAsJsonAsync(Returns + "/" + state.Id + "/post",new SupplierReturnConfirmation(state.Revision),Ct);
    private static Task<HttpResponseMessage> Unpost(HttpClient admin, Guid id) => admin.PostAsync(Returns + "/" + id + "/unpost",null,Ct);

    [Fact]
    public async Task Manager_can_find_a_posted_purchase_create_and_post_a_return_only()
    {
        using var admin = await Staff.AdminAsync(api);
        using var manager = await Staff.ManagerAsync(api);
        var item = await api.AddProductAsync("ruchnyi-instrument", "Повернення менеджером", 50m, stock: 0);
        var receipt = await Receipt(admin, new NewLine(item.Id, 3m, 12.35m));
        var picker = await manager.ReadAsync<RegisterPage<DocumentRow>>(Root + "/documents?register=in&queue=postedPurchases");
        picker.Items.ShouldContain(d => d.Id == receipt.Id);
        picker.Items.ShouldAllBe(d => d.Kind == "in" && d.Status == "posted");
        (await Source(manager, receipt.Id)).Lines.Single().Price.ShouldBe(12.35m);
        foreach (var route in new[] { "/documents", "/documents?type=bankPayment", "/documents?type=cashOrder", "/accounts", "/money-transactions" })
            (await manager.GetAsync(Root + route, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.GetAsync(Doc(receipt.Id), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await manager.ReadAsync<InvoiceState>(Doc(receipt.Id) + "/operations")).Payments.ShouldBeEmpty();

        var state = await Create(manager, Draft(receipt, new SupplierReturnSelection(1, 2m)));
        (await manager.ReadAsync<DocumentCard>(Doc(state.Id))).Parents.Single().Id.ShouldBe(receipt.Id);
        (await manager.ReadAsync<InvoiceState>(Doc(state.Id) + "/operations")).Status.ShouldBe("draft");
        var journal = await manager.ReadAsync<RegisterPage<DocumentRow>>(Root + "/documents?register=supplierReturn&status=draft");
        journal.Items.ShouldContain(d => d.Id == state.Id);
        (await manager.DeleteAsync(Returns + "/" + state.Id + "?expectedRevision=" + state.Revision, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Post(manager, state)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Source(manager, receipt.Id)).Lines.Single().ReturnedQuantity.ShouldBe(2m);
        (await Unpost(manager, state.Id)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var history = await manager.ReadAsync<RegisterPage<ProductMovement>>(Root + "/product-history?account=polivalko-native&productRef=" + item.Id);
        history.Items.Single(x => x.DocumentId == receipt.Id).Author.ShouldNotBeNullOrWhiteSpace();
        history.Items.Single(x => x.DocumentId == state.Id).Author.ShouldBe(state.CreatedBy);
        foreach (var operation in new[] { "references", "partners", "products?search=test", "warehouse", "warehouse/suppliers",
                     "documents?register=out", "documents?register=income", "documents?register=writeOff", "inventory-reports" })
            (await manager.GetAsync(Root + "/" + operation, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK, operation);
    }

    [Fact]
    public async Task Original_line_limits_history_archived_catalog_and_distinct_staff_permissions()
    {
        using var admin = await Staff.AdminAsync(api);
        var a = await api.AddProductAsync("ruchnyi-instrument","Два рядки одного товару",450m,stock:0);
        var b = await api.AddProductAsync("ruchnyi-instrument","Товар для заміни рядка",999m,stock:0);
        var original = await Receipt(admin,new(a.Id,3m,17.35m),new(a.Id,2m,21m),new(b.Id,4m,24.68m));
        var draft = Draft(original,new(1,1m),new(3,2m));
        (await admin.PostAsJsonAsync(Returns,draft with {Day=Day.AddDays(-1)},Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync(Returns,draft with {Lines=[new(1,1m),new(1,2m)]},Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync(Returns,draft with {Lines=[new(4,1m)]},Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var tomorrow = KyivTime.Today(api.Services.GetRequiredService<TimeProvider>()).AddDays(1);
        var planned = await Create(admin,draft with { Id=Guid.NewGuid(),Day=tomorrow });
        (await Post(admin,planned)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Source(admin,original.Id)).Lines.ShouldAllBe(l => l.ReturnedQuantity == 0m);
        using var view = await TestRoles.LoginWithPermissionsAsync(api,admin,PermissionKeys.AccountingView);
        using var editor = await TestRoles.LoginWithPermissionsAsync(api,admin,PermissionKeys.AccountingView,PermissionKeys.AccountingEdit);
        (await view.PostAsJsonAsync(Returns,draft,Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await editor.PostAsJsonAsync(Returns,draft,Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var created = await Create(admin,draft);
        (await Create(admin,draft)).Revision.ShouldBe(created.Revision);
        created.Total.ShouldBe(66.71m);
        (await Post(editor,created)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await view.GetAsync(Doc(original.Id)+"/supplier-returns",Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Source(admin,original.Id)).Lines[0].WarehouseQuantity.ShouldBe(5m);
        var edit = draft with { Reason="Заміна партії",Lines=[new(2,2m)] };
        (await editor.PutAsJsonAsync(Returns+"/"+draft.Id,new SupplierReturnChange(created.Revision,edit),Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PutAsJsonAsync(Returns+"/"+draft.Id,new SupplierReturnChange(created.Revision,edit),Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await editor.DeleteAsync(Returns+"/"+draft.Id+"?expectedRevision="+created.Revision,Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.DeleteAsync(Returns+"/"+draft.Id+"?expectedRevision="+created.Revision,Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Post(admin,created)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var corrected = await State(admin,draft.Id);
        corrected.Total.ShouldBe(42m);
        var card = await admin.ReadAsync<DocumentCard>(Doc(draft.Id));
        card.Parents.Single().Id.ShouldBe(original.Id);
        card.Lines.Single().CatalogId.ShouldBe(a.Id);
        var history = await admin.ReadAsync<RegisterPage<ProductMovement>>(Root+"/product-history?account=polivalko-native&productRef="+b.Id);
        history.Items.ShouldNotContain(l=>l.DocumentId==draft.Id);
        (await admin.ReadAsync<DocumentCard>(Doc(original.Id))).Related.ShouldContain(l=>l.Id==draft.Id);
        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id==a.Id).ExecuteUpdateAsync(s => s
            .SetProperty(p=>p.IsVisible,false).SetProperty(p=>p.IsArchived,true),Ct));
        var source = await Source(admin,original.Id);
        source.Lines[1].Archived.ShouldBeTrue();
        source.Lines[1].Price.ShouldBe(21m);
        var concurrent = await Task.WhenAll(Post(admin,corrected),Post(admin,corrected));
        concurrent.ShouldAllBe(result => result.StatusCode==HttpStatusCode.OK);
        source = await Source(admin,original.Id);
        source.Lines.Select(l=>l.RemainingQuantity).ToArray().ShouldBe(new[]{3m,0m,4m});
        source.Lines[1].WarehouseQuantity.ShouldBe(3m);
        var posted = await State(admin,draft.Id);
        posted.PostedAt.ShouldNotBeNull();
        posted.PostedBy.ShouldNotBeNullOrWhiteSpace();
        (await admin.PostAsync(Doc(original.Id)+"/unpost",null,Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Task.WhenAll(Unpost(admin,draft.Id),Unpost(admin,draft.Id))).ShouldAllBe(result=>result.StatusCode==HttpStatusCode.OK);
        (await Source(admin,original.Id)).Lines[1].WarehouseQuantity.ShouldBe(5m);
        (await State(admin,draft.Id)).CancelledAt.ShouldNotBeNull();
        var disposable = await Create(admin,Draft(original,new SupplierReturnSelection(1,1m)));
        (await admin.DeleteAsync(Returns+"/"+disposable.Id+"?expectedRevision="+disposable.Revision,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.GetAsync(Returns+"/"+disposable.Id,Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Two_drafts_cannot_return_the_last_unit_twice_and_one_reserved_product_blocks_every_line()
    {
        using var admin = await Staff.AdminAsync(api);
        var a = await api.AddProductAsync("ruchnyi-instrument","Остання одиниця",10m,stock:0);
        var b = await api.AddProductAsync("ruchnyi-instrument","Зарезервована одиниця",12m,stock:0);
        var original = await Receipt(admin,new(a.Id,2m,10m),new(b.Id,2m,12m));
        var first = await Create(admin,Draft(original,new SupplierReturnSelection(1,2m)));
        var second = await Create(admin,Draft(original,new SupplierReturnSelection(1,2m)));
        var multi = await Create(admin,Draft(original,new(1,1m),new(2,2m)));
        await api.WithDbAsync(db=>db.Set<ProductStock>().Where(p=>p.ProductId==b.Id)
            .ExecuteUpdateAsync(s=>s.SetProperty(p=>p.ReservedQuantity,1m),Ct));
        (await Post(admin,multi)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var blocked = await Source(admin,original.Id);
        blocked.Lines.ShouldAllBe(l=>l.WarehouseQuantity==2m && l.ReturnedQuantity==0m);
        var race = await Task.WhenAll(Post(admin,first),Post(admin,second));
        race.Select(r=>r.StatusCode).Order().ShouldBe(new[]{HttpStatusCode.OK,HttpStatusCode.Conflict});
        var won = race[0].IsSuccessStatusCode ? first : second;
        var lost = race[0].IsSuccessStatusCode ? second : first;
        (await State(admin,lost.Id)).Status.ShouldBe("draft");
        var separate = await Create(admin,Draft(original,new SupplierReturnSelection(2,1m)));
        (await Post(admin,separate)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var after = await Source(admin,original.Id);
        after.Lines[0].WarehouseQuantity.ShouldBe(0m);
        after.Lines[1].WarehouseQuantity.ShouldBe(1m);
        after.Lines[1].ReservedQuantity.ShouldBe(1m);
        (await Unpost(admin,won.Id)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Post(admin,lost)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Cumulative_rounding_survives_parallel_draft_prices_zero_kopecks_and_out_of_order_reversal()
    {
        using var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("ruchnyi-instrument","Дробові повернення",50m,stock:0);
        var receipt = await Receipt(admin,new NewLine(product.Id,1m,.05m));
        async Task<SupplierReturnState> Accept(decimal qty, decimal expected)
        {
            var state = await Create(admin,Draft(receipt,new SupplierReturnSelection(1,qty)));
            state.Total.ShouldBe(expected);
            (await Post(admin,state)).StatusCode.ShouldBe(HttpStatusCode.OK);
            return state;
        }
        var a = await Accept(.333m,.02m);
        var pendingDraft = Draft(receipt,new SupplierReturnSelection(1,.334m));
        var pending = await Create(admin,pendingDraft);
        pending.Total.ShouldBe(.01m);
        await Accept(.333m,.01m);
        (await Post(admin,pending)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PutAsJsonAsync(Returns+"/"+pending.Id,new SupplierReturnChange(pending.Revision,pendingDraft),Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        pending = await State(admin,pending.Id);
        pending.Total.ShouldBe(.02m);
        (await Post(admin,pending)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Source(admin,receipt.Id)).Lines.Single().ReturnedAmount.ShouldBe(.05m);
        (await Unpost(admin,a.Id)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var tiny = await Accept(.001m,0m);
        tiny.Lines[0].Amount.ShouldBe(0m);
        await Accept(.332m,.02m);
        var final = (await Source(admin,receipt.Id)).Lines.Single();
        final.ReturnedAmount.ShouldBe(.05m);
        final.ReturnedQuantity.ShouldBe(1m);
        final.WarehouseQuantity.ShouldBe(0m);
    }

    [Fact]
    public async Task Read_contract_preserves_large_kopeck_amounts_as_strings()
    {
        using var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("ruchnyi-instrument","Висока облікова вартість",1m,stock:0);
        const decimal quantity=999_999m, price=99_999_999.99m, expected=quantity*price;
        var receipt = await Receipt(admin,new NewLine(product.Id,quantity,price));
        var draft = await Create(admin,Draft(receipt,new SupplierReturnSelection(1,quantity)));
        (await Post(admin,draft)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var state = await admin.GetFromJsonAsync<JsonElement>(Returns+"/"+draft.Id,Ct);
        var source = await admin.GetFromJsonAsync<JsonElement>(Doc(receipt.Id)+"/supplier-returns",Ct);
        var line = source.GetProperty("lines")[0];
        static decimal Money(JsonElement value) => decimal.Parse(value.GetString()!,CultureInfo.InvariantCulture);
        Money(line.GetProperty("price")).ShouldBe(price);
        foreach (var value in new[] {line.GetProperty("total"),line.GetProperty("returnedAmount"),state.GetProperty("total"),
            state.GetProperty("lines")[0].GetProperty("amount"),source.GetProperty("returns")[0].GetProperty("total")})
            Money(value).ShouldBe(expected);
        line.GetProperty("quantity").GetDecimal().ShouldBe(quantity);
    }

    [Fact]
    public async Task Both_different_source_lines_may_post_concurrently_and_an_obsolete_receipt_cannot_post_a_draft()
    {
        using var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("ruchnyi-instrument","Різні партійні ціни",481m,stock:0);
        var receipt = await Receipt(admin,new(product.Id,1m,2.50m),new(product.Id,2m,3.75m));
        var a = await Create(admin,Draft(receipt,new SupplierReturnSelection(1,1m)));
        var b = await Create(admin,Draft(receipt,new SupplierReturnSelection(2,2m)));
        var race = await Task.WhenAll(Post(admin,a),Post(admin,b));
        race.ShouldAllBe(r=>r.StatusCode==HttpStatusCode.OK);
        var source = await Source(admin,receipt.Id);
        source.Lines.Select(l=>l.ReturnedAmount).ToArray().ShouldBe(new[]{2.50m,7.50m});
        source.Lines.ShouldAllBe(l=>l.RemainingQuantity==0m && l.WarehouseQuantity==0m);
        (await Task.WhenAll(Unpost(admin,a.Id),Unpost(admin,b.Id))).ShouldAllBe(r=>r.StatusCode==HttpStatusCode.OK);
        var stale = await Create(admin,Draft(receipt,new SupplierReturnSelection(1,1m)));
        (await admin.PostAsync(Doc(receipt.Id)+"/unpost",null,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Post(admin,stale)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await State(admin,stale.Id)).Status.ShouldBe("draft");
        (await Source(admin,receipt.Id)).Lines.ShouldAllBe(l=>l.WarehouseQuantity==0m && l.ReturnedQuantity==0m);
    }

    [Fact]
    public async Task Deleting_a_draft_retires_its_id_across_receipts_and_delayed_confirmations()
    {
        using var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("ruchnyi-instrument","Повернення з повторною доставкою запиту",5m,stock:0);
        var first = await Receipt(admin,new NewLine(product.Id,1m,5m));
        var other = await Receipt(admin,new NewLine(product.Id,1m,5m));
        var original = Draft(first,new SupplierReturnSelection(1,1m));
        var saved = await Create(admin,original);
        (await admin.DeleteAsync(Returns+"/"+saved.Id+"?expectedRevision="+saved.Revision,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var rerouted = original with { ReceiptId=other.Id };
        var late = await Task.WhenAll(admin.PostAsJsonAsync(Returns,original,Ct),admin.PostAsJsonAsync(Returns,rerouted,Ct));
        late.ShouldAllBe(response=>response.StatusCode==HttpStatusCode.Conflict);
        (await Post(admin,saved)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.GetAsync(Returns+"/"+saved.Id,Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        foreach (var receipt in new[] { first.Id,other.Id })
        {
            var source = await Source(admin,receipt);
            source.Returns.ShouldBeEmpty();
            source.Lines.Single().WarehouseQuantity.ShouldBe(1m);
            source.Lines.Single().ReturnedAmount.ShouldBe(0m);
            (await admin.ReadAsync<InvoiceState>(Doc(receipt)+"/operations")).Due.ShouldBe("5.00");
        }

        // Concurrent allocations for a fresh ID must also select just one receipt.
        var shared = Guid.NewGuid();
        var choices = new[] { original with {Id=shared},rerouted with {Id=shared} };
        var allocations = await Task.WhenAll(choices.Select(draft=>admin.PostAsJsonAsync(Returns,draft,Ct)));
        allocations.Select(r=>r.StatusCode).Order().ShouldBe(new[]{HttpStatusCode.OK,HttpStatusCode.Conflict});
        var accepted = choices[Array.FindIndex(allocations,r=>r.IsSuccessStatusCode)];
        (await State(admin,shared)).ReceiptId.ShouldBe(accepted.ReceiptId);
        (await admin.PostAsJsonAsync(Returns,accepted,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
