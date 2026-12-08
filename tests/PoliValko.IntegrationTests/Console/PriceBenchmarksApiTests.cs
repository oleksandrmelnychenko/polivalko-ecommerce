using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Console.Features.PriceBenchmarks;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.IntegrationTests;

public sealed class PriceBenchmarksApiTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sites_workspaces_purchase_cost_matrix_discovery_and_links_work_end_to_end()
    {
        var admin = await Staff.AdminAsync(api);
        var suffix = Guid.CreateVersion7().ToString("N")[..8];

        // 1. Seed a child subcategory under "Все для поливу" + Brand + Products
        var (parentCatId, childCatId, brandId, prod16, prod25, prodExcluded) = await api.WithDbAsync(async db =>
        {
            var parent = await db.Set<Category>().SingleAsync(c => c.Slug == "vse-dlia-polyvu", Ct);
            var subId = Guid.CreateVersion7();
            db.Add(new Category
            {
                Id = subId,
                ParentId = parent.Id,
                Slug = $"krapelnyi-polyv-{suffix}",
                Name = $"Крапельний полив {suffix}",
                SortOrder = 10,
                IsVisible = true,
            });

            var brand = new Brand
            {
                Id = Guid.CreateVersion7(),
                Slug = $"hunter-{suffix}",
            };
            brand.Rename($"Hunter {suffix}");
            db.Add(brand);

            var now = DateTimeOffset.UtcNow;
            var p1Id = Guid.CreateVersion7();
            var p1 = new Product
            {
                Id = p1Id,
                NavkoloId = $"nk-16-{suffix}",
                Sku = $"IRR-16-{suffix.ToUpperInvariant()}",
                Name = $"Трійник затискний 16 мм Hunter {suffix}",
                Slug = $"triinyk-16-{suffix}",
                CategoryId = subId,
                Brand = brand.Name,
                IsVisible = true,
                CreatedAt = now,
                UpdatedAt = now,
                Price = new ProductPrice { ProductId = p1Id, Amount = 120m, OldAmount = 140m, UpdatedAt = now },
                Stock = new ProductStock { ProductId = p1Id, Quantity = 15m, ReservedQuantity = 3m, UpdatedAt = now },
                Attributes =
                [
                    new ProductAttribute
                    {
                        Id = Guid.CreateVersion7(),
                        ProductId = p1Id,
                        Name = "Штрихкод",
                        Value = $"482000{suffix[..6]}1",
                        SortOrder = 1,
                    },
                ],
            };

            var p2Id = Guid.CreateVersion7();
            var p2 = new Product
            {
                Id = p2Id,
                NavkoloId = $"dntrade-code:dt25-{suffix}",
                Sku = $"IRR-25-{suffix.ToUpperInvariant()}",
                Name = $"Трійник затискний 25 мм Hunter {suffix}",
                Slug = $"triinyk-25-{suffix}",
                CategoryId = parent.Id,
                Brand = brand.Name,
                IsVisible = true,
                CreatedAt = now,
                UpdatedAt = now,
                Price = new ProductPrice { ProductId = p2Id, Amount = 160m, OldAmount = null, UpdatedAt = now },
                Stock = new ProductStock { ProductId = p2Id, Quantity = 8m, ReservedQuantity = 0m, UpdatedAt = now },
            };

            var pExId = Guid.CreateVersion7();
            var pEx = new Product
            {
                Id = pExId,
                NavkoloId = $"nk-ex-{suffix}",
                Sku = $"IRR-EX-{suffix.ToUpperInvariant()}",
                Name = $"Виключений товар {suffix}",
                Slug = $"excluded-{suffix}",
                CategoryId = subId,
                Brand = brand.Name,
                IsVisible = true,
                CreatedAt = now,
                UpdatedAt = now,
                Price = new ProductPrice { ProductId = pExId, Amount = 99m, UpdatedAt = now },
                Stock = new ProductStock { ProductId = pExId, Quantity = 4m, UpdatedAt = now },
            };

            db.AddRange(p1, p2, pEx);
            await db.SaveChangesAsync(Ct);

            // Seed posted polivalko-native incoming invoice (older + newer) & valko-dntrade active incoming invoice
            var nativeOldInvId = Guid.CreateVersion7();
            var nativeNewInvId = Guid.CreateVersion7();
            var nativeDraftInvId = Guid.CreateVersion7();
            var dntradeInvId = Guid.CreateVersion7();

            var oldJson = JsonSerializer.Serialize(new
            {
                date = "2026-11-10T10:00:00+02:00",
                products = new[]
                {
                    new { product = new { id = p1.Id.ToString() }, quantity = "10", price = "65.00", total = "650.00" },
                },
            });
            var newJson = JsonSerializer.Serialize(new
            {
                date = "2026-12-01T14:30:00+02:00",
                products = new[]
                {
                    new { product = new { id = p1.Id.ToString() }, quantity = "10", price = "72.50", total = "725.00" },
                },
            });
            var draftJson = JsonSerializer.Serialize(new
            {
                date = "2026-12-05T10:00:00+02:00",
                products = new[]
                {
                    new { product = new { id = p1.Id.ToString() }, quantity = "10", price = "999.00", total = "9990.00" },
                },
            });
            var dntradeJson = JsonSerializer.Serialize(new
            {
                date = "2026-11-25T11:15:00+02:00",
                status = "active",
                type = "in",
                load = "1",
                currency_iso = "UAH",
                partner = new { title = "ТОВ Полив Постач" },
                products = new[]
                {
                    new { product = new { code = $"dt25-{suffix}" }, quantity = "5", total = "550.00" },
                },
            });

            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(id, source_account, source_id, entity_type, kind, number, day, status, store_ids, partner_title, currency, total, details)
                VALUES
                    ({nativeOldInvId}, 'polivalko-native', {"nat-old-" + suffix}, 'invoice', 'in', 'ПН-1', DATE '2026-11-10', 'posted', ARRAY[]::text[], 'Старий Постачальник', 'UAH', 650.00, {oldJson}::jsonb),
                    ({nativeNewInvId}, 'polivalko-native', {"nat-new-" + suffix}, 'invoice', 'in', 'ПН-2', DATE '2026-12-01', 'posted', ARRAY[]::text[], 'Іригація Трейд', 'UAH', 725.00, {newJson}::jsonb),
                    ({nativeDraftInvId}, 'polivalko-native', {"nat-drf-" + suffix}, 'invoice', 'in', 'ПН-3', DATE '2026-12-05', 'draft', ARRAY[]::text[], 'Чернетка', 'UAH', 9990.00, {draftJson}::jsonb),
                    ({dntradeInvId}, 'valko-dntrade', {"dnt-in-" + suffix}, 'invoice', 'in', 'ДН-1', DATE '2026-11-25', 'active', ARRAY[]::text[], NULL, 'UAH', 550.00, {dntradeJson}::jsonb)
                """, Ct);

            return (parent.Id, subId, brand.Id, p1, p2, pEx);
        });

        // 2. Create two competitor sites
        var site1 = await (await admin.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/sites",
            new UpsertPriceBenchmarkSiteRequest(
                Name: $"АгроПолив {suffix}",
                BaseUrl: $"https://www.agropolyv-{suffix}.ua/catalog",
                Color: "#12b886",
                IsEnabled: true,
                SortOrder: 1,
                ParserProfile: new PriceBenchmarkParserProfileDto(PriceSelector: ".product-price")),
            Ct)).ReadAsync<PriceBenchmarkSiteDto>();

        site1.Domain.ShouldBe($"agropolyv-{suffix}.ua");
        site1.ParserProfile.PriceSelector.ShouldBe(".product-price");

        var site2 = await (await admin.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/sites",
            new UpsertPriceBenchmarkSiteRequest(
                Name: $"ВодаСад {suffix}",
                BaseUrl: $"https://vodasad-{suffix}.com.ua/",
                Color: "#fa5252",
                IsEnabled: true,
                SortOrder: 2),
            Ct)).ReadAsync<PriceBenchmarkSiteDto>();

        // 3. Parse preview with JSON-LD raw HTML & CAPTCHA detection
        var previewOk = await (await admin.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/parse-preview",
            new ParseBenchmarkPreviewRequest(
                Url: $"https://agropolyv-{suffix}.ua/p/triinyk-16",
                RawContent: """
                    <html><head>
                    <script type="application/ld+json">
                    {"@context":"https://schema.org","@type":"Product","name":"Трійник 16мм","sku":"EXT-16","offers":{"@type":"Offer","price":"112.00","highPrice":"135.00","priceCurrency":"UAH","availability":"https://schema.org/InStock"}}
                    </script>
                    </head><body></body></html>
                    """),
            Ct)).ReadAsync<ParsedOfferPreviewDto>();

        previewOk.Success.ShouldBeTrue();
        previewOk.Price.ShouldBe(112m);
        previewOk.OldPrice.ShouldBe(135m);
        previewOk.InStock.ShouldBe(true);

        var previewCaptcha = await (await admin.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/parse-preview",
            new ParseBenchmarkPreviewRequest(
                Url: $"https://agropolyv-{suffix}.ua/protected",
                RawContent: "<html><body><div class='cf-turnstile'>Just a moment...</div></body></html>"),
            Ct)).ReadAsync<ParsedOfferPreviewDto>();

        previewCaptcha.Success.ShouldBeFalse();
        previewCaptcha.Error.ShouldNotBeNull();
        previewCaptcha.Error.ShouldContain("CAPTCHA");

        // 4. Create Workspace scoped to parent category "Все для поливу" (with subcategories + brand + exclusion)
        var workspace = await (await admin.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/workspaces",
            new UpsertPriceBenchmarkWorkspaceRequest(
                Name: $"Все для поливу {suffix}",
                Description: "Щотижнева звірка цін на фітинги",
                Scope: new PriceBenchmarkScopeDto(
                    CategoryId: parentCatId,
                    IncludeSubcategories: true,
                    BrandIds: [brandId],
                    OnlyInStock: true,
                    OnlyVisible: true,
                    ExcludedProductIds: [prodExcluded.Id]),
                SiteIds: [site1.Id, site2.Id],
                Formula: new PriceBenchmarkFormulaDto(
                    BaseSource: "min_competitor",
                    IgnoreOutOfStockCompetitors: true,
                    AdjustmentPercent: -2m,
                    AdjustmentFixed: 0m,
                    MinMarginPercent: 20m,
                    RoundingMode: "9",
                    OldPriceRule: "previous_when_lowered")),
            Ct)).ReadAsync<PriceBenchmarkWorkspaceDetailDto>();

        workspace.Scope.CategoryId.ShouldBe(parentCatId);
        workspace.SiteIds.Count.ShouldBe(2);

        // 5. Discover matches from YML XML feed & bulk link
        var ymlFeed = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <yml_catalog>
              <shop>
                <offers>
                  <offer id="101" available="true">
                    <url>https://agropolyv-{suffix}.ua/items/101</url>
                    <price>109.00</price>
                    <oldprice>130.00</oldprice>
                    <vendorCode>{prod16.Sku}</vendorCode>
                    <name>Трійник затискний 16 мм</name>
                  </offer>
                  <offer id="102" available="true">
                    <url>https://agropolyv-{suffix}.ua/items/102</url>
                    <price>175.00</price>
                    <name>Трійник затискний 25 мм Hunter {suffix}</name>
                  </offer>
                </offers>
              </shop>
            </yml_catalog>
            """;

        var discovered = await (await admin.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/discover-matches",
            new DiscoverBenchmarkMatchesRequest(
                SiteId: site1.Id,
                WorkspaceId: workspace.Id,
                RawContent: ymlFeed),
            Ct)).ReadAsync<DiscoverBenchmarkMatchesResponseDto>();

        discovered.Items.Count.ShouldBe(2);
        discovered.Items[0].Candidates[0].ProductId.ShouldBe(prod16.Id);
        discovered.Items[0].Candidates[0].Confidence.ShouldBeGreaterThanOrEqualTo(0.95);
        discovered.Items[1].Candidates[0].ProductId.ShouldBe(prod25.Id);

        var bulkSaved = await (await admin.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/links/bulk",
            new BulkUpsertCompetitorLinksRequest(
            [
                new BulkCompetitorLinkItemRequest(
                    prod16.Id,
                    site1.Id,
                    discovered.Items[0].ExternalUrl,
                    discovered.Items[0].ExternalTitle,
                    discovered.Items[0].ExternalSku,
                    discovered.Items[0].Price,
                    discovered.Items[0].OldPrice,
                    discovered.Items[0].InStock),
                new BulkCompetitorLinkItemRequest(
                    prod25.Id,
                    site1.Id,
                    discovered.Items[1].ExternalUrl,
                    discovered.Items[1].ExternalTitle,
                    null,
                    discovered.Items[1].Price,
                    null,
                    true),
            ]),
            Ct)).ReadAsync<BulkUpsertCompetitorLinksResultDto>();

        bulkSaved.Saved.ShouldBe(2);

        // 6. Put manual price override on site2 for prod16 (e.g. CAPTCHA fallback)
        var manualCell = await (await admin.PutAsJsonAsync(
            "/api/v1/console/price-benchmarks/links",
            new UpsertCompetitorLinkRequest(
                ProductId: prod16.Id,
                SiteId: site2.Id,
                ProductUrl: $"https://vodasad-{suffix}.com.ua/p/16mm",
                ParseNow: false,
                ManualPriceOverride: 105m),
            Ct)).ReadAsync<CompetitorCellDto>();

        manualCell.ManualPriceOverride.ShouldBe(105m);
        manualCell.History.Count.ShouldBe(1);

        // 7. Load full Matrix and verify purchase costs, links, formula, and summary!
        var matrix = await admin.ReadAsync<PriceBenchmarkMatrixDto>(
            $"/api/v1/console/price-benchmarks/workspaces/{workspace.Id}/matrix");

        matrix.Sites.Count.ShouldBe(2);
        matrix.Rows.Count.ShouldBe(2); // prodExcluded excluded!
        matrix.Summary.TotalProducts.ShouldBe(2);
        matrix.Summary.LinkedProducts.ShouldBe(2);
        matrix.Summary.WithPurchaseCost.ShouldBe(2);
        matrix.Summary.MoreExpensiveThanMarket.ShouldBe(1); // prod16: 120 > min(109, 105)=105
        matrix.Summary.CheaperThanMarket.ShouldBe(1); // prod25: 160 < 175

        var row16 = matrix.Rows.Single(r => r.ProductId == prod16.Id);
        row16.AvailableStock.ShouldBe(12m); // 15 - 3 reserved
        row16.CategoryId.ShouldBe(childCatId);
        row16.ParentCategoryId.ShouldBe(parentCatId);
        row16.PurchaseCost.ShouldBe(72.50m); // latest posted native invoice (draft 999 ignored, older 65 ignored)
        row16.PurchaseDate.ShouldBe(new DateOnly(2026, 12, 1));
        row16.SupplierName.ShouldBe("Іригація Трейд");
        row16.Links.Count.ShouldBe(2);
        row16.Links[site1.Id.ToString()].Price.ShouldBe(109m);
        row16.Links[site2.Id.ToString()].ManualPriceOverride.ShouldBe(105m);
        // Formula on row16: min(109, 105)=105 * 0.98 = 102.90; floor 72.50 / 0.8 = 90.625; round '9' -> 99; lowered (<120) -> oldPrice = 120
        row16.RecommendedPrice.ShouldBe(99m);
        row16.RecommendedOldPrice.ShouldBe(120m);

        var row25 = matrix.Rows.Single(r => r.ProductId == prod25.Id);
        row25.PurchaseCost.ShouldBe(110m); // 550 / 5 from valko-dntrade active incoming invoice!
        row25.PurchaseDate.ShouldBe(new DateOnly(2026, 11, 25));
        row25.SupplierName.ShouldBe("ТОВ Полив Постач");
        // Formula on row25: 175 * 0.98 = 171.50; floor 110 / 0.8 = 137.50; round '9' -> 169; >= 160 -> oldPrice = null
        row25.RecommendedPrice.ShouldBe(169m);
        row25.RecommendedOldPrice.ShouldBeNull();

        // 8. Refresh with SSRF loopback URL is safely rejected and recorded in LastError
        var ssrfCell = await (await admin.PutAsJsonAsync(
            "/api/v1/console/price-benchmarks/links",
            new UpsertCompetitorLinkRequest(
                ProductId: prod25.Id,
                SiteId: site2.Id,
                ProductUrl: "http://127.0.0.1:8080/internal",
                ParseNow: false),
            Ct)).ReadAsync<CompetitorCellDto>();

        var refreshResult = await (await admin.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/refresh",
            new RefreshCompetitorLinksRequest(LinkIds: [ssrfCell.LinkId]),
            Ct)).ReadAsync<RefreshCompetitorLinksResultDto>();

        refreshResult.Total.ShouldBe(1);
        refreshResult.Failed.ShouldBe(1);
        refreshResult.UpdatedCells.ShouldHaveSingleItem().LastError.ShouldNotBeNull();

        // 9. Cleanup: delete link, workspace, and sites
        (await admin.DeleteAsync($"/api/v1/console/price-benchmarks/links/{ssrfCell.LinkId}", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.DeleteAsync($"/api/v1/console/price-benchmarks/workspaces/{workspace.Id}", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.DeleteAsync($"/api/v1/console/price-benchmarks/sites/{site1.Id}", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.DeleteAsync($"/api/v1/console/price-benchmarks/sites/{site2.Id}", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Enforces_permissions_and_csrf_protection()
    {
        var anonymous = api.CreateClient();
        (await anonymous.GetAsync("/api/v1/console/price-benchmarks/sites", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Signed-in admin WITHOUT X-CSRF-TOKEN header cannot mutate
        var adminNoCsrf = await Staff.SignInAsync(api, ApiFactory.AdminEmail);
        var noCsrfResp = await adminNoCsrf.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/sites",
            new UpsertPriceBenchmarkSiteRequest("Test", "https://example.com"),
            Ct);
        noCsrfResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await noCsrfResp.ProblemCodeAsync()).ShouldBe("auth.csrf_invalid");

        // Staff user with ONLY ProductsView cannot view purchase costs/margins or mutate price benchmarks
        var admin = await Staff.AdminAsync(api);
        var viewer = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.ProductsView);
        (await viewer.GetAsync("/api/v1/console/price-benchmarks/sites", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.GetAsync("/api/v1/console/price-benchmarks/workspaces", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/sites",
            new UpsertPriceBenchmarkSiteRequest("Forbidden", "https://example.com"),
            Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Staff user with ProductsEdit can GET benchmarks but cannot mutate (requires CatalogImportRun)
        var editor = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.ProductsEdit);
        (await editor.GetAsync("/api/v1/console/price-benchmarks/sites", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await editor.GetAsync("/api/v1/console/price-benchmarks/workspaces", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var forbidden = await editor.PostAsJsonAsync(
            "/api/v1/console/price-benchmarks/sites",
            new UpsertPriceBenchmarkSiteRequest("Forbidden", "https://example.com"),
            Ct);
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
