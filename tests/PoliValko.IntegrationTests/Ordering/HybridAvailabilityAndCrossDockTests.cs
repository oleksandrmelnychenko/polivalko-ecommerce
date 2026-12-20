using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.Catalog.Features.Storefront;
using PoliValko.Console.Features.Accounting;
using PoliValko.Infrastructure.Sync;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Cart;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.Ordering.Features.Shop;
using PoliValko.Ordering.Jobs;
using PoliValko.Payments.Domain;
using PoliValko.Payments.Features.Checkout;
using PoliValko.Payments.Features.Processing;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

[Collection("Payment settings")]
public sealed class HybridAvailabilityAndCrossDockTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_the_quote_reports_a_shortfall_and_allows_ordering_above_shelf_stock()
    {
        var inStockProduct = await api.AddProductAsync("vse-dlia-polyvu", "Дощувач без цифр залишку", 150m, stock: 2);
        var soldOutProduct = await api.AddProductAsync("vse-dlia-polyvu", "Товар без залишку", 90m, stock: 0);

        using var shopper = await Accounts.AnonymousAsync(api);

        // 1. /api/v1/catalog/availability returns InStock without leaking available/availableQuantity.
        var availResp = await shopper.GetAsync($"/api/v1/catalog/availability?ids={inStockProduct.Id},{soldOutProduct.Id}", Ct);
        availResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var availJson = await availResp.Content.ReadAsStringAsync(Ct);
        availJson.ShouldNotContain("\"available\"");
        availJson.ShouldNotContain("\"availableQuantity\"");
        var availItems = JsonSerializer.Deserialize<List<ProductAvailabilityDto>>(availJson, TestJson.Options)!
            .ToDictionary(x => x.ProductId);
        availItems[inStockProduct.Id].InStock.ShouldBeTrue();
        availItems[soldOutProduct.Id].InStock.ShouldBeFalse();

        // 2. /api/v1/cart allows quantity 25 (> shelf stock 2) without insufficient_stock or availableQuantity.
        var opened = await (await shopper.PostAsync("/api/v1/cart/open", null, Ct)).ReadAsync<ServerCartDto>();
        var saveResp = await shopper.PutJsonAsync("/api/v1/cart/", new SaveCartRequest(opened.Id, opened.Revision, [new(inStockProduct.Id, 25)]));
        saveResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var cartJson = await saveResp.Content.ReadAsStringAsync(Ct);
        cartJson.ShouldNotContain("\"availableQuantity\"");
        cartJson.ShouldNotContain("\"available\"");
        var cart = JsonSerializer.Deserialize<ServerCartDto>(cartJson, TestJson.Options)!;
        var cartLine = cart.Items.ShouldHaveSingleItem();
        cartLine.InStock.ShouldBeTrue();
        cartLine.Issue.ShouldBeNull();
        cartLine.Shortage.ShouldBeNull();
        cartLine.Quantity.ShouldBe(25);

        // 3. /api/v1/checkout/quote prices full 25 units, never flags insufficient_stock, and sets RequiresConfirmation = true.
        var quoteResp = await shopper.PostAsJsonAsync(
            "/api/v1/checkout/quote",
            new QuoteRequest([new(inStockProduct.Id, 25), new(soldOutProduct.Id, 1)]),
            TestJson.Options,
            Ct);
        quoteResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var quoteJson = await quoteResp.Content.ReadAsStringAsync(Ct);
        quoteJson.ShouldNotContain("\"availableQuantity\"");
        quoteJson.ShouldNotContain("\"insufficient_stock\"");
        var quote = JsonSerializer.Deserialize<QuoteDto>(quoteJson, TestJson.Options)!;
        quote.Items[0].InStock.ShouldBeTrue();
        quote.Items[0].Issue.ShouldBeNull();
        quote.Items[0].LineTotal.ShouldBe(MoneyDto.Hryvnia(3750m));
        quote.Items[0].Shortage.ShouldBe(new StockShortageDto(23, true));
        quote.Items[1].Shortage.ShouldBeNull();
        quote.Items[1].InStock.ShouldBeFalse();
        quote.Items[1].Issue.ShouldBe(QuoteIssues.Unavailable);
        quote.Items[1].LineTotal.ShouldBe(MoneyDto.Hryvnia(0m));
        quote.RequiresConfirmation.ShouldBeTrue();

        // 4. Attempting to order a completely unavailable product returns 409 without leaking numeric stock.
        var rejected = await new CheckoutApiTests(api).PostOrderAsync(
            CheckoutApiTests.Order(soldOutProduct.Id, 2, "180.00", CheckoutApiTests.UniquePhone()),
            Guid.NewGuid().ToString());
        rejected.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problemJson = await rejected.Content.ReadAsStringAsync(Ct);
        problemJson.ShouldNotContain("\"availableQuantity\"");
        problemJson.ShouldNotContain("\"available\"");
    }

    [Fact]
    public async Task Supplier_availability_enforces_partner_toggle_buffer_freshness_margin_and_product_modes()
    {
        using var admin = await Staff.AdminAsync(api);
        using var guest = api.CreateClient();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var product = await api.AddProductAsync("vse-dlia-polyvu", $"Клапан під постачальника {suffix}", 200m, stock: 0);
        var partnerId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(
            "/api/v1/console/accounting/partners",
            new NewPartner(partnerId, $"Постачальник Гібрид {suffix}", "juridical", "Постачальники"),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await admin.PutAsJsonAsync(
            $"/api/v1/console/accounting/partners/{partnerId}/offers",
            new
            {
                productId = product.Id,
                purchasePrice = 130m,
                stockQuantity = 5m,
                supplierSku = $"SUP-HYB-{suffix}",
                supplierTitle = "Клапан постачальника",
                leadTimeDays = 3,
            },
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        async Task<ProductAvailabilityDto> LiveAsync() =>
            (await guest.ReadAsync<List<ProductAvailabilityDto>>($"/api/v1/catalog/availability?ids={product.Id}")).Single();

        // By default partner shop_enabled is not active -> out of stock.
        (await LiveAsync()).InStock.ShouldBeFalse();

        // Enable supplier for storefront with min buffer = 2, freshness = 7 days, default lead time = 3 days.
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.supplier_shop_settings(partner_id, shop_enabled, min_stock_quantity, freshness_days, default_lead_time_days, updated_at)
            VALUES ({partnerId}, true, 2, 7, 3, now())
            ON CONFLICT (partner_id) DO UPDATE SET
                shop_enabled = EXCLUDED.shop_enabled,
                min_stock_quantity = EXCLUDED.min_stock_quantity,
                freshness_days = EXCLUDED.freshness_days,
                default_lead_time_days = EXCLUDED.default_lead_time_days,
                updated_at = now()
            """, Ct));

        var enabled = await LiveAsync();
        enabled.InStock.ShouldBeTrue();
        enabled.DeliveryNote.ShouldBe("відправлення 1–3 дн.");

        // Buffer check: min_stock_quantity = 10 > offer stock 5 -> out of stock.
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.supplier_shop_settings SET min_stock_quantity = 10 WHERE partner_id = {partnerId}
            """, Ct));
        (await LiveAsync()).InStock.ShouldBeFalse();

        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.supplier_shop_settings SET min_stock_quantity = 2 WHERE partner_id = {partnerId}
            """, Ct));
        (await LiveAsync()).InStock.ShouldBeTrue();

        // Freshness TTL check: stale offer older than 7 days -> out of stock.
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.supplier_offers SET updated_at = now() - interval '9 days'
            WHERE partner_id = {partnerId} AND product_id = {product.Id}
            """, Ct));
        (await LiveAsync()).InStock.ShouldBeFalse();

        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.supplier_offers SET updated_at = now()
            WHERE partner_id = {partnerId} AND product_id = {product.Id}
            """, Ct));
        (await LiveAsync()).InStock.ShouldBeTrue();

        // Per-offer disable flag -> out of stock.
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.supplier_offers SET is_disabled = true
            WHERE partner_id = {partnerId} AND product_id = {product.Id}
            """, Ct));
        (await LiveAsync()).InStock.ShouldBeFalse();

        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.supplier_offers SET is_disabled = false
            WHERE partner_id = {partnerId} AND product_id = {product.Id}
            """, Ct));
        (await LiveAsync()).InStock.ShouldBeTrue();

        // Margin guard: purchase_price >= retail price (200) -> out of stock.
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.supplier_offers SET purchase_price = 205
            WHERE partner_id = {partnerId} AND product_id = {product.Id}
            """, Ct));
        (await LiveAsync()).InStock.ShouldBeFalse();

        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.supplier_offers SET purchase_price = 130
            WHERE partner_id = {partnerId} AND product_id = {product.Id}
            """, Ct));
        (await LiveAsync()).InStock.ShouldBeTrue();

        // Product-level availability_mode overrides:
        (await admin.PutAsJsonAsync(
            $"/api/v1/console/catalog/products/{product.Id}/availability-mode",
            new SetProductAvailabilityModeRequest(ProductAvailabilityModes.WarehouseOnly),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LiveAsync()).InStock.ShouldBeFalse();

        (await admin.PutAsJsonAsync(
            $"/api/v1/console/catalog/products/{product.Id}/availability-mode",
            new SetProductAvailabilityModeRequest(ProductAvailabilityModes.ForceInStock),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var forcedIn = await LiveAsync();
        forcedIn.InStock.ShouldBeTrue();
        forcedIn.DeliveryNote.ShouldNotBeNullOrWhiteSpace();

        // Even with own warehouse stock > 0, force_out_of_stock stops sales.
        await api.WithDbAsync(db => db.Set<ProductStock>().Where(s => s.ProductId == product.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Quantity, 5m), Ct));
        (await admin.PutAsJsonAsync(
            $"/api/v1/console/catalog/products/{product.Id}/availability-mode",
            new SetProductAvailabilityModeRequest(ProductAvailabilityModes.ForceOutOfStock),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LiveAsync()).InStock.ShouldBeFalse();

        (await admin.PutAsJsonAsync(
            $"/api/v1/console/catalog/products/{product.Id}/availability-mode",
            new SetProductAvailabilityModeRequest(ProductAvailabilityModes.Auto),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var backToOwnStock = await LiveAsync();
        backToOwnStock.InStock.ShouldBeTrue();
        backToOwnStock.DeliveryNote.ShouldBeNull();
    }

    [Fact]
    public async Task Split_reservation_sets_awaiting_confirmation_blocks_premature_shipping_confirms_card_payment_and_allocates_shortage()
    {
        using var admin = await Staff.AdminAsync(api);
        using var client = api.CreateClient();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var product = await api.AddProductAsync("vse-dlia-polyvu", $"Насос під дозабір {suffix}", 300m, stock: 2);
        var regularProduct = await api.AddProductAsync("vse-dlia-polyvu", $"Шланг на складі {suffix}", 100m, stock: 10);

        var orgId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var account = $"crossdock-{suffix}";
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.references(id, source_account, kind, source_id, title)
            VALUES ({orgId}, {account}, 'organization', 'org-1', 'ФОП Дозабір'),
                   ({storeId}, {account}, 'store', 'store-1', 'Основний склад');
            INSERT INTO accounting.warehouse_stock(org_id, store_id, product_id, quantity)
            VALUES ({orgId}, {storeId}, {product.Id}, 2),
                   ({orgId}, {storeId}, {regularProduct.Id}, 10);
            """, Ct));

        await api.WithScopeAsync(async sp =>
        {
            var connected = await sp.GetRequiredService<ICatalogWarehouseSource>()
                .ConnectBulkAsync(orgId, storeId, overwriteExisting: false, Ct);
            connected.Connected.ShouldBe(2);
            return 0;
        });

        var partnerId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(
            "/api/v1/console/accounting/partners",
            new NewPartner(partnerId, $"Постачальник Дозабір {suffix}", "juridical", "Постачальники"),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync(
            $"/api/v1/console/accounting/partners/{partnerId}/offers",
            new
            {
                productId = product.Id,
                purchasePrice = 190m,
                stockQuantity = 10m,
                supplierSku = $"SUP-CD-{suffix}",
                supplierTitle = "Насос опт",
                leadTimeDays = 2,
            },
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.supplier_shop_settings(partner_id, shop_enabled, min_stock_quantity, freshness_days, default_lead_time_days, updated_at)
            VALUES ({partnerId}, true, 1, 14, 2, now())
            """, Ct));

        // Regular order without shortage for filter comparison.
        var regularOrder = await TestOrders.PlaceAsync(api, regularProduct.Id, 1, 100m, CheckoutApiTests.UniquePhone());

        // Customer places Card order for 5 units when warehouse has 2 free -> split reserve (2 warehouse + 3 shortage).
        var phone = CheckoutApiTests.UniquePhone();
        var orderReq = CheckoutApiTests.Order(product.Id, 5, "1500.00", phone) with
        {
            Payment = new PaymentRequest(PaymentCodes.Card),
        };
        var created = await (await new CheckoutApiTests(api).PostOrderAsync(orderReq, Guid.NewGuid().ToString()))
            .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);

        created.Status.ShouldBe(OrderStatus.AwaitingConfirmation);
        created.PaymentStatus.ShouldBe(PaymentStatus.Pending);
        created.PaymentRequired.ShouldBeFalse();

        // Online card payment is blocked until staff confirms the order.
        var prematurePay = await client.PostWithKeyAsync(
            $"/api/v1/orders/{created.Number}/payments",
            new StartPaymentRequest(created.AccessToken));
        prematurePay.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await prematurePay.ProblemCodeAsync()).ShouldBe("payments.not_payable");

        // Shelf stock never went negative: Quantity = 2, ReservedQuantity = 2.
        var shelf = await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == product.Id, Ct));
        (shelf.Quantity, shelf.ReservedQuantity).ShouldBe((2m, 2m));

        // Console detail & ?shortage=true list filter expose exact split reservation counts.
        var detail = await admin.ReadAsync<ConsoleOrderDto>($"/api/v1/console/orders/{created.Number}");
        detail.HasShortage.ShouldBeTrue();
        detail.ShortageQuantity.ShouldBe(3);
        var detailItem = detail.Items.ShouldHaveSingleItem();
        detailItem.ReservedQuantity.ShouldBe(2);
        detailItem.ShortageQuantity.ShouldBe(3);

        var shortageList = await admin.ReadAsync<PagedResponse<ConsoleOrderListItemDto>>("/api/v1/console/orders?shortage=true&pageSize=100");
        var listedShortage = shortageList.Items.Single(o => o.Number == created.Number);
        listedShortage.HasShortage.ShouldBeTrue();
        listedShortage.ShortageQuantity.ShouldBe(3);
        shortageList.Items.ShouldNotContain(o => o.Number == regularOrder.Number);

        // Staff confirms the AwaitingConfirmation order -> transitions cleanly to AwaitingPayment and unlocks card payment!
        var confirmed = await (await admin.PostAsJsonAsync(
                $"/api/v1/console/orders/{created.Number}/status",
                new ChangeOrderStatusRequest(OrderStatus.Confirmed, "Постачальник підтвердив дозабір 3 шт."),
                Ct))
            .ReadAsync<ConsoleOrderDto>();
        confirmed.Status.ShouldBe(OrderStatus.AwaitingPayment);

        var guestAfterConfirm = await client.ReadAsync<OrderDto>(
            $"/api/v1/orders/{created.Number}?token={Uri.EscapeDataString(created.AccessToken)}");
        guestAfterConfirm.CanPay.ShouldBeTrue();

        var startPay = await (await client.PostWithKeyAsync(
                $"/api/v1/orders/{created.Number}/payments",
                new StartPaymentRequest(created.AccessToken)))
            .ReadAsync<StartPaymentDto>();
        var invoiceId = startPay.PageUrl[(startPay.PageUrl.LastIndexOf('/') + 1)..];
        (await client.PostAsJsonAsync(
            $"/api/v1/payments/sandbox/{invoiceId}/complete",
            new CompleteSandboxPaymentRequest("success", null),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Attempting to ship before shortage is received & allocated is blocked with 409!
        var blockedShip = await admin.PostAsJsonAsync(
            $"/api/v1/console/orders/{created.Number}/status",
            new ChangeOrderStatusRequest(OrderStatus.Shipped, "Спроба ранньої відправки"),
            Ct);
        blockedShip.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await blockedShip.ProblemCodeAsync()).ShouldBe("ordering.shortage_unfulfilled");

        // Supplier goods arrive (+3 -> total 5 in warehouse & catalog.product_stock), then staff allocates shortage.
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.warehouse_stock SET quantity = 5
            WHERE org_id = {orgId} AND store_id = {storeId} AND product_id = {product.Id};
            UPDATE catalog.product_stock SET quantity = 5, updated_at = now()
            WHERE product_id = {product.Id};
            """, Ct));

        var allocated = await (await admin.PostAsJsonAsync(
                $"/api/v1/console/orders/{created.Number}/allocate-shortage",
                new { },
                Ct))
            .ReadAsync<ConsoleOrderDto>();
        allocated.HasShortage.ShouldBeFalse();
        allocated.ShortageQuantity.ShouldBe(0);
        allocated.Items.Single().ReservedQuantity.ShouldBe(5);
        allocated.Items.Single().ShortageQuantity.ShouldBe(0);

        var shelfAfterAlloc = await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == product.Id, Ct));
        (shelfAfterAlloc.Quantity, shelfAfterAlloc.ReservedQuantity).ShouldBe((5m, 5m));

        var shortageListAfter = await admin.ReadAsync<PagedResponse<ConsoleOrderListItemDto>>("/api/v1/console/orders?shortage=true&pageSize=100");
        shortageListAfter.Items.ShouldNotContain(o => o.Number == created.Number);

        // Now shipping succeeds in one parcel and writes off all 5 units cleanly!
        var shipped = await admin.PostAsJsonAsync(
            $"/api/v1/console/orders/{created.Number}/status",
            new ChangeOrderStatusRequest(OrderStatus.Shipped, "Повністю скомплектовано та відправлено"),
            Ct);
        shipped.StatusCode.ShouldBe(HttpStatusCode.OK);

        var shelfAfterShip = await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == product.Id, Ct));
        (shelfAfterShip.Quantity, shelfAfterShip.ReservedQuantity).ShouldBe((0m, 0m));
    }

    [Fact]
    public async Task Updating_order_items_cancels_stale_invoice_opens_fresh_amount_invoice_and_rejects_stale_amount_webhook()
    {
        using var admin = await Staff.AdminAsync(api);
        using var client = api.CreateClient();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var prod = await api.AddProductAsync("ruchnyi-instrument", $"Секатор P0 інвойс {suffix}", 300m, stock: 10);

        // Part A: UpdateOrderItems enqueues PaymentCancellationRequested AND StartPayment refuses to reuse stale-amount invoice.
        var order1 = await (await new CheckoutApiTests(api).PostOrderAsync(
                CheckoutApiTests.Order(prod.Id, 1, "300.00", CheckoutApiTests.UniquePhone()) with
                {
                    Payment = new PaymentRequest(PaymentCodes.Card),
                },
                Guid.NewGuid().ToString()))
            .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);

        var firstInvoice = await (await client.PostWithKeyAsync(
                $"/api/v1/orders/{order1.Number}/payments",
                new StartPaymentRequest(order1.AccessToken)))
            .ReadAsync<StartPaymentDto>();

        var updated = await (await admin.PutAsJsonAsync(
                $"/api/v1/console/orders/{order1.Number}/items",
                new UpdateOrderItemsRequest([new CartLineRequest(prod.Id, 2)], "Клієнт попросив 2 шт."),
                Ct))
            .ReadAsync<ConsoleOrderDto>();
        updated.Total.Value.ShouldBe("600.00");

        var order1Id = await api.WithDbAsync(db => db.Set<Order>().Where(o => o.Number == order1.Number).Select(o => o.Id).SingleAsync(Ct));
        var cancelQueued = await api.WithDbAsync(async db =>
            (await db.OutboxMessages.Where(m => m.Type == PaymentCancellationRequested.Type).Select(m => m.Payload).ToListAsync(Ct))
            .Count(p => p.Contains(order1Id.ToString(), StringComparison.OrdinalIgnoreCase)));
        cancelQueued.ShouldBeGreaterThanOrEqualTo(1);

        // Even before outbox runs, StartPayment withdraws the 300.00 invoice and opens a new 600.00 invoice.
        var secondInvoice = await (await client.PostWithKeyAsync(
                $"/api/v1/orders/{order1.Number}/payments",
                new StartPaymentRequest(order1.AccessToken)))
            .ReadAsync<StartPaymentDto>();
        secondInvoice.PaymentId.ShouldNotBe(firstInvoice.PaymentId);

        var storedFirst = await api.WithDbAsync(db => db.Set<Payment>().AsNoTracking().SingleAsync(p => p.Id == firstInvoice.PaymentId, Ct));
        storedFirst.Status.ShouldBe(PaymentAttemptStatus.Expired);
        storedFirst.FailureReason.ShouldBe(StartPayment.AmountChangedReason);

        var storedSecond = await api.WithDbAsync(db => db.Set<Payment>().AsNoTracking().SingleAsync(p => p.Id == secondInvoice.PaymentId, Ct));
        storedSecond.Amount.ShouldBe(600m);

        // Part B: If a late webhook arrives for an old 400.00 invoice after order total increased to 800.00, order is NOT marked Paid!
        var prod2 = await api.AddProductAsync("ruchnyi-instrument", $"Лопата P0 вебхук {suffix}", 400m, stock: 10);
        var order2 = await (await new CheckoutApiTests(api).PostOrderAsync(
                CheckoutApiTests.Order(prod2.Id, 1, "400.00", CheckoutApiTests.UniquePhone()) with
                {
                    Payment = new PaymentRequest(PaymentCodes.Card),
                },
                Guid.NewGuid().ToString()))
            .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);

        var staleStart = await (await client.PostWithKeyAsync(
                $"/api/v1/orders/{order2.Number}/payments",
                new StartPaymentRequest(order2.AccessToken)))
            .ReadAsync<StartPaymentDto>();
        var staleInvoiceId = staleStart.PageUrl[(staleStart.PageUrl.LastIndexOf('/') + 1)..];

        (await admin.PutAsJsonAsync(
            $"/api/v1/console/orders/{order2.Number}/items",
            new UpdateOrderItemsRequest([new CartLineRequest(prod2.Id, 2)], "Збільшили до 2 шт."),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var webhookBody = JsonSerializer.SerializeToUtf8Bytes(new
        {
            invoiceId = staleInvoiceId,
            status = "success",
            amount = "400.00",
            modifiedDate = DateTimeOffset.UtcNow,
        });
        var webhookReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments/webhooks/sandbox")
        {
            Content = new ByteArrayContent(webhookBody),
        };
        webhookReq.Headers.Add(
            "X-Sandbox-Signature",
            Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(ApiFactory.SandboxSecret), webhookBody)));
        (await client.SendAsync(webhookReq, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var order2After = await admin.ReadAsync<ConsoleOrderDto>($"/api/v1/console/orders/{order2.Number}");
        order2After.Status.ShouldBe(OrderStatus.AwaitingPayment);
        order2After.PaymentStatus.ShouldBe(PaymentStatus.Pending);

        var stalePaymentRow = await api.WithDbAsync(db => db.Set<Payment>().AsNoTracking().SingleAsync(p => p.Id == staleStart.PaymentId, Ct));
        stalePaymentRow.Status.ShouldBe(PaymentAttemptStatus.Succeeded);
        stalePaymentRow.FailureReason.ShouldBe(PaymentProcessor.OrderAmountMismatchNote);

        var alerts = await api.WithDbAsync(async db =>
            (await db.OutboxMessages.Where(m => m.Type == IntegrationAlert.Type).Select(m => m.Payload).ToListAsync(Ct))
            .Where(p => p.Contains(order2.Number, StringComparison.Ordinal))
            .ToList());
        alerts.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Unpaid_bank_transfer_orders_expire_after_72_hours_and_release_stock_unless_partially_paid()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var product = await api.AddProductAsync("ruchnyi-instrument", $"Товар експірації IBAN {suffix}", 200m, stock: 6);

        var org = await (await admin.PostAsJsonAsync(
                "/api/v1/console/accounting/references/organizations",
                new ReferenceRequest("ФОП Експірація IBAN " + suffix),
                Ct))
            .ReadAsync<RegisterReference>();
        var orgId = Guid.Parse(org.Id);
        var bank = await (await admin.PostAsJsonAsync(
                "/api/v1/console/accounting/accounts",
                new CreateMoneyAccountRequest(orgId, "IBAN рахунок " + suffix, "bank", "UA213223130000026007233566001", 0m, new DateOnly(2026, 1, 1)),
                Ct))
            .ReadAsync<MoneyAccountRow>();

        try
        {
            (await admin.PutAsJsonAsync(
                "/api/v1/console/settings/payments/bank-transfer",
                new SaveBankTransferSettingsRequest(true, "ФОП Тест", "1234567890", "UA213223130000026007233566001", "ПриватБанк", "Оплата №{number}"),
                Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            async Task<OrderCreatedDto> PlaceIbanOrderAsync()
            {
                var req = CheckoutApiTests.Order(product.Id, 2, "400.00", CheckoutApiTests.UniquePhone()) with
                {
                    Payment = new PaymentRequest(PaymentCodes.BankTransfer),
                };
                return await (await new CheckoutApiTests(api).PostOrderAsync(req, Guid.NewGuid().ToString()))
                    .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
            }

            var expiredOrder = await PlaceIbanOrderAsync();
            var partialPaidOrder = await PlaceIbanOrderAsync();
            var recentOrder = await PlaceIbanOrderAsync();

            (await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == product.Id, Ct)))
                .ReservedQuantity.ShouldBe(6m);

            // Record a partial manual payment on partialPaidOrder so expiry job leaves it untouched.
            (await admin.PostAsJsonAsync(
                $"/api/v1/console/orders/{partialPaidOrder.Number}/manual-payments",
                new RecordOrderManualPaymentRequest(Guid.NewGuid(), new DateOnly(2026, 11, 20), 100m, "bank", bank.Id, null, "Частковий аванс", orgId),
                Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            var oldTimestamp = DateTimeOffset.UtcNow.AddHours(-75);
            await api.WithDbAsync(async db =>
            {
                var oldIds = await db.Set<Order>()
                    .Where(o => o.Number == expiredOrder.Number || o.Number == partialPaidOrder.Number)
                    .Select(o => o.Id)
                    .ToArrayAsync(Ct);
                await db.Set<Order>()
                    .Where(o => oldIds.Contains(o.Id))
                    .ExecuteUpdateAsync(s => s.SetProperty(o => o.CreatedAt, oldTimestamp), Ct);
                await db.Set<OrderStatusChange>()
                    .Where(h => oldIds.Contains(h.OrderId))
                    .ExecuteUpdateAsync(s => s.SetProperty(h => h.At, oldTimestamp), Ct);
                return 0;
            });

            await api.WithScopeAsync(services => UnpaidOrderExpiryJob.ExpireAsync(services, Ct));

            var statuses = await api.WithDbAsync(db => db.Set<Order>()
                .AsNoTracking()
                .Where(o => o.Number == expiredOrder.Number || o.Number == partialPaidOrder.Number || o.Number == recentOrder.Number)
                .ToDictionaryAsync(o => o.Number, o => o.Status, Ct));

            statuses[expiredOrder.Number].ShouldBe(OrderStatus.Cancelled);
            statuses[partialPaidOrder.Number].ShouldBe(OrderStatus.AwaitingPayment);
            statuses[recentOrder.Number].ShouldBe(OrderStatus.AwaitingPayment);

            // expiredOrder released its 2 units -> 4 units remain reserved.
            (await api.WithDbAsync(db => db.Set<ProductStock>().AsNoTracking().SingleAsync(s => s.ProductId == product.Id, Ct)))
                .ReservedQuantity.ShouldBe(4m);
        }
        finally
        {
            await admin.PutAsJsonAsync(
                "/api/v1/console/settings/payments/bank-transfer",
                new SaveBankTransferSettingsRequest(false, null, null, null, null, null),
                Ct);
        }
    }
}
