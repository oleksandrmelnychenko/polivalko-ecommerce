using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Console.Categories;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Sync;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class ConsoleProductLifecycleTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Numbering_uses_numeric_internal_codes_including_archive_and_retains_the_last_allocation()
    {
        var legacy = await api.AddProductAsync("ruchnyi-instrument", "Архівний товар", 1m, stock: 0, visible: false);
        var imported = await api.AddProductAsync("ruchnyi-instrument", "Імпортований товар", 2m);
        var other = await api.AddProductAsync("ruchnyi-instrument", "Товар із текстовим кодом", 3m);
        await api.WithScopeAsync(async services =>
        {
            var db = services.GetRequiredService<PoliValkoDbContext>();
            var settings = services.GetRequiredService<ISettingsStore>();
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            await ProductImportExclusions.LockAsync(db, Ct);
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE catalog.products IN SHARE ROW EXCLUSIVE MODE", Ct);
            // Keep the synthetic codes and the counter inside this rolled-back transaction.
            await db.Set<Product>().Where(p => p.Id == legacy.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.NavkoloId, "dntrade-code:10000000000000000000")
                .SetProperty(p => p.IsArchived, true), Ct);
            await db.Set<Product>().Where(p => p.Id == imported.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.SourceCode, "9999999999999999999"), Ct);
            await db.Set<Product>().Where(p => p.Id == other.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.SourceCode, "ABC99999999999999999999")
                .SetProperty(p => p.Sku, "99999999999999999999"), Ct);

            Task<string> Next() => ProductLifecycle.NextProductCodeAsync(db, settings, "test", Ct);
            (await Next()).ShouldBe("10000000000000000001");
            (await Next()).ShouldBe("10000000000000000002");
            await db.Set<Product>().Where(p => p.Id == imported.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.SourceCode, " 10000000000000000010 "), Ct);
            (await Next()).ShouldBe("10000000000000000011");
            await tx.RollbackAsync(Ct);
            return true;
        });
    }

    [Fact]
    public async Task Concurrent_copies_get_distinct_searchable_codes_and_keep_their_own_articles()
    {
        const string path = "/api/v1/console/catalog/products";
        using var admin = await Staff.AdminAsync(api);
        var original = await api.AddProductAsync("ruchnyi-instrument", "Копія товару", 10);
        var placeholder = new CreateCatalogProductRequest(original.Name, "", original.CategoryId);
        async Task<Guid> Create(string sku) =>
            await (await admin.PostAsJsonAsync(path, placeholder with { Sku = sku }, Ct)).ReadAsync<Guid>(HttpStatusCode.Created);

        var skus = new[] { $"a-{Guid.NewGuid():N}", $"b-{Guid.NewGuid():N}" };
        var ids = await Task.WhenAll(skus.Select(Create));
        var codes = await admin.ReadAsync<Dictionary<Guid, string?>>(
            $"/api/v1/console/catalog/product-codes?ids={ids[0]}&ids={ids[1]}");
        codes[ids[0]].ShouldNotBe(codes[ids[1]]);
        for (var i = 0; i < ids.Length; i++)
        {
            var code = codes[ids[i]].ShouldNotBeNull();
            code.ShouldMatch("^[0-9]+$");
            var page = await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{path}?q={code}");
            var row = page.Items.Single(p => p.Id == ids[i]);
            row.InternalCode.ShouldBe(code);
            row.Sku.ShouldBe(skus[i]);
        }
        (await api.WithDbAsync(db => db.Set<Product>().SingleAsync(p => p.Id == original.Id, Ct))).SourceCode.ShouldBeNull();
    }

    [Fact]
    public async Task Created_product_preserves_delivery_limits_and_starts_without_stock_or_visibility()
    {
        const string path = "/api/v1/console/catalog/products";
        var admin = await Staff.AdminAsync(api);
        var category = (await admin.ReadAsync<List<ConsoleCategoryDto>>("/api/v1/console/catalog/categories")).First();
        var request = new CreateCatalogProductRequest("Насіння", $"copy-{Guid.NewGuid():N}", category.Id,
            Attributes: [new ProductAttributeDto("Колір", "Зелений")], DeliveryRestriction: DeliveryRestrictions.PickupOnly);
        var invalid = await admin.PostAsJsonAsync(path, request with { DeliveryRestriction = "unknown" }, Ct);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var id = await (await admin.PostAsJsonAsync(path, request, Ct)).ReadAsync<Guid>(HttpStatusCode.Created);
        var copy = await admin.ReadAsync<ConsoleProductDto>($"{path}/{id}");
        copy.DeliveryRestriction.ShouldBe(DeliveryRestrictions.PickupOnly);
        copy.Attributes.ShouldContain(a => a.Name == "Колір" && a.Value == "Зелений");
        copy.Navkolo.Stock.ShouldBe(0);
        copy.IsVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task Concurrent_storefront_edits_merge_independent_fields_and_reject_a_stale_overwrite()
    {
        const string path = "/api/v1/console/catalog/products";
        var admin = await Staff.AdminAsync(api);
        var category = (await admin.ReadAsync<List<ConsoleCategoryDto>>("/api/v1/console/catalog/categories")).First();
        var id = await (await admin.PostAsJsonAsync(path, new CreateCatalogProductRequest("Товар", $"qa-{Guid.NewGuid():N}", category.Id), Ct))
            .ReadAsync<Guid>(HttpStatusCode.Created);
        var url = $"{path}/{id}";
        var original = await admin.ReadAsync<ConsoleProductDto>(url);
        var expected = new ProductStorefrontSnapshot(original.DisplayName, original.Slug, original.CategoryId, original.Brand,
            original.DescriptionHtml, original.IsVisible, original.SeoTitle, original.SeoDescription, original.Attributes, original.LabelIds);
        var edit = new UpdateProductRequest(expected.DisplayName, expected.Slug, expected.CategoryId, expected.Brand, expected.DescriptionHtml,
            expected.IsVisible, expected.SeoTitle, expected.SeoDescription, expected.Attributes, expected.LabelIds, ExpectedStorefront: expected);

        var responses = await Task.WhenAll(
            admin.PutAsJsonAsync(url, edit with { DisplayName = "Нова назва" }, Ct),
            admin.PutAsJsonAsync(url, edit with { SeoTitle = "Новий SEO" }, Ct));
        foreach (var response in responses) response.EnsureSuccessStatusCode();
        var stale = await admin.PutAsJsonAsync(url, edit with { DisplayName = "Застаріла правка" }, Ct);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var final = await admin.ReadAsync<ConsoleProductDto>(url);
        final.DisplayName.ShouldBe("Нова назва");
        final.SeoTitle.ShouldBe("Новий SEO");
    }

    [Fact]
    public async Task Created_product_can_be_archived_and_restored_without_changing_identity()
    {
        const string path = "/api/v1/console/catalog/products";
        var admin = await Staff.AdminAsync(api);
        var category = (await admin.ReadAsync<List<ConsoleCategoryDto>>("/api/v1/console/catalog/categories")).First();
        var sku = $"qa-{Guid.NewGuid():N}";
        var input = new CreateCatalogProductRequest("Ручний товар", sku, category.Id);
        var id = await (await admin.PostAsJsonAsync(path, input, Ct)).ReadAsync<Guid>(HttpStatusCode.Created);
        (await admin.PostAsJsonAsync(path, input, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var url = $"{path}/{id}";
        var visible = new SetProductsVisibilityRequest([id], true);
        (await admin.PostAsJsonAsync($"{path}/visibility", visible, Ct)).EnsureSuccessStatusCode();
        foreach (var archived in new[] { true, true, false })
        {
            (await admin.PutAsJsonAsync($"{url}/archive", new SetProductArchiveRequest(archived), Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            var product = await admin.ReadAsync<ConsoleProductDto>(url);
            product.Id.ShouldBe(id);
            product.IsArchived.ShouldBe(archived);
            product.IsVisible.ShouldBeFalse();
            product.Navkolo.Sku.ShouldBe(sku);
            (await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{path}?q={sku}")).TotalItems.ShouldBe(archived ? 0 : 1);
            (await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{path}?q={sku}&archived=true")).TotalItems.ShouldBe(archived ? 1 : 0);
            if (archived) (await admin.PostAsJsonAsync($"{path}/visibility", visible, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task Archive_is_blocked_when_product_has_reserved_or_warehouse_stock_and_dtos_expose_warehouse_fields()
    {
        var admin = await Staff.AdminAsync(api);
        var reservedProduct = await api.AddProductAsync("ruchnyi-instrument", "Товар у резерві для архіву", 200m, stock: 5);
        var warehouseProduct = await api.AddProductAsync("ruchnyi-instrument", "Товар зі складу для архіву", 200m, stock: 5);
        var order = await TestOrders.PlaceAsync(api, reservedProduct.Id, 2, 200m, CheckoutApiTests.UniquePhone());

        var blockedReserve = await admin.PutAsJsonAsync($"/api/v1/console/catalog/products/{reservedProduct.Id}/archive", new SetProductArchiveRequest(true), Ct);
        blockedReserve.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await blockedReserve.ProblemCodeAsync()).ShouldBe("catalog.product_archive_blocked");

        var orgId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var account = $"archive-test-{Guid.NewGuid():N}";
        await api.WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.references(id, source_account, kind, source_id, title)
                VALUES ({orgId}, {account}, 'organization', 'org-arch', 'Архів ФОП'),
                       ({storeId}, {account}, 'store', 'store-arch', 'Основний склад');
                INSERT INTO accounting.warehouse_stock(org_id, store_id, product_id, quantity)
                VALUES ({orgId}, {storeId}, {reservedProduct.Id}, 7),
                       ({orgId}, {storeId}, {warehouseProduct.Id}, 4);
                """, Ct);
            return 0;
        });

        await api.WithScopeAsync(async sp =>
        {
            var bulk = await sp.GetRequiredService<ICatalogWarehouseSource>()
                .ConnectBulkAsync(orgId, storeId, overwriteExisting: false, Ct);
            bulk.Connected.ShouldBe(2);
            bulk.Skipped.ShouldBe(0);
            bulk.Conflicts.ShouldBeEmpty();
            return 0;
        });

        var listItem = (await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"/api/v1/console/catalog/products?q={reservedProduct.Sku}")).Items.ShouldHaveSingleItem();
        listItem.Stock.ShouldBe(7m);
        listItem.ReservedQuantity.ShouldBe(2m);
        listItem.AvailableQuantity.ShouldBe(5m);
        listItem.WarehouseOrgId.ShouldBe(orgId);
        listItem.WarehouseStoreId.ShouldBe(storeId);
        listItem.WarehouseStoreTitle.ShouldBe("Основний склад");

        var detail = await admin.ReadAsync<ConsoleProductDto>($"/api/v1/console/catalog/products/{reservedProduct.Id}");
        detail.ReservedQuantity.ShouldBe(2m);
        detail.AvailableQuantity.ShouldBe(5m);
        detail.WarehouseOrgId.ShouldBe(orgId);
        detail.WarehouseStoreId.ShouldBe(storeId);
        detail.WarehouseStoreTitle.ShouldBe("Основний склад");

        var blockedWarehouse = await admin.PutAsJsonAsync($"/api/v1/console/catalog/products/{warehouseProduct.Id}/archive", new SetProductArchiveRequest(true), Ct);
        blockedWarehouse.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await blockedWarehouse.ProblemCodeAsync()).ShouldBe("catalog.product_archive_blocked");

        await api.WithScopeAsync(async sp =>
        {
            var sources = sp.GetRequiredService<ICatalogWarehouseSource>();
            var cannotDisconnect = await sources.DisconnectAsync(reservedProduct.Id, Ct);
            cannotDisconnect.Conflict.ShouldNotBeNull();

            var disconnected = await sources.DisconnectAsync(warehouseProduct.Id, Ct);
            disconnected.Conflict.ShouldBeNull();
            disconnected.ProductId.ShouldBe(warehouseProduct.Id);
            return 0;
        });

        var afterDisconnect = await admin.ReadAsync<ConsoleProductDto>($"/api/v1/console/catalog/products/{warehouseProduct.Id}");
        afterDisconnect.WarehouseOrgId.ShouldBeNull();
        afterDisconnect.WarehouseStoreId.ShouldBeNull();
        afterDisconnect.WarehouseStoreTitle.ShouldBeNull();

        // Cancel order to release reservation cleanly.
        (await admin.PostJsonAsync($"/api/v1/console/orders/{order.Number}/status", new ChangeOrderStatusRequest(OrderStatus.Cancelled, "Тест")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Create_supports_full_product_fields_and_validates_prices_and_slug()
    {
        const string path = "/api/v1/console/catalog/products";
        var admin = await Staff.AdminAsync(api);
        var category = (await admin.ReadAsync<List<ConsoleCategoryDto>>("/api/v1/console/catalog/categories")).First();
        var brand = await CatalogDictionaries.CreateBrandAsync(admin);
        var label = await CatalogDictionaries.CreateLabelAsync(admin);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var sku = $"RICH-{suffix}";
        var slug = $"rich-product-{suffix}";

        api.Storefront.Tags.Clear();
        var id = await (await admin.PostAsJsonAsync(
                path,
                new CreateCatalogProductRequest(
                    Name: $"Облікова назва {suffix}",
                    Sku: sku,
                    CategoryId: category.Id,
                    DisplayName: $"Вітринна назва {suffix}",
                    Slug: slug,
                    Brand: brand.Name,
                    Price: 199.90m,
                    OldPrice: 249.00m,
                    Barcode: "2001234567893",
                    DescriptionHtml: "<p>Повний опис товару</p><script>alert(1)</script>",
                    VariantGroup: "VG-1",
                    VariantLabel: "500 мл",
                    AvailabilityMode: ProductAvailabilityModes.WarehouseOnly,
                    IsVisible: true,
                    Attributes: [new ProductAttributeDto("Об'єм", "500 мл")],
                    LabelIds: [label.Id],
                    SeoTitle: "SEO Заголовок",
                    SeoDescription: "SEO Опис"),
                TestJson.Options,
                Ct))
            .ReadAsync<Guid>(HttpStatusCode.Created);

        api.Storefront.Tags.ShouldContain("products");
        api.Storefront.Tags.ShouldContain("catalog");

        var created = await admin.ReadAsync<ConsoleProductDto>($"{path}/{id}");
        created.Navkolo.Sku.ShouldBe(sku);
        created.Navkolo.Name.ShouldBe($"Облікова назва {suffix}");
        created.Navkolo.Price.ShouldBe(MoneyDto.Hryvnia(199.90m));
        created.Navkolo.OldPrice.ShouldBe(MoneyDto.Hryvnia(249.00m));
        created.Navkolo.VariantGroup.ShouldBe("VG-1");
        created.Navkolo.VariantLabel.ShouldBe("500 мл");
        created.DisplayName.ShouldBe($"Вітринна назва {suffix}");
        created.Slug.ShouldBe(slug);
        created.Brand.ShouldBe(brand.Name);
        created.IsVisible.ShouldBeTrue();
        created.AvailabilityMode.ShouldBe(ProductAvailabilityModes.WarehouseOnly);
        created.DescriptionHtml.ShouldNotBeNull();
        created.DescriptionHtml!.ShouldContain("Повний опис товару");
        created.DescriptionHtml!.ShouldNotContain("<script>");
        created.SeoTitle.ShouldBe("SEO Заголовок");
        created.SeoDescription.ShouldBe("SEO Опис");
        created.LabelIds.ShouldBe([label.Id]);
        created.Attributes.ShouldContain(a => a.Name == "Штрихкод" && a.Value == "2001234567893");
        created.Attributes.ShouldContain(a => a.Name == "Об'єм" && a.Value == "500 мл");

        // Reject OldPrice <= Price
        var badOldPrice = await admin.PostAsJsonAsync(
            path,
            new CreateCatalogProductRequest("Bad price", $"BADP-{suffix}", category.Id, Price: 200m, OldPrice: 150m),
            TestJson.Options,
            Ct);
        badOldPrice.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await badOldPrice.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("oldPrice");

        // Reject duplicate custom slug
        var dupSlug = await admin.PostAsJsonAsync(
            path,
            new CreateCatalogProductRequest("Dup slug", $"DUPS-{suffix}", category.Id, Slug: slug),
            TestJson.Options,
            Ct);
        dupSlug.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await dupSlug.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey("slug");
    }
}
