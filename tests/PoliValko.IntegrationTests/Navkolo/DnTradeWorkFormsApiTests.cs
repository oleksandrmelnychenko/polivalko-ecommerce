using System.Net;

namespace PoliValko.IntegrationTests;

public sealed class DnTradeWorkFormsApiTests(ApiFactory api)
{
    private const string Forms = "/api/v1/console/dntrade-work-forms";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Retired_dntrade_work_forms_endpoints_return_not_found()
    {
        using var admin = await Staff.AdminAsync(api);
        (await admin.GetAsync(Forms, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.GetAsync($"{Forms}/{Guid.NewGuid()}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
