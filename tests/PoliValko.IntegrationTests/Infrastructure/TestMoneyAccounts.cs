using System.Net.Http.Json;
using PoliValko.Console.Features.Accounting;

namespace PoliValko.IntegrationTests;

internal static class TestMoneyAccounts
{
    public static async Task<Guid> CreateAsync(HttpClient admin, string kind = "cash", string? organization = null)
    {
        const string root = "/api/v1/console/accounting";
        var ct = TestContext.Current.CancellationToken;
        var tag = Guid.NewGuid().ToString("N");
        organization ??= (await (await admin.PostAsJsonAsync(root + "/references/organizations",
            new ReferenceRequest("Тестова організація " + tag), ct)).ReadAsync<RegisterReference>()).Id;
        return (await (await admin.PostAsJsonAsync(root + "/accounts", new CreateMoneyAccountRequest(
            Guid.Parse(organization), "Облік " + tag, kind, null, 0, new DateOnly(2020, 1, 1)), ct)).ReadAsync<MoneyAccountRow>()).Id;
    }
}
