using PoliValko.Delivery.Features.Directory;

namespace PoliValko.UnitTests.Delivery;

public sealed class DeliverySearchTests
{
    private readonly DemoNovaPoshtaDirectory _demo = new();

    [Theory]
    [InlineData("Киев", "demo-kyiv")]
    [InlineData("Харьков", "demo-kharkiv")]
    [InlineData("Одесса", "demo-odesa")]
    [InlineData("Львов", "demo-lviv")]
    [InlineData("Днепр", "demo-dnipro")]
    [InlineData("Kyiv", "demo-kyiv")]
    [InlineData("Bucha", "demo-bucha")]
    [InlineData("rb]d", "demo-kyiv")]
    public async Task Demo_settlements_handle_russian_aliases_transliteration_and_keyboard_layout(string query, string expectedRef)
    {
        var results = await _demo.SearchSettlementsAsync(query, 20, CancellationToken.None);

        results.ShouldNotBeEmpty();
        results[0].Ref.ShouldBe(expectedRef);
    }

    [Fact]
    public async Task Demo_settlements_support_area_search_and_typo_tolerance()
    {
        var byArea = await _demo.SearchSettlementsAsync("Одеська", 20, CancellationToken.None);
        byArea.Select(s => s.Ref).ShouldContain("demo-odesa");

        var byTypo = await _demo.SearchSettlementsAsync("Бучаа", 20, CancellationToken.None);
        byTypo.Select(s => s.Ref).ShouldContain("demo-bucha");
    }

    [Fact]
    public async Task Demo_warehouses_rank_exact_number_first_and_support_russian_and_multitoken_queries()
    {
        var byNumber = await _demo.GetWarehousesAsync("demo-kyiv", "№ 12", CancellationToken.None);
        byNumber.ShouldNotBeNull();
        byNumber.ShouldNotBeEmpty();
        byNumber[0].Number.ShouldBe(12);

        var byRussian = await _demo.GetWarehousesAsync("demo-kyiv", "отделение 12", CancellationToken.None);
        byRussian.ShouldNotBeNull();
        byRussian.Select(w => w.Number).ShouldContain(12);

        var multiToken = await _demo.GetWarehousesAsync("demo-bucha", "вокзальна 2", CancellationToken.None);
        multiToken.ShouldNotBeNull();
        multiToken.ShouldHaveSingleItem().Number.ShouldBe(2);
    }
}
