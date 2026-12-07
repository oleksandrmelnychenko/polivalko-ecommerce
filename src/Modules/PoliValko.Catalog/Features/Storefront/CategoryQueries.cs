using Microsoft.AspNetCore.Http.HttpResults;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Infrastructure.Web;

namespace PoliValko.Catalog.Features.Storefront;

internal static class CategoryQueries
{
    public static readonly StringComparer NaturalOrder = UkrainianSort.Natural;

    public static Task<List<Category>> LoadVisibleCategoriesAsync(PoliValkoDbContext db, CancellationToken ct) =>
        CatalogVisibility.CategoriesAsync(db, ct);

    public static IEnumerable<Guid> Descendants(Guid id, ILookup<Guid?, Category> byParent)
    {
        var visited = new HashSet<Guid> { id };
        var queue = new Queue<Guid>();
        queue.Enqueue(id);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var child in byParent[current])
            {
                if (visited.Add(child.Id))
                {
                    yield return child.Id;
                    queue.Enqueue(child.Id);
                }
            }
        }
    }

    public static CategoryRefDto ToRef(Category c) => new(c.Id, c.Slug, c.Name);

    public static ProblemHttpResult CategoryNotFound(string slug) =>
        Problems.NotFound("catalog.category_not_found", "Категорію не знайдено", $"Категорії '{slug}' немає або вона прихована.");

    public static string EscapeLike(string value) => SqlLike.EscapePattern(value);
}
