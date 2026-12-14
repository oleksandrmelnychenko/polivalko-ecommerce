using System.Net;
using System.Net.Http.Json;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Console.Orders;

namespace PoliValko.IntegrationTests;

public sealed class DeliveryPrepaymentTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(165, "165.00", "0.00")]
    [InlineData(200, "200.00", "0.00")]
    [InlineData(501, "200.00", "301.00")]
    public async Task Shipping_requires_actual_payment_and_counts_it_once(int total, string required, string balance)
    {
        using var admin = await Staff.AdminAsync(api);
        using var guest = api.CreateClient();
        var product = await api.AddProductAsync("vse-dlia-roslyn", "Передоплата", total, 5);
        var order = await TestOrders.PlaceAsync(api, product.Id, 1, total, CheckoutApiTests.UniquePhone());
        var path = $"/api/v1/console/orders/{order.Number}";
        var url = $"/api/v1/orders/{order.Number}?token={Uri.EscapeDataString(order.AccessToken)}";
        var plan = (await guest.ReadAsync<OrderDto>(url)).CodPrepayment!;
        plan.Required.Value.ShouldBe(required);
        plan.OnDelivery.Value.ShouldBe(balance);
        (await admin.PostAsJsonAsync(path + "/status", new { status = "confirmed" }, Ct)).EnsureSuccessStatusCode();
        var account = await TestOrders.PayAsync(admin, order.Number, Math.Min(total, 200) - 0.01m);
        var partial = await guest.ReadAsync<OrderDto>(url);
        partial.CodPrepayment!.Due.Value.ShouldBe("0.01");
        partial.CanCancel.ShouldBeFalse();
        var blocked = await admin.PostAsJsonAsync(path + "/status", new { status = "shipped" }, Ct);
        blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await blocked.ProblemCodeAsync()).ShouldBe("ordering.prepayment_required");
        await TestOrders.PayAsync(admin, order.Number, 0.01m, account);
        var paid = await guest.ReadAsync<OrderDto>(url);
        paid.CodPrepayment!.Due.Value.ShouldBe("0.00");
        paid.CodPrepayment.OnDelivery.Value.ShouldBe(balance);
        paid.BankTransfer.ShouldBeNull();
        var ready = await admin.ReadAsync<ConsoleOrderDto>(path);
        ready.AllowedTransitions.ShouldContain(OrderStatus.Shipped);
        var payments = await admin.ReadAsync<List<OrderManualPaymentDto>>(path + "/manual-payments");
        var cent = payments.Single(p => p.Amount == "0.01");
        var reversed = await (await admin.DeleteAsync(path + "/manual-payments/" + cent.Id, Ct)).ReadAsync<ConsoleOrderDto>();
        reversed.AllowedTransitions.ShouldNotContain(OrderStatus.Shipped);
        reversed.CodPrepayment!.Due.Value.ShouldBe("0.01");
        await TestOrders.PayAsync(admin, order.Number, 0.01m, account);
        (await admin.PostAsJsonAsync(path + "/status", new { status = "shipped" }, Ct)).EnsureSuccessStatusCode();
        var shipped = await guest.ReadAsync<OrderDto>(url);
        shipped.CodPrepayment!.OnDelivery.Value.ShouldBe(balance);
        shipped.BankTransfer.ShouldBeNull();
    }
}
