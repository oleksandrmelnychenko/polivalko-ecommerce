using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.Ordering.Features.Checkout;

namespace PoliValko.IntegrationTests;

internal static class TestOrders
{
    public static async Task<Guid> PayAsync(HttpClient admin, string number, decimal amount, Guid? accountId = null)
    {
        var account = accountId ?? await TestMoneyAccounts.CreateAsync(admin);
        var request = new RecordOrderManualPaymentRequest(Guid.NewGuid(), new DateOnly(2025, 1, 1),
            amount, "cash", account, null, "Передоплата");
        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{number}/manual-payments", request,
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        return account;
    }

    public static async Task<OrderCreatedDto> PlaceAsync(ApiFactory api, Guid productId, int quantity, decimal unitPrice, string phone, CustomerRequest? customer = null)
    {
        var total = (unitPrice * quantity).ToString("0.00", CultureInfo.InvariantCulture);
        var body = CheckoutApiTests.Order(productId, quantity, total, phone);
        var response = await new CheckoutApiTests(api).PostOrderAsync(customer is null ? body : body with { Customer = customer }, Guid.NewGuid().ToString());
        return await response.ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
    }
}
