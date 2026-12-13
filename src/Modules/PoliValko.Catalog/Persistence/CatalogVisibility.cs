using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Persistence;

internal static class CatalogVisibility
{
    public static async Task<List<Category>> CategoriesAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var categories = await db.Set<Category>().AsNoTracking().Where(c => c.IsVisible).ToListAsync(ct);
        var visible = ReachableIds(categories.ToLookup(c => c.ParentId, c => c.Id));
        return categories.Where(c => visible.Contains(c.Id))
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name, UkrainianSort.NaturalIgnoreCase)
            .ThenBy(c => c.Id)
            .ToList();
    }

    public static async Task<IQueryable<Product>> ProductsAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        // Product-only queries need neither display order nor descriptions and SEO fields.
        var paths = await db.Set<Category>().AsNoTracking()
            .Where(c => c.IsVisible)
            .Select(c => new { c.Id, c.ParentId })
            .ToListAsync(ct);
        var ids = ReachableIds(paths.ToLookup(c => c.ParentId, c => c.Id));
        return Products(db, ids.ToArray());
    }

    private static HashSet<Guid> ReachableIds(ILookup<Guid?, Guid> children)
    {
        var visible = new HashSet<Guid>();
        var pending = new Queue<Guid>(children[null]);
        while (pending.TryDequeue(out var id))
        {
            if (!visible.Add(id)) continue;
            foreach (var child in children[id]) pending.Enqueue(child);
        }

        return visible;
    }

    public static IQueryable<Product> Products(PoliValkoDbContext db, Guid[] categoryIds) =>
        db.Set<Product>().AsNoTracking().Where(p => p.IsVisible && !p.IsArchived && categoryIds.Contains(p.CategoryId));
}
