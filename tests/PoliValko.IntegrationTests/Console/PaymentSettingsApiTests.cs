using System.Net;
using PoliValko.Console.Features.Settings;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.IntegrationTests;

[Collection("Payment settings")]
public sealed class PaymentSettingsApiTests(ApiFactory api)
{
    private const string Payments = "/api/v1/console/settings/payments";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Payment_and_receipt_settings_are_read_from_configuration()
    {
        var manager = await Staff.ManagerAsync(api);
        (await manager.GetAsync(Payments, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var admin = await Staff.AdminAsync(api);
        var settings = await admin.ReadAsync<PaymentSettingsDto>(Payments);

        // Codes of the banks the buyer can choose; another test may add LiqPay test keys in the console.
        settings.Provider.Split(',').ShouldContain("sandbox");
        settings.Mode.ShouldBe("Test");
        (settings.FiscalProvider, settings.FiscalMode).ShouldBe(("Stub", "Stub"));
        settings.IssueOn.ShouldBe(new ReceiptIssueDto("payment", "completion", "none"));

        var viewer = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.ProductsView);
        (await viewer.GetAsync(Payments, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
