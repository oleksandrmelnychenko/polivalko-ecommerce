using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class ConsoleProductFilter
{
    public static IQueryable<Product> CreatedSince(this IQueryable<Product> products, DateTimeOffset now, int days)
    {
        var since = now.AddDays(-days);
        return products.Where(p => p.CreatedAt >= since);
    }

    public static IQueryable<Product> HiddenWithStock(this IQueryable<Product> products) =>
        products.Where(p => !p.IsVisible && p.Stock.Quantity - p.Stock.ReservedQuantity > 0);

    public static IQueryable<Product> WithBrand(this IQueryable<Product> products, string brand)
    {
        var brands = brand
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Brand.Normalize)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (brands.Length == 0)
        {
            return products;
        }

        return brands.Length == 1
            ? products.Where(p => p.Brand != null && p.Brand.Trim().ToUpper() == brands[0])
            : products.Where(p => p.Brand != null && brands.Contains(p.Brand.Trim().ToUpper()));
    }

    public static IQueryable<Product> WithLabel(this IQueryable<Product> products, PoliValkoDbContext db, ProductLabel label, DateTimeOffset now) => label.Kind switch
    {
        LabelKind.Sale => products.Where(p => p.Price.Amount > 0m && p.Price.OldAmount != null && p.Price.OldAmount > p.Price.Amount),
        LabelKind.New => products.CreatedSince(now, label.NewDays ?? 0),
        _ => products.Where(p => db.Set<ProductLabelLink>().Any(l => l.ProductId == p.Id && l.LabelId == label.Id)),
    };

    /// <summary>
    /// Applies fill-completeness filters using HTML-stripped plain-text checks for descriptions
    /// (so "&lt;p&gt;&amp;nbsp;&lt;/p&gt;" counts as missing and HTML tags do not inflate short-description length).
    /// </summary>
    public static async Task<IQueryable<Product>?> WithFillAsync(
        this IQueryable<Product> products,
        PoliValkoDbContext db,
        bool archived,
        string? fill,
        CancellationToken ct)
    {
        switch (fill?.Trim().ToLowerInvariant())
        {
            case null or "":
                return products;
            case ProductFillFilters.MissingPhoto:
                return products.Where(p => !p.Images.Any());
            case ProductFillFilters.MissingDescription:
            {
                var ids = await FindMissingDescriptionIdsAsync(db, archived, ct);
                return ids.Length == 0 ? products.Where(_ => false) : products.Where(p => ids.Contains(p.Id));
            }
            case ProductFillFilters.ShortDescription:
            {
                var ids = await FindShortDescriptionIdsAsync(db, archived, ct);
                return ids.Length == 0 ? products.Where(_ => false) : products.Where(p => ids.Contains(p.Id));
            }
            case ProductFillFilters.MissingBrand:
                return products.Where(p => p.Brand == null || p.Brand.Trim() == string.Empty);
            case ProductFillFilters.MissingAttributes:
                return products.Where(p => !p.Attributes.Any());
            case ProductFillFilters.AnyMissing:
            {
                var missingDescIds = await FindMissingDescriptionIdsAsync(db, archived, ct);
                return products.Where(p => !p.Images.Any() || missingDescIds.Contains(p.Id) || !p.Attributes.Any());
            }
            default:
                return null;
        }
    }

    public static Task<int> CountNeedsFillingAsync(PoliValkoDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM catalog.products p
            WHERE NOT p.is_archived
              AND (
                  NOT EXISTS (SELECT 1 FROM catalog.product_images i WHERE i.product_id = p.id)
                  OR NOT EXISTS (SELECT 1 FROM catalog.product_attributes a WHERE a.product_id = p.id)
                  OR length(btrim(regexp_replace(regexp_replace(coalesce(p.description_html, ''), '<[^>]+>', ' ', 'g'), '(&nbsp;|\s)+', ' ', 'g'))) = 0
              )
            """).SingleAsync(ct);

    private static async Task<Guid[]> FindMissingDescriptionIdsAsync(PoliValkoDbContext db, bool archived, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT p.id AS "Value"
            FROM catalog.products p
            WHERE p.is_archived = {archived}
              AND length(btrim(regexp_replace(regexp_replace(coalesce(p.description_html, ''), '<[^>]+>', ' ', 'g'), '(&nbsp;|\s)+', ' ', 'g'))) = 0
            """).ToArrayAsync(ct);

    private static async Task<Guid[]> FindShortDescriptionIdsAsync(PoliValkoDbContext db, bool archived, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT p.id AS "Value"
            FROM catalog.products p
            WHERE p.is_archived = {archived}
              AND length(btrim(regexp_replace(regexp_replace(coalesce(p.description_html, ''), '<[^>]+>', ' ', 'g'), '(&nbsp;|\s)+', ' ', 'g')))
                  BETWEEN 1 AND {ProductFillFilters.ShortDescriptionLength - 1}
            """).ToArrayAsync(ct);

    /// <summary>Returns the selected category together with all its nested subcategories (cycle-safe).</summary>
    public static HashSet<Guid> ExpandCategoryIds(Guid rootId, IEnumerable<(Guid Id, Guid? ParentId)> categories)
    {
        var byParent = categories
            .Where(c => c.ParentId.HasValue)
            .ToLookup(c => c.ParentId!.Value, c => c.Id);
        var ids = new HashSet<Guid> { rootId };
        var queue = new Queue<Guid>();
        queue.Enqueue(rootId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var childId in byParent[current])
            {
                if (ids.Add(childId))
                {
                    queue.Enqueue(childId);
                }
            }
        }

        return ids;
    }
}
