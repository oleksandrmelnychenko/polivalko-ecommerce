using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Console.AttributeNames;

internal static class ListAttributeNames
{
    public static async Task<Ok<List<AttributeNameDto>>> HandleAsync(
        [FromQuery(Name = "categoryId")] Guid? categoryId,
        [FromQuery(Name = "q")] string? q,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var attributes = db.Set<Product>().AsNoTracking().Where(p => !p.IsArchived);
        if (categoryId is { } id)
        {
            var categories = await db.Set<Category>().AsNoTracking().Select(c => new { c.Id, c.ParentId }).ToListAsync(ct);
            var ids = ConsoleProductFilter.ExpandCategoryIds(id, categories.Select(c => (c.Id, c.ParentId)));
            attributes = attributes.Where(p => ids.Contains(p.CategoryId));
        }

        var pairs = await attributes
            .SelectMany(p => p.Attributes)
            .Select(a => new { a.Name, a.ProductId })
            .Distinct()
            .ToListAsync(ct);
        var used = pairs
            .GroupBy(a => a.Name)
            .Select(g => new AttributeNameDto(g.Key, g.Count()))
            .ToList();
        var seen = used.Select(a => AttributeDefinition.Normalize(a.Name)).ToHashSet(StringComparer.Ordinal);
        var dictionary = await db.Set<AttributeDefinition>().AsNoTracking()
            .OrderBy(d => d.SortOrder)
            .Select(d => new { d.Name, d.NormalizedName, d.Aliases })
            .ToListAsync(ct);
        var aliasesByNorm = dictionary.ToDictionary(d => d.NormalizedName, d => d.Aliases, StringComparer.Ordinal);
        var names = used
            .Concat(dictionary.Where(d => seen.Add(d.NormalizedName)).Select(d => new AttributeNameDto(d.Name, 0)))
            .OrderByDescending(a => a.ProductCount)
            .ThenBy(a => a.Name, UkrainianSort.NaturalIgnoreCase)
            .ToList();

        if (!string.IsNullOrWhiteSpace(q))
        {
            var docs = names.Select((a, idx) => new SearchDocumentInput<int>(
                Key: idx,
                SortTitle: a.Name,
                Fields:
                [
                    new(SearchFieldKind.DisplayName, a.Name),
                    new(SearchFieldKind.Attributes, aliasesByNorm.TryGetValue(AttributeDefinition.Normalize(a.Name), out var al) && al.Count > 0 ? string.Join(' ', al) : null, WeightOverride: 200.0),
                ])).ToList();
            var matched = AnalyticalSearchScorer.Search(docs, q);
            names = matched.Hits.Select(h => names[h.Key]).ToList();
        }

        return TypedResults.Ok(names);
    }
}
