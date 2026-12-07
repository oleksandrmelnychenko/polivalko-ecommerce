using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Console.Categories;

internal static class ListCategories
{
    public static async Task<Ok<List<ConsoleCategoryDto>>> HandleAsync(
        [FromQuery(Name = "q")] string? q,
        [FromQuery(Name = "visible")] bool? visible,
        [FromQuery(Name = "parentId")] Guid? parentId,
        [FromQuery(Name = "sort")] string? sort,
        PoliValkoDbContext db,
        CatalogSearchIndex searchIndex,
        CancellationToken ct)
    {
        var counts = await db.Set<Product>().AsNoTracking()
            .Where(p => !p.IsArchived)
            .GroupBy(p => p.CategoryId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        var categories = await db.Set<Category>().AsNoTracking().ToListAsync(ct);

        if (visible is { } isVisible)
        {
            categories = categories.Where(c => c.IsVisible == isVisible).ToList();
        }

        if (parentId is { } pid)
        {
            categories = categories.Where(c => c.ParentId == pid).ToList();
        }

        Dictionary<Guid, int>? rankOrder = null;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var hits = await searchIndex.SearchConsoleCategoriesAsync(db, q, limit: null, ct);
            rankOrder = hits.Select((h, idx) => (h.Id, idx)).ToDictionary(x => x.Id, x => x.idx);
            categories = categories.Where(c => rankOrder.ContainsKey(c.Id)).ToList();
        }

        var dtos = categories.Select(c => CategoryEditor.ToDto(c, counts.GetValueOrDefault(c.Id))).ToList();
        var sortKey = sort?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(sortKey))
        {
            sortKey = rankOrder is not null ? "relevance" : "order_asc";
        }

        var ordered = sortKey switch
        {
            "relevance" when rankOrder is not null => dtos
                .OrderBy(c => rankOrder.GetValueOrDefault(c.Id, int.MaxValue))
                .ThenBy(c => c.SortOrder)
                .ThenBy(c => c.Name, UkrainianSort.NaturalIgnoreCase)
                .ThenBy(c => c.Id),
            "name_asc" => dtos.OrderBy(c => c.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(c => c.Id),
            "name_desc" => dtos.OrderByDescending(c => c.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(c => c.Id),
            "products_desc" => dtos.OrderByDescending(c => c.ProductCount).ThenBy(c => c.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(c => c.Id),
            "products_asc" => dtos.OrderBy(c => c.ProductCount).ThenBy(c => c.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(c => c.Id),
            _ => dtos.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(c => c.Id),
        };

        return TypedResults.Ok(ordered.ToList());
    }
}
