using PoliValko.Catalog.Contracts;
using PoliValko.Navkolo.Features.SalesArchive;

namespace PoliValko.UnitTests.Navkolo;

public sealed class DnTradeProductSalesMatchingTests
{
    [Fact]
    public async Task Matches_native_sales_by_catalog_id_and_merges_with_dntrade_code_sales_on_same_day()
    {
        var day = new DateOnly(2026, 11, 10);
        var catalogId = Guid.NewGuid();
        var otherCatalogId = Guid.NewGuid();
        var catalog = new FakeCatalogReporting(
            [
                new AnalyticsCatalogProduct(catalogId, "Шланг 25м", "HOSE-25", 10m),
                new AnalyticsCatalogProduct(otherCatalogId, "Фітинг 1/2", "FIT-12", 5m),
            ],
            [
                new AnalyticsCatalogMatch(catalogId, "dntrade-code:77001", "Шланг 25м", "HOSE-25"),
                new AnalyticsCatalogMatch(otherCatalogId, "dntrade-code:77002", "Фітинг 1/2", "FIT-12"),
            ]);

        var sut = new DnTradeProductSales(null!, catalog);

        var nativeLine = new DnTradeSalesLine(catalogId.ToString(), null, "HOSE-25", "Шланг 25м", 2m, 500m);
        var nativeDay = new DnTradeProductSales.ArchivedProductDay(day, "polivalko-native", $"native:{catalogId}", nativeLine)
        {
            Lines = 1,
            SoldUnits = 2m,
            GrossRevenue = 500m,
        };

        var dntradeLine = new DnTradeSalesLine(Guid.NewGuid().ToString(), "77001", "HOSE-25", "Шланг з DNTrade", 3m, 750m);
        var dntradeDay = new DnTradeProductSales.ArchivedProductDay(day, "valko-dntrade", $"dntrade:{dntradeLine.ProviderId}", dntradeLine)
        {
            Lines = 1,
            SoldUnits = 3m,
            GrossRevenue = 750m,
        };

        var dntradeOtherLine = new DnTradeSalesLine(Guid.NewGuid().ToString(), "77002", "FIT-12", "Фітинг", 1m, 40m);
        var dntradeOtherDay = new DnTradeProductSales.ArchivedProductDay(day, "valko-dntrade", $"dntrade:{dntradeOtherLine.ProviderId}", dntradeOtherLine)
        {
            Lines = 1,
            SoldUnits = 1m,
            GrossRevenue = 40m,
        };

        var (rows, unmatched) = await sut.MatchProductsAsync([nativeDay, dntradeDay, dntradeOtherDay], singleExternalAccount: true, TestContext.Current.CancellationToken);

        unmatched.ShouldBe(0);
        rows.Length.ShouldBe(2);

        var merged = rows.Single(r => r.CatalogProductId == catalogId);
        merged.ProductKey.ShouldBe(catalogId.ToString());
        merged.Name.ShouldBe("Шланг 25м");
        merged.Sku.ShouldBe("HOSE-25");
        merged.SoldUnits.ShouldBe(5m);
        merged.GrossRevenue.ShouldBe(1250m);

        var other = rows.Single(r => r.CatalogProductId == otherCatalogId);
        other.SoldUnits.ShouldBe(1m);
        other.GrossRevenue.ShouldBe(40m);
    }

    [Fact]
    public async Task Multi_external_accounts_still_disable_ambiguous_dntrade_code_while_matching_native_by_id()
    {
        var day = new DateOnly(2026, 11, 10);
        var catalogId = Guid.NewGuid();
        var catalog = new FakeCatalogReporting(
            [new AnalyticsCatalogProduct(catalogId, "Шланг 25м", "HOSE-25", 10m)],
            [new AnalyticsCatalogMatch(catalogId, "dntrade-code:77001", "Шланг 25м", "HOSE-25")]);

        var sut = new DnTradeProductSales(null!, catalog);

        var nativeLine = new DnTradeSalesLine(catalogId.ToString(), null, "HOSE-25", "Шланг 25м", 2m, 500m);
        var nativeDay = new DnTradeProductSales.ArchivedProductDay(day, "polivalko-native", $"native:{catalogId}", nativeLine)
        {
            Lines = 1,
            SoldUnits = 2m,
            GrossRevenue = 500m,
        };

        var externalLine = new DnTradeSalesLine(Guid.NewGuid().ToString(), "77001", "HOSE-25", "Шланг", 1m, 250m);
        var externalDay = new DnTradeProductSales.ArchivedProductDay(day, "other-dntrade", $"dntrade:{externalLine.ProviderId}", externalLine)
        {
            Lines = 1,
            SoldUnits = 1m,
            GrossRevenue = 250m,
        };

        var (rows, unmatched) = await sut.MatchProductsAsync([nativeDay, externalDay], singleExternalAccount: false, TestContext.Current.CancellationToken);

        unmatched.ShouldBe(1);
        rows.Single(r => r.CatalogProductId == catalogId).SoldUnits.ShouldBe(2m);
        rows.Single(r => r.CatalogProductId is null).SoldUnits.ShouldBe(1m);
    }

    private sealed class FakeCatalogReporting(
        IReadOnlyList<AnalyticsCatalogProduct> products,
        IReadOnlyList<AnalyticsCatalogMatch> matches) : ICatalogReporting
    {
        public Task<IReadOnlyList<AnalyticsCatalogProduct>> GetAnalyticsProductsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AnalyticsCatalogProduct>>(products.Where(p => ids.Contains(p.Id)).ToList());

        public Task<IReadOnlyList<AnalyticsCatalogMatch>> FindAnalyticsProductsAsync(IReadOnlyCollection<string> externalIds, IReadOnlyCollection<string> skus, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AnalyticsCatalogMatch>>(
                matches.Where(m => externalIds.Contains(m.ExternalId) || skus.Contains(m.Sku)).ToList());

        public Task<IReadOnlyList<ProductCard>> GetProductCardsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<LowStockProduct>> GetLowStockAsync(int take, CancellationToken ct, Guid[]? productIds = null) => throw new NotSupportedException();
        public Task<CatalogSearchHits> SearchCatalogAsync(string term, bool includeProducts, int limit, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected catalog search.");
        public Task<AnalyticsCatalogInventory> GetSupplierInventoryAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<AnalyticsCatalogInventory> GetAnalyticsInventoryAsync(CancellationToken ct) => throw new NotSupportedException();
    }
}
