namespace PoliValko.Catalog.Contracts;

public sealed record CatalogBenchmarkFilter(
    Guid? CategoryId = null,
    bool IncludeSubcategories = true,
    IReadOnlyCollection<Guid>? BrandIds = null,
    bool OnlyInStock = false,
    bool OnlyVisible = false,
    string? Search = null,
    IReadOnlyCollection<Guid>? IncludedProductIds = null,
    IReadOnlyCollection<Guid>? ExcludedProductIds = null);

public sealed record CatalogBenchmarkProductRow(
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
    IReadOnlyList<string> Barcodes,
    string? InternalCode = null);

public interface ICatalogBenchmarkProducts
{
    Task<IReadOnlyList<CatalogBenchmarkProductRow>> QueryProductsAsync(
        CatalogBenchmarkFilter filter,
        CancellationToken ct = default);

    Task<IReadOnlyList<CatalogBenchmarkProductRow>> GetProductsByIdsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct = default);
}
