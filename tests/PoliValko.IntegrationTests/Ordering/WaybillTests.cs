using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Features.Console.Orders;

namespace PoliValko.IntegrationTests;

public sealed class WaybillTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(501, 301, false)]
    [InlineData(200, 0, false)]
    [InlineData(501, 301, true)]
    public async Task Confirmed_shipping_sends_the_exact_balance_only_once(int total, int balance, bool loseResponse)
    {
        using var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("vse-dlia-roslyn", "ТТН", total, 5);
        var order = await TestOrders.PlaceAsync(api, product.Id, 1, total, CheckoutApiTests.UniquePhone());
        var path = $"/api/v1/console/orders/{order.Number}";
        (await admin.PostAsJsonAsync(path + "/status", new { status = "confirmed" }, Ct)).EnsureSuccessStatusCode();
        var warehouse = Guid.NewGuid().ToString();
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE ordering.orders SET warehouse_ref={warehouse} WHERE number={order.Number}", Ct));
        var request = new WaybillRequest(true, balance, total, 1, 20, 15, 10, "Садовий інвентар", "Олена", "Тестова",
            balance == 0 ? "Іванівна" : null);
        using var handler = new Carrier(warehouse, loseResponse);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/") };
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new[] { "Key", "Phone", "City", "Warehouse", "Party", "Contact" }
                .Select(key => new KeyValuePair<string, string?>("NovaSender:" + key, Guid.NewGuid().ToString()))).Build();
        var client = new NovaWaybillClient(http, config, TimeProvider.System);
        Task<int?> Create(WaybillRequest input) => api.WithScopeAsync(async services =>
        {
            var result = await CreateWaybill.HandleAsync(order.Number, input, new ClaimsPrincipal(),
                services.GetRequiredService<PoliValkoDbContext>(), services.GetRequiredService<ICatalogReservations>(),
                handler, client, services.GetRequiredService<NovaSettings>(), Ct);
            return ((IStatusCodeHttpResult)result).StatusCode;
        });

        (await Create(request)).ShouldBe(409);
        await TestOrders.PayAsync(admin, order.Number, 200);
        (await Create(request with { Confirmed = false })).ShouldBe(409);
        (await Create(request with { ExpectedCod = balance + 1 })).ShouldBe(409);
        handler.Empty = false;
        (await Create(request)).ShouldBe(409);
        handler.Empty = true;
        if (balance > 0)
        {
            (await Create(request)).ShouldBe(409);
            handler.Saves.ShouldBe(0);
            handler.AllowControl = true;
        }
        (await Create(request)).ShouldBe(loseResponse ? 503 : 200);
        (await Create(request)).ShouldBe(loseResponse ? 409 : 200);
        handler.Saves.ShouldBe(1);
        handler.Recipient.GetProperty("LastName").GetString().ShouldBe("Тестова");
        handler.Recipient.GetProperty("FirstName").GetString().ShouldBe("Олена");
        handler.Recipient.GetProperty("MiddleName").GetString().ShouldBe(request.MiddleName ?? "");
        handler.Document.GetProperty("InfoRegClientBarcodes").GetString().ShouldBe(order.Number);
        handler.Document.GetProperty("RecipientAddress").GetString().ShouldBe(warehouse);
        handler.Document.GetProperty("OptionsSeat")[0].GetProperty("volumetricWidth").GetInt32().ShouldBe(15);
        handler.Document.GetProperty("PayerType").GetString().ShouldBe("Recipient");
        handler.Document.TryGetProperty("BackwardDeliveryData", out _).ShouldBeFalse();
        if (balance == 0) handler.Document.TryGetProperty("AfterpaymentOnGoodsCost", out _).ShouldBeFalse();
        else handler.Document.GetProperty("AfterpaymentOnGoodsCost").GetString().ShouldBe("301");
        (await admin.ReadAsync<ConsoleOrderDto>(path)).LocalWaybill.ShouldBe(loseResponse ? "pending" : handler.Number);
        if (loseResponse)
        {
            handler.Empty = false;
            await api.WithDbAsync(async db =>
            {
                var loaded = await db.Set<PoliValko.Ordering.Domain.Order>().SingleAsync(o => o.Number == order.Number, Ct);
                await CreateWaybill.ReconcileAsync(db, handler, loaded, Ct);
                return true;
            });
            (await admin.ReadAsync<ConsoleOrderDto>(path)).LocalWaybill.ShouldBe(handler.Number);
        }
        (await admin.PostAsJsonAsync(path + "/status", new { status = "shipped" }, Ct)).EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData("380671112233", false, true, true)]
    [InlineData("380671112233", false, false, false)]
    [InlineData("380671112234", false, false, true)]
    [InlineData("380671112233", true, false, true)]
    public async Task Verify_sender_with_read_only_requests(string phone, bool duplicate, bool expected, bool control)
    {
        using var handler = new DirectoryHandler(phone, duplicate, control);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/") };
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["NOVAPOSHTA_SENDER_API_KEY"] = "test",
        }).Build();
        var client = new NovaWaybillClient(http, config, TimeProvider.System);
        client.Ready.ShouldBeTrue();
        var fingerprint = NovaWaybillClient.Fingerprint("Тестовий Іван Іванович", "380671112233");
        if (expected)
        {
            var result = await client.ResolveAsync(Ct, fingerprint);
            result.Phone.ShouldBe(phone);
            result.Party.ShouldBe(handler.Party);
        }
        else await Should.ThrowAsync<InvalidDataException>(() => client.ResolveAsync(Ct, fingerprint));
    }

    private sealed class DirectoryHandler(string phone, bool duplicate, bool control) : HttpMessageHandler
    {
        public string Party { get; } = Guid.NewGuid().ToString();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            body.GetProperty("apiKey").GetString().ShouldBe("test");
            object Contact() => new { Ref = Guid.NewGuid(), Description = "Тестовий Іван Іванович", Phones = phone };
            object[] data = body.GetProperty("calledMethod").GetString() switch
            {
                "getWarehouses" => [new { Ref = Guid.NewGuid(), CityRef = Guid.NewGuid(), CityDescription = "Буча",
                    Number = "1", Description = "Відділення №1" }],
                "getCounterparties" => [new { Ref = Party, Description = "ТЕСТОВИЙ ІВАН ІВАНОВИЧ ФОП", CounterpartyType = "Organization" }],
                "getCounterpartyOptions" => [new { CanAfterpaymentOnGoodsCost = control }],
                "getCounterpartyContactPersons" => duplicate ? [Contact(), Contact()] : [Contact()],
                _ => throw new InvalidOperationException("Unexpected write request"),
            };
            return new HttpResponseMessage { Content = JsonContent.Create(new { success = true, data }, options: new JsonSerializerOptions()) };
        }
    }

    private sealed class Carrier(string warehouse, bool lost) : HttpMessageHandler, IWaybillRegistry
    {
        public bool AllowControl { get; set; }
        public bool Empty { get; set; } = true;
        public string Number { get; } = Random.Shared.NextInt64(20000000000000, 21000000000000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        public int Saves { get; private set; }
        public JsonElement Document { get; private set; }
        public JsonElement Recipient { get; private set; }
        public Task<string[]?> FindAsync(string number, CancellationToken ct) =>
            Task.FromResult<string[]?>(Empty ? [] : [Number]);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            object response;
            switch (body.GetProperty("modelName").GetString())
            {
                case "CounterpartyGeneral":
                    body.GetProperty("calledMethod").GetString().ShouldBe("getCounterpartyOptions");
                    response = new { CanAfterpaymentOnGoodsCost = AllowControl };
                    break;
                case "Address": response = new { Ref = warehouse, CityRef = "city" }; break;
                case "Counterparty":
                    Recipient = body.GetProperty("methodProperties");
                    response = new { Ref = "party", ContactPerson = new { data = new[] { new { Ref = "person" } } } };
                    break;
                default:
                    Saves++;
                    Document = body.GetProperty("methodProperties");
                    if (lost) throw new HttpRequestException();
                    response = new { IntDocNumber = Number };
                    break;
            }
            return new HttpResponseMessage { Content = JsonContent.Create(new { success = true, data = new[] { response } },
                options: new JsonSerializerOptions()) };
        }
    }
}
