using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Console.Features.Accounting;

namespace PoliValko.IntegrationTests;

public sealed class AccountingRegisterTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/accounting";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Registers_link_imported_documents_and_preserve_exact_native_drafts_on_retry()
    {
        using var admin = await Staff.AdminAsync(api);
        using var ordersOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PoliValko.Infrastructure.Security.Permissions.PermissionKeys.OrdersView);
        (await ordersOnly.GetAsync(Root + "/partners", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var account = "register-" + Guid.NewGuid().ToString("N");
        var source = """
            {"schemaVersion":1,"source":"dntrade","entityType":"invoice","sourceId":"INV","documentType":"in","sourceDate":"2026-11-20","organizationId":"org","total":"12.51","currency":"980","raw":{"partner":{"external_id":"PART","title":"Example"},"organization":{"title":"Register org"},"number":"register-137","products":[{"product":{"title":"Item"},"price":"12.51","quantity":"1","total":"12.51"}]}}
            {"schemaVersion":1,"source":"dntrade","entityType":"partner","sourceId":"part","raw":{"title":"Example"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"store","sourceId":"store","raw":{"title":"Register store"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"cashOrder","sourceId":"settle","documentType":"out","raw":{"parent_document":{"external_id":"inv","type":"in"}}}
            {"schemaVersion":1,"source":"dntrade","entityType":"customerReturn","sourceId":"return-customer","documentType":"back","sourceDate":"2026-04-07","raw":{"number":"register-return-customer"}}
            {"schemaVersion":1,"source":"dntrade","entityType":"invoice","sourceId":"return-supplier","documentType":"back_from_provider","sourceDate":"2026-04-07","raw":{"number":"register-return-supplier"}}
            """;
        await api.SeedDnTradeArchiveAsync(account, source, Ct);
        var docs = await admin.ReadAsync<RegisterPage<DocumentRow>>(Root + "/documents?register=in&q=register-137");
        var invoice = docs.Items.Single(x => x.SourceAccount == account);
        var returns = await admin.ReadAsync<RegisterPage<DocumentRow>>(Root + "/documents?register=customerReturn&q=register-return&from=2026-04-01&to=2026-04-30");
        returns.Items.Where(x => x.SourceAccount == account).ShouldHaveSingleItem().SourceId.ShouldBe("return-customer");
        invoice.PartnerId.ShouldNotBeNull();
        var card = await admin.ReadAsync<DocumentCard>(Root + "/documents/" + invoice.Id);
        card.Lines.ShouldHaveSingleItem().Total.ShouldBe("12.51");
        card.Related.ShouldHaveSingleItem().SourceId.ShouldBe("settle");
        (await admin.ReadAsync<PartnerCard>(Root + "/partners/" + invoice.PartnerId)).Partner.Title.ShouldBe("Example");
        var newPartner = new NewPartner(Guid.NewGuid(), "Register test native", "individual");
        (await admin.PostAsJsonAsync(Root + "/partners", newPartner, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var refs = await admin.ReadAsync<References>(Root + "/references");
        var product = await api.AddProductAsync("ruchnyi-instrument", "Тест реєстру", 12.51m, stock: 2);
        var draft = new NewDraft(Guid.NewGuid(),newPartner.Id,"out","draft-137",new(2026,11,20),
            refs.Organizations.First(x=>x.Title=="Register org").Id,refs.Stores.First(x=>x.Title=="Register store").Id,
            [new(product.Id,1.5m,12.51m)]);
        (await (await admin.PostAsJsonAsync(Root+"/drafts",draft,Ct)).ReadAsync<Guid>()).ShouldBe(draft.Id);
        (await (await admin.PostAsJsonAsync(Root+"/drafts",draft,Ct)).ReadAsync<Guid>()).ShouldBe(draft.Id);
        (await admin.PostAsJsonAsync(Root+"/drafts",draft with { Number="different" },Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var saved = await admin.ReadAsync<DocumentCard>(Root + "/documents/" + draft.Id);
        saved.Document.Amount.ShouldBe("18.77");
        saved.Lines.ShouldHaveSingleItem().CatalogId.ShouldBe(product.Id);
        var movements = await admin.ReadAsync<RegisterPage<ProductMovement>>(Root+"/product-history?account=polivalko-native&productRef="+product.Id);
        movements.Items.ShouldHaveSingleItem().Total.ShouldBe("18.77");
        (await admin.ReadAsync<RegisterPage<DocumentRow>>(Root+"/documents?partnerId="+newPartner.Id)).Items.ShouldHaveSingleItem();
        var draftUrl = Root+"/documents/"+draft.Id;
        var emptyStore = await admin.ReadAsync<InvoiceState>(draftUrl+"/operations");
        emptyStore.Stock.Single().After.ShouldBe(-1.5m);
        var confirmation=new PostInvoice(emptyStore.Revision);
        (await admin.PostAsJsonAsync(draftUrl+"/post",confirmation,Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var purchase = draft with { Id=Guid.NewGuid(),Kind="in",Number="purchase-137",Lines=[new(product.Id,3m,10m)] };
        await (await admin.PostAsJsonAsync(Root+"/drafts",purchase,Ct)).ReadAsync<Guid>();
        var purchaseUrl=Root+"/documents/"+purchase.Id;
        var initialPurchase=await admin.ReadAsync<InvoiceState>(purchaseUrl+"/operations");
        var edit=new DraftChange(initialPurchase.Revision,purchase with { Number="corrected-137" });
        (await admin.PutAsJsonAsync(Root+"/drafts/"+purchase.Id,edit,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(purchaseUrl+"/post",new PostInvoice(initialPurchase.Revision),Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var receiptConfirmation=new PostInvoice((await admin.ReadAsync<InvoiceState>(purchaseUrl+"/operations")).Revision);
        var posts=await Task.WhenAll(admin.PostAsJsonAsync(purchaseUrl+"/post",receiptConfirmation,Ct),admin.PostAsJsonAsync(purchaseUrl+"/post",receiptConfirmation,Ct));
        posts.ShouldAllBe(p=>p.StatusCode==HttpStatusCode.OK);
        (await admin.ReadAsync<InvoiceState>(purchaseUrl+"/operations")).Stock.Single().After.ShouldBe(3m);
        (await (await admin.PostAsJsonAsync(draftUrl+"/post",confirmation,Ct)).ReadAsync<Guid>()).ShouldBe(draft.Id);
        var payment=new InvoicePayment(Guid.NewGuid(),draft.Day,10m,"cash","Каса","137-1",await TestMoneyAccounts.CreateAsync(admin,"cash",draft.OrganizationId));
        var pays=await Task.WhenAll(admin.PostAsJsonAsync(draftUrl+"/payments",payment,Ct),admin.PostAsJsonAsync(draftUrl+"/payments",payment,Ct));
        pays.ShouldAllBe(p=>p.StatusCode==HttpStatusCode.OK);
        var state=await admin.ReadAsync<InvoiceState>(draftUrl+"/operations");
        state.Stock.Single().After.ShouldBe(1.5m);
        state.Payments.Count.ShouldBe(1);
        state.Due.ShouldBe("8.77");
        (await admin.PostAsJsonAsync(draftUrl+"/payments",payment with {Id=Guid.NewGuid()},Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var partial=await admin.ReadAsync<RegisterPage<DocumentRow>>(Root+"/documents?queue=receivable&partnerId="+newPartner.Id);
        partial.Items.Single().PaymentStatus.ShouldBe("partial");
        var position=await admin.ReadAsync<List<PartnerPosition>>(Root+"/partners/"+newPartner.Id+"/positions");
        position.Single().Receivable.ShouldBe("8.77");
        decimal.Parse(position.Single().Payable,System.Globalization.CultureInfo.InvariantCulture).ShouldBe(30m);
        var closingPayment = new { id=Guid.NewGuid(),day=draft.Day,amount="8.77",method="bank",accountTitle="Рахунок",accountId=await TestMoneyAccounts.CreateAsync(admin,"bank",draft.OrganizationId),reference="137-2" };
        (await admin.PostAsJsonAsync(draftUrl+"/payments",closingPayment,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var settled=await admin.ReadAsync<RegisterPage<DocumentRow>>(Root+"/documents?queue=settled&partnerId="+newPartner.Id);
        settled.Items.Single().Id.ShouldBe(draft.Id);
        (await admin.ReadAsync<InvoiceState>(draftUrl+"/operations")).Due.ShouldBe("0.00");
        var stock=await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root+"/warehouse?store="+draft.StoreId);
        stock.Items.Single(s=>s.ProductId==product.Id).Quantity.ShouldBe(1.5m);
        var opening=new StockOpening(Guid.NewGuid(),Guid.Parse(draft.OrganizationId),Guid.Parse(draft.StoreId),product.Id,12.5m,draft.Day,"inventory-137");
        (await admin.PostAsJsonAsync(Root+"/warehouse/openings",opening,Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var counted=await api.AddProductAsync("ruchnyi-instrument", "Інвентаризація 137", 1m,stock:0);
        opening=opening with { ProductId=counted.Id };
        (await admin.PostAsJsonAsync(Root+"/warehouse/openings",opening,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(Root+"/warehouse/openings",opening,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root+"/warehouse?store="+draft.StoreId)).Items.Single(s=>s.ProductId==counted.Id).Opening.ShouldBe(12.5m);
        using var clerk=await TestRoles.LoginWithPermissionsAsync(api,admin,PoliValko.Infrastructure.Security.Permissions.PermissionKeys.AccountingView);
        (await clerk.PostAsJsonAsync(draftUrl+"/post",confirmation,Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await clerk.PostAsJsonAsync(draftUrl+"/payments",payment,Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private sealed record References(List<RegisterReference> Organizations,List<RegisterReference> Stores);

    [Fact]
    public async Task Renamed_partners_keep_matching_report_rows_and_link_in_bulk()
    {
        using var admin = await Staff.AdminAsync(api);
        var account = "names-" + Guid.NewGuid().ToString("N");
        object Row(string section,string? level,params string[] values) =>
            new { section,level,cells=values.Select(value=>new { value }) };
        var report = new { schemaVersion=1,source="dntrade",entityType="financialReport",sourceId="names-report",sourceDate="2026-11-20",
            documentType="Взаєморозрахунки з контрагентами",raw=new { tables=new[] { new[] {
                Row("TBODY",null," Іван (Шашлики)","","","",""),Row("TBODY","indent","Main","0,00 грн.","10,00 грн.","0,00 грн.","-10,00 грн."),
                Row("TBODY",null,"Петро","","","",""),Row("TBODY","indent","Main","0,00 грн.","5,00 грн.","0,00 грн.","-5,00 грн."),
                Row("TBODY","indent","Main","0,00 грн.","7,00 грн.","0,00 грн.","-7,00 грн."),
                Row("TFOOT",null,"Разом","0,00 грн.","22,00 грн.","0,00 грн.","-22,00 грн.")
            } } } };
        object Partner(string id,string title) => new { schemaVersion=1,source="dntrade",entityType="partner",sourceId=id,raw=new { title } };
        var invoice = new { schemaVersion=1,source="dntrade",entityType="invoice",sourceId="names-invoice",documentType="in",sourceDate="2026-11-20",organizationId="org-names",
            raw=new { number="names-1",organization=new { title="Org "+account },partner=new { external_id="p1",title=" Іван (Шашлики)" } } };
        var body = string.Join("\n",new[]{report,Partner("p1"," Іван (Шашлики)"),Partner("p2","Петро"),Partner("p3","Петро"),invoice}
            .Select(x=>System.Text.Json.JsonSerializer.Serialize(x)));
        await api.SeedDnTradeArchiveAsync(account, body, Ct);
        var partner = (await admin.ReadAsync<RegisterPage<PartnerRow>>(Root+"/partners?q=шашлики")).Items.Single(p=>p.SourceAccount==account);

        var rename = new PartnerNameChange(partner.Id,"Іван","Шашлики",partner.Title,null);
        var changes = new PartnerNameChanges([rename]);
        (await (await admin.PostAsJsonAsync(Root+"/partners/names",changes,Ct)).ReadAsync<int>()).ShouldBe(1);
        (await (await admin.PostAsJsonAsync(Root+"/partners/names",changes,Ct)).ReadAsync<int>()).ShouldBe(0);
        (await admin.PostAsJsonAsync(Root+"/partners/names",new PartnerNameChanges([rename with {Title="Інший"}]),Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(Root+"/partners/names",new PartnerNameChanges([rename with {Title=" "}]),Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var renamed = (await admin.ReadAsync<RegisterPage<PartnerRow>>(Root+"/partners?q=шашлики")).Items.Single(p=>p.Id==partner.Id);
        renamed.Title.ShouldBe("Іван");
        renamed.Note.ShouldBe("Шашлики");
        renamed.SourceTitle.ShouldBe(" Іван (Шашлики)");
        (await admin.ReadAsync<RegisterPage<DocumentRow>>(Root+"/documents?partnerId="+partner.Id)).Items.Single().PartnerTitle.ShouldBe("Іван");

        var reportId = (await admin.ReadAsync<List<BalanceReport>>(Root+"/balance-reports")).Single(r=>r.SourceAccount==account).Id;
        var url = Root+"/balance-reports/"+reportId;
        var rows = await admin.ReadAsync<List<BalanceRow>>(url);
        rows[0].Candidate.ShouldBe(partner.Id);
        rows[0].PartnerName.ShouldBe("Іван");
        rows[1].CandidateCount.ShouldBe(2);
        using var clerk = await TestRoles.LoginWithPermissionsAsync(api,admin,PoliValko.Infrastructure.Security.Permissions.PermissionKeys.AccountingView);
        (await clerk.PostAsync(url+"/partner-links",null,Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await clerk.PostAsJsonAsync(Root+"/partners/names",changes,Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await (await admin.PostAsync(url+"/partner-links",null,Ct)).ReadAsync<int>()).ShouldBe(1);
        (await (await admin.PostAsync(url+"/partner-links",null,Ct)).ReadAsync<int>()).ShouldBe(0);
        rows = await admin.ReadAsync<List<BalanceRow>>(url);
        rows[0].LinkedPartner.ShouldBe(partner.Id);
        rows[1].LinkedPartner.ShouldBeNull();
        rows.Single(r=>r.Footer).LinkedPartner.ShouldBeNull();

        // One heading can hold rows of different same-named partners; each row links on its own.
        var namesakes = (await admin.ReadAsync<RegisterPage<PartnerRow>>(Root+"/partners?q=петро")).Items
            .Where(p=>p.SourceAccount==account).OrderBy(p=>p.SourceId).ToList();
        var rowUrl = url+"/rows/"+rows[2].Position+"/partner";
        (await clerk.PutAsJsonAsync(rowUrl,new BalanceRowLink(namesakes[1].Id,null),Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PutAsJsonAsync(rowUrl,new BalanceRowLink(namesakes[1].Id,null),Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync(rowUrl,new BalanceRowLink(namesakes[1].Id,null),Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync(rowUrl,new BalanceRowLink(namesakes[0].Id,null),Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PutAsJsonAsync(url+"/rows/"+rows[1].Position+"/partner",new BalanceRowLink(namesakes[0].Id,null),Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync(url+"/rows/"+rows.Single(r=>r.Footer).Position+"/partner",new BalanceRowLink(namesakes[0].Id,null),Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        rows = await admin.ReadAsync<List<BalanceRow>>(url);
        rows[1].LinkedPartner.ShouldBe(namesakes[0].Id);
        rows[1].RowLinked.ShouldBeTrue();
        rows[2].LinkedPartner.ShouldBe(namesakes[1].Id);
        rows[2].PartnerName.ShouldBe("Петро");
        rows[0].RowLinked.ShouldBeFalse();

        var org = (await admin.ReadAsync<References>(Root+"/references")).Organizations.Single(x=>x.Title=="Org "+account);
        var opening = new ConfirmOpening(rows[2].Position,namesakes[1].Id,Guid.Parse(org.Id),"payable",rows[2].Closing!);
        (await admin.PostAsJsonAsync(url+"/openings",opening with {PartnerId=namesakes[0].Id},Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(url+"/openings",opening,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync(rowUrl,new BalanceRowLink(namesakes[0].Id,namesakes[1].Id),Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.ReadAsync<List<PartnerOpening>>(Root+"/partners/"+namesakes[1].Id+"/openings")).Single().Amount.ShouldBe("7.00");
    }

    [Fact]
    public async Task Merged_duplicate_moves_its_debts_and_documents_to_the_main_card_and_can_be_undone()
    {
        using var admin = await Staff.AdminAsync(api);
        var account = "merge-" + Guid.NewGuid().ToString("N");
        object Row(string section,string? level,params string[] values) =>
            new { section,level,cells=values.Select(value=>new { value }) };
        var report = new { schemaVersion=1,source="dntrade",entityType="financialReport",sourceId="merge-report",sourceDate="2026-11-20",
            documentType="Взаєморозрахунки з контрагентами",raw=new { tables=new[] { new[] {
                Row("TBODY",null,"ТОВ \"Тест\"","","","",""),Row("TBODY","indent","Main","0,00 грн.","10,00 грн.","0,00 грн.","-10,00 грн."),
                Row("TBODY",null,"ТОВ Тест","","","",""),Row("TBODY","indent","Main","0,00 грн.","20,00 грн.","0,00 грн.","-20,00 грн.")
            } } } };
        object Partner(string id,string title) => new { schemaVersion=1,source="dntrade",entityType="partner",sourceId=id,raw=new { title } };
        object Invoice(string id,string partner) => new { schemaVersion=1,source="dntrade",entityType="invoice",sourceId=id,documentType="in",
            sourceDate="2026-11-20",organizationId="org-merge",raw=new { number=id,organization=new { title="Org "+account },partner=new { external_id=partner } } };
        var body = string.Join("\n",new[]{report,Partner("m1","ТОВ \"Тест\""),Partner("m2","ТОВ Тест"),Invoice("inv-1","m1"),Invoice("inv-2","m2")}
            .Select(x=>System.Text.Json.JsonSerializer.Serialize(x)));
        await api.SeedDnTradeArchiveAsync(account, body, Ct);
        var cards = (await admin.ReadAsync<RegisterPage<PartnerRow>>(Root+"/partners?q=тест")).Items
            .Where(p=>p.SourceAccount==account).OrderBy(p=>p.SourceId).ToList();
        var (main,duplicate) = (cards[0].Id,cards[1].Id);
        var reportId = (await admin.ReadAsync<List<BalanceReport>>(Root+"/balance-reports")).Single(r=>r.SourceAccount==account).Id;
        var url = Root+"/balance-reports/"+reportId;
        (await (await admin.PostAsync(url+"/partner-links",null,Ct)).ReadAsync<int>()).ShouldBe(2);
        var rows = await admin.ReadAsync<List<BalanceRow>>(url);
        var org = (await admin.ReadAsync<References>(Root+"/references")).Organizations.Single(x=>x.Title=="Org "+account);
        (await admin.PostAsJsonAsync(url+"/openings",new ConfirmOpening(rows[1].Position,duplicate,Guid.Parse(org.Id),"payable",rows[1].Closing!),Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        async Task<int> Documents(Guid id) => (await admin.ReadAsync<RegisterPage<DocumentRow>>(Root+"/documents?partnerId="+id)).Total;
        async Task<List<CurrentPartnerBalance>> Debts() =>
            (await admin.ReadAsync<RegisterPage<CurrentPartnerBalance>>(Root+"/current-balances?org="+org.Id)).Items;

        using var clerk = await TestRoles.LoginWithPermissionsAsync(api,admin,PoliValko.Infrastructure.Security.Permissions.PermissionKeys.AccountingView);
        (await clerk.PostAsJsonAsync(Root+"/partners/"+main+"/merge",new PartnerMerge([duplicate]),Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PostAsJsonAsync(Root+"/partners/"+main+"/merge",new PartnerMerge([main]),Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await (await admin.PostAsJsonAsync(Root+"/partners/"+main+"/merge",new PartnerMerge([duplicate]),Ct)).ReadAsync<int>()).ShouldBe(1);
        (await admin.PostAsJsonAsync(Root+"/partners/"+duplicate+"/merge",new PartnerMerge([main]),Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await admin.ReadAsync<RegisterPage<PartnerRow>>(Root+"/partners?q=тест")).Items.Where(p=>p.SourceAccount==account)
            .Select(p=>p.Id).ToArray().ShouldBe(new[]{main});
        var card = await admin.ReadAsync<PartnerCard>(Root+"/partners/"+main);
        card.Merged.Single().Id.ShouldBe(duplicate);
        (await admin.ReadAsync<PartnerCard>(Root+"/partners/"+duplicate)).Partner.MergedInto.ShouldBe(main);
        (await Documents(main)).ShouldBe(2);
        (await Documents(duplicate)).ShouldBe(0);
        (await Debts()).Single().ShouldSatisfyAllConditions(d=>d.PartnerId.ShouldBe(main),d=>d.Payable.ShouldBe("20.00"));
        rows = await admin.ReadAsync<List<BalanceRow>>(url);
        rows.ShouldAllBe(r=>r.LinkedPartner==main);
        (await admin.PutAsJsonAsync(url+"/rows/"+rows[1].Position+"/partner",new BalanceRowLink(duplicate,null),Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await admin.PostAsync(Root+"/partners/"+main+"/unmerge",null,Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await (await admin.PostAsync(Root+"/partners/"+duplicate+"/unmerge",null,Ct)).ReadAsync<Guid>()).ShouldBe(main);
        (await Documents(main)).ShouldBe(1);
        (await Documents(duplicate)).ShouldBe(1);
        (await Debts()).Single().PartnerId.ShouldBe(duplicate);
        rows = await admin.ReadAsync<List<BalanceRow>>(url);
        rows[0].LinkedPartner.ShouldBe(main);
        rows[1].LinkedPartner.ShouldBe(duplicate);
        (await admin.ReadAsync<RegisterPage<PartnerRow>>(Root+"/partners?q=тест")).Items.Count(p=>p.SourceAccount==account).ShouldBe(2);

        // Namesakes confirmed as different partners are no longer offered for a merge.
        var pair = new DistinctPartners([duplicate,main]);
        (await clerk.PostAsJsonAsync(Root+"/partners/distinct",pair,Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await (await admin.PostAsJsonAsync(Root+"/partners/distinct",pair,Ct)).ReadAsync<int>()).ShouldBe(1);
        (await (await admin.PostAsJsonAsync(Root+"/partners/distinct",pair,Ct)).ReadAsync<int>()).ShouldBe(0);
        (await admin.ReadAsync<List<DistinctPair>>(Root+"/partners/distinct"))
            .ShouldContain(p=>(p.FirstId==main && p.SecondId==duplicate) || (p.FirstId==duplicate && p.SecondId==main));
        (await admin.ReadAsync<PartnerCard>(Root+"/partners/"+main)).DistinctFrom.Single().Id.ShouldBe(duplicate);
        (await admin.PostAsJsonAsync(Root+"/partners/"+main+"/merge",new PartnerMerge([duplicate]),Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await (await admin.PostAsJsonAsync(Root+"/partners/distinct/remove",pair,Ct)).ReadAsync<int>()).ShouldBe(1);
        (await admin.ReadAsync<PartnerCard>(Root+"/partners/"+main)).DistinctFrom.ShouldBeEmpty();
    }

    [Fact]
    public async Task Settlement_keeps_unmarked_currency_and_requires_an_explicit_partner_link()
    {
        using var admin = await Staff.AdminAsync(api);
        var account = "balances-" + Guid.NewGuid().ToString("N");
        object Row(string section,string? level,params string[] values) =>
            new { section,level,cells=values.Select(value=>new { value }) };
        var report = new { schemaVersion=1,source="dntrade",entityType="financialReport",sourceId="balances-test",sourceDate="2026-11-20",
            documentType="Взаєморозрахунки з контрагентами",raw=new { tables=new[] { new[] {
                Row("TBODY",null,"Example","","","",""),Row("TBODY","indent","UAH","0,00 грн.","123,45 грн.","0,00 грн.","-123,46 грн."),
                Row("TBODY","indent","Other","0,00","223,00","223,00","0,00"),
                Row("TBODY","indent","Main","0,00 грн.","123,45 грн.","0,00 грн.","-123,45 грн.")
            } } } };
        var partner = new { schemaVersion=1,source="dntrade",entityType="partner",sourceId="partner",raw=new { title="Example" } };
        var secondReport=report with {sourceId="balances-second"};
        var orgInvoice=new {schemaVersion=1,source="dntrade",entityType="invoice",sourceId="orgdoc",documentType="in",organizationId="org-settle",raw=new { organization=new {title="Org "+account}}};
        var store=new {schemaVersion=1,source="dntrade",entityType="store",sourceId="store",raw=new {title="Store "+account}};
        var body = string.Join("\n",new object[]{report,secondReport,partner,orgInvoice,store}.Select(x=>System.Text.Json.JsonSerializer.Serialize(x)));
        await api.SeedDnTradeArchiveAsync(account, body, Ct);
        var list = await admin.ReadAsync<List<BalanceReport>>(Root+"/balance-reports");
        var reportId = list.Single(r=>r.SourceAccount==account && r.SourceId==report.sourceId).Id;
        var url = Root+"/balance-reports/"+reportId;
        var rows = await admin.ReadAsync<List<BalanceRow>>(url);
        rows[0].Difference.ShouldBe("-0.01");
        rows[1].Incoming.ShouldBeNull();
        rows[1].SourceAmounts[1].ShouldBe("223,00");
        rows[0].LinkedPartner.ShouldBeNull();
        rows[0].CandidateCount.ShouldBe(1);
        var link = new BalancePartnerLink(rows[0].HeadingPosition!.Value,rows[0].Candidate!.Value,null);
        (await admin.PutAsJsonAsync(url+"/partner",link,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.ReadAsync<List<BalanceRow>>(url)).ShouldAllBe(r=>r.LinkedPartner==link.PartnerId);
        var org=(await admin.ReadAsync<References>(Root+"/references")).Organizations.Single(x=>x.Title=="Org "+account);
        var input=new ConfirmOpening(rows[2].Position,link.PartnerId,Guid.Parse(org.Id),"payable",rows[2].Closing!);
        using var clerk=await TestRoles.LoginWithPermissionsAsync(api,admin,PoliValko.Infrastructure.Security.Permissions.PermissionKeys.AccountingView);
        (await clerk.PostAsJsonAsync(url+"/openings",input,Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PostAsJsonAsync(url+"/openings",input with {Position=rows[0].Position,Closing=rows[0].Closing!},Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(url+"/openings",input with {Position=rows[1].Position},Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var results=await Task.WhenAll(admin.PostAsJsonAsync(url+"/openings",input,Ct),admin.PostAsJsonAsync(url+"/openings",input,Ct));
        var opening=await results[0].ReadAsync<Guid>();
        (await results[1].ReadAsync<Guid>()).ShouldBe(opening);
        (await admin.PostAsJsonAsync(url+"/openings",input with {Direction="receivable"},Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var secondUrl=Root+"/balance-reports/"+list.Single(r=>r.SourceAccount==account && r.SourceId==secondReport.sourceId).Id;
        (await admin.PutAsJsonAsync(secondUrl+"/partner",link,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(secondUrl+"/openings",input,Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var partnerUrl=Root+"/partners/"+link.PartnerId;
        (await admin.ReadAsync<List<PartnerOpening>>(partnerUrl+"/openings")).Single().Amount.ShouldBe("123.45");
        var payUrl=Root+"/openings/"+opening+"/payments";
        var pay=new InvoicePayment(Guid.NewGuid(),new(2026,11,20),23.46m,"bank","Test bank","Legacy 1",await TestMoneyAccounts.CreateAsync(admin,"bank",org.Id));
        (await admin.PostAsJsonAsync(payUrl,pay with {Day=new(2026,11,19)},Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var payments=await Task.WhenAll(admin.PostAsJsonAsync(payUrl,pay,Ct),admin.PostAsJsonAsync(payUrl,pay,Ct));
        payments.ShouldAllBe(p=>p.StatusCode==HttpStatusCode.OK);
        (await admin.ReadAsync<List<RecordedPayment>>(payUrl)).Single().Amount.ShouldBe("23.46");
        var ledger = (await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>(Root+"/money-transactions?accountId="+pay.AccountId))
            .Items.Single(t => t.InvoicePaymentId == pay.Id);
        ledger.Amount.ShouldBe("-23.46");
        ledger.Category.ShouldBe("Виплата за початковим боргом");
        (await admin.ReadAsync<List<PartnerPosition>>(partnerUrl+"/positions")).Single().Payable.ShouldBe("99.99");
        (await admin.PostAsJsonAsync(payUrl,pay with {Id=Guid.NewGuid(),Amount=100m},Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var otherPartner=new NewPartner(Guid.NewGuid(),"Another "+account,"individual");
        (await admin.PostAsJsonAsync(Root+"/partners",otherPartner,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync(url+"/partner",link with {Previous=link.PartnerId,PartnerId=otherPartner.Id},Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var item=await api.AddProductAsync("ruchnyi-instrument","Тест початкового боргу",10.01m,stock:0);
        var storeId=(await admin.ReadAsync<References>(Root+"/references")).Stores.Single(s=>s.Title==store.raw.title).Id;
        var purchase=new NewDraft(Guid.NewGuid(),link.PartnerId,"in","new-1",pay.Day,org.Id,storeId,[new(item.Id,1m,10.01m)]);
        (await admin.PostAsJsonAsync(Root+"/drafts",purchase,Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var docUrl=Root+"/documents/"+purchase.Id;
        var revision=(await admin.ReadAsync<InvoiceState>(docUrl+"/operations")).Revision;
        (await admin.PostAsJsonAsync(docUrl+"/post",new PostInvoice(revision),Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var filtered=Root+"/current-balances?org="+org.Id+"&q=Example&direction=";
        (await admin.ReadAsync<RegisterPage<CurrentPartnerBalance>>(filtered+"payable")).Items.Single().Payable.ShouldBe("110.00");
        (await admin.ReadAsync<RegisterPage<CurrentPartnerBalance>>(filtered+"receivable")).Total.ShouldBe(0);
        (await admin.ReadAsync<List<PartnerPosition>>(partnerUrl+"/positions")).Single().Payable.ShouldBe("110.00");
    }

    [Fact]
    public async Task Native_references_customer_returns_draft_deletion_payment_reversal_and_unpost_work_end_to_end()
    {
        using var admin = await Staff.AdminAsync(api);
        using var viewer = await TestRoles.LoginWithPermissionsAsync(api, admin, PoliValko.Infrastructure.Security.Permissions.PermissionKeys.AccountingView);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        // Organizations & Stores CRUD
        (await viewer.PostAsJsonAsync(Root + "/references/organizations", new ReferenceRequest("NoPerm " + suffix), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("ФОП Новий " + suffix), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest("Склад Новий " + suffix), Ct)).ReadAsync<RegisterReference>();
        (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("ФОП Новий " + suffix), Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var renamedOrg = await (await admin.PutAsJsonAsync(Root + "/references/organizations/" + org.Id,
            new RenameReferenceRequest("ФОП Оновлений " + suffix), Ct)).ReadAsync<RegisterReference>();
        renamedOrg.Title.ShouldBe("ФОП Оновлений " + suffix);
        var renamedStore = await (await admin.PutAsJsonAsync(Root + "/references/stores/" + store.Id,
            new RenameReferenceRequest("Склад Оновлений " + suffix), Ct)).ReadAsync<RegisterReference>();
        renamedStore.Title.ShouldBe("Склад Оновлений " + suffix);
        var refs = await admin.ReadAsync<References>(Root + "/references");
        refs.Organizations.ShouldContain(o => o.Id == org.Id && o.Title == renamedOrg.Title);
        refs.Stores.ShouldContain(s => s.Id == store.Id && s.Title == renamedStore.Title);

        var partner = new NewPartner(Guid.NewGuid(), "Покупець повернення " + suffix, "individual");
        (await admin.PostAsJsonAsync(Root + "/partners", partner, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var product = await api.AddProductAsync("ruchnyi-instrument", "Товар повернення " + suffix, 200m, stock: 0);
        var day = new DateOnly(2026, 11, 23);

        // Draft deletion on draft vs posted
        var disposable = new NewDraft(Guid.NewGuid(), partner.Id, "customerReturn", "RET-DEL-" + suffix, day,
            org.Id, store.Id, [new(product.Id, 1m, 200m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", disposable, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewer.DeleteAsync(Root + "/drafts/" + disposable.Id, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var disposableState = Root + "/documents/" + disposable.Id + "/operations";
        var previousRevision = (await admin.ReadAsync<InvoiceState>(disposableState)).Revision;
        var correction = new DraftChange(previousRevision, disposable with { Lines = [new(product.Id, 2.5m, 4m)] });
        (await admin.PutAsJsonAsync(Root + "/drafts/" + disposable.Id, correction, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.DeleteAsync(Root + "/drafts/" + disposable.Id + "?expectedRevision=" + previousRevision, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.ReadAsync<InvoiceState>(disposableState)).Total.ShouldBe("10.00");
        (await admin.DeleteAsync(Root + "/drafts/" + disposable.Id, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.GetAsync(Root + "/documents/" + disposable.Id, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Native customerReturn draft -> preview shows firstMovement -> post adds +qty & tracks payable credit
        var ret = new NewDraft(Guid.NewGuid(), partner.Id, "customerReturn", "RET-" + suffix, day,
            org.Id, store.Id, [new(product.Id, 2m, 200m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", ret, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var retUrl = Root + "/documents/" + ret.Id;
        var preview = await admin.ReadAsync<InvoiceState>(retUrl + "/operations");
        preview.Stock.Single().ShouldSatisfyAllConditions(
            s => s.Before.ShouldBe(0m),
            s => s.Change.ShouldBe(2m),
            s => s.After.ShouldBe(2m),
            s => s.FirstMovement.ShouldBeTrue());

        (await admin.PostAsJsonAsync(retUrl + "/post", new PostInvoice(preview.Revision), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.DeleteAsync(Root + "/drafts/" + ret.Id, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.ReadAsync<RegisterPage<DocumentRow>>(Root + "/documents?register=customerReturn&q=" + ret.Number))
            .Items.ShouldContain(d => d.Id == ret.Id);
        (await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root + "/warehouse?store=" + store.Id))
            .Items.Single(w => w.ProductId == product.Id).Quantity.ShouldBe(2m);

        // Record payout to customer, verify due drops, verify unpost is blocked while payment exists
        var payment = new InvoicePayment(Guid.NewGuid(), day, 150m, "cash", "Каса", "PAY-" + suffix, await TestMoneyAccounts.CreateAsync(admin,"cash",org.Id));
        (await admin.PostAsJsonAsync(retUrl + "/payments", payment, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.ReadAsync<InvoiceState>(retUrl + "/operations")).ShouldSatisfyAllConditions(
            s => s.Paid.ShouldBe("150.00"),
            s => s.Due.ShouldBe("250.00"));
        (await admin.PostAsync(retUrl + "/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Delete payment (requires AccountingPost), verify due restores to 400.00
        (await viewer.DeleteAsync(Root + "/payments/" + payment.Id, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.DeleteAsync(Root + "/payments/" + payment.Id, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.DeleteAsync(Root + "/payments/" + payment.Id, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.ReadAsync<InvoiceState>(retUrl + "/operations")).ShouldSatisfyAllConditions(
            s => s.Paid.ShouldBe("0.00"),
            s => s.Due.ShouldBe("400.00"),
            s => s.Payments.ShouldBeEmpty());

        // Now unpost succeeds, reverses +2 back to 0, sets status to cancelled, removes from balances
        (await viewer.PostAsync(retUrl + "/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PostAsync(retUrl + "/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsync(retUrl + "/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.ReadAsync<InvoiceState>(retUrl + "/operations")).ShouldSatisfyAllConditions(
            s => s.Status.ShouldBe("cancelled"),
            s => s.Due.ShouldBeNull());
        (await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root + "/warehouse?store=" + store.Id))
            .Items.Single(w => w.ProductId == product.Id).Quantity.ShouldBe(0m);
    }

    [Fact]
    public async Task Archived_products_are_rejected_in_openings_drafts_stock_operations_and_posting()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("ФОП Архів " + suffix), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest("Склад Архів " + suffix), Ct)).ReadAsync<RegisterReference>();
        var partner = new NewPartner(Guid.NewGuid(), "Контрагент Архів " + suffix, "individual");
        (await admin.PostAsJsonAsync(Root + "/partners", partner, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var day = new DateOnly(2026, 11, 24);

        var archived = await api.AddProductAsync("ruchnyi-instrument", "Архівний товар " + suffix, 100m, stock: 0, visible: false);
        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == archived.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsArchived, true).SetProperty(p => p.IsVisible, false), Ct));

        (await admin.PostAsJsonAsync(Root + "/warehouse/openings",
            new StockOpening(Guid.NewGuid(), Guid.Parse(org.Id), Guid.Parse(store.Id), archived.Id, 5m, day, "arch-open-" + suffix), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(Root + "/drafts",
            new NewDraft(Guid.NewGuid(), partner.Id, "in", "ARCH-IN-" + suffix, day, org.Id, store.Id, [new(archived.Id, 1m, 100m)]), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync(Root + "/stock-operations",
            new StockOperationDraft(Guid.NewGuid(), "income", day, Guid.Parse(org.Id), Guid.Parse(store.Id), null, null, [new(archived.Id, 1m, 100m)]), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Archiving a product after draft creation must also block posting.
        var laterArchived = await api.AddProductAsync("ruchnyi-instrument", "Архівований після чернетки " + suffix, 100m, stock: 0);
        var invoiceDraft = new NewDraft(Guid.NewGuid(), partner.Id, "in", "ARCH-POST-" + suffix, day, org.Id, store.Id, [new(laterArchived.Id, 1m, 100m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", invoiceDraft, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var invoiceRev = (await admin.ReadAsync<InvoiceState>(Root + "/documents/" + invoiceDraft.Id + "/operations")).Revision;

        var stockDraft = new StockOperationDraft(Guid.NewGuid(), "income", day, Guid.Parse(org.Id), Guid.Parse(store.Id), null, null, [new(laterArchived.Id, 1m, 100m)]);
        (await admin.PostAsJsonAsync(Root + "/stock-operations", stockDraft, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var stockRev = (await admin.ReadAsync<StockOperationState>(Root + "/stock-operations/" + stockDraft.Id)).Revision;

        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == laterArchived.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsArchived, true).SetProperty(p => p.IsVisible, false), Ct));

        (await admin.PostAsJsonAsync(Root + "/documents/" + invoiceDraft.Id + "/post", new PostInvoice(invoiceRev), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(Root + "/stock-operations/" + stockDraft.Id + "/post", new PostStockOperation(stockRev), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Default_warehouse_auto_links_new_products_incoming_post_links_unlinked_and_catalog_init_migrates_stock()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("ФОП Авто " + suffix), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest("Склад Авто " + suffix), Ct)).ReadAsync<RegisterReference>();
        var orgId = Guid.Parse(org.Id);
        var storeId = Guid.Parse(store.Id);
        var partner = new NewPartner(Guid.NewGuid(), "Постачальник Авто " + suffix, "juridical");
        (await admin.PostAsJsonAsync(Root + "/partners", partner, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var categoryId = await api.WithDbAsync(db => db.Set<Category>().Where(c => c.Slug == "ruchnyi-instrument").Select(c => c.Id).SingleAsync(Ct));
        var day = new DateOnly(2026, 11, 25);

        try
        {
            // 1. Set default storefront warehouse and verify newly created product is auto-linked.
            (await admin.PutAsJsonAsync(Root + "/warehouse/default-shop-source", new SetDefaultWarehouseRequest(orgId, storeId), Ct))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            var def = await admin.ReadAsync<PoliValko.Catalog.Contracts.DefaultWarehouseSetting>(Root + "/warehouse/default-shop-source");
            def.OrgId.ShouldBe(orgId);
            def.StoreId.ShouldBe(storeId);

            var createdId = await (await admin.PostAsJsonAsync("/api/v1/console/catalog/products",
                new PoliValko.Catalog.Features.Console.Products.CreateCatalogProductRequest("Новий авто-товар " + suffix, "AUTO-" + suffix, categoryId), Ct))
                .ReadAsync<Guid>(HttpStatusCode.Created);
            var autoStock = await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == createdId, Ct));
            autoStock.WarehouseOrgId.ShouldBe(orgId);
            autoStock.WarehouseStoreId.ShouldBe(storeId);

            // Opening stock on auto-linked product syncs storefront quantity immediately.
            (await admin.PostAsJsonAsync(Root + "/warehouse/openings",
                new StockOpening(Guid.NewGuid(), orgId, storeId, createdId, 6m, day, "auto-open-" + suffix), Ct))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            (await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == createdId, Ct)))
                .Quantity.ShouldBe(6m);

            // 2. Clear default warehouse, then test incoming invoice + income operation with LinkUnlinkedToShop = true.
            (await admin.PutAsJsonAsync(Root + "/warehouse/default-shop-source", new SetDefaultWarehouseRequest(null, null), Ct))
                .StatusCode.ShouldBe(HttpStatusCode.OK);

            var unlinkedInvoiceProd = await api.AddProductAsync("ruchnyi-instrument", "Непідключений ПН " + suffix, 120m, stock: 0);
            var inDraft = new NewDraft(Guid.NewGuid(), partner.Id, "in", "IN-LINK-" + suffix, day, org.Id, store.Id, [new(unlinkedInvoiceProd.Id, 4m, 80m)]);
            (await admin.PostAsJsonAsync(Root + "/drafts", inDraft, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            var inState = await admin.ReadAsync<InvoiceState>(Root + "/documents/" + inDraft.Id + "/operations");
            inState.Stock.Single().UnlinkedFromShop.ShouldBeTrue();
            (await admin.PostAsJsonAsync(Root + "/documents/" + inDraft.Id + "/post", new PostInvoice(inState.Revision, LinkUnlinkedToShop: true), Ct))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            var linkedAfterInvoice = await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == unlinkedInvoiceProd.Id, Ct));
            (linkedAfterInvoice.WarehouseOrgId, linkedAfterInvoice.WarehouseStoreId, linkedAfterInvoice.Quantity).ShouldBe((orgId, storeId, 4m));
            (await admin.PostAsJsonAsync(Root + "/documents/" + inDraft.Id + "/post", new PostInvoice(inState.Revision, true), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PostAsJsonAsync(Root + "/documents/" + inDraft.Id + "/post", new PostInvoice(inState.Revision, false), Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            var unlinkedOpProd = await api.AddProductAsync("ruchnyi-instrument", "Непідключений ОП " + suffix, 150m, stock: 0);
            var opDraft = new StockOperationDraft(Guid.NewGuid(), "income", day, orgId, storeId, null, null, [new(unlinkedOpProd.Id, 5m, 90m)]);
            (await admin.PostAsJsonAsync(Root + "/stock-operations", opDraft, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            var opState = await admin.ReadAsync<StockOperationState>(Root + "/stock-operations/" + opDraft.Id);
            opState.Lines.Single().UnlinkedFromShop.ShouldBeTrue();
            (await admin.PostAsJsonAsync(Root + "/stock-operations/" + opDraft.Id + "/post", new PostStockOperation(opState.Revision, LinkUnlinkedToShop: true), Ct))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            var linkedAfterOp = await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == unlinkedOpProd.Id, Ct));
            (linkedAfterOp.WarehouseOrgId, linkedAfterOp.WarehouseStoreId, linkedAfterOp.Quantity).ShouldBe((orgId, storeId, 5m));
            (await admin.PostAsJsonAsync(Root + "/stock-operations/" + opDraft.Id + "/post", new PostStockOperation(opState.Revision, true), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PostAsJsonAsync(Root + "/stock-operations/" + opDraft.Id + "/post", new PostStockOperation(opState.Revision, false), Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            // 3. Initialize warehouse from catalog migrates unlinked positive stock into openings + links to storefront.
            var catalogOnly = await api.AddProductAsync("ruchnyi-instrument", "Залишок каталогу " + suffix, 200m, stock: 7);
            var initResult = await (await admin.PostAsJsonAsync(Root + "/warehouse/initialize-from-catalog",
                new InitializeWarehouseRequest(orgId, storeId, day, "Перенесення " + suffix, IncludeZeroStock: false, SetAsDefault: true), Ct))
                .ReadAsync<PoliValko.Catalog.Contracts.CatalogWarehouseInitResult>();
            initResult.Initialized.ShouldBeGreaterThanOrEqualTo(1);
            var migrated = await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == catalogOnly.Id, Ct));
            (migrated.WarehouseOrgId, migrated.WarehouseStoreId, migrated.Quantity).ShouldBe((orgId, storeId, 7m));
            var whQty = await api.WithDbAsync(db => db.Database.SqlQuery<decimal>($"""
                SELECT quantity AS "Value" FROM accounting.warehouse_stock
                WHERE org_id = {orgId} AND store_id = {storeId} AND product_id = {catalogOnly.Id}
                """).SingleAsync(Ct));
            whQty.ShouldBe(7m);
        }
        finally
        {
            await admin.PutAsJsonAsync(Root + "/warehouse/default-shop-source", new SetDefaultWarehouseRequest(null, null), Ct);
        }
    }

    [Fact]
    public async Task Money_accounts_ledger_invoice_payments_and_settlement_offsets_work_end_to_end()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("ФОП Каса " + suffix), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest("Склад Каса " + suffix), Ct)).ReadAsync<RegisterReference>();
        var orgId = Guid.Parse(org.Id);
        var storeId = Guid.Parse(store.Id);
        var partner = new NewPartner(Guid.NewGuid(), "Контрагент Каса " + suffix, "juridical");
        (await admin.PostAsJsonAsync(Root + "/partners", partner, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var prod = await api.AddProductAsync("ruchnyi-instrument", "Товар Каса " + suffix, 150m, stock: 20);
        var day = new DateOnly(2026, 11, 20);

        // 1. Create bank account (1000.00) and cashbox (500.00).
        var bank = await (await admin.PostAsJsonAsync(Root + "/accounts",
            new CreateMoneyAccountRequest(orgId, "ПриватБанк " + suffix, "bank", "UA213223130000026007233566001", 1000.00m, day), Ct))
            .ReadAsync<MoneyAccountRow>();
        var cash = await (await admin.PostAsJsonAsync(Root + "/accounts",
            new CreateMoneyAccountRequest(orgId, "Каса " + suffix, "cash", null, 500.00m, day), Ct))
            .ReadAsync<MoneyAccountRow>();
        bank.Balance.ShouldBe("1000.00");
        cash.Balance.ShouldBe("500.00");

        // 1b. Updating opening balance and opening day works before transactions exist.
        var editedCash = await (await admin.PutAsJsonAsync(Root + "/accounts/" + cash.Id,
            new UpdateMoneyAccountRequest(cash.Title, null, false, 600.00m, day.AddDays(-1)), Ct))
            .ReadAsync<MoneyAccountRow>();
        editedCash.OpeningBalance.ShouldBe("600.00");
        editedCash.OpeningDay.ShouldBe(day.AddDays(-1));
        editedCash.Balance.ShouldBe("600.00");
        await (await admin.PutAsJsonAsync(Root + "/accounts/" + cash.Id,
            new UpdateMoneyAccountRequest(cash.Title, null, false, 500.00m, day), Ct))
            .ReadAsync<MoneyAccountRow>();

        // 2. Manual expense from cashbox (-150.00) and transfer cash -> bank (200.00).
        var expenseId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/money-transactions",
            new CreateMoneyTransactionRequest(expenseId, cash.Id, day.AddDays(1), "expense", 150.00m, "Доставка", "КВ-1", "Тест"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var transferId = Guid.NewGuid();
        var transfer = new CreateMoneyTransferRequest(transferId, cash.Id, bank.Id, day.AddDays(1), 200.00m, "ІНК-1", "Запечатано");
        var otherOrgAccount = await TestMoneyAccounts.CreateAsync(admin);
        (await admin.PostAsJsonAsync(Root + "/money-transfers", transfer with { ToAccountId = otherOrgAccount }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(Root + "/money-transfers", transfer, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(Root + "/money-transfers", transfer, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var revised in new[] { transfer with { Amount = 201 }, transfer with { Reference = "ІНК-2" },
            transfer with { Note = null }, transfer with { Day = day }, transfer with { FromAccountId = bank.Id, ToAccountId = cash.Id } })
            (await admin.PostAsJsonAsync(Root + "/money-transfers", revised, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var accountsAfterOps = await admin.ReadAsync<List<MoneyAccountRow>>(Root + "/accounts?org=" + orgId);
        accountsAfterOps.Single(a => a.Id == bank.Id).Balance.ShouldBe("1200.00");
        accountsAfterOps.Single(a => a.Id == cash.Id).Balance.ShouldBe("150.00");

        // Opening day cannot be moved past an existing transaction (409).
        (await admin.PutAsJsonAsync(Root + "/accounts/" + cash.Id,
            new UpdateMoneyAccountRequest(cash.Title, null, false, 500.00m, day.AddDays(2)), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // 3. Post incoming invoice (300.00) and outgoing invoice (450.00) for the same partner & org.
        var inDraft = new NewDraft(Guid.NewGuid(), partner.Id, "in", "IN-M-" + suffix, day.AddDays(1), org.Id, store.Id, [new(prod.Id, 10m, 30m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", inDraft, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var inState = await admin.ReadAsync<InvoiceState>(Root + "/documents/" + inDraft.Id + "/operations");
        (await admin.PostAsJsonAsync(Root + "/documents/" + inDraft.Id + "/post", new PostInvoice(inState.Revision), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var outDraft = new NewDraft(Guid.NewGuid(), partner.Id, "out", "OUT-M-" + suffix, day.AddDays(2), org.Id, store.Id, [new(prod.Id, 3m, 150m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", outDraft, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var outState = await admin.ReadAsync<InvoiceState>(Root + "/documents/" + outDraft.Id + "/operations");
        (await admin.PostAsJsonAsync(Root + "/documents/" + outDraft.Id + "/post", new PostInvoice(outState.Revision), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // 4. Pay outgoing invoice (250.00) into bank account -> bank becomes 1450.00.
        var payId = Guid.NewGuid();
        var originalPayment = new InvoicePayment(payId, day.AddDays(2), 250.00m, "bank", "", "ПП-1", bank.Id);
        var paymentUrl = Root + "/documents/" + outDraft.Id + "/payments";
        (await admin.PostAsJsonAsync(paymentUrl, originalPayment, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var accountsAfterPay = await admin.ReadAsync<List<MoneyAccountRow>>(Root + "/accounts?org=" + orgId);
        accountsAfterPay.Single(a => a.Id == bank.Id).Balance.ShouldBe("1450.00");

        // Direct deletion of invoice-linked money transaction is blocked (409).
        var txPage = await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>(Root + "/money-transactions?accountId=" + bank.Id);
        var linkedTx = txPage.Items.Single(t => t.InvoicePaymentId == payId);
        linkedTx.CanDelete.ShouldBeFalse();
        (await admin.DeleteAsync(Root + "/money-transactions/" + linkedTx.Id, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Reversing the invoice payment cascades deletion to money_transactions -> bank reverts to 1200.00.
        (await admin.DeleteAsync(Root + "/payments/" + payId, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(paymentUrl, originalPayment, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.ReadAsync<List<MoneyAccountRow>>(Root + "/accounts?org=" + orgId))
            .Single(a => a.Id == bank.Id).Balance.ShouldBe("1200.00");

        // Re-record partial payment 150.00 into bank -> out due = 300.00, bank = 1350.00.
        var pay2Id = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/documents/" + outDraft.Id + "/payments",
            new InvoicePayment(pay2Id, day.AddDays(2), 150.00m, "bank", bank.Title, "ПП-2", bank.Id), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // 5. Settlement offset: offset 200.00 between out (due 300) and in (due 300).
        var offsetsBefore = await admin.ReadAsync<PartnerOffsetsState>(Root + "/partners/" + partner.Id + "/offsets");
        offsetsBefore.Receivables.ShouldContain(r => r.Id == outDraft.Id && r.Due == "300.00");
        offsetsBefore.Payables.ShouldContain(p => p.Id == inDraft.Id && p.Due == "300.00");

        var offsetId = Guid.NewGuid();
        var offset = new CreateSettlementOffsetRequest(offsetId, orgId, day.AddDays(3), 200.00m, "document", outDraft.Id, "document", inDraft.Id, "Акт звірки");
        var offsetUrl = Root + "/partners/" + partner.Id + "/offsets";
        (await admin.PostAsJsonAsync(offsetUrl, offset, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(offsetUrl, offset, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(offsetUrl, offset with { Note = "Інший акт" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var outAfterOffset = await admin.ReadAsync<InvoiceState>(Root + "/documents/" + outDraft.Id + "/operations");
        outAfterOffset.Paid.ShouldBe("350.00");
        outAfterOffset.Due.ShouldBe("100.00");
        outAfterOffset.OffsetTotal.ShouldBe("200.00");

        var inAfterOffset = await admin.ReadAsync<InvoiceState>(Root + "/documents/" + inDraft.Id + "/operations");
        inAfterOffset.Paid.ShouldBe("200.00");
        inAfterOffset.Due.ShouldBe("100.00");

        // Unpost is blocked while settlement offset exists.
        (await admin.PostAsync(Root + "/documents/" + inDraft.Id + "/unpost", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Reverse offset -> balances restore cleanly.
        (await admin.DeleteAsync(Root + "/offsets/" + offsetId, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(offsetUrl, offset, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var inAfterUndo = await admin.ReadAsync<InvoiceState>(Root + "/documents/" + inDraft.Id + "/operations");
        inAfterUndo.Due.ShouldBe("300.00");

        // 6. Reverse transfer leg -> removes both legs, restoring cash (+200) and bank (-200).
        var transferTx = (await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>(Root + "/money-transactions?accountId=" + cash.Id))
            .Items.Single(t => t.TransferPairId == transferId);
        (await admin.DeleteAsync(Root + "/money-transactions/" + transferTx.Id, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(Root + "/money-transfers", transfer, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var finalAccounts = await admin.ReadAsync<List<MoneyAccountRow>>(Root + "/accounts?org=" + orgId);
        finalAccounts.Single(a => a.Id == bank.Id).Balance.ShouldBe("1150.00");
        finalAccounts.Single(a => a.Id == cash.Id).Balance.ShouldBe("350.00");
    }

    [Fact]
    public async Task Accounting_products_lookup_matches_exact_barcode_sku_and_returns_latest_purchase_price()
    {
        using var admin = await Staff.AdminAsync(api);
        using var ordersOnly = await TestRoles.LoginWithPermissionsAsync(
            api, admin, PoliValko.Infrastructure.Security.Permissions.PermissionKeys.OrdersView);
        (await ordersOnly.GetAsync(Root + "/products?search=test", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var barcode = $"482999{suffix[..7]}";
        var product = await api.AddProductAsync("ruchnyi-instrument", $"Муфта сканер {suffix}", 145.50m, stock: 5);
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

        // 1. Exact barcode match before any posted incoming invoice returns retailPrice and null lastPurchasePrice.
        var beforePost = await admin.ReadAsync<List<AccountingProductLookupDto>>(
            Root + "/products?search=" + Uri.EscapeDataString(barcode));
        var first = beforePost.ShouldHaveSingleItem();
        first.Id.ShouldBe(product.Id);
        first.ExactMatch.ShouldBeTrue();
        first.Barcode.ShouldBe(barcode);
        first.RetailPrice.ShouldBe(145.50m);
        first.LastPurchasePrice.ShouldBeNull();

        // 2. Draft incoming invoice is ignored; posted incoming invoices update lastPurchasePrice by latest day.
        var partner = new NewPartner(Guid.NewGuid(), "Постачальник сканер " + suffix, "juridical");
        (await admin.PostAsJsonAsync(Root + "/partners", partner, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("Орг сканер " + suffix), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest("Склад сканер " + suffix), Ct)).ReadAsync<RegisterReference>();

        var day1 = new DateOnly(2026, 11, 10);
        var unpostedDraft = new NewDraft(Guid.NewGuid(), partner.Id, "in", "DRAFT-SC-" + suffix, day1.AddDays(5),
            org.Id, store.Id, [new(product.Id, 2m, 99.99m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", unpostedDraft, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var stillNull = await admin.ReadAsync<List<AccountingProductLookupDto>>(
            Root + "/products?search=" + Uri.EscapeDataString(barcode));
        stillNull.Single().LastPurchasePrice.ShouldBeNull();

        var inv1 = new NewDraft(Guid.NewGuid(), partner.Id, "in", "IN1-SC-" + suffix, day1,
            org.Id, store.Id, [new(product.Id, 4m, 60.00m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", inv1, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var state1 = await admin.ReadAsync<InvoiceState>(Root + "/documents/" + inv1.Id + "/operations");
        (await admin.PostAsJsonAsync(Root + "/documents/" + inv1.Id + "/post", new PostInvoice(state1.Revision), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var inv2 = new NewDraft(Guid.NewGuid(), partner.Id, "in", "IN2-SC-" + suffix, day1.AddDays(2),
            org.Id, store.Id, [new(product.Id, 3m, 72.50m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", inv2, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var state2 = await admin.ReadAsync<InvoiceState>(Root + "/documents/" + inv2.Id + "/operations");
        (await admin.PostAsJsonAsync(Root + "/documents/" + inv2.Id + "/post", new PostInvoice(state2.Revision), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Exact barcode match returns latest posted incoming unit price (72.50).
        var afterPost = await admin.ReadAsync<List<AccountingProductLookupDto>>(
            Root + "/products?search=" + Uri.EscapeDataString(barcode));
        var matchedByBarcode = afterPost.ShouldHaveSingleItem();
        matchedByBarcode.ExactMatch.ShouldBeTrue();
        matchedByBarcode.LastPurchasePrice.ShouldBe(72.50m);
        matchedByBarcode.RetailPrice.ShouldBe(145.50m);

        // Exact SKU match also returns exactMatch = true and latest purchase price.
        var bySku = await admin.ReadAsync<List<AccountingProductLookupDto>>(
            Root + "/products?search=" + Uri.EscapeDataString(product.Sku));
        var matchedBySku = bySku.Single(x => x.Id == product.Id);
        matchedBySku.ExactMatch.ShouldBeTrue();
        matchedBySku.LastPurchasePrice.ShouldBe(72.50m);

        // Batch lookup by ids returns pricing metadata.
        var byIds = await admin.ReadAsync<List<AccountingProductLookupDto>>(
            Root + "/products?ids=" + product.Id);
        var matchedById = byIds.ShouldHaveSingleItem();
        matchedById.LastPurchasePrice.ShouldBe(72.50m);
        matchedById.RetailPrice.ShouldBe(145.50m);

        // Unknown barcode returns empty list; invalid ids returns 400.
        var notFound = await admin.ReadAsync<List<AccountingProductLookupDto>>(
            Root + "/products?search=NO-SUCH-BARCODE-" + suffix);
        notFound.ShouldBeEmpty();
        (await admin.GetAsync(Root + "/products?ids=not-a-guid", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Warehouse_balances_return_images_suppliers_sorting_and_grouping()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("Орг склад " + suffix), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root + "/references/stores",
            new ReferenceRequest("Склад тест " + suffix), Ct)).ReadAsync<RegisterReference>();

        var supAlpha = new NewPartner(Guid.NewGuid(), "Альфа Постач " + suffix, "juridical");
        var supBeta = new NewPartner(Guid.NewGuid(), "Бета Постач " + suffix, "juridical");
        (await admin.PostAsJsonAsync(Root + "/partners", supAlpha, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(Root + "/partners", supBeta, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var p1 = await api.AddProductAsync("ruchnyi-instrument", $"А-Товар {suffix}", 100m, stock: 0);
        var p2 = await api.AddProductAsync("ruchnyi-instrument", $"Б-Товар {suffix}", 200m, stock: 0);
        var p3 = await api.AddProductAsync("ruchnyi-instrument", $"В-Товар {suffix}", 300m, stock: 0);

        const string imageUrl = "https://cdn.example.test/products/p1-thumb.webp";
        await api.WithDbAsync(async db =>
        {
            db.Set<ProductImage>().Add(new ProductImage
            {
                Id = Guid.NewGuid(),
                ProductId = p1.Id,
                Url = imageUrl,
                Alt = "p1",
                SortOrder = 0,
            });
            await db.SaveChangesAsync(Ct);
            return true;
        });

        var day = new DateOnly(2026, 11, 15);
        // p1 from Beta (qty 2), p2 from Alpha (qty 10), p3 zero opening with no supplier.
        var inBeta = new NewDraft(Guid.NewGuid(), supBeta.Id, "in", "WH-B-" + suffix, day,
            org.Id, store.Id, [new(p1.Id, 2m, 50m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", inBeta, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var revB = (await admin.ReadAsync<InvoiceState>(Root + "/documents/" + inBeta.Id + "/operations")).Revision;
        (await admin.PostAsJsonAsync(Root + "/documents/" + inBeta.Id + "/post", new PostInvoice(revB), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var inAlpha = new NewDraft(Guid.NewGuid(), supAlpha.Id, "in", "WH-A-" + suffix, day,
            org.Id, store.Id, [new(p2.Id, 10m, 80m)]);
        (await admin.PostAsJsonAsync(Root + "/drafts", inAlpha, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var revA = (await admin.ReadAsync<InvoiceState>(Root + "/documents/" + inAlpha.Id + "/operations")).Revision;
        (await admin.PostAsJsonAsync(Root + "/documents/" + inAlpha.Id + "/post", new PostInvoice(revA), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var openingZero = new StockOpening(Guid.NewGuid(), Guid.Parse(org.Id), Guid.Parse(store.Id), p3.Id, 0m, day, "inv-" + suffix);
        (await admin.PostAsJsonAsync(Root + "/warehouse/openings", openingZero, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // 1. Default response resolves imageUrl and supplier metadata.
        var all = await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root + "/warehouse?store=" + store.Id);
        all.Total.ShouldBe(3);
        var row1 = all.Items.Single(x => x.ProductId == p1.Id);
        row1.ImageUrl.ShouldBe(imageUrl);
        row1.SupplierId.ShouldBe(supBeta.Id);
        row1.Supplier.ShouldBe(supBeta.Title);
        var row2 = all.Items.Single(x => x.ProductId == p2.Id);
        row2.ImageUrl.ShouldBeNull();
        row2.SupplierId.ShouldBe(supAlpha.Id);
        var row3 = all.Items.Single(x => x.ProductId == p3.Id);
        row3.SupplierId.ShouldBeNull();
        row3.Supplier.ShouldBeNull();

        // 2. Sorting by quantity descending & ascending.
        var byQtyDesc = await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root + "/warehouse?store=" + store.Id + "&sort=qty_desc");
        byQtyDesc.Items.Select(x => x.ProductId).ToArray().ShouldBe([p2.Id, p1.Id, p3.Id]);
        var byQtyAsc = await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root + "/warehouse?store=" + store.Id + "&sort=qty_asc");
        byQtyAsc.Items.Select(x => x.ProductId).ToArray().ShouldBe([p3.Id, p1.Id, p2.Id]);

        // 3. Grouping by supplier orders known suppliers alphabetically and puts "no supplier" last.
        var grouped = await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root + "/warehouse?store=" + store.Id + "&groupBy=supplier");
        grouped.Items.Select(x => x.ProductId).ToArray().ShouldBe([p2.Id, p1.Id, p3.Id]);

        async Task<(RegisterPage<WarehouseBalance> Page, int Commands)> ReadPage(string filters)
        {
            var key = Guid.NewGuid().ToString("N");
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{Root}/warehouse?store={store.Id}&pageSize=2{filters}");
            request.Headers.Add(SqlCommandCounter.Header, key);
            request.Headers.Add(SqlCommandCounter.FilterHeader, "accounting.warehouse_stock");
            using var response = await admin.SendAsync(request, Ct);
            return (await response.ReadAsync<RegisterPage<WarehouseBalance>>(), SqlCommandCounter.Of(key));
        }

        var first = await ReadPage("&groupBy=supplier");
        first.Commands.ShouldBe(1);
        first.Page.Total.ShouldBe(3);
        first.Page.Items.ShouldBe(grouped.Items.Take(2).ToList());
        var last = await ReadPage("&groupBy=supplier&page=2");
        last.Commands.ShouldBe(1);
        last.Page.Total.ShouldBe(3);
        last.Page.Items.ShouldHaveSingleItem().ProductId.ShouldBe(p3.Id);
        var beyond = await ReadPage("&groupBy=supplier&page=3");
        beyond.Commands.ShouldBe(2);
        beyond.Page.Total.ShouldBe(3);
        beyond.Page.Items.ShouldBeEmpty();
        var searched = await ReadPage("&q=" + Uri.EscapeDataString("Товар") + "&supplier=" + supBeta.Id);
        searched.Commands.ShouldBe(1);
        searched.Page.Total.ShouldBe(1);
        searched.Page.Items.ShouldHaveSingleItem().ShouldBe(row1);
        var absent = await ReadPage("&supplier=" + Guid.NewGuid());
        absent.Commands.ShouldBe(1);
        absent.Page.Total.ShouldBe(0);
        absent.Page.Items.ShouldBeEmpty();

        // 4. Filtering by supplier, "none", and stock availability.
        var onlyAlpha = await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root + "/warehouse?store=" + store.Id + "&supplier=" + supAlpha.Id);
        onlyAlpha.Items.ShouldHaveSingleItem().ProductId.ShouldBe(p2.Id);
        var noSupplier = await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root + "/warehouse?store=" + store.Id + "&supplier=none");
        noSupplier.Items.ShouldHaveSingleItem().ProductId.ShouldBe(p3.Id);
        var inStock = await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root + "/warehouse?store=" + store.Id + "&stock=in_stock");
        inStock.Total.ShouldBe(2);
        var zeroStock = await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root + "/warehouse?store=" + store.Id + "&stock=zero");
        zeroStock.Items.ShouldHaveSingleItem().ProductId.ShouldBe(p3.Id);

        // 5. Suppliers endpoint returns counts for the store including "Без постачальника".
        var suppliers = await admin.ReadAsync<List<WarehouseSupplierOption>>(Root + "/warehouse/suppliers?store=" + store.Id);
        suppliers.Count.ShouldBe(3);
        suppliers[0].Id.ShouldBe(supAlpha.Id);
        suppliers[0].ProductCount.ShouldBe(1);
        suppliers[1].Id.ShouldBe(supBeta.Id);
        suppliers[1].ProductCount.ShouldBe(1);
        suppliers[2].Id.ShouldBeNull();
        suppliers[2].Title.ShouldBe("Без постачальника");
        suppliers[2].ProductCount.ShouldBe(1);

        // 6. Invalid query values return 400.
        (await admin.GetAsync(Root + "/warehouse?sort=bogus", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.GetAsync(Root + "/warehouse?stock=bogus", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.GetAsync(Root + "/warehouse?groupBy=bogus", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.GetAsync(Root + "/warehouse?supplier=not-a-guid", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
