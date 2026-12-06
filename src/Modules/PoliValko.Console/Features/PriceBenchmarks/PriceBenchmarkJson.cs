using System.Text.Json;
using PoliValko.Console.Domain.PriceBenchmarks;

namespace PoliValko.Console.Features.PriceBenchmarks;

internal static class PriceBenchmarkJson
{
    public const int MaxHistoryEntries = 20;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static readonly IReadOnlyList<ColumnLayoutItemDto> DefaultColumns =
    [
        new("product", Visible: true, Pinned: "left", Width: 300),
        new("category_brand", Visible: false, Pinned: null, Width: 168),
        new("purchase_cost", Visible: true, Pinned: null, Width: 152),
        new("our_price", Visible: true, Pinned: null, Width: 132),
        new("market_summary", Visible: true, Pinned: null, Width: 196),
        new("recommended", Visible: true, Pinned: null, Width: 138),
        new("draft_price", Visible: true, Pinned: "right", Width: 248),
    ];

    public static PriceBenchmarkParserProfileDto ReadParserProfile(string? json) =>
        DeserializeOrDefault(json, () => new PriceBenchmarkParserProfileDto());

    public static string WriteParserProfile(PriceBenchmarkParserProfileDto? profile) =>
        JsonSerializer.Serialize(NormalizeParserProfile(profile), JsonOptions);

    public static PriceBenchmarkScopeDto ReadScope(string? json) =>
        NormalizeScope(DeserializeOrDefault(json, DefaultScope));

    public static string WriteScope(PriceBenchmarkScopeDto? scope) =>
        JsonSerializer.Serialize(NormalizeScope(scope), JsonOptions);

    public static IReadOnlyList<Guid> ReadSiteIds(string? json)
    {
        var ids = DeserializeOrDefault<List<Guid>>(json, static () => []);
        return ids.Where(id => id != Guid.Empty).Distinct().ToList();
    }

    public static string WriteSiteIds(IEnumerable<Guid>? siteIds) =>
        JsonSerializer.Serialize(
            (siteIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList(),
            JsonOptions);

    public static PriceBenchmarkTableConfigDto ReadTableConfig(string? json) =>
        NormalizeTableConfig(DeserializeOrDefault(json, DefaultTableConfig));

    public static string WriteTableConfig(PriceBenchmarkTableConfigDto? config) =>
        JsonSerializer.Serialize(NormalizeTableConfig(config), JsonOptions);

    public static PriceBenchmarkFormulaDto ReadFormula(string? json) =>
        NormalizeFormula(DeserializeOrDefault(json, DefaultFormula));

    public static string WriteFormula(PriceBenchmarkFormulaDto? formula) =>
        JsonSerializer.Serialize(NormalizeFormula(formula), JsonOptions);

    public static List<CompetitorPriceHistoryEntryDto> ReadHistory(string? json) =>
        DeserializeOrDefault<List<CompetitorPriceHistoryEntryDto>>(json, static () => []);

    public static string WriteHistory(IEnumerable<CompetitorPriceHistoryEntryDto> history) =>
        JsonSerializer.Serialize(
            history.TakeLast(MaxHistoryEntries).ToList(),
            JsonOptions);

    public static CompetitorCellDto ToCellDto(ProductCompetitorLink link) =>
        new(
            link.Id,
            link.SiteId,
            link.ProductUrl,
            link.ExternalTitle,
            link.ExternalSku,
            link.Price,
            link.OldPrice,
            link.ManualPriceOverride,
            link.InStock,
            string.IsNullOrWhiteSpace(link.Currency) ? "UAH" : link.Currency,
            link.SourceMethod,
            link.LastParsedAt,
            link.LastError,
            link.PreviousPrice,
            ReadHistory(link.HistoryJson));

    public static void AppendHistorySnapshot(
        ProductCompetitorLink link,
        DateTimeOffset capturedAt,
        decimal? price,
        bool? inStock)
    {
        if (price is null || price <= 0m)
        {
            return;
        }

        var history = ReadHistory(link.HistoryJson);
        if (history.Count > 0)
        {
            var last = history[^1];
            if (last.Price == price && last.InStock == inStock && (capturedAt - last.CapturedAt).TotalMinutes < 1)
            {
                return;
            }
        }

        history.Add(new CompetitorPriceHistoryEntryDto(capturedAt, price, inStock));
        if (history.Count > MaxHistoryEntries)
        {
            history.RemoveRange(0, history.Count - MaxHistoryEntries);
        }

        link.HistoryJson = WriteHistory(history);
    }

    public static bool TryExtractDomain(string? rawUrl, out Uri? uri, out string domain)
    {
        uri = null;
        domain = string.Empty;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        var host = parsed.Host.Trim().ToLowerInvariant().TrimEnd('.');
        if (host.StartsWith("www.", StringComparison.Ordinal) && host.Length > 4)
        {
            host = host[4..];
        }

        domain = host;
        return domain.Length is > 0 and <= 255;
    }

    public static PriceBenchmarkScopeDto DefaultScope() =>
        new(
            CategoryId: null,
            IncludeSubcategories: true,
            BrandIds: [],
            OnlyInStock: false,
            OnlyVisible: false,
            Search: null,
            IncludedProductIds: [],
            ExcludedProductIds: []);

    public static PriceBenchmarkTableConfigDto DefaultTableConfig() =>
        new(
            Columns: DefaultColumns,
            GroupBy: "category",
            Density: "comfortable",
            HighlightThresholdPct: 5m,
            ShowSparklines: true);

    public static PriceBenchmarkFormulaDto DefaultFormula() =>
        new(
            BaseSource: "min_competitor",
            SpecificSiteId: null,
            IgnoreOutOfStockCompetitors: true,
            AdjustmentPercent: 0m,
            AdjustmentFixed: 0m,
            MinMarginPercent: null,
            MinMarkupFixed: null,
            MaxChangePercent: null,
            RoundingMode: "none",
            OldPriceRule: "unchanged");

    public static PriceBenchmarkParserProfileDto NormalizeParserProfile(PriceBenchmarkParserProfileDto? profile)
    {
        if (profile is null)
        {
            return new PriceBenchmarkParserProfileDto();
        }

        return new PriceBenchmarkParserProfileDto(
            CleanNullable(profile.PriceSelector, 500),
            CleanNullable(profile.OldPriceSelector, 500),
            CleanNullable(profile.AvailabilitySelector, 500),
            CleanNullable(profile.TitleSelector, 500),
            CleanNullable(profile.SkuSelector, 500),
            CleanNullable(profile.CatalogItemSelector, 500),
            CleanNullable(profile.CatalogLinkSelector, 500),
            CleanNullable(profile.CatalogPriceSelector, 500),
            CleanNullable(profile.CatalogTitleSelector, 500),
            CleanNullable(profile.InStockPatterns, 500),
            CleanNullable(profile.OutOfStockPatterns, 500));
    }

    public static PriceBenchmarkScopeDto NormalizeScope(PriceBenchmarkScopeDto? scope)
    {
        if (scope is null)
        {
            return DefaultScope();
        }

        return new PriceBenchmarkScopeDto(
            scope.CategoryId is { } cid && cid != Guid.Empty ? cid : null,
            scope.IncludeSubcategories,
            (scope.BrandIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList(),
            scope.OnlyInStock,
            scope.OnlyVisible,
            CleanNullable(scope.Search, 160),
            (scope.IncludedProductIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList(),
            (scope.ExcludedProductIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList());
    }

    public static PriceBenchmarkTableConfigDto NormalizeTableConfig(PriceBenchmarkTableConfigDto? config)
    {
        if (config is null)
        {
            return DefaultTableConfig();
        }

        var columns = (config.Columns is { Count: > 0 } ? config.Columns : DefaultColumns)
            .Where(c => !string.IsNullOrWhiteSpace(c.Key))
            .Select(c => new ColumnLayoutItemDto(
                c.Key.Trim(),
                c.Visible,
                c.Pinned is "left" or "right" ? c.Pinned : null,
                c.Width is >= 40 and <= 1200 ? c.Width : null))
            .ToList();

        if (columns.Count == 0)
        {
            columns = DefaultColumns.ToList();
        }

        var groupBy = config.GroupBy is "none" or "category" or "brand" ? config.GroupBy : "none";
        var density = config.Density is "compact" or "comfortable" ? config.Density : "compact";
        var threshold = Math.Clamp(config.HighlightThresholdPct, 0m, 100m);

        return new PriceBenchmarkTableConfigDto(
            columns,
            groupBy,
            density,
            threshold,
            config.ShowSparklines);
    }

    public static PriceBenchmarkFormulaDto NormalizeFormula(PriceBenchmarkFormulaDto? formula)
    {
        if (formula is null)
        {
            return DefaultFormula();
        }

        var baseSource = PriceBenchmarkFormulaCalculator.AllowedBaseSources.Contains(formula.BaseSource ?? string.Empty)
            ? formula.BaseSource!
            : "min_competitor";

        var rounding = PriceBenchmarkFormulaCalculator.AllowedRoundingModes.Contains(formula.RoundingMode ?? string.Empty)
            ? formula.RoundingMode!
            : "none";

        var oldPriceRule = PriceBenchmarkFormulaCalculator.AllowedOldPriceRules.Contains(formula.OldPriceRule ?? string.Empty)
            ? formula.OldPriceRule!
            : "unchanged";

        return new PriceBenchmarkFormulaDto(
            baseSource,
            formula.SpecificSiteId is { } sid && sid != Guid.Empty ? sid : null,
            formula.IgnoreOutOfStockCompetitors,
            decimal.Round(Math.Clamp(formula.AdjustmentPercent, -99m, 1000m), 2),
            decimal.Round(Math.Clamp(formula.AdjustmentFixed, -1_000_000m, 1_000_000m), 2),
            formula.MinMarginPercent is { } mmp ? decimal.Round(Math.Clamp(mmp, -100m, 99.9m), 2) : null,
            formula.MinMarkupFixed is { } mmf ? decimal.Round(Math.Clamp(mmf, -1_000_000m, 1_000_000m), 2) : null,
            formula.MaxChangePercent is { } mcp and > 0m ? decimal.Round(Math.Clamp(mcp, 0.1m, 1000m), 2) : null,
            rounding,
            oldPriceRule);
    }

    private static string? CleanNullable(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static T DeserializeOrDefault<T>(string? json, Func<T> fallback)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return fallback();
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? fallback();
        }
        catch (JsonException)
        {
            return fallback();
        }
    }
}
