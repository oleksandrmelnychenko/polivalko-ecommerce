using System.Net;
using System.Net.Http.Json;
using PoliValko.Console.Features.Accounting;

namespace PoliValko.IntegrationTests;

public sealed class SupplierReturnSettlementTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/accounting";
    private static readonly DateOnly Day = new(2026,11,20);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private sealed record Books(Guid Org, string Store, Guid Partner, Guid Product, Guid Bank);

    private async Task<Books> OpenBooks(HttpClient admin)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var org = await (await admin.PostAsJsonAsync(Root+"/references/organizations",new ReferenceRequest("Org "+suffix),Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(Root+"/references/stores",new ReferenceRequest("Store "+suffix),Ct)).ReadAsync<RegisterReference>();
        var partner = await (await admin.PostAsJsonAsync(Root+"/partners",new NewPartner(Guid.NewGuid(),"Supplier "+suffix,"juridical"),Ct)).ReadAsync<Guid>();
        var product = await api.AddProductAsync("ruchnyi-instrument","Повернення "+suffix,1m,stock:0);
        return new(Guid.Parse(org.Id),store.Id,partner,product.Id,await TestMoneyAccounts.CreateAsync(admin,"bank",org.Id));
    }

    private static async Task<Guid> Receive(HttpClient admin, Books books, decimal quantity, decimal price)
    {
        var id=Guid.NewGuid();
        var draft=new NewDraft(id,books.Partner,"in","R-"+id.ToString("N"),Day,books.Org.ToString(),books.Store,[new(books.Product,quantity,price)]);
        await (await admin.PostAsJsonAsync(Root+"/drafts",draft,Ct)).ReadAsync<Guid>();
        var state=await Operations(admin,id);
        return await (await admin.PostAsJsonAsync(Root+"/documents/"+id+"/post",new PostInvoice(state.Revision),Ct)).ReadAsync<Guid>();
    }

    private static async Task<SupplierReturnState> DraftReturn(HttpClient admin, Guid receipt, decimal quantity)
    {
        var draft=new SupplierReturnDraft(Guid.NewGuid(),receipt,Day.AddDays(1),"Повернено постачальнику",[new(1,quantity)]);
        var id=await (await admin.PostAsJsonAsync(Root+"/supplier-returns",draft,Ct)).ReadAsync<Guid>();
        return await admin.ReadAsync<SupplierReturnState>(Root+"/supplier-returns/"+id);
    }

    private static Task<HttpResponseMessage> Post(HttpClient admin, SupplierReturnState draft) =>
        admin.PostAsJsonAsync(Root+"/supplier-returns/"+draft.Id+"/post",new SupplierReturnConfirmation(draft.Revision),Ct);

    private static Task<HttpResponseMessage> Reverse(HttpClient admin, Guid id) =>
        admin.PostAsync(Root+"/supplier-returns/"+id+"/unpost",null,Ct);

    private static Task<InvoiceState> Operations(HttpClient admin, Guid id) =>
        admin.ReadAsync<InvoiceState>(Root+"/documents/"+id+"/operations");

    private static Task<HttpResponseMessage> Pay(HttpClient admin, Guid documentId, Books books, decimal amount) =>
        admin.PostAsJsonAsync(Root+"/documents/"+documentId+"/payments",
            new InvoicePayment(Guid.NewGuid(),Day.AddDays(2),amount,"bank","","Платіж",books.Bank),Ct);

    [Fact]
    public async Task Return_offsets_only_open_purchase_debt_and_refunds_and_manual_offsets_block_reversal()
    {
        using var admin=await Staff.AdminAsync(api);
        var books=await OpenBooks(admin);
        var receipt=await Receive(admin,books,10,10);
        var other=await Receive(admin,books,4,10);
        await (await Pay(admin,receipt,books,73.14m)).ReadAsync<Guid>();
        var draft=await DraftReturn(admin,receipt,6);
        await (await Post(admin,draft)).ReadAsync<Guid>();
        await (await Post(admin,draft)).ReadAsync<Guid>();

        var offsetUrl=Root+"/partners/"+books.Partner+"/offsets";
        var offsets=await admin.ReadAsync<PartnerOffsetsState>(offsetUrl);
        var automatic=offsets.Offsets.Single();
        automatic.IsAutomatic.ShouldBeTrue();
        automatic.Amount.ShouldBe("26.86");
        offsets.Receivables.Single(r=>r.Id==draft.Id).Due.ShouldBe("33.14");
        (await Operations(admin,receipt)).Due.ShouldBe("0.00");
        (await Operations(admin,draft.Id)).AutomaticOffsetTotal.ShouldBe("26.86");
        (await admin.DeleteAsync(Root+"/offsets/"+automatic.Id,Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsync(Root+"/documents/"+receipt+"/unpost",null,Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var money=await (await Pay(admin,draft.Id,books,8.12m)).ReadAsync<Guid>();
        var manual=new CreateSettlementOffsetRequest(Guid.NewGuid(),books.Org,Day.AddDays(2),9.19m,"document",draft.Id,"document",other,"Чергове постачання");
        await (await admin.PostAsJsonAsync(offsetUrl,manual,Ct)).ReadAsync<Guid>();
        var state=await Operations(admin,draft.Id);
        state.Due.ShouldBe("15.83");
        state.OffsetTotal.ShouldBe("36.05");
        state.Payments.Single().Id.ShouldBe(money);
        (await Operations(admin,other)).Due.ShouldBe("30.81");
        var ledger=(await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>(Root+"/money-transactions?accountId="+books.Bank)).Items;
        ledger.Count.ShouldBe(2);
        ledger.Single(t=>t.InvoicePaymentId==money).Amount.ShouldBe("8.12");
        ledger.Single(t=>t.InvoicePaymentId==money).Category.ShouldBe("Повернення коштів від постачальника");
        (await Reverse(admin,draft.Id)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        await (await admin.DeleteAsync(Root+"/payments/"+money,Ct)).ReadAsync<Guid>();
        (await Reverse(admin,draft.Id)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await (await admin.DeleteAsync(Root+"/offsets/"+manual.Id,Ct)).ReadAsync<Guid>();
        await (await Reverse(admin,draft.Id)).ReadAsync<Guid>();
        await (await Reverse(admin,draft.Id)).ReadAsync<Guid>();
        (await Operations(admin,draft.Id)).Status.ShouldBe("cancelled");
        var staleOffset = manual with { Id = Guid.NewGuid() };
        var rejectedOffset = await admin.PostAsJsonAsync(offsetUrl,staleOffset,Ct);
        rejectedOffset.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await rejectedOffset.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(Ct))!.Detail.ShouldNotBeNull().ShouldContain("сторновано");
        var missingOffset = staleOffset with { ReceivableId = Guid.NewGuid() };
        (await admin.PostAsJsonAsync(offsetUrl,missingOffset,Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var rejectedPayment = await Pay(admin,draft.Id,books,1m);
        rejectedPayment.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await rejectedPayment.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(Ct))!.Detail.ShouldNotBeNull().ShouldContain("сторновано");
        (await Operations(admin,receipt)).Due.ShouldBe("26.86");
        (await Operations(admin,other)).Due.ShouldBe("40.00");
        (await admin.ReadAsync<PartnerOffsetsState>(offsetUrl)).Offsets.ShouldBeEmpty();
        (await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>(Root+"/money-transactions?accountId="+books.Bank)).Items.Single().Amount.ShouldBe("-73.14");
        (await admin.ReadAsync<List<PartnerPosition>>(Root+"/partners/"+books.Partner+"/positions")).Single().Payable.ShouldBe("66.86");
        (await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root+"/warehouse?store="+books.Store)).Items.Single().Quantity.ShouldBe(14m);
    }

    [Fact]
    public async Task Supplier_payment_and_dispatch_compete_for_the_same_receipt_balance()
    {
        using var admin=await Staff.AdminAsync(api);
        var books=await OpenBooks(admin);
        var receipt=await Receive(admin,books,10,10);
        var draft=await DraftReturn(admin,receipt,8);
        var results=await Task.WhenAll(Pay(admin,receipt,books,70m),Post(admin,draft));
        results[1].StatusCode.ShouldBe(HttpStatusCode.OK);
        var paid=results[0].StatusCode==HttpStatusCode.OK;
        if (!paid) results[0].StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var state=await Operations(admin,draft.Id);
        state.Due.ShouldBe(paid ? "50.00" : "0.00");
        state.AutomaticOffsetTotal.ShouldBe(paid ? "30.00" : "80.00");
        (await Operations(admin,receipt)).Due.ShouldBe(paid ? "0.00" : "20.00");
        var ledger=(await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>(Root+"/money-transactions?accountId="+books.Bank)).Items;
        if (paid) ledger.Single().Amount.ShouldBe("-70.00"); else ledger.ShouldBeEmpty();
    }

    [Fact]
    public async Task Reversing_the_original_payment_restores_its_payable_and_preserves_received_supplier_cash()
    {
        using var admin=await Staff.AdminAsync(api);
        var books=await OpenBooks(admin);
        var receipt=await Receive(admin,books,10,10);
        var sourcePayment=await (await Pay(admin,receipt,books,80m)).ReadAsync<Guid>();
        var draft=await DraftReturn(admin,receipt,6);
        await (await Post(admin,draft)).ReadAsync<Guid>();
        var incoming=await (await Pay(admin,draft.Id,books,15m)).ReadAsync<Guid>();
        await (await admin.DeleteAsync(Root+"/payments/"+sourcePayment,Ct)).ReadAsync<Guid>();
        var balances=(await admin.ReadAsync<List<PartnerPosition>>(Root+"/partners/"+books.Partner+"/positions")).Single();
        (balances.Receivable,balances.Payable).ShouldBe(("25.00","80.00"));
        var returnState=await Operations(admin,draft.Id);
        (returnState.AutomaticOffsetTotal,returnState.Due).ShouldBe(("20.00","25.00"));
        var journal=(await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>(Root+"/money-transactions?accountId="+books.Bank)).Items;
        journal.Single().InvoicePaymentId.ShouldBe(incoming);
        journal.Single().Amount.ShouldBe("15.00");

        var manual=new CreateSettlementOffsetRequest(Guid.NewGuid(),books.Org,Day.AddDays(3),25m,"document",draft.Id,"document",receipt,"Звірка після виправлення оплати");
        var offsetUrl=Root+"/partners/"+books.Partner+"/offsets";
        await (await admin.PostAsJsonAsync(offsetUrl,manual,Ct)).ReadAsync<Guid>();
        (await Operations(admin,draft.Id)).Due.ShouldBe("0.00");
        (await Operations(admin,receipt)).Due.ShouldBe("55.00");
        (await Pay(admin,draft.Id,books,0.01m)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(offsetUrl,manual with {Id=Guid.NewGuid(),Amount=0.01m},Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Reverse(admin,draft.Id)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Supplier_refund_and_unposting_the_return_have_one_winner()
    {
        using var admin=await Staff.AdminAsync(api);
        var books=await OpenBooks(admin);
        var receipt=await Receive(admin,books,5,10);
        await (await Pay(admin,receipt,books,50m)).ReadAsync<Guid>();
        var draft=await DraftReturn(admin,receipt,3);
        await (await Post(admin,draft)).ReadAsync<Guid>();
        var attempts=await Task.WhenAll(Pay(admin,draft.Id,books,8.17m),Reverse(admin,draft.Id));
        attempts.Count(x=>x.StatusCode==HttpStatusCode.OK).ShouldBe(1);
        attempts.Count(x=>x.StatusCode==HttpStatusCode.Conflict).ShouldBe(1);
        var paid=attempts[0].StatusCode==HttpStatusCode.OK;
        var state=await Operations(admin,draft.Id);
        state.Status.ShouldBe(paid ? "posted" : "cancelled");
        state.Due.ShouldBe(paid ? "21.83" : null);
        (await admin.ReadAsync<List<MoneyAccountRow>>(Root+"/accounts?org="+books.Org)).Single().Balance.ShouldBe(paid ? "-41.83" : "-50.00");
        (await admin.ReadAsync<RegisterPage<WarehouseBalance>>(Root+"/warehouse?store="+books.Store)).Items.Single().Quantity.ShouldBe(paid ? 2m : 5m);
    }

    [Fact]
    public async Task Cash_and_a_manual_offset_cannot_consume_the_same_supplier_credit_twice()
    {
        using var admin=await Staff.AdminAsync(api);
        var books=await OpenBooks(admin);
        var first=await Receive(admin,books,3,10);
        await (await Pay(admin,first,books,30m)).ReadAsync<Guid>();
        var next=await Receive(admin,books,2,10);
        var draft=await DraftReturn(admin,first,3);
        await (await Post(admin,draft)).ReadAsync<Guid>();
        var offset=new CreateSettlementOffsetRequest(Guid.NewGuid(),books.Org,Day.AddDays(2),19.10m,"document",draft.Id,"document",next,"Інша закупівля");
        var responses=await Task.WhenAll(Pay(admin,draft.Id,books,19.10m),
            admin.PostAsJsonAsync(Root+"/partners/"+books.Partner+"/offsets",offset,Ct));
        responses.Count(x=>x.StatusCode==HttpStatusCode.OK).ShouldBe(1);
        responses.Count(x=>x.StatusCode==HttpStatusCode.Conflict).ShouldBe(1);
        var paid=responses[0].StatusCode==HttpStatusCode.OK;
        (await Operations(admin,draft.Id)).Due.ShouldBe("10.90");
        (await Operations(admin,next)).Due.ShouldBe(paid ? "20.00" : "0.90");
        (await admin.ReadAsync<List<MoneyAccountRow>>(Root+"/accounts?org="+books.Org)).Single().Balance.ShouldBe(paid ? "-10.90" : "-30.00");
    }

    [Fact]
    public async Task Legal_receipt_above_one_trillion_supports_automatic_settlement_and_a_confirmed_refund()
    {
        using var admin=await Staff.AdminAsync(api);
        var books=await OpenBooks(admin);
        var receipt=await Receive(admin,books,100000m,10000000.01m);
        var unpaid=await DraftReturn(admin,receipt,100000m);
        await (await Post(admin,unpaid)).ReadAsync<Guid>();
        (await Operations(admin,unpaid.Id)).AutomaticOffsetTotal.ShouldBe("1000000001000.00");
        await (await Reverse(admin,unpaid.Id)).ReadAsync<Guid>();
        await (await Pay(admin,receipt,books,1000000001000m)).ReadAsync<Guid>();
        var paid=await DraftReturn(admin,receipt,100000m);
        await (await Post(admin,paid)).ReadAsync<Guid>();
        (await Operations(admin,paid.Id)).Due.ShouldBe("1000000001000.00");
        (await Operations(admin,paid.Id)).AutomaticOffsetTotal.ShouldBe("0.00");
        await (await Pay(admin,paid.Id,books,1000000001000m)).ReadAsync<Guid>();
        (await Operations(admin,paid.Id)).Due.ShouldBe("0.00");
        (await admin.ReadAsync<List<MoneyAccountRow>>(Root+"/accounts?org="+books.Org)).Single().Balance.ShouldBe("0.00");
    }
}
