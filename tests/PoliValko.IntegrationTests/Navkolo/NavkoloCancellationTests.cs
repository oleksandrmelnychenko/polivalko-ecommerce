using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Identity.Features.Auth;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Navkolo.Configuration;
using PoliValko.Navkolo.Contracts;
using PoliValko.Navkolo.Integrations.NavkoloApi;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Console.Orders;

namespace PoliValko.IntegrationTests;

public sealed class NavkoloCancellationTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private sealed record TestOrder(Guid Id, Guid ProductId, string Number);

    private async Task<TestOrder> CreateAsync()
    {
        var product = await api.AddProductAsync("vse-dlia-polyvu", "Перевірка скасування Навколо", 150, 5);
        using var client = api.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders") { Content = JsonContent.Create(CheckoutApiTests.Order(product.Id, 2, "300.00", CheckoutApiTests.UniquePhone()), options: TestJson.Options) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var created = await (await client.SendAsync(request, Ct)).ReadAsync<OrderCreatedDto>(HttpStatusCode.Created);
        var id = await api.WithDbAsync(db => db.Set<Order>().Where(o => o.Number == created.Number).Select(o => o.Id).SingleAsync(Ct));
        return new(id, product.Id, created.Number);
    }

    private WebApplicationFactory<Program> Host(Provider provider, bool orderSyncEnabled = true, string mode = "Stub") => api.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
    {
        services.RemoveAll<INavkoloClient>(); services.AddSingleton<INavkoloClient>(provider);
        services.RemoveAll<INavkoloSettings>(); services.AddSingleton<INavkoloSettings>(new TestSettings(orderSyncEnabled, mode));
    }));
    private static async Task Export(WebApplicationFactory<Program> host, TestOrder order)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IOutboxHandler<OrderExportRequested>>().HandleAsync(new(order.Id), Ct);
    }
    private static async Task SyncCancellation(WebApplicationFactory<Program> host, TestOrder order)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IOutboxHandler<OrderCancellationRequested>>().HandleAsync(new(order.Id), Ct);
    }
    private static async Task<HttpClient> AdminAsync(WebApplicationFactory<Program> host)
    {
        var admin = host.CreateClient();
        (await admin.PostAsJsonAsync("/api/v1/console/auth/login", new LoginRequest(ApiFactory.AdminEmail, ApiFactory.TestPassword), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var csrf = await admin.GetFromJsonAsync<CsrfTokenDto>("/api/v1/console/auth/csrf", Ct);
        admin.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);
        return admin;
    }

    private async Task Cancel(WebApplicationFactory<Program> host, TestOrder order, bool expectCancellationMessage = true)
    {
        using var admin = await AdminAsync(host);
        (await admin.PostJsonAsync($"/api/v1/console/orders/{order.Number}/status", new ChangeOrderStatusRequest(OrderStatus.Cancelled, "Тест Навколо"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostJsonAsync($"/api/v1/console/orders/{order.Number}/status", new ChangeOrderStatusRequest(OrderStatus.Cancelled, "Повтор"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var messages = await api.WithDbAsync(db => db.OutboxMessages.Where(m => m.Type == OrderCancellationRequested.Type).Select(m => m.Payload).ToListAsync(Ct));
        messages.Count(p => p.Contains(order.Id.ToString(), StringComparison.OrdinalIgnoreCase)).ShouldBe(expectCancellationMessage ? 1 : 0);
    }
    private Task<decimal> Reserved(TestOrder order) => api.WithDbAsync(db => db.Set<ProductStock>().Where(p => p.ProductId == order.ProductId).Select(p => p.ReservedQuantity).SingleAsync(Ct));

    [Fact]
    public async Task Cancellation_before_export_releases_once_and_prevents_late_creation()
    {
        var order = await CreateAsync(); var provider = new Provider(); await using var host = Host(provider);
        await Cancel(host, order); (await Reserved(order)).ShouldBe(0);
        await Task.WhenAll(Export(host, order), SyncCancellation(host, order), SyncCancellation(host, order));
        provider.Uploads.ShouldBe(0); provider.Cancellations.ShouldBe(0);
        (await Reserved(order)).ShouldBe(0);
    }

    [Fact]
    public async Task Failed_remote_cancellation_holds_stock_then_concurrent_retries_release_exactly_once()
    {
        var order = await CreateAsync(); var provider = new Provider(); await using var host = Host(provider);
        await Export(host, order); await Cancel(host, order);
        (await Reserved(order)).ShouldBe(2);
        provider.FailCancellation = true;
        await Should.ThrowAsync<NavkoloUnavailableException>(() => SyncCancellation(host, order));
        (await Reserved(order)).ShouldBe(2);
        provider.FailCancellation = false;
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => SyncCancellation(host, order)));
        provider.Cancellations.ShouldBe(1);
        await Export(host, order); provider.Uploads.ShouldBe(1);
        (await Reserved(order)).ShouldBe(0);
        var saved = await api.WithDbAsync(db => db.Set<Order>().AsNoTracking().SingleAsync(o => o.Id == order.Id, Ct));
        saved.NavkoloCancellationSynchronizedAt.ShouldNotBeNull();
        (await api.WithDbAsync(db => db.Set<ProductStock>().Where(p => p.ProductId == order.ProductId).Select(p => p.Quantity).SingleAsync(Ct))).ShouldBe(5);
    }

    [Fact]
    public async Task Lost_export_response_still_requires_remote_cancellation()
    {
        var order = await CreateAsync(); var provider = new Provider { LoseUploadResponse = true }; await using var host = Host(provider);
        await Should.ThrowAsync<HttpRequestException>(() => Export(host, order));
        await Cancel(host, order); (await Reserved(order)).ShouldBe(2);
        await SyncCancellation(host, order);
        provider.Cancellations.ShouldBe(1); (await Reserved(order)).ShouldBe(0);
    }

    [Fact]
    public async Task Product_only_sync_skips_export_and_allows_local_cancellation()
    {
        var order = await CreateAsync();
        var provider = new Provider();
        await using var host = Host(provider, orderSyncEnabled: false);

        await Export(host, order);

        provider.Uploads.ShouldBe(0);
        var saved = await api.WithDbAsync(db => db.Set<Order>().AsNoTracking().SingleAsync(o => o.Id == order.Id, Ct));
        saved.NavkoloExportAttemptedAt.ShouldBeNull();
        (await Reserved(order)).ShouldBe(2);

        await Cancel(host, order, expectCancellationMessage: false);
        await SyncCancellation(host, order);
        provider.Cancellations.ShouldBe(0);
        (await Reserved(order)).ShouldBe(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Product_only_sync_holds_exported_reservations_until_remote_cancellation_is_available(bool loseUploadResponse)
    {
        var order = await CreateAsync();
        var provider = new Provider { LoseUploadResponse = loseUploadResponse };
        await using var enabledHost = Host(provider);
        await using var productOnlyHost = Host(provider, orderSyncEnabled: false);
        if (loseUploadResponse)
            await Should.ThrowAsync<HttpRequestException>(() => Export(enabledHost, order));
        else
            await Export(enabledHost, order);

        await Cancel(enabledHost, order);
        await Should.ThrowAsync<NavkoloUnavailableException>(() => SyncCancellation(productOnlyHost, order));

        provider.Cancellations.ShouldBe(0);
        (await Reserved(order)).ShouldBe(2);
        var saved = await api.WithDbAsync(db => db.Set<Order>().AsNoTracking().SingleAsync(o => o.Id == order.Id, Ct));
        saved.NavkoloCancellationSynchronizedAt.ShouldBeNull();

        await SyncCancellation(enabledHost, order);
        provider.Cancellations.ShouldBe(1);
        (await Reserved(order)).ShouldBe(0);
    }

    [Fact]
    public async Task Cancellation_during_export_waits_for_the_upload_and_cannot_be_overwritten()
    {
        var order = await CreateAsync(); var provider = new Provider { PauseUpload = true }; await using var host = Host(provider);
        var exporting = Export(host, order);
        await provider.UploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        try
        {
            await Cancel(host, order); (await Reserved(order)).ShouldBe(2);
            var cancelling = SyncCancellation(host, order);
            provider.ContinueUpload.TrySetResult();
            await Task.WhenAll(exporting, cancelling);
            provider.RemoteCancelled.ShouldBeTrue(); (await Reserved(order)).ShouldBe(0);
            await Export(host, order); provider.Uploads.ShouldBe(1);
        }
        finally { provider.ContinueUpload.TrySetResult(); }
    }

    [Fact]
    public async Task A_shipped_order_is_written_off_and_its_cancellation_does_not_return_the_goods_to_sale()
    {
        var order = await CreateAsync(); var provider = new Provider(); await using var host = Host(provider);
        await Export(host, order);
        using var admin = await AdminAsync(host);
        await TestOrders.PayAsync(admin, order.Number, 200m);
        foreach (var status in new[] { OrderStatus.Confirmed, OrderStatus.Shipped })
            (await admin.PostJsonAsync($"/api/v1/console/orders/{order.Number}/status", new ChangeOrderStatusRequest(status, "Тест"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Cancel(host, order); await SyncCancellation(host, order);
        // The goods left at shipment: the reserve ended then and the stock went down; the cancel brings back neither.
        (await Reserved(order)).ShouldBe(0);
        var row = await api.WithDbAsync(db => db.Set<StockReservation>().AsNoTracking().SingleAsync(r => r.OrderId == order.Id, Ct));
        row.Consumed.ShouldBeTrue(); row.Released.ShouldBeTrue();
    }

    [Fact]
    public async Task Disabling_order_sync_releases_exported_order_reservation_locally_on_cancellation()
    {
        var order = await CreateAsync();
        var provider = new Provider();
        await using var enabledHost = Host(provider, orderSyncEnabled: true);
        await using var disabledHost = Host(provider, orderSyncEnabled: false);
        await Export(enabledHost, order);
        (await Reserved(order)).ShouldBe(2);

        using var admin = disabledHost.CreateClient();
        (await admin.PostAsJsonAsync("/api/v1/console/auth/login", new LoginRequest(ApiFactory.AdminEmail, ApiFactory.TestPassword), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var csrf = await admin.GetFromJsonAsync<CsrfTokenDto>("/api/v1/console/auth/csrf", Ct);
        admin.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);

        (await admin.PostJsonAsync($"/api/v1/console/orders/{order.Number}/status", new ChangeOrderStatusRequest(OrderStatus.Cancelled, "Обмін вимкнено")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Reserved(order)).ShouldBe(0);
    }

    [Fact]
    public async Task Disabled_mode_releases_exported_order_reservation_locally_on_cancellation()
    {
        var order = await CreateAsync();
        var provider = new Provider();
        await using var enabledHost = Host(provider, orderSyncEnabled: true, mode: "Stub");
        await using var disabledModeHost = Host(provider, orderSyncEnabled: true, mode: NavkoloModes.Disabled);
        await Export(enabledHost, order);
        (await Reserved(order)).ShouldBe(2);

        using var admin = disabledModeHost.CreateClient();
        (await admin.PostAsJsonAsync("/api/v1/console/auth/login", new LoginRequest(ApiFactory.AdminEmail, ApiFactory.TestPassword), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var csrf = await admin.GetFromJsonAsync<CsrfTokenDto>("/api/v1/console/auth/csrf", Ct);
        admin.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);

        (await admin.PostJsonAsync($"/api/v1/console/orders/{order.Number}/status", new ChangeOrderStatusRequest(OrderStatus.Cancelled, "Режим Disabled")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Reserved(order)).ShouldBe(0);
    }

    private sealed class TestSettings(bool orderSyncEnabled, string mode = "Stub") : INavkoloSettings
    {
        public bool OrderSyncEnabled { get; } = orderSyncEnabled;
        public Task<string> GetModeAsync(CancellationToken ct) => Task.FromResult(mode);
    }
    private sealed class Provider : INavkoloClient
    {
        public bool FailCancellation, LoseUploadResponse, PauseUpload, RemoteCancelled;
        public int Uploads, Cancellations;
        public TaskCompletionSource UploadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ContinueUpload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<NavkoloProductRecord>> GetCatalogAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<NavkoloProductRecord>>([]);
        public Task<IReadOnlyList<PriceStockRecord>> GetPriceStockAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<PriceStockRecord>>([]);
        public async Task<string> SendOrderAsync(NavkoloOrder order, CancellationToken ct)
        {
            Interlocked.Increment(ref Uploads); UploadStarted.TrySetResult();
            if (PauseUpload) await ContinueUpload.Task.WaitAsync(ct);
            RemoteCancelled = false;
            if (LoseUploadResponse) throw new HttpRequestException("Simulated response loss after remote commit");
            return order.Id!.Value.ToString();
        }
        public Task CancelOrderAsync(Guid orderId, string? reference, CancellationToken ct)
        {
            if (FailCancellation) throw new NavkoloUnavailableException("Simulated ERP outage");
            Interlocked.Increment(ref Cancellations); RemoteCancelled = true; return Task.CompletedTask;
        }
    }
}
