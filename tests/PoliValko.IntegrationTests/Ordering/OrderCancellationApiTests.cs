using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Account;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.Ordering.Features.Shop;
using PoliValko.Payments.Domain;
using PoliValko.Payments.Features.Checkout;
using PoliValko.Payments.Features.Refunds;
using PoliValko.Payments.Integrations.Providers;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

[Collection("Payment settings")]
public sealed class OrderCancellationApiTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HttpClient _client = api.CreateClient();

    [Fact]
    public async Task Guest_can_cancel_unpaid_order_releases_stock_and_cancels_open_payment_invoice()
    {
        var product = await api.AddProductAsync("vse-dlia-polyvu", "Зрошувач для скасування", 350m, stock: 4);
        var created = await PlaceCardOrderAsync(product.Id, 2, 700m);

        var before = await _client.GetFromJsonAsync<OrderDto>(
            $"/api/v1/orders/{created.Number}?token={Uri.EscapeDataString(created.AccessToken)}",
            TestJson.Options,
            Ct);
        before!.CanPay.ShouldBeTrue();
        before.CanCancel.ShouldBeTrue();

        var started = await (await _client.PostWithKeyAsync(
                $"/api/v1/orders/{created.Number}/payments",
                new StartPaymentRequest(created.AccessToken)))
            .ReadAsync<StartPaymentDto>();
        (await ActiveReservedAsync(product.Id, created.Number)).ShouldBe(2);

        var cancelled = await (await _client.PostAsJsonAsync(
                $"/api/v1/orders/{created.Number}/cancel",
                new CancelGuestOrderRequest(created.AccessToken, "  Передумав купувати  "),
                TestJson.Options,
                Ct))
            .ReadAsync<OrderDto>();
        cancelled.Status.ShouldBe(OrderStatus.Cancelled);
        cancelled.CanCancel.ShouldBeFalse();
        cancelled.CanPay.ShouldBeFalse();
        (await ActiveReservedAsync(product.Id, created.Number)).ShouldBe(0);

        var admin = await Staff.AdminAsync(api);
        var consoleOrder = await admin.ReadAsync<ConsoleOrderDto>($"/api/v1/console/orders/{created.Number}");
        var last = consoleOrder.History.Last();
        last.To.ShouldBe(OrderStatus.Cancelled);
        last.By.ShouldBe("Покупець");
        last.Reason.ShouldBe("Передумав купувати");

        await api.ProcessOutboxAsync();
        var attempt = await api.WithDbAsync(db => db.Set<Payment>().AsNoTracking().SingleAsync(p => p.Id == started.PaymentId, Ct));
        attempt.Status.ShouldBe(PaymentAttemptStatus.Expired);
    }

    [Fact]
    public async Task Guest_cancel_rejects_wrong_token_too_long_reason_paid_shipped_and_already_cancelled_orders()
    {
        var product = await api.AddProductAsync("ruchnyi-instrument", "Ножиці для перевірки скасування", 250m, stock: 10);
        var cod = await TestOrders.PlaceAsync(api, product.Id, 1, 250m, CheckoutApiTests.UniquePhone());

        (await _client.PostAsJsonAsync($"/api/v1/orders/{cod.Number}/cancel", new CancelGuestOrderRequest("wrong-token"), TestJson.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _client.PostAsJsonAsync($"/api/v1/orders/{cod.Number}/cancel", new CancelGuestOrderRequest(""), TestJson.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _client.PostAsJsonAsync($"/api/v1/orders/PV-000000/cancel", new CancelGuestOrderRequest(cod.AccessToken), TestJson.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _client.PostAsJsonAsync($"/api/v1/orders/{cod.Number}/cancel", new CancelGuestOrderRequest(cod.AccessToken, new string('а', 301)), TestJson.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Blank reason falls back to default and second cancel returns 409.
        var first = await (await _client.PostAsJsonAsync($"/api/v1/orders/{cod.Number}/cancel", new CancelGuestOrderRequest(cod.AccessToken, "   "), TestJson.Options, Ct))
            .ReadAsync<OrderDto>();
        first.Status.ShouldBe(OrderStatus.Cancelled);
        var second = await _client.PostAsJsonAsync($"/api/v1/orders/{cod.Number}/cancel", new CancelGuestOrderRequest(cod.AccessToken), TestJson.Options, Ct);
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await second.ProblemCodeAsync()).ShouldBe("ordering.cannot_cancel");

        // Paid order cannot be cancelled by guest.
        var paid = await PaidCardOrderAsync(product.Id, 1, 250m);
        var paidView = await _client.GetFromJsonAsync<OrderDto>(
            $"/api/v1/orders/{paid.Number}?token={Uri.EscapeDataString(paid.AccessToken)}", TestJson.Options, Ct);
        paidView!.CanCancel.ShouldBeFalse();
        var paidCancel = await _client.PostAsJsonAsync($"/api/v1/orders/{paid.Number}/cancel", new CancelGuestOrderRequest(paid.AccessToken), TestJson.Options, Ct);
        paidCancel.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await paidCancel.ProblemCodeAsync()).ShouldBe("ordering.cannot_cancel");

        // Shipped order cannot be cancelled by guest.
        var shipped = await TestOrders.PlaceAsync(api, product.Id, 1, 250m, CheckoutApiTests.UniquePhone());
        var admin = await Staff.AdminAsync(api);
        await TestOrders.PayAsync(admin, shipped.Number, 200m);
        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{shipped.Number}/status", new { status = "confirmed" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{shipped.Number}/status", new { status = "shipped" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var shippedView = await _client.GetFromJsonAsync<OrderDto>(
            $"/api/v1/orders/{shipped.Number}?token={Uri.EscapeDataString(shipped.AccessToken)}", TestJson.Options, Ct);
        shippedView!.CanCancel.ShouldBeFalse();
        (await _client.PostAsJsonAsync($"/api/v1/orders/{shipped.Number}/cancel", new CancelGuestOrderRequest(shipped.AccessToken), TestJson.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Guest_cannot_cancel_bank_transfer_order_with_partial_manual_payment()
    {
        var product = await api.AddProductAsync("hospodarchi-tovary", "Бак IBAN частково оплачений", 500m, stock: 5);
        var admin = await Staff.AdminAsync(api);
        var bankAccount = await TestMoneyAccounts.CreateAsync(admin, kind: "bank");
        var created = await PlaceBankTransferOrderAsync(admin, product.Id, 1, 500m);

        var before = await _client.GetFromJsonAsync<OrderDto>(
            $"/api/v1/orders/{created.Number}?token={Uri.EscapeDataString(created.AccessToken)}", TestJson.Options, Ct);
        before!.CanCancel.ShouldBeTrue();

        var record = await admin.PostAsJsonAsync($"/api/v1/console/orders/{created.Number}/manual-payments", new
        {
            id = Guid.NewGuid(),
            day = KyivTime.Today(TimeProvider.System).ToString("yyyy-MM-dd"),
            amount = "150.00",
            method = "bank",
            accountId = bankAccount,
            reference = "Часткова передплата",
        }, Ct);
        record.StatusCode.ShouldBe(HttpStatusCode.OK);

        var after = await _client.GetFromJsonAsync<OrderDto>(
            $"/api/v1/orders/{created.Number}?token={Uri.EscapeDataString(created.AccessToken)}", TestJson.Options, Ct);
        after!.CanCancel.ShouldBeFalse();
        var attempt = await _client.PostAsJsonAsync(
            $"/api/v1/orders/{created.Number}/cancel",
            new CancelGuestOrderRequest(created.AccessToken),
            TestJson.Options,
            Ct);
        attempt.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await attempt.ProblemCodeAsync()).ShouldBe("ordering.cannot_cancel");
    }

    [Fact]
    public async Task Customer_can_cancel_own_unpaid_order_from_account_but_not_strangers()
    {
        var product = await api.AddProductAsync("vse-dlia-polyvu", "Шланг кабінетний для скасування", 600m, stock: 5);
        var (owner, _) = await Accounts.RegisterAsync(api);
        var (stranger, _) = await Accounts.RegisterAsync(api);

        var body = CheckoutApiTests.Order(product.Id, 1, "600.00", CheckoutApiTests.UniquePhone());
        var created = await (await new CheckoutApiTests(api).PostOrderAsync(body, Guid.NewGuid().ToString(), owner))
            .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);

        (await owner.ReadAsync<PagedResponse<AccountOrderListItemDto>>("/api/v1/account/orders"))
            .Items.ShouldHaveSingleItem().CanCancel.ShouldBeTrue();
        (await owner.ReadAsync<OrderDto>($"/api/v1/account/orders/{created.Number}")).CanCancel.ShouldBeTrue();

        (await _client.PostAsync($"/api/v1/account/orders/{created.Number}/cancel", null, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await stranger.PostAsJsonAsync($"/api/v1/account/orders/{created.Number}/cancel", new CancelAccountOrderRequest("Чуже"), TestJson.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var cancelled = await (await owner.PostAsJsonAsync(
                $"/api/v1/account/orders/{created.Number}/cancel",
                new CancelAccountOrderRequest("Замовив інший розмір"),
                TestJson.Options,
                Ct))
            .ReadAsync<OrderDto>();
        cancelled.Status.ShouldBe(OrderStatus.Cancelled);
        cancelled.CanCancel.ShouldBeFalse();
        (await ActiveReservedAsync(product.Id, created.Number)).ShouldBe(0);
        (await owner.ReadAsync<PagedResponse<AccountOrderListItemDto>>("/api/v1/account/orders"))
            .Items.ShouldHaveSingleItem().CanCancel.ShouldBeFalse();
    }

    [Fact]
    public async Task Console_card_refund_with_cancel_on_success_cancels_order_only_after_provider_confirms()
    {
        var product = await api.AddProductAsync("vse-dlia-polyvu", "Форсунка з поверненням і скасуванням", 190m, stock: 5);
        var created = await PaidCardOrderAsync(product.Id, 1, 190m);
        var admin = await Staff.AdminAsync(api);

        var pendingOrder = await (await admin.PostWithKeyAsync(
                $"/api/v1/console/orders/{created.Number}/refunds",
                new CreateRefundRequest(
                    [new RefundLineRequest(product.Id, 1)],
                    "Покупець скасував оплачене замовлення",
                    ReturnToStock: true,
                    CancelOrderOnSuccess: true)))
            .ReadAsync<ConsoleOrderDto>();

        pendingOrder.Status.ShouldBe(OrderStatus.Paid, "до відповіді банку замовлення ще не скасовується");
        pendingOrder.PaymentStatus.ShouldBe(PaymentStatus.Succeeded);
        var refund = pendingOrder.Refunds.ShouldHaveSingleItem();
        refund.Status.ShouldBe(RefundStatus.Pending);
        refund.CancelOrderOnSuccess.ShouldBeTrue();

        await api.ProcessOutboxAsync();

        var settled = await admin.ReadAsync<ConsoleOrderDto>($"/api/v1/console/orders/{created.Number}");
        settled.Status.ShouldBe(OrderStatus.Cancelled);
        settled.PaymentStatus.ShouldBe(PaymentStatus.Refunded);
        settled.Refunds.ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Succeeded);
        settled.History.Last().ShouldSatisfyAllConditions(
            h => h.To.ShouldBe(OrderStatus.Cancelled),
            h => h.By.ShouldBe("Адмін Тестовий"),
            h => h.Reason.ShouldBe("Покупець скасував оплачене замовлення"));
        (await ActiveReservedAsync(product.Id, created.Number)).ShouldBe(0);
    }

    [Fact]
    public async Task Console_card_refund_with_cancel_on_success_keeps_order_paid_when_provider_rejects()
    {
        var product = await api.AddProductAsync("vse-dlia-polyvu", "Клапан з відмовою банку", 410m, stock: 5);
        var created = await PaidCardOrderAsync(product.Id, 1, 410m);

        var (orderId, refundId) = await api.WithDbAsync(async db =>
        {
            var order = await db.Set<Order>().Include(o => o.Items).SingleAsync(o => o.Number == created.Number, Ct);
            var item = order.Items.Single();
            var id = Guid.CreateVersion7();
            db.Add(new OrderRefund
            {
                Id = id,
                OrderId = order.Id,
                Method = RefundMethod.Provider,
                Status = RefundStatus.Pending,
                Amount = item.UnitPrice,
                Reason = "Скасування з відмовою банку",
                RequestedBy = "Адмін Тестовий",
                ReturnToStock = true,
                CancelOrderOnSuccess = true,
                CreatedAt = DateTimeOffset.UtcNow,
                Lines = [new OrderRefundLine { Id = Guid.CreateVersion7(), RefundId = id, OrderItemId = item.Id, Quantity = 1, Amount = item.UnitPrice }],
            });
            await db.SaveChangesAsync(Ct);
            return (order.Id, id);
        });

        var provider = new RejectingProvider("Недостатньо коштів на еквайрингу");
        await api.WithScopeAsync(async services =>
        {
            var settlement = new RefundSettlement(
                services.GetRequiredService<PoliValkoDbContext>(),
                services.GetRequiredService<IOrderPayments>(),
                provider,
                services.GetRequiredService<IOutbox>(),
                TimeProvider.System,
                NullLogger<RefundSettlement>.Instance);
            await settlement.SubmitAsync(orderId, refundId, Ct);
            return 0;
        });

        var admin = await Staff.AdminAsync(api);
        var after = await admin.ReadAsync<ConsoleOrderDto>($"/api/v1/console/orders/{created.Number}");
        after.Status.ShouldBe(OrderStatus.Paid, "якщо банк відхилив повернення, замовлення не скасовується");
        after.PaymentStatus.ShouldBe(PaymentStatus.Succeeded);
        after.Refunds.ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Failed);
        (await ActiveReservedAsync(product.Id, created.Number)).ShouldBe(1);
    }

    [Fact]
    public async Task Console_manual_full_refund_with_cancel_on_success_cancels_iban_order_immediately()
    {
        var product = await api.AddProductAsync("hospodarchi-tovary", "Бак IBAN повне повернення", 480m, stock: 5);
        var admin = await Staff.AdminAsync(api);
        var bankAccount = await TestMoneyAccounts.CreateAsync(admin, kind: "bank");
        var created = await PlaceBankTransferOrderAsync(admin, product.Id, 1, 480m);

        var pay = await admin.PostAsJsonAsync($"/api/v1/console/orders/{created.Number}/manual-payments", new
        {
            id = Guid.NewGuid(),
            day = KyivTime.Today(TimeProvider.System).ToString("yyyy-MM-dd"),
            amount = "480.00",
            method = "bank",
            accountId = bankAccount,
            reference = "Повна оплата IBAN",
        }, Ct);
        pay.StatusCode.ShouldBe(HttpStatusCode.OK);

        var refunded = await (await admin.PostWithKeyAsync(
                $"/api/v1/console/orders/{created.Number}/refunds",
                new CreateRefundRequest(
                    [new RefundLineRequest(product.Id, 1)],
                    "Повернення на IBAN зі скасуванням",
                    ReturnToStock: true,
                    AccountId: bankAccount,
                    CancelOrderOnSuccess: true)))
            .ReadAsync<ConsoleOrderDto>();

        refunded.Status.ShouldBe(OrderStatus.Cancelled);
        refunded.PaymentStatus.ShouldBe(PaymentStatus.Refunded);
        refunded.Refunds.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(RefundStatus.Succeeded),
            r => r.CancelOrderOnSuccess.ShouldBeTrue());
        (await ActiveReservedAsync(product.Id, created.Number)).ShouldBe(0);
    }

    [Fact]
    public async Task Console_cancel_on_success_requires_status_permission_full_amount_and_unshipped_order()
    {
        var product = await api.AddProductAsync("ruchnyi-instrument", "Секатор перевірки обмежень", 300m, stock: 10);
        var created = await PaidCardOrderAsync(product.Id, 2, 600m);
        var admin = await Staff.AdminAsync(api);

        // Staff with refund permission but without status-change permission receives 403.
        var refundOnly = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.OrdersView, PermissionKeys.OrdersRefundCreate);
        var forbidden = await refundOnly.PostWithKeyAsync(
            $"/api/v1/console/orders/{created.Number}/refunds",
            new CreateRefundRequest([new RefundLineRequest(product.Id, 2)], "Без права зміни статусу", CancelOrderOnSuccess: true));
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Partial refund cannot auto-cancel the order.
        var partial = await admin.PostWithKeyAsync(
            $"/api/v1/console/orders/{created.Number}/refunds",
            new CreateRefundRequest([new RefundLineRequest(product.Id, 1)], "Лише одна штука", CancelOrderOnSuccess: true));
        partial.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await partial.ProblemCodeAsync()).ShouldBe("ordering.partial_refund_cannot_cancel");

        // Shipped order cannot use auto-cancel on refund.
        var shipped = await PaidCardOrderAsync(product.Id, 1, 300m, DeliveryCodes.NovaPoshta);
        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{shipped.Number}/status", new { status = "shipped" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var shippedRefund = await admin.PostWithKeyAsync(
            $"/api/v1/console/orders/{shipped.Number}/refunds",
            new CreateRefundRequest([new RefundLineRequest(product.Id, 1)], "Уже відправлено", CancelOrderOnSuccess: true));
        shippedRefund.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await shippedRefund.ProblemCodeAsync()).ShouldBe("ordering.cannot_cancel_with_refund");
    }

    private async Task<OrderCreatedDto> PlaceCardOrderAsync(Guid productId, int quantity, decimal total, string delivery = DeliveryCodes.Pickup)
    {
        var body = CheckoutApiTests.Order(productId, quantity, total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), CheckoutApiTests.UniquePhone()) with
        {
            Delivery = delivery == DeliveryCodes.Pickup
                ? new DeliveryRequest(DeliveryCodes.Pickup, null, null)
                : CheckoutApiTests.Order(productId, quantity, total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), CheckoutApiTests.UniquePhone()).Delivery,
            Payment = new PaymentRequest(PaymentCodes.Card),
        };
        return await (await _client.PostWithKeyAsync("/api/v1/orders", body)).ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
    }

    private async Task<OrderCreatedDto> PlaceBankTransferOrderAsync(HttpClient admin, Guid productId, int quantity, decimal total)
    {
        (await admin.PutAsJsonAsync(
            "/api/v1/console/settings/payments/bank-transfer",
            new SaveBankTransferSettingsRequest(true, "ФОП Тест", "1234567890", "UA213223130000026007233566001", "ПриватБанк", "Оплата №{number}"),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        try
        {
            var body = CheckoutApiTests.Order(productId, quantity, total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), CheckoutApiTests.UniquePhone()) with
            {
                Delivery = new DeliveryRequest(DeliveryCodes.Pickup, null, null),
                Payment = new PaymentRequest(PaymentCodes.BankTransfer),
            };
            return await (await _client.PostWithKeyAsync("/api/v1/orders", body)).ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
        }
        finally
        {
            await admin.PutAsJsonAsync(
                "/api/v1/console/settings/payments/bank-transfer",
                new SaveBankTransferSettingsRequest(false, null, null, null, null, null),
                Ct);
        }
    }

    private async Task<OrderCreatedDto> PaidCardOrderAsync(Guid productId, int quantity, decimal total, string delivery = DeliveryCodes.Pickup)
    {
        var created = await PlaceCardOrderAsync(productId, quantity, total, delivery);
        var start = await (await _client.PostWithKeyAsync(
                $"/api/v1/orders/{created.Number}/payments",
                new StartPaymentRequest(created.AccessToken)))
            .ReadAsync<StartPaymentDto>();
        var invoiceId = start.PageUrl[(start.PageUrl.LastIndexOf('/') + 1)..];
        (await _client.PostAsJsonAsync(
                $"/api/v1/payments/sandbox/{invoiceId}/complete",
                new CompleteSandboxPaymentRequest("success", null),
                Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        return created;
    }

    private Task<int> ActiveReservedAsync(Guid productId, string orderNumber) =>
        api.WithDbAsync(async db =>
        {
            var orderId = await db.Set<Order>().Where(o => o.Number == orderNumber).Select(o => o.Id).SingleAsync(Ct);
            return await db.Set<StockReservation>()
                .Where(r => r.OrderId == orderId && r.ProductId == productId && !r.Released && !r.Consumed)
                .SumAsync(r => r.Quantity, Ct);
        });

    private sealed class RejectingProvider(string error) : IPaymentProvider, IPaymentProviders
    {
        public string Name => PaymentProviderNames.Sandbox;

        public bool CanFindRefunds => false;

        public IPaymentProvider Active => this;

        public IPaymentProvider Find(string name) => this;

        public Task<ProviderRefundResult> RefundAsync(string providerPaymentId, string reference, decimal amount, IReadOnlyList<PaymentBasketItem> items, CancellationToken ct) =>
            Task.FromResult(ProviderRefundResult.Failed(error));

        public Task<ProviderRefundResult?> FindRefundAsync(string providerPaymentId, string reference, CancellationToken ct) =>
            Task.FromResult<ProviderRefundResult?>(null);

        public Task<CreatedInvoice> CreateInvoiceAsync(InvoiceRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task<ProviderPaymentStatus> GetStatusAsync(string providerPaymentId, CancellationToken ct) => throw new NotSupportedException();

        public Task<ProviderPaymentStatus> ParseWebhookAsync(byte[] body, IHeaderDictionary headers, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> CancelInvoiceAsync(string providerPaymentId, CancellationToken ct) => throw new NotSupportedException();
    }
}
