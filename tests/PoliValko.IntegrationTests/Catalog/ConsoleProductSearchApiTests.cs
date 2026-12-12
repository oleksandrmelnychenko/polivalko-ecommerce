using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Console.Brands;
using PoliValko.Catalog.Features.Console.Categories;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.Console.Features.Search;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class ConsoleProductSearchApiTests(ApiFactory api)
{
    private const string Products = "/api/v1/console/catalog/products";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Console_product_search_matches_across_all_fields_layouts_barcodes_and_typos()
    {
        var admin = await Staff.AdminAsync(api);
        var brand = await CatalogDictionaries.CreateBrandAsync(admin);
        var label = await CatalogDictionaries.CreateLabelAsync(admin);
        var categories = await admin.ReadAsync<List<ConsoleCategoryDto>>("/api/v1/console/catalog/categories");
        var category = categories.First();

        var suffix = $"k{Guid.NewGuid().ToString("N")[..7]}";
        var sku = $"MP-{suffix.ToUpperInvariant()}";
        var ean13 = "0611698152850";
        var upc12 = "611698152850";
        var supplierSku = $"SUP-{suffix}";
        var customSlug = $"super-dobryvo-{suffix}";

        var createdId = await (await admin.PostAsJsonAsync(
                Products,
                new CreateCatalogProductRequest(
                    Name: $"Добриво мінеральне для хвойних {suffix}",
                    Sku: sku,
                    CategoryId: category.Id,
                    DisplayName: $"Добриво для туй і хвої {suffix}",
                    Slug: customSlug,
                    Brand: brand.Name,
                    Price: 245.50m,
                    OldPrice: 299.00m,
                    Barcode: ean13,
                    DescriptionHtml: $"<p>Комплексне <strong>мікроелементне</strong> живлення з хелатом заліза {suffix}</p>",
                    VariantGroup: $"grp-{suffix}",
                    VariantLabel: $"Пачка 1.5 кг {suffix}",
                    AvailabilityMode: ProductAvailabilityModes.Auto,
                    IsVisible: true,
                    Attributes:
                    [
                        new ProductAttributeDto("Склад NPK", $"20-20-20 {suffix}"),
                        new ProductAttributeDto("Країна виробництва", $"Польща-{suffix}"),
                    ],
                    LabelIds: [label.Id],
                    SeoTitle: $"Купити суперпідживлення {suffix}",
                    SeoDescription: $"Доставка по Україні {suffix}"),
                TestJson.Options,
                Ct))
            .ReadAsync<Guid>(HttpStatusCode.Created);

        // Attach a supplier offer so supplier SKU & supplier name search is verified end-to-end.
        var partnerId = Guid.NewGuid();
        var offerId = Guid.NewGuid();
        const string emptyJson = "{}";
        await api.WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.partners(id, source_account, source_id, title, details)
                VALUES ({partnerId}, {$"search-test-{suffix}"}, {$"p-{suffix}"}, {$"Постачальник {suffix}"}, {emptyJson}::jsonb);
                INSERT INTO accounting.supplier_offers(id, partner_id, product_id, supplier_sku, supplier_name, purchase_price, stock_quantity)
                VALUES ({offerId}, {partnerId}, {createdId}, {supplierSku}, {$"АгроХімОпт {suffix}"}, 150.00, 10);
                """, Ct);
            return 0;
        });

        // 1. Partial SKU (case-insensitive, without prefix)
        (await SearchIdsAsync(admin, suffix)).ShouldContain(createdId);

        // 2. Homoglyph SKU ("МР-" Cyrillic vs "MP-" Latin)
        (await SearchIdsAsync(admin, $"МР-{suffix}")).ShouldHaveSingleItem().ShouldBe(createdId);

        // 3. Barcode exact (EAN-13) and cross-format (UPC-A 12-digit -> matches stored EAN-13)
        (await SearchIdsAsync(admin, ean13)).ShouldContain(createdId);
        (await SearchIdsAsync(admin, upc12)).ShouldContain(createdId);

        // 4. Brand name
        (await SearchIdsAsync(admin, brand.Name)).ShouldContain(createdId);

        // 5. Category name + token
        (await SearchIdsAsync(admin, $"{category.Name} {suffix}")).ShouldContain(createdId);

        // 6. Custom attribute value (NPK & country)
        (await SearchIdsAsync(admin, $"20-20-20 {suffix}")).ShouldHaveSingleItem().ShouldBe(createdId);
        (await SearchIdsAsync(admin, $"Польща-{suffix}")).ShouldHaveSingleItem().ShouldBe(createdId);

        // 7. Description text (HTML stripped)
        (await SearchIdsAsync(admin, $"хелатом заліза {suffix}")).ShouldHaveSingleItem().ShouldBe(createdId);

        // 8. SEO title & Variant label
        (await SearchIdsAsync(admin, $"суперпідживлення {suffix}")).ShouldHaveSingleItem().ShouldBe(createdId);
        (await SearchIdsAsync(admin, $"Пачка 1.5 кг {suffix}")).ShouldHaveSingleItem().ShouldBe(createdId);

        // 9. Manual label name
        (await SearchIdsAsync(admin, $"{label.Name} {suffix}")).ShouldContain(createdId);

        // 10. Supplier offer SKU & supplier name
        (await SearchIdsAsync(admin, supplierSku)).ShouldHaveSingleItem().ShouldBe(createdId);
        (await SearchIdsAsync(admin, $"АгроХімОпт {suffix}")).ShouldHaveSingleItem().ShouldBe(createdId);

        // 11. Pasted full storefront product URL -> matches by slug
        (await SearchIdsAsync(admin, $"https://www.poli-valko.com/product/{customSlug}?ref=test")).ShouldHaveSingleItem().ShouldBe(createdId);

        // 12. Multi-word out-of-order Ukrainian stems ("хвойного добрива")
        (await SearchIdsAsync(admin, $"хвойного добрива {suffix}")).ShouldHaveSingleItem().ShouldBe(createdId);

        // 13. Wrong keyboard layout ("lj,hbdj" -> "добриво")
        (await SearchIdsAsync(admin, "lj,hbdj")).ShouldContain(createdId);

        // 14. Typo-tolerant pg_trgm fallback ("мінералне" / "добривво")
        var uniqueWordProduct = await api.AddProductAsync(category.Slug, "Аераторскарифікатор унікальний", 500m);
        (await SearchIdsAsync(admin, "Аераторскарифікаттор")).ShouldContain(uniqueWordProduct.Id);

        // 15. Global console search (Ctrl+K) also finds by barcode & supplier SKU
        var byBarcodeGlobal = await admin.ReadAsync<ConsoleSearchDto>($"/api/v1/console/search?q={Uri.EscapeDataString(upc12)}");
        byBarcodeGlobal.Products.Select(p => p.Id).ShouldContain(createdId);

        var bySupplierSkuGlobal = await admin.ReadAsync<ConsoleSearchDto>($"/api/v1/console/search?q={Uri.EscapeDataString(supplierSku)}");
        bySupplierSkuGlobal.Products.ShouldHaveSingleItem().Id.ShouldBe(createdId);

        // 16. Russian synonym + unit equivalence + partner title in Console search
        (await SearchIdsAsync(admin, $"удобрение 1500г {suffix}")).ShouldHaveSingleItem().ShouldBe(createdId);
        (await SearchIdsAsync(admin, $"Постачальник {suffix}")).ShouldHaveSingleItem().ShouldBe(createdId);

        // 17. Console products sorting + invalid sort 400
        var byPriceDesc = await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{Products}?q={Uri.EscapeDataString(suffix)}&sort=price_desc&pageSize=10");
        byPriceDesc.Items.ShouldContain(i => i.Id == createdId);
        (await admin.GetAsync($"{Products}?sort=not_a_sort", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // 18. Console categories, brands, and attributes search
        var catSearch = await admin.ReadAsync<List<ConsoleCategoryDto>>($"/api/v1/console/catalog/categories?q={Uri.EscapeDataString(category.Name)}");
        catSearch.ShouldContain(c => c.Id == category.Id);
        var brandSearch = await admin.ReadAsync<List<BrandDto>>($"/api/v1/console/catalog/brands?q={Uri.EscapeDataString(brand.Name)}");
        brandSearch.ShouldContain(b => b.Id == brand.Id);
    }

    private static async Task<IReadOnlyList<Guid>> SearchIdsAsync(HttpClient client, string q)
    {
        var page = await client.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{Products}?q={Uri.EscapeDataString(q)}&pageSize=50");
        return page.Items.Select(i => i.Id).ToList();
    }
}
