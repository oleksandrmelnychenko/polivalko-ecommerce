using PoliValko.Ordering.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Search;

public sealed record SearchOrderHitDto(string Number, string CustomerName, string Phone, OrderStatus Status, MoneyDto Total, DateTimeOffset CreatedAt);

public sealed record SearchProductHitDto(Guid Id, string Name, string Sku, string? ImageUrl, MoneyDto Price, bool IsVisible);

public sealed record SearchCustomerHitDto(string Phone, string Name, int? Orders);

public sealed record SearchCategoryHitDto(
    Guid Id,
    string Slug,
    string Name,
    string Path,
    string? ParentName,
    int ProductCount,
    bool IsVisible);

public sealed record SearchPartnerHitDto(Guid Id, string Title, string? Category, string? Note, string? SourceId);

public sealed record SearchDocumentHitDto(
    Guid Id,
    string EntityType,
    string? Kind,
    string? Number,
    DateOnly? Day,
    string? PartnerTitle,
    string? Total,
    string? Status);

public sealed record ConsoleSearchDto(
    IReadOnlyList<SearchOrderHitDto> Orders,
    IReadOnlyList<SearchProductHitDto> Products,
    IReadOnlyList<SearchCustomerHitDto> Customers,
    IReadOnlyList<SearchCategoryHitDto>? Categories = null,
    IReadOnlyList<SearchPartnerHitDto>? Partners = null,
    IReadOnlyList<SearchDocumentHitDto>? Documents = null);
