using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Sync;

namespace PoliValko.IntegrationTests;

public sealed class BulkProductRemovalTests(ApiFactory api)
{
    private const string Path = "/api/v1/console/catalog/products";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Delete_requires_permission_and_only_removes_unused_products()
    {
        using var admin = await Staff.AdminAsync(api);
        using var editor = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.ProductsView, PermissionKeys.ProductsEdit);
        var empty = await api.AddProductAsync("vse-dlia-roslyn", "Без залишку", 90, 0);
        var stocked = await api.AddProductAsync("vse-dlia-roslyn", "Залишок", 90, 3);
        var input = new RemoveProductsRequest([empty.Id, stocked.Id, empty.Id]);
        (await editor.PostAsJsonAsync(Path + "/delete", input, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var result = await (await admin.PostAsJsonAsync(Path + "/delete", input, Ct)).ReadAsync<RemoveProductsResult>();
        result.Updated.ShouldBe(1);
        result.Skipped.Single().Id.ShouldBe(stocked.Id);
        await SyncAgain(empty);
        (await api.WithDbAsync(db => db.Set<Product>().AnyAsync(p => p.NavkoloId == empty.NavkoloId, Ct))).ShouldBeFalse();
        (await api.WithDbAsync(db => db.Set<Product>().AnyAsync(p => p.Id == stocked.Id, Ct))).ShouldBeTrue();
    }

    [Fact]
    public async Task Archive_excludes_code_from_full_and_nightly_import_until_restored()
    {
        using var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("vse-dlia-roslyn", "До архіву", 90, 0);
        var code = "dntrade-code:" + product.Sku;
        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == product.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.NavkoloId, code), Ct));
        var result = await (await admin.PostAsJsonAsync(Path + "/archive", new RemoveProductsRequest([product.Id]), Ct))
            .ReadAsync<RemoveProductsResult>();
        result.Updated.ShouldBe(1);
        var saved = await api.WithDbAsync(db => db.Set<Product>().SingleAsync(p => p.Id == product.Id, Ct));
        await SyncAgain(saved);
        saved = await api.WithDbAsync(db => db.Set<Product>().Include(p => p.Stock).SingleAsync(p => p.Id == product.Id, Ct));
        saved.IsArchived.ShouldBeTrue();
        saved.IsVisible.ShouldBeFalse();
        saved.Stock!.Quantity.ShouldBe(0);
        (await Excluded()).ShouldBeTrue();
        (await admin.PutAsJsonAsync($"{Path}/{product.Id}/archive", new { archived = false }, Ct)).EnsureSuccessStatusCode();
        (await Excluded()).ShouldBeFalse();

        Task<bool> Excluded() => api.WithDbAsync(async db =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            return (await ProductImportExclusions.LoadAsync(db, Ct)).Contains("other-uuid", product.Sku, "new-sku", nightly: true);
        });
    }

    [Fact]
    public async Task Receipt_history_protects_a_zero_stock_product_and_bulk_archive_accepts_it()
    {
        using var admin = await Staff.AdminAsync(api);
        var shelf = await api.AddCategoryAsync();
        var sold = await api.AddSoldProductAsync(shelf, "Товар із чеком", stock: 0);
        await api.AddReceiptsAsync(sold, new DateOnly(2024, 3, 1), 1);
        var input = new RemoveProductsRequest([sold.Id]);
        var result = await (await admin.PostAsJsonAsync(Path + "/delete", input, Ct)).ReadAsync<RemoveProductsResult>();
        result.Updated.ShouldBe(0);
        result.Skipped.Single().Id.ShouldBe(sold.Id);
        (await (await admin.PostAsJsonAsync(Path + "/archive", input, Ct)).ReadAsync<RemoveProductsResult>()).Updated.ShouldBe(1);
    }

    private async Task SyncAgain(Product product)
    {
        var full = await api.WithScopeAsync(s => s.GetRequiredService<ICatalogImporter>().ImportProductsAsync(
            [new NavkoloProductRecord(product.NavkoloId, product.Sku, "Повтор", "Все для поливу", 95, null, 7)], Ct));
        full.Errors.ShouldBeEmpty();
        full.Unchanged.ShouldBe(1);
        var delta = await api.WithScopeAsync(s => s.GetRequiredService<ICatalogImporter>().ApplyPriceStockAsync(
            [new PriceStockRecord(product.NavkoloId, 95, null, 7)], Ct));
        delta.Errors.ShouldBeEmpty();
        delta.Unchanged.ShouldBe(1);
    }
}
