using System.ComponentModel;
using Microsoft.AspNetCore.Mvc;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Console.Products;

public sealed record ConsoleProductListItemDto(
    Guid Id,
    string Sku,
    string Name,
    string? DisplayName,
    string Slug,
    string CategoryName,
    MoneyDto Price,
    decimal Stock,
    bool IsVisible,
    string? ImageUrl,
    bool HasDescription,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ConsoleProductLabelDto> Labels,
    decimal ReservedQuantity = 0m,
    decimal AvailableQuantity = 0m,
    Guid? WarehouseOrgId = null,
    Guid? WarehouseStoreId = null,
    string? WarehouseStoreTitle = null,
    MoneyDto? OldPrice = null,
    DateTimeOffset? PriceUpdatedAt = null,
    string AvailabilityMode = ProductAvailabilityModes.Auto,
    MoneyDto? LastPurchasePrice = null,
    DateOnly? LastPurchaseDay = null,
    DateTimeOffset? EditedAt = null,
    string? EditedBy = null,
    string? InternalCode = null,
    string? SupplierSku = null);

public sealed record ConsoleProductLabelDto(Guid Id, string Name, LabelTone Tone, LabelKind Kind);

public sealed record ConsoleProductQuery(
    [FromQuery(Name = "q")] string? Q,
    [FromQuery(Name = "categoryId")] Guid? CategoryId,
    [FromQuery(Name = "visible")] bool? Visible,
    [FromQuery(Name = "stock")] string? Stock,
    [FromQuery(Name = "brand")] string? Brand,
    [FromQuery(Name = "labelId")] Guid? LabelId,
    [property: Description("missing-photo | missing-description | short-description | missing-attributes | missing-brand | any-missing")] [FromQuery(Name = "fill")] string? Fill,
    [property: Description("Створені за останні N днів")] [FromQuery(Name = "newDays")] int? NewDays,
    [property: Description("Приховані товари, що є в наявності")] [FromQuery(Name = "hiddenWithStock")] bool? HiddenWithStock,
    [FromQuery(Name = "page")] int? Page,
    [FromQuery(Name = "pageSize")] int? PageSize,
    [FromQuery(Name = "archived")] bool? Archived = null,
    [property: Description("zero | sale | below_cost")] [FromQuery(Name = "price")] string? Price = null,
    [property: Description("auto | warehouse_only | force_in_stock | force_out_of_stock")] [FromQuery(Name = "availabilityMode")] string? AvailabilityMode = null,
    [property: Description("relevance | name_asc | name_desc | code_asc | code_desc | sku_asc | sku_desc | price_asc | price_desc | stock_asc | stock_desc | total_stock_asc | total_stock_desc | updated_desc | updated_asc | edited_desc | edited_asc | created_desc | created_asc | category_asc | category_desc | visible_asc | visible_desc (або базова колонка + sortDir)")] [FromQuery(Name = "sort")] string? Sort = null,
    [property: Description("asc | desc")] [FromQuery(Name = "sortDir")] string? SortDir = null,
    [FromQuery(Name = "priceMin")] decimal? PriceMin = null,
    [FromQuery(Name = "priceMax")] decimal? PriceMax = null,
    [FromQuery(Name = "warehouseStoreId")] Guid? WarehouseStoreId = null,
    [property: Description("true = відредаговані вручну, false = ще не редагувались")] [FromQuery(Name = "edited")] bool? Edited = null);

public static class ConsoleProductSort
{
    public const string Relevance = "relevance";
    public const string NameAsc = "name_asc";
    public const string NameDesc = "name_desc";
    public const string CodeAsc = "code_asc";
    public const string CodeDesc = "code_desc";
    public const string SkuAsc = "sku_asc";
    public const string SkuDesc = "sku_desc";
    public const string PriceAsc = "price_asc";
    public const string PriceDesc = "price_desc";
    public const string StockAsc = "stock_asc";
    public const string StockDesc = "stock_desc";
    public const string TotalStockAsc = "total_stock_asc";
    public const string TotalStockDesc = "total_stock_desc";
    public const string UpdatedDesc = "updated_desc";
    public const string UpdatedAsc = "updated_asc";
    public const string EditedDesc = "edited_desc";
    public const string EditedAsc = "edited_asc";
    public const string CreatedDesc = "created_desc";
    public const string CreatedAsc = "created_asc";
    public const string CategoryAsc = "category_asc";
    public const string CategoryDesc = "category_desc";
    public const string VisibleAsc = "visible_asc";
    public const string VisibleDesc = "visible_desc";

    public static readonly string[] All =
    [
        Relevance, NameAsc, NameDesc, CodeAsc, CodeDesc, SkuAsc, SkuDesc, PriceAsc, PriceDesc,
        StockAsc, StockDesc, TotalStockAsc, TotalStockDesc,
        UpdatedDesc, UpdatedAsc, EditedDesc, EditedAsc, CreatedDesc, CreatedAsc,
        CategoryAsc, CategoryDesc, VisibleAsc, VisibleDesc,
    ];

    public static bool TryResolve(string? rawSort, string? rawDir, bool hasQuery, out string resolved, out string? errorField)
    {
        errorField = null;
        var dir = string.IsNullOrWhiteSpace(rawDir) ? null : rawDir.Trim().ToLowerInvariant();
        if (dir is not (null or "asc" or "desc"))
        {
            resolved = NameAsc;
            errorField = "sortDir";
            return false;
        }

        if (string.IsNullOrWhiteSpace(rawSort))
        {
            resolved = hasQuery ? Relevance : (dir == "desc" ? NameDesc : NameAsc);
            return true;
        }

        var key = rawSort.Trim().ToLowerInvariant();
        if (All.Contains(key))
        {
            resolved = key;
            return true;
        }

        var suffix = dir ?? (key is "updated" or "updated_at" or "edited" or "edited_at" or "created" or "created_at" ? "desc" : "asc");
        var mapped = key switch
        {
            "name" => suffix == "desc" ? NameDesc : NameAsc,
            "code" => suffix == "desc" ? CodeDesc : CodeAsc,
            "sku" => suffix == "desc" ? SkuDesc : SkuAsc,
            "price" => suffix == "desc" ? PriceDesc : PriceAsc,
            "stock" or "available" => suffix == "desc" ? StockDesc : StockAsc,
            "total_stock" or "totalstock" => suffix == "desc" ? TotalStockDesc : TotalStockAsc,
            "updated" or "updated_at" or "updatedat" => suffix == "asc" ? UpdatedAsc : UpdatedDesc,
            "edited" or "edited_at" or "editedat" => suffix == "asc" ? EditedAsc : EditedDesc,
            "created" or "created_at" or "createdat" => suffix == "asc" ? CreatedAsc : CreatedDesc,
            "category" or "category_name" => suffix == "desc" ? CategoryDesc : CategoryAsc,
            "visible" or "is_visible" => suffix == "desc" ? VisibleDesc : VisibleAsc,
            _ => null,
        };

        if (mapped is null)
        {
            resolved = NameAsc;
            errorField = "sort";
            return false;
        }

        resolved = mapped;
        return true;
    }
}

public sealed record SetProductsVisibilityRequest(IReadOnlyList<Guid>? ProductIds, bool? Visible);

public sealed record SetProductsVisibilityResult(int Updated);

public sealed record SetProductAvailabilityModeRequest(string? AvailabilityMode);

public sealed record SetProductsAvailabilityModeRequest(IReadOnlyList<Guid>? ProductIds, string? AvailabilityMode);

public sealed record SetProductsAvailabilityModeResult(int Updated);

public sealed record SetProductEditedRequest(bool Edited);

public sealed record SetProductsEditedRequest(IReadOnlyList<Guid>? ProductIds, bool? Edited);

public sealed record SetProductsEditedResult(int Updated);

public sealed record ConsoleProductCountsDto(int All, int NeedsFilling, int Recent30, int HiddenWithStock, int OutOfStock, int NotEdited = 0, int Edited = 0);

public sealed record BulkUpdateProductsRequest(
    IReadOnlyList<Guid>? ProductIds,
    Guid? CategoryId,
    string? Brand,
    IReadOnlyList<Guid>? AddLabelIds,
    IReadOnlyList<Guid>? RemoveLabelIds,
    bool? IsVisible,
    string? AvailabilityMode = null,
    Guid[]? AddComplementIds = null);

public sealed record BulkUpdateProductsResult(int Updated);

public sealed record NavkoloProductFieldsDto(
    string NavkoloId,
    string Sku,
    string Name,
    string? GroupRef,
    MoneyDto Price,
    MoneyDto? OldPrice,
    decimal Stock,
    DateTimeOffset PriceUpdatedAt,
    DateTimeOffset StockUpdatedAt,
    string? VariantGroup,
    string? VariantLabel,
    DateOnly? SaleUntil = null);

public sealed record ConsoleProductImageDto(Guid Id, string Url, string Alt, int SortOrder, string? Credit);

public sealed record ProductComplementDto(Guid Id, string Name, string Sku, string? InternalCode, bool IsArchived);

public sealed record ConsoleProductDto(
    Guid Id,
    NavkoloProductFieldsDto Navkolo,
    string? DisplayName,
    string Slug,
    Guid CategoryId,
    string? Brand,
    string? DescriptionHtml,
    bool IsVisible,
    string? SeoTitle,
    string? SeoDescription,
    IReadOnlyList<ProductAttributeDto> Attributes,
    IReadOnlyList<ConsoleProductImageDto> Images,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<Guid> LabelIds,
    IReadOnlyList<ConsoleProductLabelDto> Labels,
    DateTimeOffset CreatedAt,
    bool IsArchived = false,
    decimal ReservedQuantity = 0m,
    decimal AvailableQuantity = 0m,
    Guid? WarehouseOrgId = null,
    Guid? WarehouseStoreId = null,
    string? WarehouseStoreTitle = null,
    string AvailabilityMode = ProductAvailabilityModes.Auto,
    DateTimeOffset? EditedAt = null,
    string? EditedBy = null,
    string DeliveryRestriction = DeliveryRestrictions.Standard,
    IReadOnlyList<ProductComplementDto>? Complements = null,
    IReadOnlyList<ProductComplementDto>? Alternatives = null);

public sealed record UpdateProductRequest(
    string? DisplayName,
    string? Slug,
    Guid? CategoryId,
    string? Brand,
    string? DescriptionHtml,
    bool IsVisible,
    string? SeoTitle,
    string? SeoDescription,
    IReadOnlyList<ProductAttributeDto>? Attributes,
    IReadOnlyList<Guid>? LabelIds = null,
    ProductAccountingEdit? Accounting = null,
    ProductStorefrontSnapshot? ExpectedStorefront = null,
    string? AvailabilityMode = null,
    string? DeliveryRestriction = null,
    Guid[]? ComplementIds = null,
    Guid[]? AlternativeIds = null);

public sealed record ProductStorefrontSnapshot(
    string? DisplayName, string Slug, Guid CategoryId, string? Brand, string? DescriptionHtml,
    bool IsVisible, string? SeoTitle, string? SeoDescription,
    IReadOnlyList<ProductAttributeDto> Attributes, IReadOnlyList<Guid> LabelIds,
    string? AvailabilityMode = null,
    string? DeliveryRestriction = null,
    Guid[]? ComplementIds = null,
    Guid[]? AlternativeIds = null);

public sealed record ProductAccountingFields(string Sku, string Name, string? GroupRef, string? VariantGroup, string? VariantLabel);

public sealed record ProductAccountingEdit(ProductAccountingFields Expected, ProductAccountingFields Value);

public sealed record ProductImageOrderItem(Guid Id, string? Alt);

public sealed record UpdateProductImagesRequest(IReadOnlyList<ProductImageOrderItem>? Images);
