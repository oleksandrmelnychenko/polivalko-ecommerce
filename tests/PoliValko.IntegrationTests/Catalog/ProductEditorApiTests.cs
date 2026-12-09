using System.Net;
using System.Net.Http.Json;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class ProductEditorApiTests(ApiFactory api)
{
    [Fact]
    public async Task Edits_accounting_and_compare_at_preserves_identity_and_rejects_stale_edits()
    {
        var ct = TestContext.Current.CancellationToken;
        var item = await api.AddProductAsync("vse-dlia-polyvu", "Редагування обліку", 27m);
        using var admin = await Staff.AdminAsync(api);
        var path = $"/api/v1/console/catalog/products/{item.Id}";
        var before = (await admin.ReadAsync<ConsoleProductDto>(path)).Navkolo;
        var original = new ProductAccountingFields(before.Sku, before.Name, before.GroupRef, before.VariantGroup, before.VariantLabel);
        var changed = original with { Name = "Трійник", Sku = $"test-{Guid.NewGuid():N}", VariantGroup = "tube", VariantLabel = "16 мм" };
        var request = new UpdateProductRequest(null, null, null, null, null, true, null, null, [], Accounting: new(original, changed));
        var result = await (await admin.PutAsJsonAsync(path, request, TestJson.Options, ct)).ReadAsync<ConsoleProductDto>();
        result.Navkolo.ShouldBe(before with { Name = changed.Name, Sku = changed.Sku, VariantGroup = "tube", VariantLabel = "16 мм" });
        (await admin.PutAsJsonAsync(path, request, TestJson.Options, ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var price = new AdjustUpstreamPriceChange(item.Id, changed.Sku, 27m, null, before.PriceUpdatedAt, 25m, true, 30m);
        const string pricePath = "/api/v1/console/catalog/products/price";
        (await admin.PostAsJsonAsync(pricePath, new AdjustUpstreamPriceRequest([price]), TestJson.Options, ct)).EnsureSuccessStatusCode();
        var updated = (await admin.ReadAsync<ConsoleProductDto>(path)).Navkolo;
        updated.Price.ShouldBe(MoneyDto.Hryvnia(25m));
        updated.OldPrice.ShouldBe(MoneyDto.Hryvnia(30m));
        var clear = price with { ExpectedPrice = 25m, ExpectedOldPrice = 30m, ExpectedPriceUpdatedAt = updated.PriceUpdatedAt, OldPrice = null };
        (await admin.PostAsJsonAsync(pricePath, new AdjustUpstreamPriceRequest([clear]), TestJson.Options, ct)).EnsureSuccessStatusCode();
        (await admin.ReadAsync<ConsoleProductDto>(path)).Navkolo.OldPrice.ShouldBeNull();
    }

    [Fact]
    public async Task Tracks_manual_edits_filters_sorts_and_toggles_single_and_bulk()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = await Staff.AdminAsync(api);
        const string basePath = "/api/v1/console/catalog/products";
        var marker = $"ed-{Guid.NewGuid():N}"[..10];

        var beforeCounts = await admin.ReadAsync<ConsoleProductCountsDto>($"{basePath}/counts");
        var first = await api.AddProductAsync("vse-dlia-polyvu", $"Шланг {marker} A", 120m);
        var second = await api.AddProductAsync("vse-dlia-polyvu", $"Шланг {marker} B", 150m);
        var third = await api.AddProductAsync("vse-dlia-polyvu", $"Шланг {marker} C", 180m);

        var afterCreateCounts = await admin.ReadAsync<ConsoleProductCountsDto>($"{basePath}/counts");
        afterCreateCounts.NotEdited.ShouldBe(beforeCounts.NotEdited + 3);
        afterCreateCounts.Edited.ShouldBe(beforeCounts.Edited);

        // Freshly imported products are unedited.
        var initialDto = await admin.ReadAsync<ConsoleProductDto>($"{basePath}/{first.Id}");
        initialDto.EditedAt.ShouldBeNull();
        initialDto.EditedBy.ShouldBeNull();

        // Bulk visibility toggle must NOT mark a product as manually edited.
        (await admin.PostAsJsonAsync(
            $"{basePath}/visibility",
            new SetProductsVisibilityRequest([first.Id], false),
            TestJson.Options,
            ct)).EnsureSuccessStatusCode();
        (await admin.ReadAsync<ConsoleProductDto>($"{basePath}/{first.Id}")).EditedAt.ShouldBeNull();

        // Saving product card stamps EditedAt + EditedBy automatically.
        var saved = await (await admin.PutAsJsonAsync(
            $"{basePath}/{first.Id}",
            new UpdateProductRequest("Шланг відредагований", null, null, null, "<p>Готово</p>", true, null, null, []),
            TestJson.Options,
            ct)).ReadAsync<ConsoleProductDto>();
        saved.EditedAt.ShouldNotBeNull();
        saved.EditedBy.ShouldNotBeNullOrWhiteSpace();

        // Filters & counts reflect the edit.
        var editedPage = await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{basePath}?q={marker}&edited=true");
        editedPage.Items.ShouldHaveSingleItem().Id.ShouldBe(first.Id);
        editedPage.Items[0].EditedAt.ShouldNotBeNull();
        editedPage.Items[0].EditedBy.ShouldNotBeNullOrWhiteSpace();

        var notEditedPage = await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{basePath}?q={marker}&edited=false");
        notEditedPage.Items.Select(x => x.Id).Order().ShouldBe(new[] { second.Id, third.Id }.Order());

        var midCounts = await admin.ReadAsync<ConsoleProductCountsDto>($"{basePath}/counts");
        midCounts.NotEdited.ShouldBe(beforeCounts.NotEdited + 2);
        midCounts.Edited.ShouldBe(beforeCounts.Edited + 1);

        // Sorting: edited_asc puts unedited first; edited_desc puts edited first and unedited last.
        var ascPage = await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{basePath}?q={marker}&sort=edited_asc");
        ascPage.Items.Last().Id.ShouldBe(first.Id);

        var descPage = await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{basePath}?q={marker}&sort=edited_desc");
        descPage.Items.First().Id.ShouldBe(first.Id);

        // Manual single toggle: clear without changing UpdatedAt, then re-mark.
        var updatedAtBeforeToggle = saved.UpdatedAt;
        var cleared = await (await admin.PutAsJsonAsync(
            $"{basePath}/{first.Id}/edited",
            new SetProductEditedRequest(false),
            TestJson.Options,
            ct)).ReadAsync<ConsoleProductDto>();
        cleared.EditedAt.ShouldBeNull();
        cleared.EditedBy.ShouldBeNull();
        cleared.UpdatedAt.ShouldBe(updatedAtBeforeToggle, TimeSpan.FromMilliseconds(1));

        var marked = await (await admin.PutAsJsonAsync(
            $"{basePath}/{first.Id}/edited",
            new SetProductEditedRequest(true),
            TestJson.Options,
            ct)).ReadAsync<ConsoleProductDto>();
        marked.EditedAt.ShouldNotBeNull();
        marked.EditedBy.ShouldNotBeNullOrWhiteSpace();
        marked.UpdatedAt.ShouldBe(cleared.UpdatedAt);

        // Bulk mark: first is already marked, so only second + third should update (2).
        var bulkMarked = await (await admin.PostAsJsonAsync(
            $"{basePath}/edited",
            new SetProductsEditedRequest([first.Id, second.Id, third.Id], true),
            TestJson.Options,
            ct)).ReadAsync<SetProductsEditedResult>();
        bulkMarked.Updated.ShouldBe(2);

        (await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{basePath}?q={marker}&edited=false")).Items.ShouldBeEmpty();

        // Bulk clear all three.
        var bulkCleared = await (await admin.PostAsJsonAsync(
            $"{basePath}/edited",
            new SetProductsEditedRequest([first.Id, second.Id, third.Id], false),
            TestJson.Options,
            ct)).ReadAsync<SetProductsEditedResult>();
        bulkCleared.Updated.ShouldBe(3);

        (await admin.ReadAsync<PagedResponse<ConsoleProductListItemDto>>($"{basePath}?q={marker}&edited=true")).Items.ShouldBeEmpty();
    }
}
