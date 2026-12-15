using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Web;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class ConsoleProductQueries
{
    public static Task<Product?> LoadProductAsync(PoliValkoDbContext db, Guid id, bool tracking, CancellationToken ct)
    {
        var query = db.Set<Product>()
            .Include(p => p.Price)
            .Include(p => p.Stock)
            .Include(p => p.Images)
            .Include(p => p.Attributes)
            .AsSplitQuery();
        return (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(p => p.Id == id, ct);
    }

    // Archive imports encode the store code in NavkoloId. API imports use a UUID
    // and supply the store code independently. Sku may be a legacy code fallback.
    internal sealed record Identifiers(Guid Id, string? Code, string? Article);

    internal static Task<List<Identifiers>> LoadIdentifiersAsync(IQueryable<Product> products, CancellationToken ct) =>
        products.Select(p => ResolveIdentifiers(p.Id, p.NavkoloId, p.SourceCode, p.Sku,
            p.Attributes.Where(a => a.Name.Trim().ToLower() == "артикул dntrade" && a.Value.Trim() != "")
                .OrderBy(a => a.SortOrder).ThenBy(a => a.Id)
                .Select(a => a.Value).FirstOrDefault())).ToListAsync(ct);

    private static Identifiers ResolveIdentifiers(Guid id, string externalId, string? sourceCode, string sku, string? archiveArticle)
    {
        const string prefix = "dntrade-code:";
        var code = externalId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? externalId[prefix.Length..].Trim() : sourceCode?.Trim();
        var article = sku.Trim();
        if (article.Length == 0 || article == code) article = archiveArticle?.Trim() ?? "";
        return new(id, string.IsNullOrEmpty(code) ? null : code,
            string.IsNullOrEmpty(article) || article == code ? null : article);
    }

    public static async Task<List<ConsoleProductListItemDto>> ProjectListItemsAsync(PoliValkoDbContext db, IQueryable<Product> products, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await products
            .Join(db.Set<Category>(), p => p.CategoryId, c => c.Id, (p, c) => new ListRow(
                p.Id,
                p.Sku,
                p.Name,
                p.DisplayName,
                p.Slug,
                c.Name,
                p.Price.Amount,
                p.Price.OldAmount,
                p.Price.UpdatedAt,
                p.Stock.Quantity,
                p.Stock.ReservedQuantity,
                p.Stock.WarehouseOrgId,
                p.Stock.WarehouseStoreId,
                p.Stock.AvailabilityMode,
                p.IsVisible,
                p.Images.OrderBy(i => i.SortOrder).Select(i => i.Url).FirstOrDefault(),
                p.UpdatedAt,
                p.CreatedAt,
                p.EditedAt,
                p.EditedBy,
                ResolveIdentifiers(p.Id, p.NavkoloId, p.SourceCode, p.Sku,
                    p.Attributes.Where(a => a.Name.Trim().ToLower() == "артикул dntrade" && a.Value.Trim() != "")
                        .OrderBy(a => a.SortOrder).ThenBy(a => a.Id)
                        .Select(a => a.Value).FirstOrDefault())))
            .ToListAsync(ct);
        if (rows.Count == 0)
        {
            return [];
        }

        var productIds = rows.Select(r => r.Id).ToList();
        var labels = await ProductLabelSet.LoadAsync(db, productIds, now, ct);
        var enrichments = await LoadListEnrichmentAsync(db, productIds, ct);
        return rows.Select(r =>
        {
            enrichments.TryGetValue(r.Id, out var extra);
            return r.ToDto(
                Labels(labels.For(r.Id, r.Price, r.OldPrice, r.CreatedAt)),
                extra?.HasDescription ?? false,
                extra?.WarehouseStoreTitle,
                extra?.LastCostPrice,
                extra?.LastCostDay);
        }).ToList();
    }

    public static async Task<Dictionary<Guid, ConsoleProductListItemDto>> LoadListItemsAsync(PoliValkoDbContext db, IEnumerable<Guid> ids, DateTimeOffset now, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0)
        {
            return [];
        }

        var rows = await ProjectListItemsAsync(db, db.Set<Product>().AsNoTracking().Where(p => list.Contains(p.Id)), now, ct);
        return rows.ToDictionary(r => r.Id);
    }

    public static async Task<ConsoleProductDto> ToDtoAsync(PoliValkoDbContext db, Product p, DateTimeOffset now, CancellationToken ct)
    {
        var linked = await db.Set<ProductLabelLink>().AsNoTracking()
            .Where(l => l.ProductId == p.Id)
            .Join(db.Set<ProductLabel>(), l => l.LabelId, l => l.Id, (_, label) => label)
            .OrderBy(l => l.SortOrder)
            .ThenBy(l => l.Name)
            .Select(l => l.Id)
            .ToListAsync(ct);
        var labels = await ProductLabelSet.LoadAsync(db, [p.Id], now, ct);
        var storeTitles = await LoadStoreTitlesAsync(db, [p.Stock.WarehouseStoreId], ct);
        var storeTitle = p.Stock.WarehouseStoreId is { } storeId ? storeTitles.GetValueOrDefault(storeId) : null;
        return ToDto(p, linked, Labels(labels.For(p.Id, p.Price.Amount, p.Price.OldAmount, p.CreatedAt)), storeTitle);
    }

    public static IReadOnlyList<ConsoleProductLabelDto> Labels(IReadOnlyList<ProductLabel> labels) =>
        labels.Select(l => new ConsoleProductLabelDto(l.Id, l.Name, l.Tone, l.Kind)).ToList();

    public static readonly string[] ProductTags = [StorefrontTags.Products, StorefrontTags.Collections];

    public static ProblemHttpResult ProductNotFound() => Problems.NotFound("catalog.product_not_found", "Товар не знайдено");

    private static async Task<Dictionary<Guid, string>> LoadStoreTitlesAsync(PoliValkoDbContext db, IEnumerable<Guid?> storeIds, CancellationToken ct)
    {
        var ids = storeIds.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var rows = await db.Database.SqlQuery<StoreTitleRow>($"""
            SELECT id, title
            FROM accounting.references
            WHERE kind = 'store' AND id = ANY({ids})
            """).ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => r.Title);
    }

    private static ConsoleProductDto ToDto(Product p, IReadOnlyList<Guid> labelIds, IReadOnlyList<ConsoleProductLabelDto> labels, string? warehouseStoreTitle) => new(
        p.Id,
        new NavkoloProductFieldsDto(
            p.NavkoloId,
            p.Sku,
            p.Name,
            p.NavkoloGroupRef,
            MoneyDto.Hryvnia(p.Price.Amount),
            p.Price.OldAmount is { } old ? MoneyDto.Hryvnia(old) : null,
            p.Stock.Quantity,
            p.Price.UpdatedAt,
            p.Stock.UpdatedAt,
            p.VariantGroup,
            p.VariantLabel),
        p.DisplayName,
        p.Slug,
        p.CategoryId,
        p.Brand,
        p.DescriptionHtml,
        p.IsVisible,
        p.SeoTitle,
        p.SeoDescription,
        p.Attributes.OrderBy(a => a.SortOrder).Select(a => new ProductAttributeDto(a.Name, a.Value)).ToList(),
        p.Images.OrderBy(i => i.SortOrder).Select(i => new ConsoleProductImageDto(i.Id, i.Url, i.Alt, i.SortOrder, i.Credit)).ToList(),
        p.UpdatedAt,
        labelIds,
        labels,
        p.CreatedAt,
        p.IsArchived,
        p.Stock.ReservedQuantity,
        Math.Max(0m, p.Stock.Quantity - p.Stock.ReservedQuantity),
        p.Stock.WarehouseOrgId,
        p.Stock.WarehouseStoreId,
        warehouseStoreTitle,
        p.Stock.AvailabilityMode,
        p.EditedAt,
        p.EditedBy);

    private static async Task<Dictionary<Guid, ListEnrichmentRow>> LoadListEnrichmentAsync(PoliValkoDbContext db, IReadOnlyList<Guid> productIds, CancellationToken ct)
    {
        if (productIds.Count == 0)
        {
            return [];
        }

        var ids = productIds.Distinct().ToArray();
        var rows = await db.Database.SqlQuery<ListEnrichmentRow>($"""
            SELECT p.id AS product_id,
                   (p.description_html IS NOT NULL
                    AND p.description_html <> ''
                    AND length(btrim(regexp_replace(regexp_replace(p.description_html, '<[^>]+>', ' ', 'g'), '(&nbsp;|&#160;|&#xA0;|\s)+', ' ', 'gi'))) > 0) AS has_description,
                   st.title AS warehouse_store_title,
                   lc.price AS last_cost_price,
                   lc.day AS last_cost_day
            FROM catalog.products p
            LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
            LEFT JOIN accounting.references st ON st.id = ps.warehouse_store_id AND st.kind = 'store'
            LEFT JOIN accounting.product_last_costs lc ON lc.product_id = p.id
            WHERE p.id = ANY({ids})
            """).ToListAsync(ct);
        return rows.ToDictionary(r => r.ProductId);
    }

    private sealed record StoreTitleRow(Guid Id, string Title);

    private sealed record ListEnrichmentRow(
        Guid ProductId,
        bool HasDescription,
        string? WarehouseStoreTitle,
        decimal? LastCostPrice,
        DateOnly? LastCostDay);

    private sealed record ListRow(
        Guid Id,
        string Sku,
        string Name,
        string? DisplayName,
        string Slug,
        string CategoryName,
        decimal Price,
        decimal? OldPrice,
        DateTimeOffset PriceUpdatedAt,
        decimal Stock,
        decimal ReservedQuantity,
        Guid? WarehouseOrgId,
        Guid? WarehouseStoreId,
        string AvailabilityMode,
        bool IsVisible,
        string? ImageUrl,
        DateTimeOffset UpdatedAt,
        DateTimeOffset CreatedAt,
        DateTimeOffset? EditedAt,
        string? EditedBy,
        Identifiers Codes)
    {
        public ConsoleProductListItemDto ToDto(
            IReadOnlyList<ConsoleProductLabelDto> labels,
            bool hasDescription,
            string? warehouseStoreTitle,
            decimal? lastCostPrice,
            DateOnly? lastCostDay) =>
            new(Id, Sku, Name, DisplayName, Slug, CategoryName, MoneyDto.Hryvnia(Price), Stock, IsVisible, ImageUrl,
                hasDescription, UpdatedAt, labels,
                ReservedQuantity, Math.Max(0m, Stock - ReservedQuantity), WarehouseOrgId, WarehouseStoreId, warehouseStoreTitle,
                OldPrice is { } old ? MoneyDto.Hryvnia(old) : null, PriceUpdatedAt, AvailabilityMode,
                lastCostPrice is { } cost ? MoneyDto.Hryvnia(cost) : null, lastCostDay,
                EditedAt, EditedBy, Codes.Code, Codes.Article);
    }
}
