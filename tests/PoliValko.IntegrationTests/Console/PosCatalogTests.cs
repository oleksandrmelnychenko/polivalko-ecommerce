using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Console.Features.Accounting;
using PoliValko.Console.Features.Pos;

namespace PoliValko.IntegrationTests;

public sealed class PosCatalogTests(ApiFactory api)
{
    private const string PosRoot = "/api/v1/console/pos";
    private const string AccountingRoot = "/api/v1/console/accounting";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pos_search_ignores_descriptions_and_does_not_match_volume_inside_codes()
    {
        using var admin = await Staff.AdminAsync(api);
        const string marker = "Adriatest";
        var first = await api.AddProductAsync("hospodarchi-tovary", $"Ізотермічний контейнер {marker}, 10 л", 949m, slug: $"adriatic-{marker}-10");
        var target = await api.AddProductAsync("hospodarchi-tovary", $"Ізотермічний контейнер {marker}, 6 л", 789m);
        await api.AddProductAsync("hospodarchi-tovary", "Ізотермічний контейнер іншої марки, 6 л", 399m);
        var extra = await api.AddProductAsync("hospodarchi-tovary", "Засіб для компосту", 65m);
        var attributeOnly = await api.AddProductAsync("hospodarchi-tovary", "Добриво", 89m);
        const string descriptionOnly = "Vermicomposting";
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE catalog.products SET source_code = '61642', sku = 'AB-6615', navkolo_id = 'dntrade-code:61642' WHERE id = {first.Id};
            UPDATE catalog.products SET description_html = '<p>Контейнер 6 л ' || {marker} || ' ' || {descriptionOnly} || '</p>' WHERE id = {extra.Id};
            INSERT INTO catalog.product_attributes(id, product_id, name, value, sort_order)
            VALUES ({Guid.NewGuid()}, {attributeOnly.Id}, 'Опис', 'Контейнер 6 л ' || {marker} || ' ' || {descriptionOnly}, 0)
            """, Ct));

        foreach (var (query, expected) in new[]
        {
            ($"контейнер {marker}", new[] { first.Id, target.Id }),
            ($"контейнер 6 {marker}", new[] { target.Id }),
            (descriptionOnly, Array.Empty<Guid>()),
        })
        {
            var q = Uri.EscapeDataString(query);
            var page = await admin.ReadAsync<PosCatalogPageDto>($"{PosRoot}/catalog?q={q}");
            page.Total.ShouldBe(expected.Length, query);
            page.Items.Select(x => x.Id).Order().ShouldBe(expected.Order(), query);
            var lookup = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q={q}");
            lookup.Select(x => x.Id).Order().ShouldBe(expected.Order(), query);
            lookup.ShouldNotContain(x => x.ExactMatch);
        }

        var partial = await admin.ReadAsync<PosCatalogPageDto>($"{PosRoot}/catalog?q=6164");
        partial.Items.ShouldContain(x => x.Id == first.Id && !x.ExactMatch);
    }

    [Fact]
    public async Task A_partial_code_or_retired_article_must_not_auto_select_a_product()
    {
        using var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("hospodarchi-tovary", "Контроль пошуку товару", 80m);
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE catalog.products SET source_code = '004427', sku = 'NEW12345' WHERE id = {product.Id};
            INSERT INTO catalog.product_attributes(id, product_id, name, value, sort_order) VALUES
                ({Guid.NewGuid()}, {product.Id}, 'Штрихкод', '12785640', 0),
                ({Guid.NewGuid()}, {product.Id}, 'Артикул DNTrade', 'OLD12485', 1)
            """, Ct));
        foreach (var q in new[] { "00442", "X12785640", "OLD12485" })
        {
            var lookup = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q={q}");
            var accounting = await admin.ReadAsync<List<AccountingProductLookupDto>>($"{AccountingRoot}/products?search={q}");
            lookup.ShouldNotContain(x => x.Id == product.Id && x.ExactMatch, q);
            accounting.ShouldNotContain(x => x.Id == product.Id && x.ExactMatch, q);
            if (q == "00442")
            {
                lookup.ShouldContain(x => x.Id == product.Id);
                accounting.ShouldContain(x => x.Id == product.Id);
            }
        }
    }

    [Theory]
    [InlineData("00587", false)]
    [InlineData("78235412", false)]
    [InlineData("74245813", true)]
    [InlineData("12161", true)]
    public async Task Internal_codes_are_exact_matches_in_pos_and_accounting(string code, bool archive)
    {
        using var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("hospodarchi-tovary", "Тест коду каси", 80m);
        var external = archive ? "dntrade-code:" + code : product.NavkoloId;
        string? source = archive ? null : code;
        var sku = code == "00587" ? "T-02227834" : "T-" + code.PadLeft(8, '0');
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE catalog.products SET navkolo_id = {external}, source_code = {source}, sku = {sku}
            WHERE id = {product.Id}
            """, Ct));
        foreach (var q in new[] { code, sku, sku.Replace("-", "", StringComparison.Ordinal) })
        {
            var lookup = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q={q}");
            lookup.ShouldContain(x => x.Id == product.Id && x.ExactMatch);
            var page = await admin.ReadAsync<PosCatalogPageDto>($"{PosRoot}/catalog?q={q}");
            page.Items.ShouldContain(x => x.Id == product.Id);
            var accounting = await admin.ReadAsync<List<AccountingProductLookupDto>>($"{AccountingRoot}/products?search={q}");
            accounting.ShouldContain(x => x.Id == product.Id && x.ExactMatch, q);
        }
    }

    [Fact]
    public async Task Pos_categories_and_catalog_filter_recursively_by_category_search_and_live_stock()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));

        var parentSlug = $"pos-parent-{suffix}";
        var childSlug = $"pos-child-{suffix}";
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();

        await api.WithDbAsync(async db =>
        {
            var rootId = await db.Set<Category>()
                .Where(c => c.Slug == "ruchnyi-instrument")
                .Select(c => c.Id)
                .SingleAsync(Ct);
            db.Set<Category>().Add(new Category
            {
                Id = parentId,
                ParentId = rootId,
                Slug = parentSlug,
                Name = $"Полив ПОС {suffix}",
                SortOrder = 1,
                IsVisible = true,
            });
            db.Set<Category>().Add(new Category
            {
                Id = childId,
                ParentId = parentId,
                Slug = childSlug,
                Name = $"Крапельний ПОС {suffix}",
                SortOrder = 2,
                IsVisible = true,
            });
            return await db.SaveChangesAsync(Ct);
        });

        var inStockProduct = await api.AddProductAsync(childSlug, $"Стрічка ПОС {suffix}", 180m, stock: 0);
        var zeroStockProduct = await api.AddProductAsync(parentSlug, $"Муфта ПОС {suffix}", 45m, stock: 0);

        var org = await (await admin.PostAsJsonAsync(AccountingRoot + "/references/organizations",
            new ReferenceRequest($"ФОП Каталог {suffix}", Guid.NewGuid()), Ct)).ReadAsync<RegisterReference>();
        var store = await (await admin.PostAsJsonAsync(AccountingRoot + "/references/stores",
            new ReferenceRequest($"Склад Каталог {suffix}", Guid.NewGuid()), Ct)).ReadAsync<RegisterReference>();

        (await admin.PostAsJsonAsync(AccountingRoot + "/warehouse/openings",
            new StockOpening(Guid.NewGuid(), Guid.Parse(org.Id), Guid.Parse(store.Id), inStockProduct.Id, 12m, today.AddDays(-1), "Залишок"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // 1. Categories include parent (total=2, direct=1) and child (total=1, direct=1).
        var categories = await admin.ReadAsync<List<PosCategoryDto>>($"{PosRoot}/categories");
        var parentCat = categories.Single(c => c.Id == parentId);
        parentCat.DirectProductCount.ShouldBe(1);
        parentCat.TotalProductCount.ShouldBe(2);
        var childCat = categories.Single(c => c.Id == childId);
        childCat.ParentId.ShouldBe(parentId);
        childCat.TotalProductCount.ShouldBe(1);

        // 2. Selecting parent category returns BOTH parent + child products, with in-stock item ordered first.
        var parentPage = await admin.ReadAsync<PosCatalogPageDto>(
            $"{PosRoot}/catalog?categoryId={parentId}&storeId={store.Id}&orgId={org.Id}");
        parentPage.Total.ShouldBe(2);
        parentPage.Items.Count.ShouldBe(2);
        parentPage.Items[0].Id.ShouldBe(inStockProduct.Id);
        parentPage.Items[0].Stock.ShouldBe(12m);
        parentPage.Items[1].Id.ShouldBe(zeroStockProduct.Id);
        parentPage.Items[1].Stock.ShouldBe(0m);

        // 3. inStockOnly=true hides the zero-stock item.
        var inStockPage = await admin.ReadAsync<PosCatalogPageDto>(
            $"{PosRoot}/catalog?categoryId={parentId}&storeId={store.Id}&orgId={org.Id}&inStockOnly=true");
        inStockPage.Total.ShouldBe(1);
        inStockPage.Items.ShouldHaveSingleItem().Id.ShouldBe(inStockProduct.Id);

        // 4. Search query narrows within category (or globally).
        var searchPage = await admin.ReadAsync<PosCatalogPageDto>(
            $"{PosRoot}/catalog?q={Uri.EscapeDataString(zeroStockProduct.Sku)}&storeId={store.Id}&orgId={org.Id}");
        searchPage.Total.ShouldBe(1);
        searchPage.Items.ShouldHaveSingleItem().Id.ShouldBe(zeroStockProduct.Id);
    }

    [Fact]
    public async Task Pos_smart_search_handles_barcode_variants_glued_prefix_multiword_layout_and_typos()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..6];

        var mower = await api.AddProductAsync("ruchnyi-instrument", $"Газонокосарка електрична {suffix}", 4990m, stock: 5);
        var hose = await api.AddProductAsync("ruchnyi-instrument", $"Шланг поливальний 1/2, 30 м {suffix}", 1290m, stock: 8);

        var ean13WithLeadingZero = "0611698159668";
        await api.WithDbAsync(async db =>
        {
            db.Set<ProductAttribute>().Add(new ProductAttribute
            {
                ProductId = hose.Id,
                Name = "Штрихкод",
                Value = ean13WithLeadingZero,
                SortOrder = 0,
            });
            return await db.SaveChangesAsync(Ct);
        });

        // 1. UPC-A 12-digit scan matches EAN-13 stored with leading 0.
        var upcLookup = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q=611698159668");
        upcLookup.ShouldContain(x => x.Id == hose.Id && x.ExactMatch);

        // 2. Glued stale text + barcode ("газоно611698159668") rescues the barcode and returns the hose (NOT the mower).
        var gluedLookup = await admin.ReadAsync<List<PosLookupItemDto>>(
            $"{PosRoot}/lookup?q={Uri.EscapeDataString("газоно611698159668")}");
        gluedLookup.ShouldHaveSingleItem().Id.ShouldBe(hose.Id);
        gluedLookup[0].ExactMatch.ShouldBeTrue();

        // 3. Unknown glued barcode returns empty (must NOT fuzzy-match "Газонокосарка").
        var unknownGlued = await admin.ReadAsync<List<PosLookupItemDto>>(
            $"{PosRoot}/lookup?q={Uri.EscapeDataString("газоно999988887777")}");
        unknownGlued.ShouldBeEmpty();

        // 4. Multi-word out-of-order search ("30 шланг <suffix>").
        var multiWord = await admin.ReadAsync<PosCatalogPageDto>(
            $"{PosRoot}/catalog?q={Uri.EscapeDataString($"30 шланг {suffix}")}");
        multiWord.Items.ShouldContain(x => x.Id == hose.Id);

        // 5. Wrong keyboard layout ("ufpjyrjcfhrf" -> "газонокосарка" / "ufpjy" -> "газон").
        var wrongLayout = await admin.ReadAsync<PosCatalogPageDto>(
            $"{PosRoot}/catalog?q={Uri.EscapeDataString("ufpjyrjcfhrf")}");
        wrongLayout.Items.ShouldContain(x => x.Id == mower.Id);

        // 6. Typo-tolerant pg_trgm search ("газонакосарка" -> "Газонокосарка").
        var typo = await admin.ReadAsync<PosCatalogPageDto>(
            $"{PosRoot}/catalog?q={Uri.EscapeDataString("газонакосарка")}");
        typo.Items.ShouldContain(x => x.Id == mower.Id);

        // 7. Compact SKU without hyphen matches hyphenated SKU.
        var compactSku = mower.Sku.Replace("-", "", StringComparison.Ordinal);
        var skuLookup = await admin.ReadAsync<List<PosLookupItemDto>>(
            $"{PosRoot}/lookup?q={Uri.EscapeDataString(compactSku)}");
        skuLookup.ShouldContain(x => x.Id == mower.Id && x.ExactMatch);
    }

    [Fact]
    public async Task Scanner_lookup_resolves_gtin14_15digit_dntrade_sku_attributes_homoglyphs_and_barcode_binding()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..6];

        // 1. Hunter rotator stored with 14-digit GTIN-14 box barcode & Cyrillic "МР" in name.
        var rotator = await api.AddProductAsync("ruchnyi-instrument", $"Ротатор МР 100090 {suffix}", 350m, stock: 5);
        // 2. Product stored with corrupted 15-digit DNTrade double-scan (valid EAN-13 4823073710111 + "48").
        var napalm = await api.AddProductAsync("ruchnyi-instrument", $"Напалм тест {suffix}", 290m, stock: 4);
        // 3. Product stored with 15-digit SKU + truncated EAN-13 ("9xxxx" + "6411501311") + manufacturer SKU attribute.
        var shovel = await api.AddProductAsync("ruchnyi-instrument", $"Лопата тест {suffix}", 1900m, stock: 3);
        var shortSku = $"9{Random.Shared.Next(1000, 9999)}";
        var mfrSku = $"FSK-{suffix}";

        await api.WithDbAsync(async db =>
        {
            await db.Set<Product>().Where(p => p.Id == shovel.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Sku, shortSku), Ct);
            db.Set<ProductAttribute>().AddRange(
                new ProductAttribute { Id = Guid.NewGuid(), ProductId = rotator.Id, Name = "Штрихкод", Value = "20611698152854", SortOrder = 1 },
                new ProductAttribute { Id = Guid.NewGuid(), ProductId = napalm.Id, Name = "Штрихкод", Value = "482307371011148", SortOrder = 1 },
                new ProductAttribute { Id = Guid.NewGuid(), ProductId = shovel.Id, Name = "Штрихкод", Value = $"{shortSku}6411501311", SortOrder = 1 },
                new ProductAttribute { Id = Guid.NewGuid(), ProductId = shovel.Id, Name = "Артикул виробника", Value = mfrSku, SortOrder = 2 });
            return await db.SaveChangesAsync(Ct);
        });

        // Scanning 12-digit unit UPC-A 611698152850 hits GTIN-14 box 20611698152854 with exactMatch = true in BOTH POS and Accounting.
        var byUpc = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q=611698152850");
        byUpc.ShouldContain(x => x.Id == rotator.Id && x.ExactMatch);

        var byUpcAccounting = await admin.ReadAsync<List<AccountingProductLookupDto>>($"{AccountingRoot}/products?search=611698152850");
        byUpcAccounting.ShouldContain(x => x.Id == rotator.Id && x.ExactMatch);

        // Scanning clean 13-digit EAN-13 hits 15-digit DNTrade double-scan with exactMatch = true.
        var byDoubleScan = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q=4823073710111");
        byDoubleScan.ShouldContain(x => x.Id == napalm.Id && x.ExactMatch);

        // Scanning 13-digit Fiskars EAN-13 hits 15-digit SKU+truncated-EAN13 with exactMatch = true.
        var bySkuPrefixTrunc = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q=6411501311993");
        bySkuPrefixTrunc.ShouldContain(x => x.Id == shovel.Id && x.ExactMatch);

        var mistyped = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q=6411501311990");
        mistyped.ShouldContain(x => x.Id == shovel.Id && !x.ExactMatch);

        // Scanning manufacturer SKU attribute (with or without dashes) returns exactMatch = true.
        var byMfrSku = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q={Uri.EscapeDataString(mfrSku.Replace("-", ""))}");
        byMfrSku.ShouldContain(x => x.Id == shovel.Id && x.ExactMatch);

        // Latin "MP 100090" matches Cyrillic "Ротатор МР 100090".
        var byHomoglyph = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q={Uri.EscapeDataString($"MP 100090 {suffix}")}");
        byHomoglyph.ShouldContain(x => x.Id == rotator.Id);

        // Quick POS barcode binding attaches an unknown barcode, blocks duplicate binding, and makes it immediately scannable.
        var newBarcode = $"611699{Random.Shared.Next(100000, 999999)}";
        (await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q={newBarcode}")).ShouldBeEmpty();

        var bindResp = await admin.PostAsJsonAsync($"{PosRoot}/products/{rotator.Id}/barcode", new BindPosBarcodeRequest(newBarcode), Ct);
        bindResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var bound = await bindResp.ReadAsync<BindPosBarcodeResultDto>();
        bound.ProductId.ShouldBe(rotator.Id);
        bound.Barcode.ShouldBe(newBarcode);
        bound.AlreadyPresent.ShouldBeFalse();

        // Idempotent re-bind on same product succeeds; binding same barcode to another product returns 409 Conflict.
        var rebind = await (await admin.PostAsJsonAsync($"{PosRoot}/products/{rotator.Id}/barcode", new BindPosBarcodeRequest(newBarcode), Ct))
            .ReadAsync<BindPosBarcodeResultDto>();
        rebind.AlreadyPresent.ShouldBeTrue();
        (await admin.PostAsJsonAsync($"{PosRoot}/products/{napalm.Id}/barcode", new BindPosBarcodeRequest(newBarcode), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Subsequent scan resolves immediately with exactMatch = true.
        var afterBind = await admin.ReadAsync<List<PosLookupItemDto>>($"{PosRoot}/lookup?q={newBarcode}");
        afterBind.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            x => x.Id.ShouldBe(rotator.Id),
            x => x.ExactMatch.ShouldBeTrue());
    }
}
