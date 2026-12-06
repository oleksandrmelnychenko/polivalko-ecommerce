using PoliValko.Catalog.Contracts;
using PoliValko.Console.Features.PriceBenchmarks.Parsing;

namespace PoliValko.Console.Features.PriceBenchmarks;

internal sealed record DiscoveredFeedItem(
    string Url,
    string Title,
    string? ExternalSku,
    string? Barcode,
    decimal? Price,
    decimal? OldPrice,
    bool? InStock,
    string? ImageUrl);

internal sealed record FeedDiscoveryOutcome(
    bool Success,
    IReadOnlyList<DiscoveredFeedItem> Items,
    string? Error = null);

internal interface IPriceBenchmarkParserService
{
    Task<ParsedOfferPreviewDto> FetchAndParseOfferAsync(
        string url,
        PriceBenchmarkParserProfileDto? profile = null,
        CancellationToken ct = default);

    ParsedOfferPreviewDto ParseHtmlOffer(
        string html,
        string url,
        PriceBenchmarkParserProfileDto? profile = null);

    Task<FeedDiscoveryOutcome> DiscoverFeedItemsAsync(
        string? sourceUrl,
        string? rawContent,
        string baseUrl,
        PriceBenchmarkParserProfileDto? profile = null,
        CancellationToken ct = default);

    IReadOnlyList<DiscoveredCatalogCandidateDto> SuggestMatches(
        DiscoveredFeedItem externalItem,
        IReadOnlyList<CatalogBenchmarkProductRow> catalogProducts,
        int maxResults = 3);
}

internal sealed class DefaultPriceBenchmarkParserService(
    SafePriceHttpFetcher fetcher,
    HtmlOfferParser offerParser,
    CatalogFeedParser catalogFeedParser,
    SmartProductMatcher productMatcher)
    : IPriceBenchmarkParserService
{
    public async Task<ParsedOfferPreviewDto> FetchAndParseOfferAsync(
        string url,
        PriceBenchmarkParserProfileDto? profile = null,
        CancellationToken ct = default)
    {
        var parsed = await fetcher.FetchAndParseOfferAsync(
            url,
            ToDomainProfile(profile),
            offerParser,
            ct);

        return ToPreviewDto(parsed);
    }

    public ParsedOfferPreviewDto ParseHtmlOffer(
        string html,
        string url,
        PriceBenchmarkParserProfileDto? profile = null)
    {
        var parsed = offerParser.ParseHtml(html, url, ToDomainProfile(profile));
        return ToPreviewDto(parsed);
    }

    public async Task<FeedDiscoveryOutcome> DiscoverFeedItemsAsync(
        string? sourceUrl,
        string? rawContent,
        string baseUrl,
        PriceBenchmarkParserProfileDto? profile = null,
        CancellationToken ct = default)
    {
        var content = rawContent;
        var effectiveBaseUrl = !string.IsNullOrWhiteSpace(sourceUrl) ? sourceUrl.Trim() : baseUrl;

        if (string.IsNullOrWhiteSpace(content))
        {
            if (string.IsNullOrWhiteSpace(sourceUrl))
            {
                return new FeedDiscoveryOutcome(false, [], "Вкажіть посилання на категорію/фід або вставте вміст.");
            }

            var fetch = await fetcher.FetchContentAsync(sourceUrl.Trim(), ct);
            if (!fetch.Success || fetch.Content is null)
            {
                return new FeedDiscoveryOutcome(
                    false,
                    [],
                    fetch.Error ?? "Не вдалося завантажити фід або сторінку категорії.");
            }

            content = fetch.Content;
            effectiveBaseUrl = string.IsNullOrWhiteSpace(fetch.FinalUrl) ? effectiveBaseUrl : fetch.FinalUrl;
        }

        var parsedItems = catalogFeedParser.ParseContent(content, effectiveBaseUrl, ToDomainProfile(profile));
        var items = parsedItems
            .Select(static i => new DiscoveredFeedItem(
                i.Url,
                i.Title,
                i.ExternalSku,
                i.Barcode,
                i.Price,
                i.OldPrice,
                i.InStock,
                i.ImageUrl))
            .ToList();

        return new FeedDiscoveryOutcome(true, items);
    }

    public IReadOnlyList<DiscoveredCatalogCandidateDto> SuggestMatches(
        DiscoveredFeedItem externalItem,
        IReadOnlyList<CatalogBenchmarkProductRow> catalogProducts,
        int maxResults = 3)
    {
        if (catalogProducts.Count == 0 || maxResults <= 0)
        {
            return [];
        }

        var byId = catalogProducts.ToDictionary(p => p.ProductId);
        var candidates = catalogProducts
            .Select(static p => new CatalogProductCandidateInput(
                p.ProductId,
                p.Sku,
                p.Name,
                p.BrandName,
                p.Barcodes))
            .ToList();

        var parsedItem = new ParsedCatalogItemData(
            externalItem.Url,
            externalItem.Title,
            externalItem.ExternalSku,
            externalItem.Barcode,
            externalItem.Price,
            externalItem.OldPrice,
            externalItem.InStock,
            externalItem.ImageUrl);

        var suggestions = productMatcher.SuggestMatches(parsedItem, candidates, maxResults);
        var results = new List<DiscoveredCatalogCandidateDto>(suggestions.Count);

        foreach (var suggestion in suggestions)
        {
            if (byId.TryGetValue(suggestion.ProductId, out var product))
            {
                results.Add(new DiscoveredCatalogCandidateDto(
                    product.ProductId,
                    product.Sku,
                    product.Name,
                    product.Price,
                    suggestion.Confidence,
                    suggestion.MatchReason));
            }
        }

        return results;
    }

    private static DomainParserProfileData? ToDomainProfile(PriceBenchmarkParserProfileDto? profile) =>
        profile is null
            ? null
            : new DomainParserProfileData(
                PriceSelector: profile.PriceSelector,
                OldPriceSelector: profile.OldPriceSelector,
                AvailabilitySelector: profile.AvailabilitySelector,
                TitleSelector: profile.TitleSelector,
                SkuSelector: profile.SkuSelector,
                CatalogItemSelector: profile.CatalogItemSelector,
                CatalogLinkSelector: profile.CatalogLinkSelector,
                CatalogPriceSelector: profile.CatalogPriceSelector,
                CatalogTitleSelector: profile.CatalogTitleSelector,
                InStockPatterns: profile.InStockPatterns,
                OutOfStockPatterns: profile.OutOfStockPatterns);

    private static ParsedOfferPreviewDto ToPreviewDto(ParsedOfferData data) =>
        new(
            data.Success,
            data.Url,
            data.Domain,
            data.Title,
            data.ExternalSku,
            data.Price,
            data.OldPrice,
            data.Currency,
            data.InStock,
            data.SourceMethod,
            data.Error);
}
