namespace PoliValko.Console.Features.PriceBenchmarks;

internal sealed record CompetitorOfferInput(
    Guid SiteId,
    decimal? EffectivePrice,
    bool? InStock,
    bool HasManualOverride = false);

internal sealed record PriceBenchmarkFormulaInput(
    decimal CurrentPrice,
    decimal? CurrentOldPrice,
    decimal? PurchaseCost,
    IReadOnlyList<CompetitorOfferInput> CompetitorOffers);

internal sealed record PriceBenchmarkFormulaResult(
    decimal? RecommendedPrice,
    decimal? RecommendedOldPrice);

internal static class PriceBenchmarkFormulaCalculator
{
    private const decimal MaxPrice = 9_999_999_999.99m;

    public static readonly IReadOnlySet<string> AllowedBaseSources = new HashSet<string>(StringComparer.Ordinal)
    {
        "min_competitor",
        "avg_competitor",
        "median_competitor",
        "max_competitor",
        "specific_site",
        "purchase_cost",
        "current_price",
    };

    public static readonly IReadOnlySet<string> AllowedRoundingModes = new HashSet<string>(StringComparer.Ordinal)
    {
        "none",
        "int",
        "5",
        "10",
        "9",
        "99",
    };

    public static readonly IReadOnlySet<string> AllowedOldPriceRules = new HashSet<string>(StringComparer.Ordinal)
    {
        "unchanged",
        "clear",
        "previous_when_lowered",
        "max_market",
    };

    public static PriceBenchmarkFormulaResult Calculate(
        PriceBenchmarkFormulaInput input,
        PriceBenchmarkFormulaDto formula)
    {
        var eligiblePrices = GetEligibleCompetitorPrices(input.CompetitorOffers, formula.IgnoreOutOfStockCompetitors);
        return Calculate(input, formula, eligiblePrices);
    }

    public static PriceBenchmarkFormulaResult Calculate(
        PriceBenchmarkFormulaInput input,
        PriceBenchmarkFormulaDto formula,
        IReadOnlyList<decimal> eligiblePrices)
    {
        var basePrice = ResolveBasePrice(input, formula, eligiblePrices);
        if (basePrice is null || basePrice.Value <= 0m)
        {
            return new PriceBenchmarkFormulaResult(null, input.CurrentOldPrice);
        }

        // 1. Percentage + fixed UAH offset
        var candidate = Math.Max(0.01m, basePrice.Value * (1m + formula.AdjustmentPercent / 100m) + formula.AdjustmentFixed);

        // 2. Max step clamp around currentPrice (evaluated before margin guard so margin floor always wins)
        if (formula.MaxChangePercent is { } maxChangePct and > 0m && input.CurrentPrice > 0m)
        {
            var minAllowed = input.CurrentPrice * (1m - maxChangePct / 100m);
            var maxAllowed = input.CurrentPrice * (1m + maxChangePct / 100m);
            candidate = Math.Clamp(candidate, minAllowed, maxAllowed);
        }

        // 3. Margin guard floor over purchaseCost
        var minFloor = ComputeMarginFloor(input.PurchaseCost, formula.MinMarginPercent, formula.MinMarkupFixed);
        if (minFloor is { } floorValue && candidate < floorValue)
        {
            candidate = floorValue;
        }

        // 4. Rounding (stepping up to floor if rounding would undercut minimum margin)
        var rounded = ApplyRounding(candidate, formula.RoundingMode);
        if (minFloor is { } guardFloor && rounded < guardFloor)
        {
            rounded = RoundUpToFloor(guardFloor, formula.RoundingMode);
        }

        if (rounded <= 0m)
        {
            return new PriceBenchmarkFormulaResult(null, input.CurrentOldPrice);
        }

        var recommendedPrice = Math.Min(MaxPrice, decimal.Round(rounded, 2, MidpointRounding.AwayFromZero));
        var maxMarketPrice = eligiblePrices.Count > 0 ? eligiblePrices[^1] : (decimal?)null;
        var recommendedOldPrice = ResolveOldPrice(
            recommendedPrice,
            input.CurrentPrice,
            input.CurrentOldPrice,
            maxMarketPrice,
            formula.OldPriceRule);

        return new PriceBenchmarkFormulaResult(recommendedPrice, recommendedOldPrice);
    }

    public static List<decimal> GetEligibleCompetitorPrices(
        IReadOnlyList<CompetitorOfferInput> offers,
        bool ignoreOutOfStock)
    {
        var prices = new List<decimal>(offers.Count);
        foreach (var offer in offers)
        {
            if (offer.EffectivePrice is not { } price || price <= 0m)
            {
                continue;
            }

            if (ignoreOutOfStock && offer.InStock == false && !offer.HasManualOverride)
            {
                continue;
            }

            prices.Add(price);
        }

        prices.Sort();
        return prices;
    }

    public static decimal ApplyRounding(decimal value, string? roundingMode)
    {
        var clamped = Math.Max(0m, value);
        return (roundingMode ?? "none") switch
        {
            "int" => decimal.Round(clamped, 0, MidpointRounding.AwayFromZero),
            "5" => clamped <= 0m ? 0m : Math.Max(5m, decimal.Round(clamped / 5m, 0, MidpointRounding.AwayFromZero) * 5m),
            "10" => clamped <= 0m ? 0m : Math.Max(10m, decimal.Round(clamped / 10m, 0, MidpointRounding.AwayFromZero) * 10m),
            "9" => RoundEndingNine(clamped),
            "99" => RoundEndingNineNinety(clamped),
            _ => decimal.Round(clamped, 2, MidpointRounding.AwayFromZero),
        };
    }

    public static decimal RoundUpToFloor(decimal floor, string? roundingMode)
    {
        var target = Math.Max(0.01m, floor);
        return (roundingMode ?? "none") switch
        {
            "int" => decimal.Ceiling(target),
            "5" => decimal.Ceiling(target / 5m) * 5m,
            "10" => decimal.Ceiling(target / 10m) * 10m,
            "9" => target < 9m ? 9m : decimal.Ceiling((target + 1m) / 10m) * 10m - 1m,
            "99" => target <= 9.90m
                ? 9.90m
                : decimal.Round(decimal.Ceiling((target + 0.10m) / 10m) * 10m - 0.10m, 2, MidpointRounding.AwayFromZero),
            _ => decimal.Ceiling(target * 100m) / 100m,
        };
    }

    private static decimal? ComputeMarginFloor(
        decimal? purchaseCost,
        decimal? minMarginPercent,
        decimal? minMarkupFixed)
    {
        if (purchaseCost is not { } cost || cost <= 0m)
        {
            return null;
        }

        decimal? floor = null;
        if (minMarginPercent is { } minMarginPct)
        {
            var clampedPct = Math.Clamp(minMarginPct, -100m, 95m);
            var marginFloor = clampedPct >= 0m
                ? cost / (1m - clampedPct / 100m)
                : cost * (1m + clampedPct / 100m);
            floor = floor is null ? marginFloor : Math.Max(floor.Value, marginFloor);
        }

        if (minMarkupFixed is { } minMarkup)
        {
            var fixedFloor = cost + minMarkup;
            floor = floor is null ? fixedFloor : Math.Max(floor.Value, fixedFloor);
        }

        return floor is { } raw ? decimal.Round(Math.Max(0.01m, raw), 2, MidpointRounding.AwayFromZero) : null;
    }

    private static decimal RoundEndingNine(decimal clamped)
    {
        var rounded10 = decimal.Round(clamped / 10m, 0, MidpointRounding.AwayFromZero) * 10m;
        return rounded10 >= 10m
            ? rounded10 - 1m
            : decimal.Round(clamped, 0, MidpointRounding.AwayFromZero);
    }

    private static decimal RoundEndingNineNinety(decimal clamped)
    {
        var rounded10 = decimal.Round(clamped / 10m, 0, MidpointRounding.AwayFromZero) * 10m;
        return rounded10 >= 10m
            ? rounded10 - 0.10m
            : decimal.Round(clamped, 2, MidpointRounding.AwayFromZero);
    }

    private static decimal? ResolveBasePrice(
        PriceBenchmarkFormulaInput input,
        PriceBenchmarkFormulaDto formula,
        IReadOnlyList<decimal> sortedCompetitorPrices)
    {
        return (formula.BaseSource ?? "min_competitor") switch
        {
            "min_competitor" => sortedCompetitorPrices.Count > 0 ? sortedCompetitorPrices[0] : null,
            "max_competitor" => sortedCompetitorPrices.Count > 0 ? sortedCompetitorPrices[^1] : null,
            "avg_competitor" => sortedCompetitorPrices.Count > 0 ? sortedCompetitorPrices.Average() : null,
            "median_competitor" => ComputeMedian(sortedCompetitorPrices),
            "specific_site" => ResolveSpecificSitePrice(input.CompetitorOffers, formula.SpecificSiteId, formula.IgnoreOutOfStockCompetitors),
            "purchase_cost" => input.PurchaseCost is > 0m ? input.PurchaseCost : null,
            "current_price" => input.CurrentPrice > 0m ? input.CurrentPrice : null,
            _ => null,
        };
    }

    private static decimal? ComputeMedian(IReadOnlyList<decimal> sorted)
    {
        var count = sorted.Count;
        if (count == 0)
        {
            return null;
        }

        var mid = count / 2;
        return count % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) / 2m;
    }

    private static decimal? ResolveSpecificSitePrice(
        IReadOnlyList<CompetitorOfferInput> offers,
        Guid? specificSiteId,
        bool ignoreOutOfStock)
    {
        if (specificSiteId is null || specificSiteId == Guid.Empty)
        {
            return null;
        }

        foreach (var offer in offers)
        {
            if (offer.SiteId != specificSiteId.Value)
            {
                continue;
            }

            if (offer.EffectivePrice is not { } price || price <= 0m)
            {
                return null;
            }

            if (ignoreOutOfStock && offer.InStock == false && !offer.HasManualOverride)
            {
                return null;
            }

            return price;
        }

        return null;
    }

    private static decimal? ResolveOldPrice(
        decimal recommendedPrice,
        decimal currentPrice,
        decimal? currentOldPrice,
        decimal? maxMarketPrice,
        string? oldPriceRule)
    {
        return (oldPriceRule ?? "unchanged") switch
        {
            "clear" => null,
            "previous_when_lowered" => recommendedPrice < currentPrice
                ? decimal.Round(currentPrice, 2, MidpointRounding.AwayFromZero)
                : (currentOldPrice is { } existingOld && existingOld > recommendedPrice ? existingOld : null),
            "max_market" => maxMarketPrice is { } maxComp && decimal.Round(maxComp, 2, MidpointRounding.AwayFromZero) > recommendedPrice
                ? decimal.Round(maxComp, 2, MidpointRounding.AwayFromZero)
                : null,
            _ => currentOldPrice is { } unchangedOld && unchangedOld > recommendedPrice ? unchangedOld : null,
        };
    }
}
