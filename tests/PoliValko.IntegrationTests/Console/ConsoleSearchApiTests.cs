using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Search;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class ConsoleSearchApiTests(ApiFactory api)
{
    [Fact]
    public async Task Accounting_search_uses_approximate_names_only_when_direct_hits_are_empty()
    {
        var admin = await Staff.AdminAsync(api);
        var ct = TestContext.Current.CancellationToken;
        var account = $"test-search-{Guid.NewGuid():N}";
        var partnerId = Guid.NewGuid();
        var docId = Guid.NewGuid();
        const string title = "Hydrogarden Floriculture";
        const string typo = "Hydrogarxen";
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.partners(id, source_account, source_id, title, details)
            VALUES ({partnerId}, {account}, {partnerId.ToString()}, {title}, jsonb_build_object());
            INSERT INTO accounting.documents(id, source_account, source_id, entity_type, kind, day, status, store_ids,
                partner_title, partner_ref, total, details)
            VALUES ({docId}, {account}, {docId.ToString()}, 'invoice', 'out', CURRENT_DATE, 'active', ARRAY[]::text[],
                {title}, {partnerId.ToString()}, 90, jsonb_build_object());
            """, ct));

        Task<ConsoleSearchDto> SearchAsync(string q) =>
            admin.ReadAsync<ConsoleSearchDto>($"/api/v1/console/search?q={Uri.EscapeDataString(q)}");

        var fallback = await SearchAsync($"Floriculture {typo}");
        fallback.Partners!.Select(x => x.Id).ShouldContain(partnerId);
        fallback.Documents!.Select(x => x.Id).ShouldContain(docId);

        var directId = Guid.NewGuid();
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.partners(id, source_account, source_id, title, details)
            VALUES ({directId}, {account}, {directId.ToString()}, {typo}, jsonb_build_object())
            """, ct));
        var exact = await SearchAsync(typo);
        exact.Partners!.ShouldHaveSingleItem().Id.ShouldBe(directId);
        exact.Documents!.Select(x => x.Id).ShouldContain(docId);
    }

    [Fact]
    public async Task Search_finds_orders_products_and_customers()
    {
        var phone = CheckoutApiTests.UniquePhone();
        var product = await api.AddProductAsync("ruchnyi-instrument", "Культиватор для пошуку", 1320m, stock: 5);
        var created = await TestOrders.PlaceAsync(api, product.Id, 1, 1320m, phone);
        var manager = await Staff.ManagerAsync(api);

        var byNumber = await manager.ReadAsync<ConsoleSearchDto>($"/api/v1/console/search?q={created.Number.ToLowerInvariant()}");
        var hit = byNumber.Orders.ShouldHaveSingleItem();
        hit.Number.ShouldBe(created.Number);
        hit.Phone.ShouldBe(phone);
        hit.Total.ShouldBe(MoneyDto.Hryvnia(1320m));

        var bySku = await manager.ReadAsync<ConsoleSearchDto>($"/api/v1/console/search?q={product.Sku.ToLowerInvariant()}");
        var found = bySku.Products.ShouldHaveSingleItem();
        found.Id.ShouldBe(product.Id);
        found.Price.ShouldBe(MoneyDto.Hryvnia(1320m));
        found.IsVisible.ShouldBeTrue();

        var byPhone = await manager.ReadAsync<ConsoleSearchDto>($"/api/v1/console/search?q={Uri.EscapeDataString(phone)}");
        byPhone.Customers.ShouldHaveSingleItem().ShouldBe(new SearchCustomerHitDto(phone, "Олена Тестова", null));

        var tooShort = await manager.ReadAsync<ConsoleSearchDto>("/api/v1/console/search?q=%20P%20");
        tooShort.Orders.ShouldBeEmpty();
        tooShort.Products.ShouldBeEmpty();
        tooShort.Customers.ShouldBeEmpty();
    }
}
