namespace PoliValko.Console.Features.PriceBenchmarks.Parsing;

public sealed record DomainParserProfileData(
    string? PriceSelector = null,
    string? OldPriceSelector = null,
    string? AvailabilitySelector = null,
    string? TitleSelector = null,
    string? SkuSelector = null,
    string? CatalogItemSelector = null,
    string? CatalogLinkSelector = null,
    string? CatalogPriceSelector = null,
    string? CatalogTitleSelector = null,
    string? InStockPatterns = null,
    string? OutOfStockPatterns = null);

public sealed record ParsedOfferData(
    bool Success,
    string Url,
    string? Domain,
    string? Title,
    string? ExternalSku,
    decimal? Price,
    decimal? OldPrice,
    string Currency,
    bool? InStock,
    string? SourceMethod,
    string? Error);

public sealed record ParsedCatalogItemData(
    string Url,
    string Title,
    string? ExternalSku,
    string? Barcode,
    decimal? Price,
    decimal? OldPrice,
    bool? InStock,
    string? ImageUrl);

public sealed record CatalogProductCandidateInput(
    Guid ProductId,
    string Sku,
    string Name,
    string? BrandName,
    IReadOnlyList<string> Barcodes);

public sealed record ProductMatchSuggestion(
    Guid ProductId,
    double Confidence,
    string MatchReason);

public sealed record PriceFetchResult(
    bool Success,
    string FinalUrl,
    string? Domain,
    int? StatusCode,
    string? Content,
    string? ContentType,
    bool IsAntiBotBlocked,
    string? ErrorCode,
    string? Error);
