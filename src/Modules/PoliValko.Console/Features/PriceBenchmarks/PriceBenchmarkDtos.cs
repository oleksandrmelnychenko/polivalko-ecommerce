namespace PoliValko.Console.Features.PriceBenchmarks;

public sealed record PriceBenchmarkParserProfileDto(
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

public sealed record PriceBenchmarkSiteDto(
    Guid Id,
    string Name,
    string Domain,
    string BaseUrl,
    string Color,
    bool IsEnabled,
    int SortOrder,
    PriceBenchmarkParserProfileDto ParserProfile,
    int LinksCount,
    DateTimeOffset? LastParsedAt);

public sealed record PriceBenchmarkSitesListDto(IReadOnlyList<PriceBenchmarkSiteDto> Items);

public sealed record UpsertPriceBenchmarkSiteRequest(
    string Name,
    string BaseUrl,
    string? Color = null,
    bool IsEnabled = true,
    int SortOrder = 0,
    PriceBenchmarkParserProfileDto? ParserProfile = null);

public sealed record ParseBenchmarkPreviewRequest(
    string? Url = null,
    string? RawContent = null,
    Guid? SiteId = null,
    PriceBenchmarkParserProfileDto? ParserProfile = null);

public sealed record ParsedOfferPreviewDto(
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

public sealed record PriceBenchmarkScopeDto(
    Guid? CategoryId = null,
    bool IncludeSubcategories = true,
    IReadOnlyList<Guid>? BrandIds = null,
    bool OnlyInStock = false,
    bool OnlyVisible = false,
    string? Search = null,
    IReadOnlyList<Guid>? IncludedProductIds = null,
    IReadOnlyList<Guid>? ExcludedProductIds = null);

public sealed record ColumnLayoutItemDto(
    string Key,
    bool Visible = true,
    string? Pinned = null,
    int? Width = null);

public sealed record PriceBenchmarkTableConfigDto(
    IReadOnlyList<ColumnLayoutItemDto> Columns,
    string GroupBy = "none",
    string Density = "compact",
    decimal HighlightThresholdPct = 5m,
    bool ShowSparklines = true);

public sealed record PriceBenchmarkFormulaDto(
    string BaseSource = "min_competitor",
    Guid? SpecificSiteId = null,
    bool IgnoreOutOfStockCompetitors = true,
    decimal AdjustmentPercent = 0m,
    decimal AdjustmentFixed = 0m,
    decimal? MinMarginPercent = null,
    decimal? MinMarkupFixed = null,
    decimal? MaxChangePercent = null,
    string RoundingMode = "none",
    string OldPriceRule = "unchanged");

public sealed record PriceBenchmarkWorkspaceSummaryDto(
    Guid Id,
    string Name,
    string? Description,
    Guid? CategoryId,
    int SiteCount,
    DateTimeOffset UpdatedAt);

public sealed record PriceBenchmarkWorkspacesListDto(IReadOnlyList<PriceBenchmarkWorkspaceSummaryDto> Items);

public sealed record PriceBenchmarkWorkspaceDetailDto(
    Guid Id,
    string Name,
    string? Description,
    PriceBenchmarkScopeDto Scope,
    IReadOnlyList<Guid> SiteIds,
    PriceBenchmarkTableConfigDto TableConfig,
    PriceBenchmarkFormulaDto Formula,
    DateTimeOffset UpdatedAt);

public sealed record UpsertPriceBenchmarkWorkspaceRequest(
    string Name,
    string? Description = null,
    PriceBenchmarkScopeDto? Scope = null,
    IReadOnlyList<Guid>? SiteIds = null,
    PriceBenchmarkTableConfigDto? TableConfig = null,
    PriceBenchmarkFormulaDto? Formula = null);

public sealed record CompetitorPriceHistoryEntryDto(
    DateTimeOffset CapturedAt,
    decimal? Price,
    bool? InStock);

public sealed record CompetitorCellDto(
    Guid LinkId,
    Guid SiteId,
    string ProductUrl,
    string? ExternalTitle,
    string? ExternalSku,
    decimal? Price,
    decimal? OldPrice,
    decimal? ManualPriceOverride,
    bool? InStock,
    string Currency,
    string? SourceMethod,
    DateTimeOffset? LastParsedAt,
    string? LastError,
    decimal? PreviousPrice,
    IReadOnlyList<CompetitorPriceHistoryEntryDto> History);

public sealed record PriceBenchmarkRowDto(
    Guid ProductId,
    string Sku,
    string NavkoloId,
    string Name,
    string Slug,
    string? ImageUrl,
    Guid CategoryId,
    string CategoryName,
    Guid? ParentCategoryId,
    string? ParentCategoryName,
    Guid? BrandId,
    string? BrandName,
    decimal AvailableStock,
    bool IsVisible,
    decimal Price,
    decimal? OldPrice,
    DateTimeOffset PriceUpdatedAt,
    decimal? PurchaseCost,
    DateOnly? PurchaseDate,
    string? SupplierName,
    decimal? RecommendedPrice,
    decimal? RecommendedOldPrice,
    IReadOnlyDictionary<string, CompetitorCellDto> Links);

public sealed record PriceBenchmarkMatrixSummaryDto(
    int TotalProducts,
    int LinkedProducts,
    int WithPurchaseCost,
    int CheaperThanMarket,
    int MoreExpensiveThanMarket,
    int ParseErrors);

public sealed record PriceBenchmarkMatrixDto(
    PriceBenchmarkWorkspaceDetailDto Workspace,
    IReadOnlyList<PriceBenchmarkSiteDto> Sites,
    IReadOnlyList<PriceBenchmarkRowDto> Rows,
    PriceBenchmarkMatrixSummaryDto Summary);

public sealed record UpsertCompetitorLinkRequest(
    Guid ProductId,
    Guid SiteId,
    string ProductUrl,
    bool ParseNow = true,
    decimal? ManualPriceOverride = null);

public sealed record RefreshCompetitorLinksRequest(
    Guid? WorkspaceId = null,
    IReadOnlyList<Guid>? ProductIds = null,
    IReadOnlyList<Guid>? SiteIds = null,
    IReadOnlyList<Guid>? LinkIds = null);

public sealed record RefreshCompetitorLinksResultDto(
    int Total,
    int Succeeded,
    int Failed,
    IReadOnlyList<CompetitorCellDto> UpdatedCells);

public sealed record DiscoverBenchmarkMatchesRequest(
    Guid SiteId,
    Guid? WorkspaceId = null,
    Guid? CategoryId = null,
    string? SourceUrl = null,
    string? RawContent = null);

public sealed record DiscoveredCatalogCandidateDto(
    Guid ProductId,
    string Sku,
    string Name,
    decimal CurrentPrice,
    double Confidence,
    string MatchReason);

public sealed record DiscoveredCatalogMatchDto(
    string ExternalUrl,
    string ExternalTitle,
    string? ExternalSku,
    decimal? Price,
    decimal? OldPrice,
    bool? InStock,
    IReadOnlyList<DiscoveredCatalogCandidateDto> Candidates);

public sealed record DiscoverBenchmarkMatchesResponseDto(IReadOnlyList<DiscoveredCatalogMatchDto> Items);

public sealed record BulkCompetitorLinkItemRequest(
    Guid ProductId,
    Guid SiteId,
    string ProductUrl,
    string? ExternalTitle = null,
    string? ExternalSku = null,
    decimal? InitialPrice = null,
    decimal? InitialOldPrice = null,
    bool? InitialInStock = null);

public sealed record BulkUpsertCompetitorLinksRequest(IReadOnlyList<BulkCompetitorLinkItemRequest> Items);

public sealed record BulkUpsertCompetitorLinksResultDto(int Saved);
