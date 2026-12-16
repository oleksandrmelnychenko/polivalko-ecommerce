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
    [InlineData("unknown")]
    [InlineData("rejected")]
    [InlineData("bad-key")]
    [InlineData("contacts-error")]
    [InlineData("postomat")]
    [InlineData("changed")]
    public async Task Only_verified_business_contacts_and_branches_can_be_selected(string mode)
    {
        var ct = TestContext.Current.CancellationToken;
        using var handler = new ReadOnlyCarrier(mode);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/") };
        var client = new NovaWaybillClient(http, new ConfigurationBuilder().Build(), TimeProvider.System);
        client.Configure(null, " test ");
        if (mode == "bad-key")
        {
            var error = await Should.ThrowAsync<NovaCheckException>(() => client.CheckAsync(ct));
            error.Message.ShouldContain("401");
            error.Message.ShouldNotContain("test");
            return;
        }
        var report = (await client.CheckAsync(ct)).Single();
        if (mode is "private" or "contacts-error")
        {
            report.Contacts.ShouldBeEmpty();
            report.ContactIssue.ShouldNotBeNull();
            report.Business.ShouldBe(mode != "private");
            return;
        }
        var selected = report.Contacts.Single();
        selected.Label.ShouldNotContain("380671112233");
        if (mode is "postomat" or "changed")
        {
            await Should.ThrowAsync<InvalidDataException>(() => client.VerifyAsync(selected.Id, handler.Office, ct));
            return;
        }
        var config = await client.VerifyAsync(selected.Id, handler.Office, ct);
        var next = new NovaWaybillClient(http, new ConfigurationBuilder().Build(), TimeProvider.System);
        next.Configure(config);
        var checks = handler.Checks;
        var sender = await next.ResolveAsync(ct, requireControl: false);
        handler.Checks.ShouldBe(checks);
        if (mode is "disabled" or "rejected" or "unknown")
        {
            if (mode == "disabled") report.PaymentControl.ShouldBe(false);
            else
            {
                report.PaymentControl.ShouldBeNull();
                report.ControlIssue.ShouldNotBeNull();
            }
            await Should.ThrowAsync<NovaCheckException>(() => next.ResolveAsync(ct));
        }
        else
        {
            report.PaymentControl.ShouldBe(true);
            (await next.ResolveAsync(ct)).Party.ShouldBe(handler.Party);
        }
        handler.Checks.ShouldBe(checks + 1);
        sender.Party.ShouldBe(handler.Party);
        sender.Warehouse.ShouldBe(handler.Office);
        sender.Phone.ShouldBe("380671112233");
    }

    private sealed class ReadOnlyCarrier(string mode) : HttpMessageHandler
    {
        public int Checks { get; private set; }
        public string Party { get; } = Guid.NewGuid().ToString();
        public string Office { get; } = Guid.NewGuid().ToString();
        private readonly Guid contact = Guid.NewGuid();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            json.GetProperty("apiKey").GetString().ShouldBe("test");
            var method = json.GetProperty("calledMethod").GetString();
            if (method == "getCounterpartyOptions") Checks++;
            if (mode == "bad-key" || mode == "rejected" && method == "getCounterpartyOptions"
                || mode == "contacts-error" && method == "getCounterpartyContactPersons")
                return new HttpResponseMessage { Content = JsonContent.Create(new
                {
                    success = false, errors = new[] { "denied test" }, errorCodes = new[] { "401" },
                }) };
            object[] data = method switch
            {
                "getCounterparties" => [new { Ref = Party, Description = "Тест", CounterpartyType = mode == "private" ? "PrivatePerson" : "Organization" }],
                "getCounterpartyOptions" when mode == "unknown" => [new { Other = true }],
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
