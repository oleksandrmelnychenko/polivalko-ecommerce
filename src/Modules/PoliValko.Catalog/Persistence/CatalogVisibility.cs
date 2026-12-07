using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Persistence;

internal static class CatalogVisibility
{
    public static async Task<List<Category>> CategoriesAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var categories = (await db.Set<Category>().AsNoTracking().ToListAsync(ct))
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name, UkrainianSort.NaturalIgnoreCase)
            .ThenBy(c => c.Id)
            .ToList();
        var children = categories.ToLookup(c => c.ParentId);
        var visible = new HashSet<Guid>();
        var pending = new Queue<Category>(children[null]);
        while (pending.TryDequeue(out var category))
        {
            if (!category.IsVisible || !visible.Add(category.Id)) continue;
            foreach (var child in children[category.Id]) pending.Enqueue(child);
        }

        return categories.Where(c => visible.Contains(c.Id)).ToList();
    }

    public static async Task<IQueryable<Product>> ProductsAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var ids = (await CategoriesAsync(db, ct)).Select(c => c.Id).ToArray();
        return Products(db, ids);
    }

    public static IQueryable<Product> Products(PoliValkoDbContext db, Guid[] categoryIds) =>
        db.Set<Product>().AsNoTracking().Where(p => p.IsVisible && !p.IsArchived && categoryIds.Contains(p.CategoryId));
}
