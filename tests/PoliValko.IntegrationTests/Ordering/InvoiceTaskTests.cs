using System.Net;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class InvoiceTaskTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Order_matches_compact_separated_article()
    {
        using var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("vse-dlia-roslyn", "Перевірка артикулу", 250, 2);
        var request = CheckoutApiTests.Order(product.Id, 1, "250.00", CheckoutApiTests.UniquePhone());
        var created = await (await new CheckoutApiTests(api).PostOrderAsync(request, Guid.NewGuid().ToString()))
            .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE ordering.order_items SET supplier_sku = 'T-02227834', internal_code = '009-81234'
            WHERE product_id = {product.Id}
            """, Ct));
        foreach (var term in new[] { "T02227834", "00981234" })
        {
            var list = await admin.ReadAsync<PagedResponse<ConsoleOrderListItemDto>>($"/api/v1/console/orders?q={term}");
            list.Items.ShouldContain(item => item.Number == created.Number);
        }
    }

    [Fact]
    public async Task Cancelled_order_is_removed_from_pending_invoices()
    {
        using var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("vse-dlia-roslyn", "Скасований рахунок", 250, 2);
        var request = CheckoutApiTests.Order(product.Id, 1, "250.00", CheckoutApiTests.UniquePhone()) with { InvoiceRequested = true };
        var created = await (await new CheckoutApiTests(api).PostOrderAsync(request, Guid.NewGuid().ToString()))
            .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
        var path = $"/api/v1/console/orders/{created.Number}";
        (await admin.PostAsJsonAsync(path + "/status", new { status = "cancelled", reason = "На прохання клієнта" }, Ct))
            .EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync(path + "/invoice-task", new { sent = true }, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var list = await admin.ReadAsync<PagedResponse<ConsoleOrderListItemDto>>(
            $"/api/v1/console/orders?q={created.Number}&invoicePending=true");
        list.Items.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Task_is_visible_until_staff_confirm_sending(bool requested)
    {
        using var admin = await Staff.AdminAsync(api);
        using var guest = api.CreateClient();
        var product = await api.AddProductAsync("vse-dlia-roslyn", "Замовлення з рахунком", 500, 5);
        var request = CheckoutApiTests.Order(product.Id, 1, "500.00", CheckoutApiTests.UniquePhone()) with
        {
            InvoiceRequested = requested, NoCallback = true, Comment = "Після обіду",
        };
        var created = await (await new CheckoutApiTests(api).PostOrderAsync(request, Guid.NewGuid().ToString()))
            .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
        var path = $"/api/v1/console/orders/{created.Number}";
        var url = $"/api/v1/orders/{created.Number}?token={Uri.EscapeDataString(created.AccessToken)}";
        var filter = $"?q={created.Number}&invoicePending=true";
        Task<HttpResponseMessage> Update(bool sent) => admin.PostAsJsonAsync(path + "/invoice-task", new { sent }, Ct);
        (await guest.ReadAsync<OrderDto>(url)).InvoiceRequested.ShouldBe(requested);
        await api.ProcessOutboxAsync();
        var notification = api.Notifier.Sent.Single(n => n.Title == $"Нове замовлення {created.Number}");
        notification.Body.Contains("надіслати рахунок").ShouldBe(requested);
        notification.Body.ShouldContain("не передзвонювати");
        if (!requested)
        {
            (await Update(true)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await Update(false)).EnsureSuccessStatusCode();
        }
        var pending = await admin.ReadAsync<PagedResponse<ConsoleOrderListItemDto>>("/api/v1/console/orders" + filter);
        pending.Items.Single().InvoicePending.ShouldBeTrue();
        (await admin.ReadAsync<ConsoleOrderCountsDto>("/api/v1/console/orders/counts" + filter)).InvoicePending.ShouldBe(1);
        var done = await (await Update(true)).ReadAsync<ConsoleOrderDto>();
        done.InvoiceSentAt.ShouldNotBeNull();
        done.Comment.ShouldBe("Після обіду");
        (await (await Update(true)).ReadAsync<ConsoleOrderDto>()).InvoiceSentAt.ShouldBe(done.InvoiceSentAt);
        (await guest.ReadAsync<OrderDto>(url)).InvoiceSentAt.ShouldBe(done.InvoiceSentAt);
        (await admin.ReadAsync<PagedResponse<ConsoleOrderListItemDto>>("/api/v1/console/orders" + filter)).Items.ShouldBeEmpty();
    }
}
