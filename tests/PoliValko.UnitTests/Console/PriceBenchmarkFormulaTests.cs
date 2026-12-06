using PoliValko.Console.Domain.PriceBenchmarks;
using PoliValko.Console.Features.PriceBenchmarks;

namespace PoliValko.UnitTests.Console;

public sealed class PriceBenchmarkFormulaTests
{
    private static readonly Guid SiteA = Guid.Parse("0192f3a0-1000-7000-8000-000000000001");
    private static readonly Guid SiteB = Guid.Parse("0192f3a0-1000-7000-8000-000000000002");
    private static readonly Guid SiteC = Guid.Parse("0192f3a0-1000-7000-8000-000000000003");
    private static readonly Guid SiteD = Guid.Parse("0192f3a0-1000-7000-8000-000000000004");

    [Fact]
    public void Calculates_min_max_avg_and_median_competitor_sources()
    {
        var input = new PriceBenchmarkFormulaInput(
            CurrentPrice: 250m,
            CurrentOldPrice: null,
            PurchaseCost: 120m,
            CompetitorOffers:
            [
                new(SiteA, 200m, true),
                new(SiteB, 220m, true),
                new(SiteC, 260m, true),
                new(SiteD, 320m, true),
            ]);

        PriceBenchmarkFormulaCalculator.Calculate(input, Formula("min_competitor")).RecommendedPrice.ShouldBe(200m);
        PriceBenchmarkFormulaCalculator.Calculate(input, Formula("max_competitor")).RecommendedPrice.ShouldBe(320m);
        PriceBenchmarkFormulaCalculator.Calculate(input, Formula("avg_competitor")).RecommendedPrice.ShouldBe(250m);
        PriceBenchmarkFormulaCalculator.Calculate(input, Formula("median_competitor")).RecommendedPrice.ShouldBe(240m);

        var oddInput = input with
        {
            CompetitorOffers =
            [
                new(SiteA, 190m, true),
                new(SiteB, 215m, true),
                new(SiteC, 300m, true),
            ],
        };
        PriceBenchmarkFormulaCalculator.Calculate(oddInput, Formula("median_competitor")).RecommendedPrice.ShouldBe(215m);
    }

    [Fact]
    public void Respects_ignore_out_of_stock_competitors_and_specific_site()
    {
        var input = new PriceBenchmarkFormulaInput(
            CurrentPrice: 300m,
            CurrentOldPrice: null,
            PurchaseCost: 150m,
            CompetitorOffers:
            [
                new(SiteA, 180m, InStock: false),
                new(SiteB, 240m, InStock: true),
                new(SiteC, 260m, InStock: null),
            ]);

        var ignoringOut = Formula("min_competitor") with { IgnoreOutOfStockCompetitors = true };
        PriceBenchmarkFormulaCalculator.Calculate(input, ignoringOut).RecommendedPrice.ShouldBe(240m);

        var includingOut = Formula("min_competitor") with { IgnoreOutOfStockCompetitors = false };
        PriceBenchmarkFormulaCalculator.Calculate(input, includingOut).RecommendedPrice.ShouldBe(180m);

        var specificOutIgnored = Formula("specific_site") with { SpecificSiteId = SiteA, IgnoreOutOfStockCompetitors = true };
        PriceBenchmarkFormulaCalculator.Calculate(input, specificOutIgnored).RecommendedPrice.ShouldBeNull();

        var specificOutIncluded = Formula("specific_site") with { SpecificSiteId = SiteA, IgnoreOutOfStockCompetitors = false };
        PriceBenchmarkFormulaCalculator.Calculate(input, specificOutIncluded).RecommendedPrice.ShouldBe(180m);

        var specificInStock = Formula("specific_site") with { SpecificSiteId = SiteB, IgnoreOutOfStockCompetitors = true };
        PriceBenchmarkFormulaCalculator.Calculate(input, specificInStock).RecommendedPrice.ShouldBe(240m);

        // Manual override remains active even when competitor page is marked out of stock
        var manualOnOutOfStock = input with
        {
            CompetitorOffers =
            [
                new(SiteA, 195m, InStock: false, HasManualOverride: true),
                new(SiteB, 240m, InStock: true),
            ],
        };
        PriceBenchmarkFormulaCalculator.Calculate(manualOnOutOfStock, ignoringOut).RecommendedPrice.ShouldBe(195m);
        PriceBenchmarkFormulaCalculator.Calculate(manualOnOutOfStock, specificOutIgnored).RecommendedPrice.ShouldBe(195m);
    }

    [Fact]
    public void Supports_purchase_cost_and_current_price_sources_with_offsets()
    {
        var input = new PriceBenchmarkFormulaInput(
            CurrentPrice: 400m,
            CurrentOldPrice: null,
            PurchaseCost: 200m,
            CompetitorOffers: []);

        var fromCost = Formula("purchase_cost") with { AdjustmentPercent = 35m, AdjustmentFixed = 10m };
        PriceBenchmarkFormulaCalculator.Calculate(input, fromCost).RecommendedPrice.ShouldBe(280m);

        var fromCurrent = Formula("current_price") with { AdjustmentPercent = -10m, AdjustmentFixed = -5m };
        PriceBenchmarkFormulaCalculator.Calculate(input, fromCurrent).RecommendedPrice.ShouldBe(355m);

        var missingCost = input with { PurchaseCost = null };
        PriceBenchmarkFormulaCalculator.Calculate(missingCost, fromCost).RecommendedPrice.ShouldBeNull();
    }

    [Fact]
    public void Applies_margin_guard_floor_for_margin_percent_and_fixed_markup()
    {
        // Purchase cost = 80 UAH; minMarginPercent = 20% means (price - 80) / price >= 0.20 => price >= 100.00 UAH
        var input = new PriceBenchmarkFormulaInput(
            CurrentPrice: 120m,
            CurrentOldPrice: null,
            PurchaseCost: 80m,
            CompetitorOffers: [new(SiteA, 90m, true)]);

        var withMarginFloor = Formula("min_competitor") with
        {
            AdjustmentPercent = -5m, // 85.50 before guard
            MinMarginPercent = 20m,
        };
        PriceBenchmarkFormulaCalculator.Calculate(input, withMarginFloor).RecommendedPrice.ShouldBe(100m);

        var withHigherFixedMarkup = withMarginFloor with { MinMarkupFixed = 35m }; // 80 + 35 = 115 > 100
        PriceBenchmarkFormulaCalculator.Calculate(input, withHigherFixedMarkup).RecommendedPrice.ShouldBe(115m);

        // Rounding mode '9' never drops below 100.00 UAH floor (steps up to 109 instead of 99) and overrides maxChangePercent
        var withNineRoundingAndMaxStep = withMarginFloor with { RoundingMode = "9", MaxChangePercent = 5m };
        var lowCurrentInput = input with { CurrentPrice = 90m };
        PriceBenchmarkFormulaCalculator.Calculate(lowCurrentInput, withNineRoundingAndMaxStep).RecommendedPrice.ShouldBe(109m);
    }

    [Fact]
    public void Clamps_step_change_by_max_change_percent()
    {
        var input = new PriceBenchmarkFormulaInput(
            CurrentPrice: 200m,
            CurrentOldPrice: null,
            PurchaseCost: 80m,
            CompetitorOffers: [new(SiteA, 300m, true)]);

        var clampUp = Formula("min_competitor") with { MaxChangePercent = 15m };
        PriceBenchmarkFormulaCalculator.Calculate(input, clampUp).RecommendedPrice.ShouldBe(230m);

        var dropInput = input with { CompetitorOffers = [new(SiteA, 120m, true)] };
        var clampDown = Formula("min_competitor") with { MaxChangePercent = 10m };
        PriceBenchmarkFormulaCalculator.Calculate(dropInput, clampDown).RecommendedPrice.ShouldBe(180m);
    }

    [Theory]
    [InlineData("123.456", "none", "123.46")]
    [InlineData("123.60", "int", "124")]
    [InlineData("123.10", "5", "125")]
    [InlineData("121.90", "5", "120")]
    [InlineData("126.00", "10", "130")]
    [InlineData("124.00", "10", "120")]
    [InlineData("126.00", "9", "129")]
    [InlineData("123.00", "9", "119")]
    [InlineData("4.20", "9", "4")]
    [InlineData("126.00", "99", "129.90")]
    [InlineData("14.00", "99", "9.90")]
    public void Applies_all_rounding_modes_consistently(string raw, string mode, string expected)
    {
        var rawDecimal = decimal.Parse(raw, System.Globalization.CultureInfo.InvariantCulture);
        var expectedDecimal = decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture);
        PriceBenchmarkFormulaCalculator.ApplyRounding(rawDecimal, mode).ShouldBe(expectedDecimal);
    }

    [Fact]
    public void Evaluates_old_price_rules_correctly()
    {
        var loweredInput = new PriceBenchmarkFormulaInput(
            CurrentPrice: 300m,
            CurrentOldPrice: 350m,
            PurchaseCost: 150m,
            CompetitorOffers:
            [
                new(SiteA, 250m, true),
                new(SiteB, 340m, true),
            ]);

        PriceBenchmarkFormulaCalculator.Calculate(loweredInput, Formula("min_competitor") with { OldPriceRule = "unchanged" })
            .RecommendedOldPrice.ShouldBe(350m);

        PriceBenchmarkFormulaCalculator.Calculate(loweredInput, Formula("min_competitor") with { OldPriceRule = "clear" })
            .RecommendedOldPrice.ShouldBeNull();

        PriceBenchmarkFormulaCalculator.Calculate(loweredInput, Formula("min_competitor") with { OldPriceRule = "previous_when_lowered" })
            .RecommendedOldPrice.ShouldBe(300m);

        PriceBenchmarkFormulaCalculator.Calculate(loweredInput, Formula("min_competitor") with { OldPriceRule = "max_market" })
            .RecommendedOldPrice.ShouldBe(340m);

        // When recommended price rises above currentOldPrice, unchanged does not return an invalid <= oldPrice
        var raisedInput = loweredInput with { CompetitorOffers = [new(SiteA, 380m, true)] };
        PriceBenchmarkFormulaCalculator.Calculate(raisedInput, Formula("min_competitor") with { OldPriceRule = "unchanged" })
            .RecommendedOldPrice.ShouldBeNull();
    }

    [Fact]
    public void Extracts_normalized_domain_and_caps_price_history_to_twenty_snapshots()
    {
        PriceBenchmarkJson.TryExtractDomain("https://www.Rozetka.com.ua/ua/irrigation/", out _, out var domain).ShouldBeTrue();
        domain.ShouldBe("rozetka.com.ua");

        PriceBenchmarkJson.TryExtractDomain("ftp://example.com/file", out _, out _).ShouldBeFalse();

        var link = new ProductCompetitorLink
        {
            Id = Guid.CreateVersion7(),
            ProductId = Guid.CreateVersion7(),
            SiteId = SiteA,
            ProductUrl = "https://rozetka.com.ua/p1",
        };

        var start = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        for (var i = 1; i <= 25; i++)
        {
            PriceBenchmarkJson.AppendHistorySnapshot(link, start.AddHours(i), 100m + i, i % 2 == 0);
        }

        var history = PriceBenchmarkJson.ReadHistory(link.HistoryJson);
        history.Count.ShouldBe(20);
        history[0].Price.ShouldBe(106m);
        history[^1].Price.ShouldBe(125m);
    }

    private static PriceBenchmarkFormulaDto Formula(string baseSource) =>
        new(
            BaseSource: baseSource,
            SpecificSiteId: null,
            IgnoreOutOfStockCompetitors: true,
            AdjustmentPercent: 0m,
            AdjustmentFixed: 0m,
            MinMarginPercent: null,
            MinMarkupFixed: null,
            MaxChangePercent: null,
            RoundingMode: "none",
            OldPriceRule: "unchanged");
}
