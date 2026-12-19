using System.Net;
using System.Net.Http.Json;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.Catalog.Features.Storefront;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.IntegrationTests;

public sealed class ConsoleProductLinkBuilderTests(ApiFactory api)
{
    private const string Route = "/api/v1/console/catalog/products/links";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Builder_updates_only_the_reviewed_lists_and_rolls_back_a_stale_batch()
    {
        using var admin = await Staff.AdminAsync(api);
        var first = await api.AddProductAsync("hospodarchi-tovary", "Шланг А", 35m);
        var second = await api.AddProductAsync("hospodarchi-tovary", "Шланг Б", 37m);
        var a = await api.AddProductAsync("novyi-rik", "Муфта", 50m);
        var b = await api.AddProductAsync("novyi-rik", "Кран", 55m);
        var alt = await api.AddProductAsync("hospodarchi-tovary", "Аналог", 36m);
        Guid[] sources = [first.Id, second.Id];
        async Task<ProductLinkSelection> Read() => await (await admin.PostAsJsonAsync(
            $"{Route}/read", sources, TestJson.Options, Ct)).ReadAsync<ProductLinkSelection>();
        Task<HttpResponseMessage> Save(string kind, params ProductLinkChange[] changes) =>
            admin.PutAsJsonAsync(Route, new SaveProductLinksRequest(kind, changes), TestJson.Options, Ct);
        var initial = await Read();
        initial.Rows.Length.ShouldBe(2);
        initial.Items.Select(item => item.Id).ShouldBe(sources);
        initial.Rows.ShouldAllBe(row => row.Complements.Length == 0 && row.Alternatives.Length == 0);
        (await (await Save("complements", new(first.Id, [], [a.Id, b.Id]), new(second.Id, [], [a.Id])))
            .ReadAsync<BulkUpdateProductsResult>()).Updated.ShouldBe(2);
        (await Save("alternatives", new ProductLinkChange(first.Id, [], [alt.Id]))).EnsureSuccessStatusCode();
        var saved = await Read();
        saved.Items.Select(i => i.Id).ShouldBe([first.Id, second.Id, a.Id, b.Id, alt.Id], ignoreOrder: true);
        saved.Rows[0].Complements.ShouldBe([a.Id, b.Id]);
        saved.Rows[0].Alternatives.ShouldBe([alt.Id]);
        (await Save("complements", new(first.Id, [a.Id, b.Id], []), new(second.Id, [], [b.Id])))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read()).Rows[0].Complements.ShouldBe([a.Id, b.Id]);
        (await Save("complements", new ProductLinkChange(first.Id, [a.Id, b.Id], [alt.Id]))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Save("complements", new(first.Id, [a.Id, b.Id], [b.Id, a.Id]), new(second.Id, [a.Id], []))).EnsureSuccessStatusCode();
        var product = await admin.ReadAsync<ProductDetailsDto>($"/api/v1/products/{first.Slug}");
        product.Complements!.Select(i => i.Id).ShouldBe([b.Id, a.Id]);
        product.Alternatives!.ShouldHaveSingleItem().Id.ShouldBe(alt.Id);
        (await Read()).Rows[1].Complements.ShouldBeEmpty();
        (await Save("alternatives", new ProductLinkChange(first.Id, [alt.Id], []))).EnsureSuccessStatusCode();
        (await Read()).Rows[0].Alternatives.ShouldBeEmpty();
    }

    [Fact]
    public async Task Builder_enforces_permissions_and_rejects_invalid_or_missing_products()
    {
        using var admin = await Staff.AdminAsync(api);
        using var viewer = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.ProductsView);
        var source = await api.AddProductAsync("hospodarchi-tovary", "Шланг", 34m);
        var other = await api.AddProductAsync("novyi-rik", "Насадка", 19m);
        var row = new ProductLinkChange(source.Id, [], [other.Id]);
        var valid = new SaveProductLinksRequest("complements", [row]);
        (await viewer.PostAsJsonAsync($"{Route}/read", new[] { source.Id }, TestJson.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PutAsJsonAsync(Route, valid, TestJson.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        foreach (var invalid in new[]
        {
            valid with { Kind = "unknown" },
            valid with { Changes = [row, row] },
            valid with { Changes = [row with { After = [source.Id] }] },
            valid with { Changes = [row with { After = [other.Id, other.Id] }] },
            valid with { Changes = [row with { After = [Guid.NewGuid()] }] },
            valid with { Changes = [row with { After = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray() }] },
            valid with { Changes = Enumerable.Range(0, 201).Select(_ => row with { ProductId = Guid.NewGuid() }).ToArray() },
        })
            (await admin.PutAsJsonAsync(Route, invalid, TestJson.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
