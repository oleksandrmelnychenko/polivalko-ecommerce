using System.Net;
using System.Net.Http.Json;
using PoliValko.Console.Features.Accounting;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Console.Orders;

namespace PoliValko.IntegrationTests;

public sealed class TaxIncomeRegisterTests(ApiFactory api)
{
    [Fact]
    public async Task Partial_payment_refund_and_own_transfer_are_recognized_once_in_the_correct_month()
    {
        var ct = TestContext.Current.CancellationToken;
        const string root = "/api/v1/console/accounting";
        using var admin = await Staff.AdminAsync(api);
        var org = await (await admin.PostAsJsonAsync(root + "/references/organizations",
            new ReferenceRequest("Дохід " + Guid.NewGuid()), ct)).ReadAsync<RegisterReference>();
        var orgId = Guid.Parse(org.Id);
        var day = new DateOnly(2027,1,1);
        var orgPath = root + "/organizations/" + org.Id;
        (await admin.PutAsJsonAsync(orgPath + "/tax-profiles/" + Guid.NewGuid(),
            new SaveOrganizationTaxProfile(day,"UA","ФОП","Єдиний податок, група 3","unregistered",null),ct)).EnsureSuccessStatusCode();
        var account = new CreateMoneyAccountRequest(orgId,"Банк","bank",null,0,day);
        var bank = await (await admin.PostAsJsonAsync(root + "/accounts",account,ct)).ReadAsync<MoneyAccountRow>();
        var cash = await (await admin.PostAsJsonAsync(root + "/accounts",account with {Title="Каса",Kind="cash"},ct)).ReadAsync<MoneyAccountRow>();
        var product = await api.AddProductAsync("ruchnyi-instrument","Перевірка доходу",100m,stock:5);
        var order = await (await admin.PostWithKeyAsync("/api/v1/console/orders",
            new ConsoleCreateOrderRequest([new CartLineRequest(product.Id,3)],"Тест Реєстру",CheckoutApiTests.UniquePhone(),null,
                new DeliveryRequest("pickup",null,null),"bank_transfer"))).ReadAsync<ConsoleOrderDto>(HttpStatusCode.Created);
        var orders = "/api/v1/console/orders/" + order.Number;
        var payment = new RecordOrderManualPaymentRequest(Guid.NewGuid(),day.AddDays(12),180m,"bank",bank.Id,null,"Виписка №1",orgId);
        for (var attempt=0; attempt<2; attempt++)
            (await admin.PostAsJsonAsync(orders + "/manual-payments",payment,ct)).EnsureSuccessStatusCode();
        var refund = new CreateRefundRequest([new RefundLineRequest(product.Id,1)],"Повернення передоплати",false,bank.Id,day.AddMonths(1));
        (await admin.PostWithKeyAsync(orders + "/refunds",refund with {PaymentDay=day})).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var transfer = new CreateMoneyTransferRequest(Guid.NewGuid(),bank.Id,cash.Id,day.AddDays(20),30m,"Власні кошти",null);
        (await admin.PostAsJsonAsync(root + "/money-transfers",transfer,ct)).EnsureSuccessStatusCode();
        var url = orgPath + "/tax-income?month=";
        var january = await admin.ReadAsync<TaxIncomeMonth>(url + "2027-01-01");
        january.Totals.ShouldBe(new TaxIncomeTotals("180.00","0","180.00",0,3));
        january.Lines.Count(r=>r.Treatment=="transfer").ShouldBe(2);

        var deposit = new CreateMoneyTransactionRequest(Guid.NewGuid(),bank.Id,day,"income",11.25m,null,"Виписка №2",null);
        (await admin.PostAsJsonAsync(root + "/money-transactions",deposit,ct)).EnsureSuccessStatusCode();
        (await admin.ReadAsync<TaxIncomeMonth>(url + "2027-01-01")).Totals.Pending.ShouldBe(1);
        var close = orgPath + "/tax-income/close?month=2027-01-01";
        (await admin.PostAsync(close,null,ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.ReadAsync<TaxIncomeMonth>(url + "2027-01-01")).Closure.ShouldBeNull();
        var review = new ReviewTaxIncome("excluded","Повторне відображення тієї самої оплати",null);
        var reviewUrl = orgPath + "/tax-income/" + deposit.Id + "/review";
        var revision = await (await admin.PutAsJsonAsync(reviewUrl,review,ct)).ReadAsync<Guid>();
        (await (await admin.PutAsJsonAsync(reviewUrl,review,ct)).ReadAsync<Guid>()).ShouldBe(revision);
        (await admin.PutAsJsonAsync(reviewUrl,review with {Treatment="receipt"},ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.ReadAsync<TaxIncomeMonth>(url + "2027-01-01")).Totals.ShouldBe(new TaxIncomeTotals("180.00","0","180.00",0,4));
        var closed = await (await admin.PostAsync(close,null,ct)).ReadAsync<TaxMonthClosure>();
        (await (await admin.PostAsync(close,null,ct)).ReadAsync<TaxMonthClosure>()).ShouldBe(closed);
        var archive = await admin.GetStringAsync(url + "2027-01-01",ct);
        (await admin.DeleteAsync(orders + "/manual-payments/" + payment.Id,ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(orders + "/manual-payments",payment with { Id=Guid.NewGuid(),Amount=1 },ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(orders + "/manual-payments",payment,ct)).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync(reviewUrl,review with { Treatment="receipt", ExpectedRevision=revision },ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var nextProfile = new SaveOrganizationTaxProfile(day.AddDays(10),"UA","ФОП","Єдиний податок, група 2","unknown",null);
        (await admin.PutAsJsonAsync(orgPath + "/tax-profiles/" + Guid.NewGuid(),nextProfile,ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PutAsJsonAsync(orgPath + "/tax-profiles/" + Guid.NewGuid(),nextProfile with { EffectiveFrom=day.AddMonths(1) },ct)).EnsureSuccessStatusCode();
        (await admin.PostWithKeyAsync(orders + "/refunds",refund)).EnsureSuccessStatusCode();
        var february = await admin.ReadAsync<TaxIncomeMonth>(url + "2027-02-01");
        february.Closure.ShouldBeNull();
        february.Totals.ShouldBe(new TaxIncomeTotals("0","100.00","-100.00",0,1));
        february.Lines.Single().OrderNumber.ShouldBe(order.Number);
        (await admin.GetStringAsync(url + "2027-01-01",ct)).ShouldBe(archive);
    }
}
