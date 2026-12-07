using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Console.Brands;

internal static class ListBrands
{
    public static async Task<Ok<List<BrandDto>>> HandleAsync(
        [FromQuery(Name = "q")] string? q,
        [FromQuery(Name = "sort")] string? sort,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var brands = await db.Set<Brand>().AsNoTracking().ToListAsync(ct);
        var counts = await BrandEditor.CountProductsAsync(db, ct);

        Dictionary<Guid, int>? rankOrder = null;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var docs = brands.Select(b => new SearchDocumentInput<Guid>(
                Key: b.Id,
                SortTitle: b.Name,
                Slug: b.Slug,
                Fields:
                [
                    new(SearchFieldKind.DisplayName, b.Name),
                    new(SearchFieldKind.Slug, b.Slug),
                    new(SearchFieldKind.Description, SearchTextNormalizer.StripHtml(b.Description)),
                ])).ToList();
            var result = AnalyticalSearchScorer.Search(docs, q);
            rankOrder = result.Hits.Select((h, idx) => (h.Key, idx)).ToDictionary(x => x.Key, x => x.idx);
            brands = brands.Where(b => rankOrder.ContainsKey(b.Id)).ToList();
        }

        var dtos = brands.Select(b => BrandEditor.ToDto(b, counts.GetValueOrDefault(b.NormalizedName))).ToList();
        var sortKey = sort?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(sortKey))
        {
            sortKey = rankOrder is not null ? "relevance" : "name_asc";
        }

        var ordered = sortKey switch
        {
            "relevance" when rankOrder is not null => dtos
                .OrderBy(b => rankOrder.GetValueOrDefault(b.Id, int.MaxValue))
                .ThenBy(b => b.Name, UkrainianSort.NaturalIgnoreCase)
                .ThenBy(b => b.Id),
            "name_desc" => dtos.OrderByDescending(b => b.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(b => b.Id),
            "products_desc" => dtos.OrderByDescending(b => b.ProductCount).ThenBy(b => b.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(b => b.Id),
            "products_asc" => dtos.OrderBy(b => b.ProductCount).ThenBy(b => b.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(b => b.Id),
            _ => dtos.OrderBy(b => b.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(b => b.Id),
        };

        return TypedResults.Ok(ordered.ToList());
    }
}
