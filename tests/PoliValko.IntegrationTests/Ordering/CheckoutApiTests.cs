using System.Data.Common;
using PoliValko.Infrastructure.Settings;
using PoliValko.Ordering.Features.Shop;
using PoliValko.Ordering.Features.Notifications;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Delivery.Features.Storefront;
using PoliValko.Delivery.Contracts;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Jobs;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class CheckoutApiTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HttpClient _client = api.CreateClient();

    [Fact]
    public async Task Only_a_consented_checkout_enqueues_one_matching_purchase_without_customer_details()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsStore>();
        const string pixel = "123456789012345";
        var original = await settings.GetAsync<ShopSettingsDto>(ShopSettingsStore.SettingsKey, Ct);
        var shop = original ?? new ShopSettingsDto(new ShopSellerDto("Магазин", null, null, null, null, null), []);
        await settings.SaveAsync(ShopSettingsStore.SettingsKey, shop with { MetaPixelId = pixel, MetaPixelEnabled = true }, "test", Ct);
        try
        {
            var item = await api.AddProductAsync("hospodarchi-tovary", "Горщик", 80m, stock: 10);
            using var browser = api.CreateClient();
            browser.DefaultRequestHeaders.UserAgent.ParseAdd("TestBrowser/1.0");
            var request = Order(item.Id, 2, "160.00", UniquePhone()) with { MetaBrowserId = "fb.1.1700000000000.123456" };
            Task<List<string>> Events() => api.WithDbAsync(db => db.OutboxMessages
                .Where(m => m.Type == MetaPurchase.Type).Select(m => m.Payload).ToListAsync(Ct));
            var before = (await Events()).Count;
            (await PostOrderAsync(request, Guid.NewGuid().ToString(), browser)).EnsureSuccessStatusCode();
            (await Events()).Count.ShouldBe(before);
            var consented = request with { ConsentedPixelId = pixel };
            var key = Guid.NewGuid().ToString();
            var response = await PostOrderAsync(consented, key, browser);
            var order = (await response.Content.ReadFromJsonAsync<OrderCreatedDto>(TestJson.Options, Ct))!;
            (await PostOrderAsync(consented, key, browser)).EnsureSuccessStatusCode();
            var events = await Events();
            events.Count.ShouldBe(before + 1);
            var payload = events.Single(s => s.Contains(order.Number, StringComparison.Ordinal));
            payload.ShouldNotContain(request.Customer!.Phone!);
            var message = System.Text.Json.JsonSerializer.Deserialize<MetaPurchase>(payload, TestJson.Options)!;
            message.Total.ShouldBe(160m);
            message.Items.Single().Quantity.ShouldBe(2);
            var fake = new CaptureMeta();
            var config = new Microsoft.Extensions.Configuration.ConfigurationManager { ["MetaConversions:AccessToken"] = "test-only" };
            await new SendMetaPurchase(settings, config, fake).HandleAsync(message, Ct);
            using var result = System.Text.Json.JsonDocument.Parse(fake.Body!);
            var purchase = result.RootElement.GetProperty("data")[0];
            purchase.GetProperty("event_id").GetString().ShouldBe("order-" + order.Number);
            purchase.GetProperty("custom_data").GetProperty("value").GetDecimal().ShouldBe(160m);
        }
        finally
        {
            await settings.SaveAsync(ShopSettingsStore.SettingsKey, original, "test", Ct);
        }
    }

    private sealed class CaptureMeta : HttpMessageHandler, IHttpClientFactory
    {
        public string? Body { get; private set; }
        public HttpClient CreateClient(string name) => new(this, false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Bundle_has_own_price_and_reserves_consumes_and_returns_components()
    {
        using var admin = await Staff.AdminAsync(api);
        var bundle = await api.AddProductAsync("hospodarchi-tovary", "Для розсади", 90m, stock: 0);
        var a = await api.AddProductAsync("hospodarchi-tovary", "Субстрат", 40m, stock: 2);
        var b = await api.AddProductAsync("hospodarchi-tovary", "Касета", 20m, stock: 4);
        var aCode = a.Id.ToString("N");
        var bCode = b.Id.ToString("N");
        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == bundle.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.NavkoloId, "local:" + bundle.Id.ToString("N")), Ct));
        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == a.Id || p.Id == b.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.SourceCode, p => p.Id == a.Id ? aCode : bCode), Ct));
        var route = $"/api/v1/console/catalog/products/{bundle.Id}/bundle";
        var parts = new[] { new { code = aCode, units = 2 }, new { code = bCode, units = 1 } };
        (await admin.PutAsJsonAsync(route, parts, Ct)).EnsureSuccessStatusCode();
        var url = $"/api/v1/products/{bundle.Slug}";
        var details = await _client.ReadAsync<PoliValko.Catalog.Features.Storefront.ProductDetailsDto>(url);
        async Task<bool> LiveAsync() => (await _client.ReadAsync<List<PoliValko.Catalog.Features.Storefront.ProductAvailabilityDto>>(
            $"/api/v1/catalog/availability?ids={bundle.Id}")).Single().InStock;
        (await LiveAsync()).ShouldBeTrue();
        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == a.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeliveryRestriction, DeliveryRestrictions.NoPostomat), Ct));
        var kitQuote = await _client.PostAsJsonAsync("/api/v1/checkout/quote", new QuoteRequest([new(bundle.Id, 1)]), TestJson.Options, Ct);
        (await kitQuote.ReadAsync<QuoteDto>(HttpStatusCode.OK)).DeliveryRestriction.ShouldBe(DeliveryRestrictions.NoPostomat);
        details.Bundle!.Count.ShouldBe(2);
        details.BundleSavings.ShouldNotBeNull();
        details.InStock.ShouldBeTrue();
        var mixed = Order(bundle.Id, 1, "130.00", UniquePhone()) with { Items = [new(bundle.Id, 1), new(a.Id, 1)] };
        (await PostOrderAsync(mixed, Guid.NewGuid().ToString())).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var purchase = await PostOrderAsync(Order(bundle.Id, 1, "90.00", UniquePhone()), Guid.NewGuid().ToString());
        purchase.StatusCode.ShouldBe(HttpStatusCode.Created);
        var number = (await purchase.ReadAsync<OrderCreatedDto>(HttpStatusCode.Created)).Number;
        var orderId = await api.WithDbAsync(db => db.Set<Order>().Where(o => o.Number == number).Select(o => o.Id).SingleAsync(Ct));
        (await _client.ReadAsync<PoliValko.Catalog.Features.Storefront.ProductDetailsDto>(url)).InStock.ShouldBeFalse();
        (await LiveAsync()).ShouldBeFalse();
        (await admin.PutAsJsonAsync(route, parts, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PoliValkoDbContext>();
        var reservations = scope.ServiceProvider.GetRequiredService<ICatalogReservations>();
        await using var tx = await db.Database.BeginTransactionAsync(Ct);
        await reservations.ConsumeAsync(orderId, Ct);
        async Task<decimal> Stock(Guid id) => await db.Set<ProductStock>().Where(x => x.ProductId == id).Select(x => x.Quantity).SingleAsync(Ct);
        (await Stock(a.Id)).ShouldBe(0m);
        (await Stock(b.Id)).ShouldBe(3m);
        await reservations.ApplyRefundAsync(orderId, new Dictionary<Guid, int> { [bundle.Id] = 1 }, true, Ct);
        (await Stock(a.Id)).ShouldBe(2m);
        (await Stock(b.Id)).ShouldBe(4m);
        await tx.CommitAsync(Ct);
    }

    [Fact]
    public async Task Separate_recipient_and_comment_are_saved_without_replacing_buyer()
    {
        var product = await api.AddProductAsync("ruchnyi-instrument", "Товар іншому отримувачу", 125m, stock: 3);
        var request = Order(product.Id, 1, "125.00", UniquePhone()) with
        {
            Recipient = new RecipientRequest("  Іван Отримувач  ", "067 123 45 67"),
            Comment = "  Передати після 15:00  ",
            NoCallback = true,
        };
        var response = await PostOrderAsync(request, Guid.NewGuid().ToString());
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var created = (await response.Content.ReadFromJsonAsync<OrderCreatedDto>(TestJson.Options, Ct))!;
        var stored = await api.WithDbAsync(db => db.Set<Order>().AsNoTracking().SingleAsync(o => o.Number == created.Number, Ct));
        stored.CustomerName.ShouldBe(request.Customer!.Name);
        stored.CustomerPhone.ShouldBe(request.Customer.Phone);
        stored.RecipientName.ShouldBe("Іван Отримувач");
        stored.RecipientPhone.ShouldBe("+380671234567");
        stored.Comment.ShouldBe("Передати після 15:00");
        stored.NoCallback.ShouldBeTrue();
        var view = await _client.GetFromJsonAsync<OrderDto>($"/api/v1/orders/{created.Number}?token={Uri.EscapeDataString(created.AccessToken)}", TestJson.Options, Ct);
        view!.Delivery.RecipientName.ShouldBe("Іван Отримувач");
        view.Delivery.RecipientPhone.ShouldBe("+380 67 *** ** 67");
    }

    [Theory]
    [InlineData("", "+380671234567", "recipient.name")]
    [InlineData("Петренко", "+380671234567", "recipient.name")]
    [InlineData("Петренко, 123", "+380671234567", "recipient.name")]
    [InlineData("Іван Отримувач", "123", "recipient.phone")]
    public async Task Invalid_recipient_is_rejected_without_creating_order(string name, string phone, string field)
    {
        var product = await api.AddProductAsync("ruchnyi-instrument", "Товар для перевірки отримувача", 100m);
        var key = Guid.NewGuid().ToString();
        var request = Order(product.Id, 1, "100.00", UniquePhone()) with { Recipient = new RecipientRequest(name, phone) };
        var response = await PostOrderAsync(request, key);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.Keys.ShouldContain(field);
        (await api.WithDbAsync(db => db.Set<Order>().CountAsync(o => o.IdempotencyKey == key, Ct))).ShouldBe(0);
    }

    [Fact]
    public async Task Checkout_requires_both_names_and_keeps_the_patronymic_separate_for_the_waybill()
    {
        var product = await api.AddProductAsync("ruchnyi-instrument", "Товар для перевірки імені", 100m);
        var phone = UniquePhone();
        var request = Order(product.Id, 1, "100.00", phone);
        foreach (var badName in new[] { "Петренко", "І., Петренко", "Тестова, , Іванівна", "Олена 123" })
        {
            var invalid = request with { Customer = new CustomerRequest(badName, phone, null) };
            var result = await PostOrderAsync(invalid, Guid.NewGuid().ToString());
            result.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await result.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.Keys.ShouldContain("customer.name");
        }
        var valid = request with
        {
            Customer = new CustomerRequest("Петренко-Коваль, Мар’яна, Іванівна", phone, null),
            Recipient = new RecipientRequest("О’Браєн, Анна Марія", "067 123 45 67"),
        };
        var response = await PostOrderAsync(valid, Guid.NewGuid().ToString());
        var created = await response.ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
        var order = await api.WithDbAsync(db => db.Set<Order>().SingleAsync(o => o.Number == created.Number, Ct));
        order.CustomerName.ShouldBe(valid.Customer.Name);
        order.RecipientName.ShouldBe(valid.Recipient.Name);
        order.RecipientPhone.ShouldBe("+380671234567");
    }

    [Fact]
    public async Task Mixed_orders_recheck_product_delivery_rules_and_actual_warehouse_type()
    {
        var a = await api.AddProductAsync("vse-dlia-polyvu", "Товар для відділення", 300m, stock: 20);
        var b = await api.AddProductAsync("vse-dlia-polyvu", "Товар для самовивозу", 100m, stock: 20);
        var items = new CartLineRequest[] { new(a.Id, 1), new(b.Id, 1) };
        async Task<QuoteDto> Quote() => await (await _client.PostAsJsonAsync("/api/v1/checkout/quote",
            new QuoteRequest(items), TestJson.Options, Ct)).ReadAsync<QuoteDto>(HttpStatusCode.OK);
        var branch = Order(a.Id, 1, "400.00", UniquePhone()) with { Items = items };
        var locker = branch with { Delivery = new DeliveryRequest(DeliveryCodes.NovaPoshta, "demo-bucha", "demo-bucha-p31008") };
        var courier = branch with { Delivery = new DeliveryRequest(DeliveryCodes.NovaPoshtaCourier, "demo-bucha", null,
            new DeliveryAddressRequest("Центральна", "10", null)) };
        (await Quote()).DeliveryRestriction.ShouldBe(DeliveryRestrictions.Standard);
        var created = await (await PostOrderAsync(locker, Guid.NewGuid().ToString())).ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
        (await api.WithDbAsync(db => db.Set<PoliValko.Ordering.Domain.Order>().Where(o => o.Number == created.Number)
            .Select(o => o.IsPostomat).SingleAsync(Ct))).ShouldBeTrue();

        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == a.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeliveryRestriction, DeliveryRestrictions.NoPostomat), Ct));
        var limited = await Quote();
        limited.DeliveryRestriction.ShouldBe(DeliveryRestrictions.NoPostomat);
        limited.DeliveryMethods.Select(d => d.Code).ShouldContain(DeliveryCodes.NovaPoshtaCourier);
        (await PostOrderAsync(locker, Guid.NewGuid().ToString())).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PostOrderAsync(branch, Guid.NewGuid().ToString())).StatusCode.ShouldBe(HttpStatusCode.Created);

        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == b.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeliveryRestriction, DeliveryRestrictions.PickupOnly), Ct));
        var pickup = await Quote();
        pickup.DeliveryRestriction.ShouldBe(DeliveryRestrictions.PickupOnly);
        pickup.DeliveryMethods.Single().Code.ShouldBe(DeliveryCodes.Pickup);
        foreach (var request in new[] { locker, branch, courier })
        {
            var rejected = await PostOrderAsync(request, Guid.NewGuid().ToString());
            rejected.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await rejected.Content.ReadAsStringAsync(Ct)).ShouldContain("checkout.delivery_restricted");
        }
        var allowed = branch with { Delivery = new DeliveryRequest(DeliveryCodes.Pickup, null, null), Payment = new PaymentRequest(PaymentCodes.PayOnPickup) };
        (await PostOrderAsync(allowed, Guid.NewGuid().ToString())).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Quote_prices_lines_on_server_and_flags_stock_issues()
    {
        var plenty = await api.AddProductAsync("vse-dlia-polyvu", "Шланг для розрахунку", 450m, stock: 10);
        var few = await api.AddProductAsync("vse-dlia-polyvu", "Таймер для розрахунку", 1200m, stock: 1);
        var none = await api.AddProductAsync("vse-dlia-polyvu", "Розпроданий товар", 99m, stock: 0);

        var response = await _client.PostAsJsonAsync(
            "/api/v1/checkout/quote",
            new QuoteRequest([new(plenty.Id, 2), new(few.Id, 3), new(none.Id, 1)]),
            TestJson.Options,
            Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var quote = (await response.Content.ReadFromJsonAsync<QuoteDto>(TestJson.Options, Ct))!;
        quote.Items[0].Issue.ShouldBeNull();
        quote.Items[0].InStock.ShouldBeTrue();
        quote.Items[0].LineTotal.ShouldBe(new MoneyDto("900.00", "UAH"));
        quote.Items[0].Shortage.ShouldBeNull();
        quote.Items[1].Issue.ShouldBeNull();
        quote.Items[1].InStock.ShouldBeTrue();
        quote.Items[1].Shortage.ShouldBe(new StockShortageDto(2, true));
        quote.Items[2].Shortage.ShouldBeNull();
        quote.Items[2].Issue.ShouldBe(QuoteIssues.Unavailable);
        quote.Items[2].InStock.ShouldBeFalse();
        quote.Subtotal.ShouldBe(new MoneyDto("4500.00", "UAH"));
        quote.RequiresConfirmation.ShouldBeTrue();
        quote.DeliveryMethods.Select(d => d.Code).ShouldBe([DeliveryCodes.NovaPoshta, DeliveryCodes.NovaPoshtaCourier, DeliveryCodes.Pickup]);
        quote.DataFresh.ShouldBeTrue();
    }

    [Theory]
    [InlineData(60, 5, 1, 60, 0)]
    [InlineData(100, 2, 2, 200, 0)]
    [InlineData(80, 4, 5, 200, 200)]
    [InlineData(192, 4, 5, 200, 760)]
    [InlineData(60, 5, 6, 200, 160)]
    [InlineData(85, 9, 10, 200, 650)]
    public async Task Quote_prices_full_quantity_and_warns_only_above_free_stock(
        int price, int stock, int quantity, int upfront, int balance)
    {
        var product = await api.AddProductAsync("vse-dlia-polyvu", "Товар для перевірки передоплати", price, stock: stock);
        var response = await _client.PostAsJsonAsync("/api/v1/checkout/quote",
            new QuoteRequest([new(product.Id, quantity)]), TestJson.Options, Ct);
        var quote = await response.ReadAsync<QuoteDto>();
        var item = quote.Items.ShouldHaveSingleItem();
        item.Issue.ShouldBeNull();
        item.InStock.ShouldBeTrue();
        item.Shortage.ShouldBe(quantity > stock ? new StockShortageDto(quantity - stock, true) : null);
        quote.RequiresConfirmation.ShouldBe(quantity > stock);
        quote.Total.ShouldBe(MoneyDto.Hryvnia(price * quantity));
        quote.CodPrepayment!.Required.ShouldBe(MoneyDto.Hryvnia(upfront));
        quote.CodPrepayment.OnDelivery.ShouldBe(MoneyDto.Hryvnia(balance));
        var branch = quote.DeliveryMethods.Single(m => m.Code == DeliveryCodes.NovaPoshta);
        branch.PaymentMethods.Single(p => p.Code == PaymentCodes.CashOnDelivery).Name
            .ShouldBe(balance == 0 ? "Повна передоплата" : "Післяплата у відділенні");
        quote.DeliveryMethods.Single(m => m.Code == DeliveryCodes.Pickup).PaymentMethods
            .ShouldContain(p => p.Code == PaymentCodes.PayOnPickup);
    }

    [Fact]
    public async Task Cash_on_delivery_order_is_created_and_visible_only_with_token()
    {
        var product = await api.AddProductAsync("ruchnyi-instrument", "Секатор для замовлення", 1189m, stock: 5);

        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE catalog.products SET source_code = '004411' WHERE id = {product.Id}
            """, Ct));
        var response = await PostOrderAsync(Order(product.Id, 2, "2378.00", UniquePhone()), Guid.NewGuid().ToString());

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var created = (await response.Content.ReadFromJsonAsync<OrderCreatedDto>(TestJson.Options, Ct))!;
        created.Number.ShouldMatch("^PV-[1-9][0-9]{7}$");
        created.Status.ShouldBe(OrderStatus.New);
        created.PaymentStatus.ShouldBe(PaymentStatus.NotRequired);
        created.PaymentRequired.ShouldBeFalse();
        created.Total.ShouldBe(new MoneyDto("2378.00", "UAH"));

        var view = await _client.GetFromJsonAsync<OrderDto>(
            $"/api/v1/orders/{created.Number}?token={Uri.EscapeDataString(created.AccessToken)}",
            TestJson.Options,
            Ct);
        view!.Items.ShouldHaveSingleItem().Quantity.ShouldBe(2);
        view.Items[0].InternalCode.ShouldBe("004411");
        view.Items[0].SupplierSku.ShouldBe(product.Sku);
        view.Customer.Phone.ShouldStartWith("+380 67 *** **");
        view.Delivery.SettlementName.ShouldBe("Буча");
        view.Delivery.WarehouseName!.ShouldStartWith("Відділення №1");
        view.PaymentMethod.ShouldBe(PaymentCodes.CashOnDelivery);
        view.History.ShouldHaveSingleItem().Status.ShouldBe(OrderStatus.New);

        (await _client.GetAsync($"/api/v1/orders/{created.Number}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var wrongToken = await _client.GetAsync($"/api/v1/orders/{created.Number}?token=wrong", Ct);
        wrongToken.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await wrongToken.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Code.ShouldBe("ordering.order_not_found");
    }

    [Fact]
    public async Task Order_accepts_empty_email_except_for_invoices_and_mails_only_valid_addresses()
    {
        var product = await api.AddProductAsync("ruchnyi-instrument", "Рукавиці для листа", 150m, stock: 5);
        var phone = UniquePhone();

        var withoutEmail = Order(product.Id, 1, "150.00", phone) with { Customer = new CustomerRequest("Олена Тестова", phone, " ") };
        var accepted = await PostOrderAsync(withoutEmail, Guid.NewGuid().ToString());
        accepted.StatusCode.ShouldBe(HttpStatusCode.Created);
        var rejected = await PostOrderAsync(withoutEmail with { InvoiceRequested = true }, Guid.NewGuid().ToString());
        rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await rejected.Content.ReadAsStringAsync(Ct)).ShouldContain("customer.email");

        foreach (var notAnAddress in new[] { "Олена <olena@example.com>", "olena tester@example.com", "a@example.com, b@example.com", "olena@localhost" })
        {
            var odd = Order(product.Id, 1, "150.00", phone) with { Customer = new CustomerRequest("Олена Тестова", phone, notAnAddress) };
            var refused = await PostOrderAsync(odd, Guid.NewGuid().ToString());
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("customer.email");
        }

        var email = Accounts.UniqueEmail("guest");
        var body = Order(product.Id, 1, "150.00", phone) with { Customer = new CustomerRequest("Олена Тестова", phone, email) };
        var created = await (await PostOrderAsync(body, Guid.NewGuid().ToString())).ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);

        api.Mailer.To(email, MailKind.OrderPlaced).ShouldHaveSingleItem().Link.ShouldContain($"/order/{created.Number}?token=");
        api.Mailer.LastToken(email, MailKind.OrderPlaced).ShouldBe(created.AccessToken);

        var view = await _client.GetFromJsonAsync<OrderDto>(
            $"/api/v1/orders/{created.Number}?token={Uri.EscapeDataString(created.AccessToken)}",
            TestJson.Options,
            Ct);
        view!.Customer.Email.ShouldBe($"g***{email[email.IndexOf('@')..]}");
    }

    [Fact]
    public async Task Expiry_releases_only_reservations_for_old_unconfirmed_orders()
    {
        var product = await api.AddProductAsync("ruchnyi-instrument", "Резерв до підтвердження", 150m, stock: 3);

        async Task<string> CreateOrderAsync() => (await (await PostOrderAsync(
            Order(product.Id, 1, "150.00", UniquePhone()), Guid.NewGuid().ToString()))
            .ReadAsync<OrderCreatedDto>(HttpStatusCode.Created)).Number;

        var expired = await CreateOrderAsync();
        var confirmed = await CreateOrderAsync();
        var recent = await CreateOrderAsync();
        var past = DateTimeOffset.UtcNow.AddDays(-3);
        await api.WithDbAsync(db => db.Set<Order>().Where(o => o.Number == expired || o.Number == confirmed)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.CreatedAt, past), Ct));
        await api.WithDbAsync(db => db.Set<Order>().Where(o => o.Number == confirmed)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Confirmed), Ct));

        await api.WithScopeAsync(services => UnpaidOrderExpiryJob.ExpireAsync(services, Ct));

        var states = await api.WithDbAsync(db => db.Set<Order>()
            .Where(o => o.Number == expired || o.Number == confirmed || o.Number == recent)
            .ToDictionaryAsync(o => o.Number, o => o.Status, Ct));
        states[expired].ShouldBe(OrderStatus.Cancelled);
        states[confirmed].ShouldBe(OrderStatus.Confirmed);
        states[recent].ShouldBe(OrderStatus.New);
        (await api.WithDbAsync(db => db.Set<ProductStock>().Where(s => s.ProductId == product.Id)
            .Select(s => s.ReservedQuantity).SingleAsync(Ct))).ShouldBe(2m);
    }

    [Fact]
    public async Task Changed_total_is_reported_before_the_order_is_created()
    {
        var product = await api.AddProductAsync("vse-dlia-roslyn", "Ґрунт зі зміненою ціною", 189m, stock: 20);

        var response = await PostOrderAsync(Order(product.Id, 1, "150.00", UniquePhone()), Guid.NewGuid().ToString());

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<PriceChangedProblem>(TestJson.Options, Ct);
        problem!.Code.ShouldBe("checkout.price_changed");
        problem.Total.ShouldBe(new MoneyDto("189.00", "UAH"));
    }

    [Fact]
    public async Task Insufficient_stock_rejects_the_order()
    {
        var product = await api.AddProductAsync("vse-dlia-roslyn", "Останній мішок ґрунту", 100m, stock: 0);

        var response = await PostOrderAsync(Order(product.Id, 3, "300.00", UniquePhone()), Guid.NewGuid().ToString());

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Code.ShouldBe("checkout.insufficient_stock");
    }

    [Fact]
    public async Task Full_import_holds_the_checkout_stock_lock_for_a_product_missing_from_the_feed()
    {
        var omitted = await api.AddProductAsync("vse-dlia-polyvu", "Missing", 100m, stock: 1);
        var kept = await api.AddProductAsync("vse-dlia-polyvu", "Present", 80m);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PoliValkoDbContext>();
        var importer = scope.ServiceProvider.GetRequiredService<ICatalogImporter>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        // The tiny full feed omits other fixture rows too. Never commit this transaction.
        var result = await importer.ImportProductsAsync([
            new(kept.NavkoloId, kept.Sku, kept.Name, "Все для поливу", 80m, null, 2),
        ], Ct, disableMissing: true);
        result.Errors.ShouldBeEmpty();
        (await db.Set<Product>().Where(p => p.Id == omitted.Id).Select(p => p.IsVisible).SingleAsync(Ct)).ShouldBeFalse();
        async Task<bool> CanLockAsync() => await api.WithDbAsync(other => other.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM catalog.product_stock WHERE product_id = {omitted.Id} FOR UPDATE SKIP LOCKED
            ) AS "Value"
            """).SingleAsync(Ct));
        (await CanLockAsync()).ShouldBeFalse();
        await transaction.RollbackAsync(Ct);
        (await CanLockAsync()).ShouldBeTrue();
    }

    [Theory]
    [InlineData(125, 1, false, "checkout.price_changed")]
    [InlineData(100, 0, false, "checkout.insufficient_stock")]
    [InlineData(100, 1, true, "checkout.insufficient_stock")]
    public async Task Checkout_waits_for_catalog_import_then_uses_the_committed_offer(
        int price, int stock, bool hidden, string expectedCode)
    {
        var product = await api.AddProductAsync("vse-dlia-polyvu", "Шланг", 100m, stock: 1);
        var other = await api.AddProductAsync("vse-dlia-polyvu", "Лійка", 80m);
        var key = Guid.NewGuid().ToString();
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PoliValkoDbContext>();
        var importer = scope.ServiceProvider.GetRequiredService<ICatalogImporter>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var result = await importer.ImportProductsAsync([
            new(other.NavkoloId, other.Sku, other.Name, "Все для поливу", 90m, null, 2),
            new(product.NavkoloId, product.Sku, product.Name, hidden ? "Хлам" : "Все для поливу", price, null, stock),
        ], Ct);
        result.Errors.ShouldBeEmpty();
        result.Updated.ShouldBe(2);

        var checkout = PostOrderAsync(Order(product.Id, 1, "100.00", UniquePhone()), key);
        // Observe a real wait on this transaction before committing. A scheduling delay
        // alone could let a sequential checkout pass without testing the lock.
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM pg_locks
                WHERE NOT granted AND pg_backend_pid() = ANY(pg_blocking_pids(pid))
            ) AS "Value"
            """).SingleAsync(Ct))
        {
            checkout.IsCompleted.ShouldBeFalse();
            wait.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(15));
            await Task.Delay(10, Ct);
        }
        await transaction.CommitAsync(Ct);

        using var response = await checkout;
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<PriceChangedProblem>(TestJson.Options, Ct);
        problem!.Code.ShouldBe(expectedCode);
        if (expectedCode == "checkout.price_changed") problem.Total.ShouldBe(MoneyDto.Hryvnia(price));
        (await api.WithDbAsync(ctx => ctx.Set<Order>().AnyAsync(o => o.IdempotencyKey == key, Ct))).ShouldBeFalse();
        (await api.WithDbAsync(ctx => ctx.Set<StockReservation>().AnyAsync(r => r.ProductId == product.Id, Ct))).ShouldBeFalse();
        (await api.WithDbAsync(ctx => ctx.Set<ProductStock>().Where(s => s.ProductId == product.Id)
            .Select(s => s.ReservedQuantity).SingleAsync(Ct))).ShouldBe(0m);
    }

    [Fact]
    public async Task Two_buyers_competing_for_the_last_unit_create_one_order_and_one_reservation()
    {
        var product = await api.AddProductAsync("vse-dlia-roslyn", "Останній мішок для двох покупців", 100m, stock: 1);
        var gate = new StockLockGate();
        await using var host = api.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<PoliValkoDbContext>((_, options) => options.AddInterceptors(gate))));
        using var first = host.CreateClient();
        using var second = host.CreateClient();
        var keys = new[] { Guid.NewGuid().ToString(), Guid.NewGuid().ToString() };
        var phones = new[] { UniquePhone(), $"+38068{Random.Shared.Next(1_000_000, 9_999_999)}" };
        var responses = await Task.WhenAll(
            PostOrderAsync(Order(product.Id, 1, "100.00", phones[0]), keys[0], first),
            PostOrderAsync(Order(product.Id, 1, "100.00", phones[1]), keys[1], second));

        using var left = responses[0];
        using var right = responses[1];
        gate.BothArrived.ShouldBeTrue();
        responses.Select(r => r.StatusCode).ShouldBe([HttpStatusCode.Created, HttpStatusCode.Conflict], ignoreOrder: true);
        var winner = left.StatusCode == HttpStatusCode.Created ? 0 : 1;
        var created = await responses[winner].ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
        (await responses[1 - winner].Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Code.ShouldBe("checkout.insufficient_stock");

        var order = await api.WithDbAsync(db => db.Set<Order>().SingleAsync(o => keys.Contains(o.IdempotencyKey), Ct));
        order.Number.ShouldBe(created.Number);
        order.IdempotencyKey.ShouldBe(keys[winner]);
        order.CustomerPhone.ShouldBe(phones[winner]);
        var reservation = await api.WithDbAsync(db => db.Set<StockReservation>().SingleAsync(r => r.ProductId == product.Id, Ct));
        reservation.OrderId.ShouldBe(order.Id);
        reservation.Quantity.ShouldBe(1);
        reservation.ShortageQuantity.ShouldBe(0);
        reservation.Released.ShouldBeFalse();
        (await api.WithDbAsync(db => db.Set<ProductStock>().Where(s => s.ProductId == product.Id)
            .Select(s => s.ReservedQuantity).SingleAsync(Ct))).ShouldBe(1m);
    }

    // Synchronize both independent transactions just before PostgreSQL takes the row lock.
    // Task.WhenAll alone can also pass when one checkout finishes before the other starts.
    private sealed class StockLockGate : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;
        public bool BothArrived => _ready.Task.IsCompletedSuccessfully;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("catalog.product_stock", StringComparison.Ordinal)
                && command.CommandText.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase))
            {
                if (Interlocked.Increment(ref _arrivals) == 2) _ready.TrySetResult();
                await _ready.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }

            return result;
        }
    }

    [Fact]
    public async Task Repeated_request_with_same_key_creates_one_order()
    {
        var product = await api.AddProductAsync("hospodarchi-tovary", "Відро для ідемпотентності", 315m, stock: 9);
        var phone = UniquePhone();
        var key = Guid.NewGuid().ToString();
        var body = Order(product.Id, 1, "315.00", phone);

        var first = await PostOrderAsync(body, key);
        var second = await PostOrderAsync(body, key);

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.Headers.GetValues("Idempotent-Replayed").ShouldBe(["true"]);
        (await second.Content.ReadFromJsonAsync<OrderCreatedDto>(TestJson.Options, Ct))!.Number
            .ShouldBe((await first.Content.ReadFromJsonAsync<OrderCreatedDto>(TestJson.Options, Ct))!.Number);
        (await api.WithDbAsync(db => db.Set<Order>().CountAsync(o => o.CustomerPhone == phone, Ct))).ShouldBe(1);
    }

    [Fact]
    public async Task Concurrent_requests_with_same_key_create_one_order_and_replay_after_completion()
    {
        var product = await api.AddProductAsync("hospodarchi-tovary", "Одночасне оформлення", 315m, stock: 9);
        var key = Guid.NewGuid().ToString();
        var body = Order(product.Id, 1, "315.00", UniquePhone());

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostOrderAsync(body, key)));
        var createdNumbers = new List<string>();
        foreach (var response in responses)
        {
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Created)
                    createdNumbers.Add((await response.Content.ReadFromJsonAsync<OrderCreatedDto>(TestJson.Options, Ct))!.Number);
                else
                {
                    response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
                    (await response.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Code.ShouldBe("idempotency.in_progress");
                }
            }
        }

        createdNumbers.ShouldNotBeEmpty();
        createdNumbers.Distinct().ShouldHaveSingleItem();
        using var replay = await PostOrderAsync(body, key);
        replay.StatusCode.ShouldBe(HttpStatusCode.Created);
        replay.Headers.GetValues("Idempotent-Replayed").ShouldBe(["true"]);
        (await replay.Content.ReadFromJsonAsync<OrderCreatedDto>(TestJson.Options, Ct))!.Number.ShouldBe(createdNumbers[0]);
        (await api.WithDbAsync(db => db.Set<Order>().CountAsync(o => o.IdempotencyKey == key, Ct))).ShouldBe(1);
    }

    [Fact]
    public async Task Replay_is_bound_to_customer_and_rejects_guest_transitions_and_legacy_records()
    {
        var product = await api.AddProductAsync("hospodarchi-tovary", "Ізоляція повторів", 50m, stock: 20);
        var body = Order(product.Id, 1, "50.00", UniquePhone());
        var key = Guid.NewGuid().ToString();
        var (owner, _) = await Accounts.RegisterAsync(api);
        var (other, _) = await Accounts.RegisterAsync(api);
        var first = await PostOrderAsync(body, key, owner);
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        var firstBody = await first.Content.ReadFromJsonAsync<OrderCreatedDto>(TestJson.Options, Ct);
        foreach (var client in new[] { other, _client })
        {
            var denied = await PostOrderAsync(body, key, client);
            denied.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await denied.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Code.ShouldBe("idempotency.owner_mismatch");
            denied.Headers.Contains("Idempotent-Replayed").ShouldBeFalse();
        }
        var replay = await PostOrderAsync(body, key, owner);
        (await replay.Content.ReadFromJsonAsync<OrderCreatedDto>(TestJson.Options, Ct)).ShouldBe(firstBody);
        replay.Headers.GetValues("Idempotent-Replayed").ShouldBe(["true"]);
        replay.Headers.Location.ShouldBe(first.Headers.Location);
        (await PostOrderAsync(body with { Comment = "changed" }, key, owner)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await api.WithDbAsync(db => db.Set<Order>().CountAsync(o => o.IdempotencyKey == key, Ct))).ShouldBe(1);

        var guestKey = Guid.NewGuid().ToString();
        (await PostOrderAsync(body, guestKey)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await PostOrderAsync(body, guestKey, owner)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        // Existing pre-upgrade rows cannot establish the original subject. Do not return their token or create another order.
        await api.WithDbAsync(db => db.IdempotencyRecords.Where(r => r.Key == guestKey)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.SubjectHash, (string?)null), Ct));
        (await PostOrderAsync(body, guestKey)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await api.WithDbAsync(db => db.Set<Order>().CountAsync(o => o.IdempotencyKey == guestKey, Ct))).ShouldBe(1);
        await api.WithDbAsync(db => db.IdempotencyRecords.Where(r => r.Key == key).ExecuteDeleteAsync(Ct));
        var expired = await PostOrderAsync(body, key, owner);
        expired.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await expired.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Code.ShouldBe("idempotency.result_expired");
        (await api.WithDbAsync(db => db.Set<Order>().CountAsync(o => o.IdempotencyKey == key, Ct))).ShouldBe(1);
    }

    [Fact]
    public async Task Warehouse_from_another_settlement_and_missing_offer_consent_are_validation_errors()
    {
        var product = await api.AddProductAsync("hospodarchi-tovary", "Товар для валідації", 50m);
        var body = Order(product.Id, 1, "50.00", UniquePhone()) with
        {
            Delivery = new DeliveryRequest(DeliveryCodes.NovaPoshta, "demo-bucha", "demo-lviv-b1"),
            AcceptOffer = false,
        };

        var response = await PostOrderAsync(body, Guid.NewGuid().ToString());

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>(Ct);
        problem!.Code.ShouldBe("validation.failed");
        problem.Errors!.Keys.ShouldBe(["delivery.warehouseRef", "acceptOffer"], ignoreOrder: true);
    }

    [Fact]
    public async Task Delivery_directory_finds_settlements_and_warehouses()
    {
        var settlements = await _client.GetFromJsonAsync<List<SettlementDto>>("/api/v1/delivery/np/settlements?q=буч", TestJson.Options, Ct);
        var bucha = settlements!.ShouldHaveSingleItem();
        bucha.Name.ShouldBe("Буча");

        var warehouses = await _client.GetFromJsonAsync<List<WarehouseDto>>(
            $"/api/v1/delivery/np/warehouses?settlementRef={bucha.Ref}",
            TestJson.Options,
            Ct);
        warehouses!.ShouldContain(w => w.Type == WarehouseType.Postomat);

        var unknown = await _client.GetAsync("/api/v1/delivery/np/warehouses?settlementRef=nowhere", Ct);
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await unknown.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Code.ShouldBe("delivery.settlement_not_found");

        (await _client.GetFromJsonAsync<List<PickupPointDto>>("/api/v1/delivery/pickup-points", TestJson.Options, Ct))!
            .ShouldHaveSingleItem().Name.ShouldBe("Магазин Poli Valko");
    }

    [Fact]
    public async Task Too_many_orders_from_one_address_are_rejected_with_retry_after()
    {
        await using var limited = api.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:Orders:PermitLimit", "2"));
        var client = limited.CreateClient();
        var product = await api.AddProductAsync("hospodarchi-tovary", "Товар для ліміту замовлень", 50m);
        var body = Order(product.Id, 1, "50.00", UniquePhone()) with { AcceptOffer = false };

        (await PostOrderAsync(body, Guid.NewGuid().ToString(), client)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostOrderAsync(body, Guid.NewGuid().ToString(), client)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var rejected = await PostOrderAsync(body, Guid.NewGuid().ToString(), client);

        rejected.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        rejected.Headers.RetryAfter!.Delta!.Value.ShouldBeGreaterThan(TimeSpan.Zero);
        (await rejected.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Code.ShouldBe("http.too_many_requests");
    }

    internal Task<HttpResponseMessage> PostOrderAsync(CreateOrderRequest body, string key, HttpClient? client = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders") { Content = JsonContent.Create(body, options: TestJson.Options) };
        request.Headers.Add("Idempotency-Key", key);
        return (client ?? _client).SendAsync(request, Ct);
    }

    internal static CreateOrderRequest Order(Guid productId, int quantity, string expectedTotal, string phone) => new(
        [new CartLineRequest(productId, quantity)],
        expectedTotal,
        new CustomerRequest("Олена Тестова", phone, Accounts.UniqueEmail("guest")),
        new DeliveryRequest(DeliveryCodes.NovaPoshta, "demo-bucha", "demo-bucha-b1"),
        new PaymentRequest(PaymentCodes.CashOnDelivery),
        null,
        AcceptOffer: true);

    internal static string UniquePhone() => $"+38067{Random.Shared.Next(1_000_000, 9_999_999)}";

    private sealed record PriceChangedProblem(string? Code, MoneyDto? Total);
}
