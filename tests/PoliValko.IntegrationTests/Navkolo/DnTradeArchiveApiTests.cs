using System.Net;

namespace PoliValko.IntegrationTests;

public sealed class DnTradeArchiveApiTests(ApiFactory api)
{
    private const string Url = "/api/v1/console/dntrade-archive";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Retired_dntrade_archive_endpoints_return_not_found()
    {
        using var admin = await Staff.AdminAsync(api);
        (await admin.GetAsync(Url, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.GetAsync($"{Url}/{Guid.NewGuid()}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.PostAsync($"{Url}/import?sourceAccount=valko-dntrade", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
