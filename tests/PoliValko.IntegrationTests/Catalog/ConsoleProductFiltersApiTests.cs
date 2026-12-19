using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Console.Categories;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.Catalog.Features.Storefront;
using PoliValko.Infrastructure.Audit;
using PoliValko.Navkolo.Features.NightlyStockSync;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class ConsoleProductFiltersApiTests(ApiFactory api)
{
    private const string Products = "/api/v1/console/catalog/products";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Model_search_ignores_case_spaces_and_dashes_and_unique_internal_codes_win()
    {
        using var admin = await Staff.AdminAsync(api);
        var controller = await api.AddProductAsync("hospodarchi-tovary", "Контролер Hunter NODE-100", 200m);
        var valve = await api.AddProductAsync("hospodarchi-tovary", "Контролер NODE-100-Valve-B", 250m);
        var spaced = await api.AddProductAsync("hospodarchi-tovary", "Контролер Node 100", 220m);
        await api.AddProductAsync("hospodarchi-tovary", "Контролер NODE-BT-100", 230m);
        var hose = await api.AddProductAsync("hospodarchi-tovary", "Садовий шланг", 35m);
        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == hose.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.SourceCode, "8310"), Ct));
        var adapter = await api.AddProductAsync("hospodarchi-tovary", "Адаптер 8310-33", 65m);
        async Task Check(string term, params Guid[] expected)
        {
            var q = $"q={Uri.EscapeDataString(term)}";
            var site = await admin.ReadAsync<ProductSearchResponse>($"/api/v1/products?{q}");
            site.Items.Select(p => p.Id).ShouldBe(expected, ignoreOrder: true, customMessage: term);
            (await ListAsync(admin, q)).Items.Select(p => p.Id).ShouldBe(expected, ignoreOrder: true, customMessage: term);
        }
        foreach (var text in new[] { "NODE-100", "Node 100", "node100", "NoDe‑100", "node – 100", "node   100" })
            await Check(text, controller.Id, valve.Id, spaced.Id);
        await Check("node 100 VALVE b", valve.Id);
        await Check("8310", hose.Id);
        await Check("8310-33", adapter.Id);
    }

    [Fact]
    public async Task Product_links_keep_order_skip_unavailable_and_support_atomic_bulk_additions()
    {
        using var admin = await Staff.AdminAsync(api);
        var hose = await api.AddProductAsync("hospodarchi-tovary", "Шланг з ручним підбором", 35m);
        var second = await api.AddProductAsync("hospodarchi-tovary", "Другий шланг", 37m);
        var connector = await api.AddProductAsync("novyi-rik", "Конектор", 90m);
        var adapter = await api.AddProductAsync("novyi-rik", "Перехідник", 25m);
        var missing = await api.AddProductAsync("novyi-rik", "Відсутня муфта", 30m, stock: 0);
        var hidden = await api.AddProductAsync("novyi-rik", "Прихована муфта", 45m, visible: false);
        var alternative = await api.AddProductAsync("hospodarchi-tovary", "Подібний шланг", 45m);
        var nozzle = await api.AddProductAsync("novyi-rik", "Насадка", 0.02m);
        var route = $"{Products}/{hose.Id}";
        var initial = new ProductStorefrontSnapshot(null, hose.Slug, hose.CategoryId, null, null, true, null, null, [], [],
            ComplementIds: [], AlternativeIds: []);
        var edit = new UpdateProductRequest(null, hose.Slug, null, null, null, true, null, null, [],
            ExpectedStorefront: initial, ComplementIds: [connector.Id, missing.Id, adapter.Id, hidden.Id], AlternativeIds: [alternative.Id]);
        Task<HttpResponseMessage> Save(UpdateProductRequest request) => admin.PutAsJsonAsync(route, request, TestJson.Options, Ct);
        Task<List<ProductListItemDto>> Cart(string ids) => admin.ReadAsync<List<ProductListItemDto>>($"/api/v1/products/cart-suggestions/list?products={ids}");
        (await Save(edit with { ComplementIds = [hose.Id] })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Save(edit with { ComplementIds = [adapter.Id, adapter.Id] })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Save(edit)).EnsureSuccessStatusCode();
        (await Save(edit with { ComplementIds = [] })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var saved = await admin.ReadAsync<ConsoleProductDto>(route);
        saved.Complements!.Select(x => x.Id).ShouldBe(edit.ComplementIds!);
        saved.Alternatives!.ShouldHaveSingleItem().Id.ShouldBe(alternative.Id);
        var details = await admin.ReadAsync<ProductDetailsDto>($"/api/v1/products/{hose.Slug}");
        details.Complements!.Select(x => x.Id).ShouldBe([connector.Id, adapter.Id]);
        details.Alternatives!.ShouldHaveSingleItem().Id.ShouldBe(alternative.Id);
        (await Cart(hose.Id.ToString())).Select(x => x.Id).ShouldBe([connector.Id, adapter.Id]);
        var mixed = await Cart($"{hose.Id},{connector.Id}");
        mixed[0].Id.ShouldBe(adapter.Id);
        mixed.ShouldContain(p => p.Id == nozzle.Id);
        mixed.ShouldNotContain(p => p.Id == connector.Id || p.Id == alternative.Id || p.Id == hose.Id);
        var bulk = new BulkUpdateProductsRequest([second.Id, hose.Id], null, null, null, null, null, AddComplementIds: [alternative.Id]);
        (await admin.PostAsJsonAsync($"{Products}/bulk", bulk, TestJson.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.ReadAsync<ConsoleProductDto>($"{Products}/{second.Id}")).Complements!.ShouldBeEmpty();
        bulk = bulk with { AddComplementIds = [connector.Id, nozzle.Id] };
        foreach (var expected in new[] { 2, 0 })
            (await (await admin.PostAsJsonAsync($"{Products}/bulk", bulk, TestJson.Options, Ct)).ReadAsync<BulkUpdateProductsResult>()).Updated.ShouldBe(expected);
        (await Cart(hose.Id.ToString())).Select(x => x.Id).ShouldBe([connector.Id, adapter.Id, nozzle.Id]);
        (await Cart($"{hose.Id},{second.Id}")).Select(x => x.Id).ShouldBe([connector.Id, nozzle.Id, adapter.Id]);
        (await Save(edit with { ComplementIds = [], ExpectedStorefront = null, AlternativeIds = null })).EnsureSuccessStatusCode();
        var automatic = await Cart(hose.Id.ToString());
        automatic.ShouldNotBeEmpty();
        automatic.ShouldNotContain(p => p.Id == alternative.Id);
    }

    [Fact]
    public async Task Cart_suggestions_use_configured_category_skip_cart_and_expired_promotions()
    {
        using var admin = await Staff.AdminAsync(api);
        var seed = await api.AddProductAsync("hospodarchi-tovary", "Насіння для кошика", 25m, stock: 4);
        var tray = await api.AddProductAsync("novyi-rik", "Касета для кошика", 0.01m, stock: 5);
        var route = $"/api/v1/console/catalog/categories/{seed.CategoryId}/complements";
        (await admin.PutAsJsonAsync(route, new[] { tray.CategoryId }, Ct)).EnsureSuccessStatusCode();
        (await admin.ReadAsync<Guid[]>(route)).ShouldBe(new[] { tray.CategoryId });
        await api.WithDbAsync(db => db.Set<ProductPrice>().Where(p => p.ProductId == tray.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.OldAmount, 25m)
                .SetProperty(p => p.SaleUntil, new DateOnly(2024, 1, 1)), Ct));
        var items = await admin.ReadAsync<List<PoliValko.Catalog.Features.Storefront.ProductListItemDto>>(
            $"/api/v1/products/cart-suggestions/list?products={seed.Id}");
        items.Count.ShouldBeInRange(1, 6);
        items[0].Id.ShouldBe(tray.Id);
        items[0].OldPrice.ShouldBeNull();
        items.Any(x => x.Id == seed.Id).ShouldBeFalse();
        await api.WithDbAsync(db => db.Set<ProductPrice>().Where(p => p.ProductId == tray.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.SaleUntil, new DateOnly(2099, 1, 1)), Ct));
        var details = await admin.ReadAsync<PoliValko.Catalog.Features.Storefront.ProductDetailsDto>($"/api/v1/products/{tray.Slug}");
        details.OldPrice.ShouldNotBeNull();
        (await admin.PutAsJsonAsync(route, Array.Empty<Guid>(), Ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Card_file_round_trip_updates_twenty_by_code_preserves_stock_and_can_be_undone_once()
    {
        using var admin = await Staff.AdminAsync(api);
        const string url = Products + "/cards";
        var marker = Guid.NewGuid().ToString("N")[..7];
        var ids = new List<Guid>();
        Guid categoryId = default;
        for (var i = 1; i <= 20; i++)
        {
            var product = await api.AddProductAsync("hospodarchi-tovary", $"Картка {marker} {i}", 110m, stock: 7);
            ids.Add(product.Id);
            categoryId = product.CategoryId;
            var code = $"00{marker}{i}";
            await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == product.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.SourceCode, code).SetProperty(p => p.SeoTitle, "Зберегти"), Ct));
        }
        var rows = (await admin.ReadAsync<List<CardRow>>($"{url}?categoryId={categoryId}"))
            .Where(x => x.Code.StartsWith("00" + marker)).ToList();
        rows.Count.ShouldBe(20);
        var invalid = await (await admin.PostAsJsonAsync(url, new CardFile([rows[0], rows[0]]), Ct)).ReadAsync<CardPreview>();
        invalid.Errors.Count.ShouldBe(2);
        invalid.Confirmation.ShouldBeNull();
        var file = new CardFile(rows.Select(x => x with { DisplayName = "Нова " + x.Code, SeoTitle = " ", DescriptionHtml = "<p>Опис</p>" }).ToList());
        var preview = await (await admin.PostAsJsonAsync(url, file, Ct)).ReadAsync<CardPreview>();
        preview.Changes.ShouldBe(20);
        preview.Confirmation.ShouldNotBeNull();
        var saved = await (await admin.PostAsJsonAsync(url, file with { Confirmation = preview.Confirmation }, Ct)).ReadAsync<CardPreview>();
        saved.Changes.ShouldBe(20);
        await api.WithDbAsync(async db =>
        {
            (await db.Set<Product>().CountAsync(p => ids.Contains(p.Id) && p.DisplayName!.StartsWith("Нова ")
                && p.SeoTitle == "Зберегти" && p.Price.Amount == 110m && p.Stock.Quantity == 7m, Ct)).ShouldBe(20);
            return true;
        });
        var latest = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>(url + "/latest", Ct);
        var undo = $"{url}/{latest.GetProperty("id").GetGuid()}/undo";
        (await admin.PostAsync(undo, null, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsync(undo, null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var restored = (await admin.ReadAsync<List<CardRow>>($"{url}?categoryId={categoryId}"))
            .Where(x => x.Code.StartsWith("00" + marker)).ToList();
        System.Text.Json.JsonSerializer.Serialize(restored).ShouldBe(System.Text.Json.JsonSerializer.Serialize(rows));
    }

    [Fact]
    public async Task Archive_code_is_not_a_supplier_article_and_preserves_leading_zeroes()
    {
        using var admin = await Staff.AdminAsync(api);
        var tag = Guid.NewGuid().ToString("N")[..9];
        var product = await api.AddProductAsync("hospodarchi-tovary", $"Лопата {tag}", 80m);
        var code = $"00{tag}";
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE catalog.products SET navkolo_id = { "dntrade-code:" + code }, sku = {code} WHERE id = {product.Id}
            """, Ct));
        var row = (await ListAsync(admin, $"q={code}")).Items.First();
        row.Id.ShouldBe(product.Id);
        row.InternalCode.ShouldBe(code);
        row.SupplierSku.ShouldBeNull();
        var article = $"H{tag}";
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO catalog.product_attributes (id, product_id, name, value, sort_order)
            VALUES ({Guid.NewGuid()}, {product.Id}, 'Артикул DNTrade', {article}, 0)
            """, Ct));
        (await ListAsync(admin, $"q={code}")).Items.First().SupplierSku.ShouldBe(article);

        Task<int> Sync(string? sku) =>
            api.WithDbAsync(db => DnTradeNightlyStockSync.UpdateIdentifiersAsync(db, [(code, sku)], Ct));
        var fresh = $"NEW{tag}";
        (await Sync(fresh)).ShouldBe(1);
        (await Sync(fresh)).ShouldBe(0);
        (await Sync("  ")).ShouldBe(0);
        (await Sync(null)).ShouldBe(0);
        var updated = (await ListAsync(admin, $"q={fresh}")).Items.First();
        updated.Id.ShouldBe(product.Id);
        updated.InternalCode.ShouldBe(code);
        updated.SupplierSku.ShouldBe(fresh);
        updated.Sku.ShouldBe(fresh);
        using var guest = api.CreateClient();
        var tile = (await guest.ReadAsync<PoliValko.Catalog.Features.Storefront.ProductSearchResponse>(
            $"/api/v1/products?q={code}")).Items.First();
        tile.InternalCode.ShouldBe(code);
        tile.SupplierSku.ShouldBe(fresh);
        var details = await guest.ReadAsync<PoliValko.Catalog.Features.Storefront.ProductDetailsDto>($"/api/v1/products/{tile.Slug}");
        details.InternalCode.ShouldBe(code);
        var endpoint = $"/api/v1/console/catalog/product-codes?ids={tile.Id}";
        (await guest.GetAsync(endpoint, Ct)).IsSuccessStatusCode.ShouldBeFalse();
        (await admin.ReadAsync<Dictionary<Guid, string?>>(endpoint))[tile.Id].ShouldBe(code);
        details.SupplierSku.ShouldBe(fresh);
    }

    [Fact]
    public async Task Internal_code_and_supplier_article_are_separate_searchable_and_sortable_after_sync()
    {
        using var admin = await Staff.AdminAsync(api);
        var tag = Guid.NewGuid().ToString("N")[..9];
        var first = await api.AddProductAsync("hospodarchi-tovary", $"Інвентар {tag}", 80m);
        var second = await api.AddProductAsync("hospodarchi-tovary", $"Інвентар {tag}", 80m);
        var row = new NavkoloProductRecord(first.NavkoloId, $"ART{tag}9", first.Name, "Все для поливу", 80, null, 7, SourceCode: $"00{tag}2");
        var other = row with { NavkoloId = second.NavkoloId, Sku = $"ART{tag}1", SourceCode = $"00{tag}8" };
        foreach (var record in new[] { row, row with { SourceCode = null }, row with { Sku = null } })
        {
            var sync = await api.WithScopeAsync(s => s.GetRequiredService<ICatalogImporter>().ImportProductsAsync([record, other], Ct));
            sync.Errors.ShouldBeEmpty();
        }

        foreach (var term in new[] { row.SourceCode, row.Sku })
        {
            var hit = (await ListAsync(admin, $"q={term}")).Items.First();
            hit.Id.ShouldBe(first.Id);
            hit.InternalCode.ShouldBe(row.SourceCode);
            hit.SupplierSku.ShouldBe(row.Sku);
        }
        foreach (var sort in new[] { "code_asc", "code_desc", "sku_asc", "sku_desc" })
        {
            var result = await ListAsync(admin, $"q={tag}&sort={sort}");
            result.Items.Where(x => x.Id == first.Id || x.Id == second.Id).Select(x => x.Id).ToArray()
                .ShouldBe(sort is "code_asc" or "sku_desc" ? new[] { first.Id, second.Id } : new[] { second.Id, first.Id });
        }
    }

    [Fact]
    public async Task Below_cost_combines_with_description_and_search_filters()
    {
        var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("hospodarchi-tovary", "Щітка нижче собівартості", 80m);
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.product_last_costs (product_id, price, source_account)
            VALUES ({product.Id}, 90, 'polivalko-native')
            """, Ct));

        var query = $"q={product.Sku}&price=below_cost";
        using var manager = await Staff.ManagerAsync(api);
        var hidden = (await ListAsync(manager, $"q={product.Sku}")).Items.ShouldHaveSingleItem();
        hidden.LastPurchasePrice.ShouldBeNull();
        hidden.LastPurchaseDay.ShouldBeNull();
        (await manager.GetAsync($"{Products}?{query}", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ListAsync(admin, query)).Items.ShouldHaveSingleItem().LastPurchasePrice.ShouldBe(MoneyDto.Hryvnia(90m));
        (await ListAsync(admin, $"{query}&fill=missing-description")).Items.ShouldHaveSingleItem().Id.ShouldBe(product.Id);
        (await ListAsync(admin, $"{query}&fill=short-description")).Items.ShouldBeEmpty();
        (await ListAsync(admin, $"{query}&priceMin=81")).Items.ShouldBeEmpty();
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.product_last_costs SET price = 80 WHERE product_id = {product.Id}
            """, Ct));
        (await ListAsync(admin, query)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Fill_filters_find_products_missing_photo_description_or_attributes()
    {
        var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("hospodarchi-tovary", "Совок для заповнення", 80m);

        foreach (var fill in new[] { "missing-photo", "missing-description", "missing-attributes", "missing-brand", "any-missing" })
        {
            (await ListAsync(admin, $"q={product.Sku}&fill={fill}")).Items.ShouldHaveSingleItem().Id.ShouldBe(product.Id);
        }

        // A description the editor left empty is still "no description", not a short one.
        await (await admin.PutAsJsonAsync($"{Products}/{product.Id}", new UpdateProductRequest(
                null, null, null, null, "<p><br></p>", true, null, null, []), TestJson.Options, Ct))
            .ReadAsync<ConsoleProductDto>();
        (await ListAsync(admin, $"q={product.Sku}&fill=missing-description")).Items.ShouldHaveSingleItem();
        (await ListAsync(admin, $"q={product.Sku}&fill=short-description")).Items.ShouldBeEmpty();

        await (await admin.PutAsJsonAsync($"{Products}/{product.Id}", new UpdateProductRequest(
                null, null, null, null, "<p>Опис</p>", true, null, null, [new ProductAttributeDto("Матеріал", "Метал")]), TestJson.Options, Ct))
            .ReadAsync<ConsoleProductDto>();
        (await ListAsync(admin, $"q={product.Sku}&fill=missing-description")).Items.ShouldBeEmpty();
        (await ListAsync(admin, $"q={product.Sku}&fill=short-description")).Items.ShouldHaveSingleItem();
        (await ListAsync(admin, $"q={product.Sku}&fill=missing-attributes")).Items.ShouldBeEmpty();
        (await ListAsync(admin, $"q={product.Sku}&fill=any-missing")).Items.ShouldHaveSingleItem();

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, .. new byte[32]]);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "photo.jpg");
        (await admin.PostAsync($"{Products}/{product.Id}/images", form, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ListAsync(admin, $"q={product.Sku}&fill=any-missing")).Items.ShouldBeEmpty();

        foreach (var (query, field) in new[] { ("fill=everything", "fill"), ("newDays=0", "newDays"), ($"labelId={Guid.NewGuid()}", "labelId"), ("stock=some", "stock") })
        {
            var invalid = await admin.GetAsync($"{Products}?{query}", Ct);
            invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await invalid.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey(field);
        }
    }

    [Fact]
    public async Task Counts_and_quick_filters_agree()
    {
        var manager = await Staff.ManagerAsync(api);
        var before = await manager.ReadAsync<ConsoleProductCountsDto>($"{Products}/counts");

        var marker = Guid.NewGuid().ToString("N")[..6];
        var hiddenWithStock = await api.AddProductAsync("novyi-rik", $"Гірлянда прихована {marker}", 300m, stock: 4, visible: false);
        var hiddenFullyReserved = await api.AddProductAsync("novyi-rik", $"Гірлянда в резерві {marker}", 300m, stock: 2, visible: false);
        await api.WithDbAsync(db => db.Set<ProductStock>().Where(s => s.ProductId == hiddenFullyReserved.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ReservedQuantity, 2m), Ct));
        var hiddenEmpty = await api.AddProductAsync("novyi-rik", $"Гірлянда без залишку {marker}", 300m, stock: 0, visible: false);
        var old = await api.AddProductAsync("novyi-rik", $"Гірлянда стара {marker}", 300m, createdAt: DateTimeOffset.UtcNow.AddDays(-120));

        var after = await manager.ReadAsync<ConsoleProductCountsDto>($"{Products}/counts");
        after.All.ShouldBe(before.All + 4);
        after.HiddenWithStock.ShouldBe(before.HiddenWithStock + 1);
        after.OutOfStock.ShouldBe(before.OutOfStock + 2);
        after.Recent30.ShouldBe(before.Recent30 + 3);
        after.NeedsFilling.ShouldBe(before.NeedsFilling + 4);

        (await ListAsync(manager, $"q={marker}&hiddenWithStock=true")).Items.ShouldHaveSingleItem().Id.ShouldBe(hiddenWithStock.Id);
        (await ListAsync(manager, $"q={marker}&newDays=30")).Items.Select(i => i.Id).ShouldBe([hiddenEmpty.Id, hiddenFullyReserved.Id, hiddenWithStock.Id], ignoreOrder: true);
        (await ListAsync(manager, $"q={marker}&newDays=365")).Items.Select(i => i.Id).ShouldContain(old.Id);
    }

    [Fact]
    public async Task Bulk_update_changes_category_brand_labels_and_visibility()
    {
        var admin = await Staff.AdminAsync(api);
        var manager = await Staff.ManagerAsync(api);
        var brand = await CatalogDictionaries.CreateBrandAsync(admin);
        var label = await CatalogDictionaries.CreateLabelAsync(manager);
        var target = (await admin.ReadAsync<List<ConsoleCategoryDto>>("/api/v1/console/catalog/categories")).Single(c => c.Slug == "hospodarchi-tovary");
        var first = await api.AddProductAsync("ruchnyi-instrument", "Мітла масова", 120m);
        var second = await api.AddProductAsync("ruchnyi-instrument", "Щітка масова", 60m, visible: false);

        api.Storefront.Tags.Clear();
        var result = await (await manager.PostAsJsonAsync(
                $"{Products}/bulk",
                new BulkUpdateProductsRequest([first.Id, second.Id], target.Id, brand.Name.ToLowerInvariant(), [label.Id], null, true),
                TestJson.Options,
                Ct))
            .ReadAsync<BulkUpdateProductsResult>();
        result.Updated.ShouldBe(2);
        api.Storefront.Tags.ShouldBe(["catalog", "products", "collections"], ignoreOrder: true);

        foreach (var id in new[] { first.Id, second.Id })
        {
            var product = await admin.ReadAsync<ConsoleProductDto>($"{Products}/{id}");
            product.CategoryId.ShouldBe(target.Id);
            product.Brand.ShouldBe(brand.Name);
            product.IsVisible.ShouldBeTrue();
            product.LabelIds.ShouldBe([label.Id]);
        }

        (await ListAsync(admin, $"labelId={label.Id}")).Items.Select(i => i.Id).ShouldBe([first.Id, second.Id], ignoreOrder: true);
        var again = await (await manager.PostAsJsonAsync(
                $"{Products}/bulk",
                new BulkUpdateProductsRequest([first.Id, second.Id], target.Id, null, [label.Id], null, true),
                TestJson.Options,
                Ct))
            .ReadAsync<BulkUpdateProductsResult>();
        again.Updated.ShouldBe(0);

        var removed = await (await manager.PostAsJsonAsync(
                $"{Products}/bulk",
                new BulkUpdateProductsRequest([first.Id], null, "", null, [label.Id], null),
                TestJson.Options,
                Ct))
            .ReadAsync<BulkUpdateProductsResult>();
        removed.Updated.ShouldBe(1);
        var cleared = await admin.ReadAsync<ConsoleProductDto>($"{Products}/{first.Id}");
        cleared.Brand.ShouldBeNull();
        cleared.LabelIds.ShouldBeEmpty();

        var audited = await api.WithDbAsync(db => db.Set<AuditEntry>().Where(e => e.Action == "catalog.products_bulk_updated").Select(e => e.Details).ToListAsync(Ct));
        audited.Count(d => d!.Contains(first.Sku, StringComparison.Ordinal)).ShouldBe(2);

        foreach (var (request, field) in new[]
                 {
                     (new BulkUpdateProductsRequest([], null, null, null, null, true), "productIds"),
                     (new BulkUpdateProductsRequest([first.Id], null, null, null, null, null), "productIds"),
                     (new BulkUpdateProductsRequest([first.Id], Guid.NewGuid(), null, null, null, null), "categoryId"),
                     (new BulkUpdateProductsRequest([first.Id], null, CatalogDictionaries.Unique("Невідомий"), null, null, null), "brand"),
                     (new BulkUpdateProductsRequest([first.Id], null, null, [label.Id], [label.Id], null), "removeLabelIds"),
                     (new BulkUpdateProductsRequest([first.Id, Guid.NewGuid()], null, null, null, null, false), "productIds"),
                 })
        {
            var invalid = await manager.PostAsJsonAsync($"{Products}/bulk", request, TestJson.Options, Ct);
            invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await invalid.Content.ReadFromJsonAsync<ProblemBody>(Ct))!.Errors!.ShouldContainKey(field);
        }
    }

    [Fact]
    public async Task Bulk_update_requires_product_edit_permission()
    {
        var admin = await Staff.AdminAsync(api);
        var viewer = await TestRoles.LoginWithPermissionsAsync(api, admin, PoliValko.Infrastructure.Security.Permissions.PermissionKeys.ProductsView);
        var product = await api.AddProductAsync("ruchnyi-instrument", "Граблі без прав", 100m);

        (await viewer.GetAsync($"{Products}/counts", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var denied = await viewer.PostAsJsonAsync($"{Products}/bulk", new BulkUpdateProductsRequest([product.Id], null, null, null, null, false), TestJson.Options, Ct);
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PostAsJsonAsync(CatalogDictionaries.Labels, new { name = "Без прав", tone = "red", kind = "manual", sortOrder = 0, isActive = true }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.GetAsync(CatalogDictionaries.Labels, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewer.GetAsync(CatalogDictionaries.Brands, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static Task<PagedResponse<ConsoleProductListItemDto>> ListAsync(HttpClient client, string query) =>
        client.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{Products}?{query}&pageSize=100");
}
