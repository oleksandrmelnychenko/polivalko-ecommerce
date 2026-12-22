using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Console.Features.Analytics;
using PoliValko.Identity.Features.Auth;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.IntegrationTests;

public sealed class ManagerSupplierTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/business-analytics/";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class SupplierData : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            object data = request.RequestUri!.Query switch
            {
                "?analysis=supplier-stock&days=30" => new
                {
                    periodNet = 50, suppliers = new[] { new { periodNet = 50, buyAmount = 34 } },
                    products = new[] { new { soldQty = 2, net = 50, margin = 0.5, share = 1, priorityProfit = 25 } },
                },
                "?analysis=suppliers&to=2026-11-30" => new[] { new { value = "abc", label = "Тест" } },
                "?analysis=dashboard&supplier=abc&from=2026-11-01&to=2026-11-30" => new
                {
                    start = "2026-11-01", through = "2026-11-30", excluded = 0, incompleteProducts = 0,
                    current = new { net = 99 }, products = new[] { new { name = "Лійка", sku = "x", code = "1",
                        netQuantity = -2, salesUnit = "шт", cost = -22.5, coveredCost = -22.5, lines = 1, costedLines = 1, profit = 5 } },
                },
                _ => throw new InvalidOperationException("Unexpected analytics request"),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(data) });
        }
    }

    [Fact]
    public async Task Manager_reports_expose_only_purchasing_and_supplier_costs()
    {
        using var admin = await Staff.AdminAsync(api);
        using var other = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.AccountingView, PermissionKeys.ProductsView);
        await using var host = api.WithWebHostBuilder(b => b.ConfigureServices(services =>
            services.AddHttpClient<BusinessAnalyticsClient>(h => h.BaseAddress = new Uri("http://analytics.test/"))
                .ConfigurePrimaryHttpMessageHandler(() => new SupplierData())));
        using var manager = host.CreateClient();
        (await manager.PostAsJsonAsync("/api/v1/console/auth/login", new LoginRequest(ApiFactory.ManagerEmail, ApiFactory.TestPassword), Ct))
            .EnsureSuccessStatusCode();
        const string options = "supplier-options?to=2026-11-30";
        const string movement = "supplier-movement?supplier=abc&from=2026-11-01&to=2026-11-30";
        const string stock = "supplier-stock?days=30";
        foreach (var operation in new[] { options, movement, stock })
            (await other.GetAsync(Root + operation, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.GetAsync(Root + "documents?analysis=dashboard", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.GetAsync(Root + stock + "&analysis=dashboard", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await manager.GetAsync(Root + options, Ct)).EnsureSuccessStatusCode();
        var purchases = await manager.ReadAsync<JsonElement>(Root + stock);
        purchases.GetProperty("products")[0].GetProperty("soldQty").GetInt32().ShouldBe(2);
        foreach (var value in new[] { "periodNet", "priorityProfit", "margin", "net", "share" })
            purchases.GetRawText().ShouldNotContain(value);
        var report = await manager.ReadAsync<JsonElement>(Root + movement);
        report.GetRawText().ShouldNotContain("profit");
        report.GetRawText().ShouldNotContain("current");
        report.GetProperty("products")[0].GetProperty("coveredCost").GetDecimal().ShouldBe(-22.5m);
    }
}
