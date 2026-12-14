using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Console.Features.Accounting;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.Ordering.Features.Shop;
using PoliValko.Payments.Features.Checkout;
using PoliValko.Payments.Features.Settings;

namespace PoliValko.IntegrationTests;

[Collection("Payment settings")]
public sealed class OrderE2eConsoleTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Captured_card_payment_without_a_default_account_can_be_allocated_once_and_refunded()
    {
        const string root = "/api/v1/console/accounting";
        using var admin = await Staff.AdminAsync(api);
        using var client = api.CreateClient();
        var org = await (await admin.PostAsJsonAsync(root+"/references/organizations",
            new ReferenceRequest("Звірка картки " + Guid.NewGuid()),Ct)).ReadAsync<RegisterReference>();
        var bank = await (await admin.PostAsJsonAsync(root+"/accounts",
            new CreateMoneyAccountRequest(Guid.Parse(org.Id),"Банк","bank",null,0,new DateOnly(2025,1,1)),Ct)).ReadAsync<MoneyAccountRow>();
        var product = await api.AddProductAsync("ruchnyi-instrument","Тест рознесення картки",75m,stock:3);
        var created = await (await new CheckoutApiTests(api).PostOrderAsync(
            CheckoutApiTests.Order(product.Id,1,"75.00",CheckoutApiTests.UniquePhone()) with {Payment=new PaymentRequest(PaymentCodes.Card)},
            Guid.NewGuid().ToString())).ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
        var start = await (await client.PostWithKeyAsync($"/api/v1/orders/{created.Number}/payments",
            new StartPaymentRequest(created.AccessToken))).ReadAsync<StartPaymentDto>();
        var invoice = start.PageUrl.Split('/')[^1];
        (await client.PostAsJsonAsync($"/api/v1/payments/sandbox/{invoice}/complete",new CompleteSandboxPaymentRequest("success",null),Ct)).EnsureSuccessStatusCode();
        var payment = (await admin.ReadAsync<UnallocatedMoneyPage>(root+"/unallocated-money")).Items.Single(x=>x.Document==created.Number);
        payment.Kind.ShouldBe("card_payment");
        var request = new CreateRefundRequest([new RefundLineRequest(product.Id,1)],"Тест звірки");
        (await admin.PostWithKeyAsync($"/api/v1/console/orders/{created.Number}/refunds",request)).EnsureSuccessStatusCode();
        await api.ProcessOutboxAsync();
        var refund = (await admin.ReadAsync<UnallocatedMoneyPage>(root+"/unallocated-money")).Items.Single(x=>x.Document==created.Number && x.Kind=="card_refund");
        var refundUrl = root+"/unallocated-money/card_refund/"+refund.Id+"/allocate";
        (await admin.PostAsJsonAsync(refundUrl,new AllocateMoneyRequest(bank.Id),Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        foreach (var row in new[]{payment,payment,refund,refund})
            (await admin.PostAsJsonAsync(root+"/unallocated-money/"+row.Kind+"/"+row.Id+"/allocate",new AllocateMoneyRequest(bank.Id),Ct)).EnsureSuccessStatusCode();
        var txs = await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>(root+"/money-transactions?accountId="+bank.Id);
        txs.Total.ShouldBe(2);
        (await admin.ReadAsync<List<MoneyAccountRow>>(root+"/accounts?org="+org.Id)).Single().Balance.ShouldBe("0.00");
    }

    [Fact]
    public async Task Bank_transfer_iban_checkout_manual_payment_ledger_and_storno_work_end_to_end()
    {
        using var admin = await Staff.AdminAsync(api);
        using var client = api.CreateClient();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var prod = await api.AddProductAsync("ruchnyi-instrument", "Товар IBAN " + suffix, 250m, stock: 10);
        var org = await (await admin.PostAsJsonAsync("/api/v1/console/accounting/references/organizations",
            new ReferenceRequest("ФОП IBAN " + suffix), Ct)).ReadAsync<RegisterReference>();
        var orgId = Guid.Parse(org.Id);
        var day = new DateOnly(2026, 11, 20);
        var bank = await (await admin.PostAsJsonAsync("/api/v1/console/accounting/accounts",
            new CreateMoneyAccountRequest(orgId, "Рахунок IBAN " + suffix, "bank", "UA213223130000026007233566001", 100.00m, day), Ct))
            .ReadAsync<MoneyAccountRow>();

        try
        {
            // 1. Enable IBAN settings in Console.
            (await admin.PutAsJsonAsync("/api/v1/console/settings/payments/bank-transfer",
                new SaveBankTransferSettingsRequest(true, "ФОП Тест", "1234567890", "UA213223130000026007233566001", "ПриватБанк", "Оплата №{number}"), Ct))
                .StatusCode.ShouldBe(HttpStatusCode.OK);

            var invalid = await admin.PutAsJsonAsync("/api/v1/console/settings/payments/bank-transfer",
                new SaveBankTransferSettingsRequest(true, "ФОП Тест", null, "UA223223130000026007233566001", null, null), Ct);
            invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await invalid.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.Keys.ShouldContain("iban");
            (await admin.ReadAsync<BankTransferSettingsDto>("/api/v1/console/settings/payments/bank-transfer"))
                .Iban.ShouldBe("UA213223130000026007233566001");

            // 2. Storefront checkout delivery methods now include bank_transfer.
            var methods = await client.ReadAsync<List<DeliveryMethodOptionDto>>("/api/v1/checkout/delivery-methods");
            methods.ShouldContain(m => m.PaymentMethods.Any(p => p.Code == PaymentCodes.BankTransfer));

            var cod = await TestOrders.PlaceAsync(api, prod.Id, 2, 250m, CheckoutApiTests.UniquePhone());
            var codGuest = await client.ReadAsync<OrderDto>($"/api/v1/orders/{cod.Number}?token={Uri.EscapeDataString(cod.AccessToken)}");
            codGuest.BankTransfer!.Purpose.ShouldBe($"Оплата №{cod.Number}");
            codGuest.CodPrepayment!.Due.Value.ShouldBe("200.00");
            codGuest.CodPrepayment.OnDelivery.Value.ShouldBe("300.00");

            // 3. Place IBAN order from storefront.
            var phone = CheckoutApiTests.UniquePhone();
            var orderReq = CheckoutApiTests.Order(prod.Id, 2, "500.00", phone) with { Payment = new PaymentRequest(PaymentCodes.BankTransfer) };
            var created = await (await new CheckoutApiTests(api).PostOrderAsync(orderReq, Guid.NewGuid().ToString()))
                .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
            created.Status.ShouldBe(OrderStatus.AwaitingPayment);
            created.PaymentStatus.ShouldBe(PaymentStatus.Pending);

            // 4. Guest order endpoint exposes IBAN requisites with rendered purpose.
            var guest = await client.ReadAsync<OrderDto>($"/api/v1/orders/{created.Number}?token={Uri.EscapeDataString(created.AccessToken)}");
            guest.BankTransfer.ShouldNotBeNull();
            guest.BankTransfer!.Iban.ShouldBe("UA213223130000026007233566001");
            guest.BankTransfer.Purpose.ShouldBe($"Оплата №{created.Number}");

            // 5. Record manual payment into bank account -> marks order Paid + credits bank balance (+500.00 -> 600.00).
            var payId = Guid.NewGuid();
            var paymentRequest = new RecordOrderManualPaymentRequest(payId, day.AddDays(1), 500.00m,
                "bank", bank.Id, null, "Виписка №7", orgId);
            (await admin.PostAsJsonAsync($"/api/v1/console/orders/{created.Number}/manual-payments",
                paymentRequest with { OrgId = Guid.NewGuid() }, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var afterPay = await (await admin.PostAsJsonAsync($"/api/v1/console/orders/{created.Number}/manual-payments",
                paymentRequest, Ct))
                .ReadAsync<ConsoleOrderDto>();
            afterPay.Status.ShouldBe(OrderStatus.Paid);
            afterPay.PaymentStatus.ShouldBe(PaymentStatus.Succeeded);
            afterPay.RefundLimit!.Value.ShouldBe("500.00");

            var bankAfterPay = (await admin.ReadAsync<List<MoneyAccountRow>>("/api/v1/console/accounting/accounts?org=" + orgId))
                .Single(a => a.Id == bank.Id);
            bankAfterPay.Balance.ShouldBe("600.00");

            // Once paid, guest order no longer shows unpaid IBAN prompt.
            var guestPaid = await client.ReadAsync<OrderDto>($"/api/v1/orders/{created.Number}?token={Uri.EscapeDataString(created.AccessToken)}");
            guestPaid.BankTransfer.ShouldBeNull();

            // 6. Reverse manual payment -> deletes ledger entry (bank back to 100.00) and reverts order to AwaitingPayment/Pending.
            var afterUndo = await (await admin.DeleteAsync($"/api/v1/console/orders/{created.Number}/manual-payments/{payId}", Ct))
                .ReadAsync<ConsoleOrderDto>();
            afterUndo.Status.ShouldBe(OrderStatus.AwaitingPayment);
            afterUndo.PaymentStatus.ShouldBe(PaymentStatus.Pending);
            afterUndo.RefundLimit!.Value.ShouldBe("0.00");
            afterUndo.RefundMethod.ShouldBeNull();
            afterUndo.Refundable.ShouldBeEmpty();
            (await admin.ReadAsync<List<MoneyAccountRow>>("/api/v1/console/accounting/accounts?org=" + orgId))
                .Single(a => a.Id == bank.Id).Balance.ShouldBe("100.00");
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/v1/console/settings/payments/bank-transfer",
                new SaveBankTransferSettingsRequest(false, null, null, null, null, null), Ct);
        }
    }

    [Fact]
    public async Task Manual_console_order_creation_and_item_editing_adjust_stock_reservations_atomically()
    {
        using var admin = await Staff.AdminAsync(api);
        using var client = api.CreateClient();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var prodA = await api.AddProductAsync("ruchnyi-instrument", "Товар А " + suffix, 100m, stock: 10);
        var prodB = await api.AddProductAsync("ruchnyi-instrument", "Товар Б " + suffix, 250m, stock: 8);
        var phone = CheckoutApiTests.UniquePhone();

        // 1. Create manual order directly from Console for 3 x prodA.
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/console/orders")
        {
            Content = JsonContent.Create(new ConsoleCreateOrderRequest(
                [new CartLineRequest(prodA.Id, 3)],
                "Іван Телефонний",
                phone,
                null,
                new DeliveryRequest(DeliveryCodes.Pickup, null, null),
                PaymentCodes.PayOnPickup,
                "Зателефонував клієнт",
                "Внутрішня примітка")),
        };
        req.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var created = await (await admin.SendAsync(req, Ct)).ReadAsync<ConsoleOrderDto>(HttpStatusCode.Created);
        created.Status.ShouldBe(OrderStatus.Confirmed);
        created.Total.Value.ShouldBe("300.00");
        created.CanEditItems.ShouldBeTrue();

        (await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == prodA.Id, Ct)))
            .ReservedQuantity.ShouldBe(3m);

        // 2. Edit order items: reduce prodA 3 -> 1, add 2 x prodB -> new total 100 + 500 = 600.00.
        var edited = await (await admin.PutAsJsonAsync($"/api/v1/console/orders/{created.Number}/items",
            new UpdateOrderItemsRequest([new CartLineRequest(prodA.Id, 1), new CartLineRequest(prodB.Id, 2)], "Клієнт змінив замовлення"), Ct))
            .ReadAsync<ConsoleOrderDto>();
        edited.Total.Value.ShouldBe("600.00");
        edited.Items.Count.ShouldBe(2);

        (await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == prodA.Id, Ct)))
            .ReservedQuantity.ShouldBe(1m);
        (await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == prodB.Id, Ct)))
            .ReservedQuantity.ShouldBe(2m);

        // 3. Remove prodA completely -> reserved goes to 0; then re-add prodA (2 pcs) -> tests PK re-activation cleanly!
        (await admin.PutAsJsonAsync($"/api/v1/console/orders/{created.Number}/items",
            new UpdateOrderItemsRequest([new CartLineRequest(prodB.Id, 2)], "Прибрали А"), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == prodA.Id, Ct)))
            .ReservedQuantity.ShouldBe(0m);

        var reAdded = await (await admin.PutAsJsonAsync($"/api/v1/console/orders/{created.Number}/items",
            new UpdateOrderItemsRequest([new CartLineRequest(prodA.Id, 2), new CartLineRequest(prodB.Id, 1)], "Повернули А"), Ct))
            .ReadAsync<ConsoleOrderDto>();
        reAdded.Total.Value.ShouldBe("450.00");
        (await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == prodA.Id, Ct)))
            .ReservedQuantity.ShouldBe(2m);
        (await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == prodB.Id, Ct)))
            .ReservedQuantity.ShouldBe(1m);

        // A text label cannot book cash. A linked advance blocks item editing.
        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{created.Number}/manual-payments",
            new RecordOrderManualPaymentRequest(Guid.NewGuid(), new DateOnly(2026, 11, 25), 100m, "cash", null, "Каса", "Аванс"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync($"/api/v1/console/orders/{created.Number}/manual-payments",
            new RecordOrderManualPaymentRequest(Guid.NewGuid(), new DateOnly(2026, 11, 25), 100.00m, "cash", await TestMoneyAccounts.CreateAsync(admin), "Каса", "Аванс"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync($"/api/v1/console/orders/{created.Number}/items",
            new UpdateOrderItemsRequest([new CartLineRequest(prodA.Id, 1)], "Спроба після оплати"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Online_card_payment_and_refund_affect_bank_on_their_statement_dates()
    {
        using var admin = await Staff.AdminAsync(api);
        using var client = api.CreateClient();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var prod = await api.AddProductAsync("ruchnyi-instrument", "Товар Картка " + suffix, 300m, stock: 5);
        var org = await (await admin.PostAsJsonAsync("/api/v1/console/accounting/references/organizations",
            new ReferenceRequest("ФОП Онлайн " + suffix), Ct)).ReadAsync<RegisterReference>();
        var orgId = Guid.Parse(org.Id);
        var bank = await (await admin.PostAsJsonAsync("/api/v1/console/accounting/accounts",
            new CreateMoneyAccountRequest(orgId, "Еквайринг " + suffix, "bank", null, 0.00m, new DateOnly(2026, 1, 1)), Ct))
            .ReadAsync<MoneyAccountRow>();

        var gatewaysBefore = await admin.ReadAsync<PaymentGatewaysDto>("/api/v1/console/settings/payments/gateways");
        try
        {
            // Link settlementAccountId on payment gateways.
            (await admin.PutAsJsonAsync("/api/v1/console/settings/payments/gateways",
                new SavePaymentGatewaysRequest(
                    gatewaysBefore.Revision,
                    gatewaysBefore.Mono.Enabled, null, false,
                    gatewaysBefore.LiqPay.Enabled, null, null, false,
                    gatewaysBefore.Wallets.Enabled, gatewaysBefore.Wallets.Provider,
                    bank.Id), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // Create and pay card order via Sandbox.
            var phone = CheckoutApiTests.UniquePhone();
            var created = await (await new CheckoutApiTests(api).PostOrderAsync(
                CheckoutApiTests.Order(prod.Id, 1, "300.00", phone) with { Payment = new PaymentRequest(PaymentCodes.Card) },
                Guid.NewGuid().ToString())).ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);

            var start = await (await client.PostWithKeyAsync(
                $"/api/v1/orders/{created.Number}/payments",
                new StartPaymentRequest(created.AccessToken))).ReadAsync<StartPaymentDto>();
            var invoiceId = start.PageUrl[(start.PageUrl.LastIndexOf('/') + 1)..];
            (await client.PostAsJsonAsync($"/api/v1/payments/sandbox/{invoiceId}/complete",
                new CompleteSandboxPaymentRequest("success", null), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            const string root = "/api/v1/console/accounting";
            async Task<MoneyAccountRow> Account(string filter = "") =>
                (await admin.ReadAsync<List<MoneyAccountRow>>(root + "/accounts?org=" + orgId + filter)).Single();
            var pending = await Account();
            pending.Balance.ShouldBe("0.00");
            pending.InTransit.ShouldBe("300.00");
            var payment = (await admin.ReadAsync<RegisterPage<MoneyTransactionRow>>(
                root + "/money-transactions?accountId=" + bank.Id)).Items.Single();
            payment.ValueDay.ShouldBeNull();
            var nextMonth = new DateOnly(payment.Day.Year, payment.Day.Month, 1).AddMonths(1);
            var settlementDay = nextMonth.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var csv = $"""
                payout_id;date;kind;order_number;source_id;amount
                S;{settlementDay};payout;;;294
                S;{settlementDay};payment;{created.Number};{start.PaymentId};300
                S;{settlementDay};fee;;;-6
                """;
            var url = $"{root}/accounts/{bank.Id}/payout-statements";
            foreach (var replay in new[] { false, true })
            {
                var result = await (await admin.PostAsJsonAsync(url, new ImportPayoutCsv(csv), Ct)).ReadAsync<List<PayoutResult>>();
                result.Single().PreviouslyImported.ShouldBe(replay);
            }
            var prior = await Account($"&asOf={nextMonth.AddDays(-1):yyyy-MM-dd}");
            prior.Balance.ShouldBe("0.00");
            prior.InTransit.ShouldBe("300.00");
            var settled = await Account("&asOf=" + settlementDay);
            settled.Balance.ShouldBe("294.00");
            settled.InTransit.ShouldBe("0.00");

            // An unsettled refund is owed to the acquirer until the bank records it.
            var refundReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/console/orders/{created.Number}/refunds")
            {
                Content = JsonContent.Create(new CreateRefundRequest([new RefundLineRequest(prod.Id, 1)], "Тест авто-повернення")),
            };
            refundReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            (await admin.SendAsync(refundReq, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            await api.ProcessOutboxAsync();

            var refunded = await Account();
            refunded.Balance.ShouldBe("294.00");
            refunded.InTransit.ShouldBe("-300.00");
        }
        finally
        {
            var current = await admin.ReadAsync<PaymentGatewaysDto>("/api/v1/console/settings/payments/gateways");
            await admin.PutAsJsonAsync("/api/v1/console/settings/payments/gateways",
                new SavePaymentGatewaysRequest(
                    current.Revision,
                    current.Mono.Enabled, null, false,
                    current.LiqPay.Enabled, null, null, false,
                    current.Wallets.Enabled, current.Wallets.Provider,
                    null), Ct);
        }
    }
}
