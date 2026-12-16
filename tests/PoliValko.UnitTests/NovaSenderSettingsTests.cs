using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PoliValko.Ordering.Features.Console.Orders;
using Shouldly;

namespace PoliValko.UnitTests;

public sealed class NovaSenderSettingsTests
{
    [Theory]
    [InlineData("ok")]
    [InlineData("private")]
    [InlineData("disabled")]
    [InlineData("postomat")]
    [InlineData("changed")]
    public async Task Only_verified_business_contacts_and_branches_can_be_selected(string mode)
    {
        var ct = TestContext.Current.CancellationToken;
        using var handler = new ReadOnlyCarrier(mode);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/") };
        var client = new NovaWaybillClient(http, new ConfigurationBuilder().Build(), TimeProvider.System);
        client.Configure(null, " test ");
        if (mode is "private" or "disabled")
        {
            var error = await Should.ThrowAsync<InvalidDataException>(() => client.ChoicesAsync(ct));
            error.Message.ShouldBe(mode == "private" ? "business" : "control");
            return;
        }
        var selected = (await client.ChoicesAsync(ct)).Single().Option;
        selected.Label.ShouldNotContain("380671112233");
        if (mode is "postomat" or "changed")
        {
            await Should.ThrowAsync<InvalidDataException>(() => client.VerifyAsync(selected.Id, handler.Office, ct));
            return;
        }
        var config = await client.VerifyAsync(selected.Id, handler.Office, ct);
        var next = new NovaWaybillClient(http, new ConfigurationBuilder().Build(), TimeProvider.System);
        next.Configure(config);
        var sender = await next.ResolveAsync(ct);
        sender.Party.ShouldBe(handler.Party);
        sender.Warehouse.ShouldBe(handler.Office);
        sender.Phone.ShouldBe("380671112233");
    }

    private sealed class ReadOnlyCarrier(string mode) : HttpMessageHandler
    {
        public string Party { get; } = Guid.NewGuid().ToString();
        public string Office { get; } = Guid.NewGuid().ToString();
        private readonly Guid contact = Guid.NewGuid();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            json.GetProperty("apiKey").GetString().ShouldBe("test");
            object[] data = json.GetProperty("calledMethod").GetString() switch
            {
                "getCounterparties" => [new { Ref = Party, Description = "Тест", CounterpartyType = mode == "private" ? "PrivatePerson" : "Organization" }],
                "getCounterpartyOptions" => [new { CanAfterpaymentOnGoodsCost = mode != "disabled" }],
                "getCounterpartyContactPersons" => [new { Ref = mode == "changed" ? Guid.NewGuid() : contact, Description = "Іван", Phones = "0671112233" }],
                "getWarehouses" => [new { Ref = Office, CityRef = Guid.NewGuid(), CityDescription = "Буча",
                    Description = mode == "postomat" ? "Поштомат №1" : "Відділення №1" }],
                _ => throw new InvalidOperationException("Unexpected write"),
            };
            return new HttpResponseMessage { Content = JsonContent.Create(new { success = true, data }, options: new JsonSerializerOptions()) };
        }
    }
}
