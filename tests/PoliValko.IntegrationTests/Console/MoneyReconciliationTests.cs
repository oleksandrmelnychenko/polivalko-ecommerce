using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Accounting;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Ordering.Features.Console.Orders;

namespace PoliValko.IntegrationTests;

public sealed class MoneyReconciliationTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/accounting";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Legacy_receipt_and_refund_are_allocated_once_without_changing_the_source_amounts()
    {
        using var admin = await Staff.AdminAsync(api);
        var account = await TestMoneyAccounts.CreateAsync(admin);
        var bank = await TestMoneyAccounts.CreateAsync(admin,"bank");
        var item = await api.AddProductAsync("ruchnyi-instrument", "Архівний платіж", 10m, stock: 5);
        var order = await TestOrders.PlaceAsync(api,item.Id,2,10m,CheckoutApiTests.UniquePhone());
        var receipt = Guid.NewGuid();
        var refund = Guid.NewGuid();
        await api.WithDbAsync(async db => await db.Database.ExecuteSqlAsync($"""
            INSERT INTO ordering.order_manual_payments(id,order_id,day,amount,method,account_title,reference,recorded_by)
            SELECT {receipt},id,'2026-11-21',20,'cash','Стара каса','Архів 21','Тест' FROM ordering.orders WHERE number={order.Number};
            INSERT INTO ordering.order_refunds(id,order_id,method,status,amount,reason,requested_by,return_to_stock,created_at,completed_at)
            SELECT {refund},id,'Manual','Succeeded',10,'Архів повернення','Тест',false,'2026-11-22','2026-11-22'
            FROM ordering.orders WHERE number={order.Number};
            """,Ct));
        var before = await admin.ReadAsync<UnallocatedMoneyPage>(Root+"/unallocated-money");
        before.Items.ShouldContain(i => i.Id == receipt && i.Amount == 20 && i.AccountTitle == "Стара каса");
        before.Items.ShouldContain(i => i.Id == refund && i.Amount == -10);
        using var operatorClient = await TestRoles.LoginWithPermissionsAsync(api,admin,PermissionKeys.OrdersView,PermissionKeys.OrdersStatusChange);
        (await operatorClient.GetAsync("/api/v1/console/orders/payment-accounts",Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await operatorClient.GetAsync(Root+"/accounts",Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var payerClient = await TestRoles.LoginWithPermissionsAsync(api,admin,PermissionKeys.OrdersView,PermissionKeys.AccountingPay);
        (await payerClient.ReadAsync<List<OrderPaymentAccount>>("/api/v1/console/orders/payment-accounts")).ShouldContain(a => a.Id == account);
        (await payerClient.GetAsync(Root+"/accounts",Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var url = Root+"/unallocated-money/order_payment/"+receipt+"/allocate";
        (await operatorClient.PostAsJsonAsync(url,new AllocateMoneyRequest(account),Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PostAsJsonAsync(url,new AllocateMoneyRequest(bank),Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var repeated = await Task.WhenAll(admin.PostAsJsonAsync(url,new AllocateMoneyRequest(account),Ct),
            admin.PostAsJsonAsync(url,new AllocateMoneyRequest(account),Ct));
        repeated.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(url,new AllocateMoneyRequest(bank),Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(Root+"/unallocated-money/order_refund/"+refund+"/allocate",new AllocateMoneyRequest(account),Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var after = await admin.ReadAsync<UnallocatedMoneyPage>(Root+"/unallocated-money");
        after.Items.ShouldNotContain(i => i.Id == receipt || i.Id == refund);
        var actual = await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>(Root+"/money-transactions?accountId="+account);
        actual.Total.ShouldBe(2);
        actual.Items.ShouldContain(t => t.Amount == "20.00");
        actual.Items.ShouldContain(t => t.Amount == "-10.00");
        var allocated = (await admin.ReadAsync<List<OrderManualPaymentDto>>($"/api/v1/console/orders/{order.Number}/manual-payments")).ShouldHaveSingleItem();
        using var manager = await Staff.ManagerAsync(api);
        var path = $"/api/v1/console/orders/{order.Number}/manual-payments";
        var hidden = (await manager.ReadAsync<List<OrderManualPaymentDto>>(path)).ShouldHaveSingleItem();
        hidden.AccountId.ShouldBeNull();
        hidden.AccountTitle.ShouldBeEmpty();
        hidden.Organization.ShouldBeNull();
        hidden.Amount.ShouldBe(allocated.Amount);
        (await manager.DeleteAsync($"{path}/{allocated.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.GetAsync("/api/v1/console/orders/payment-accounts", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        allocated.AccountId.ShouldBe(account);
        allocated.AccountTitle.ShouldBe((await admin.ReadAsync<List<MoneyAccountRow>>(Root+"/accounts")).Single(a => a.Id == account).Title);
    }
}
