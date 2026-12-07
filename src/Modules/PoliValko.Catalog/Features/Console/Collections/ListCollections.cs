using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Console.Collections;

internal static class ListCollections
{
    public static async Task<Ok<List<ConsoleCollectionDto>>> HandleAsync(
        [FromQuery(Name = "q")] string? q,
        [FromQuery(Name = "visible")] bool? visible,
        PoliValkoDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var query = db.Set<HomeCollection>().AsNoTracking();
        if (visible is { } isVisible)
        {
            query = query.Where(c => c.IsVisible == isVisible);
        }

        var collections = (await query.ToListAsync(ct))
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Title, UkrainianSort.NaturalIgnoreCase)
            .ThenBy(c => c.Id)
            .ToList();

        if (!string.IsNullOrWhiteSpace(q))
        {
            var docs = collections.Select(c => new SearchDocumentInput<Guid>(
                Key: c.Id,
                SortTitle: c.Title,
                PrimaryCode: c.Code,
                Fields:
                [
                    new(SearchFieldKind.DisplayName, c.Title),
                    new(SearchFieldKind.Code, c.Code),
                ])).ToList();
            var matched = AnalyticalSearchScorer.Search(docs, q);
            var byId = collections.ToDictionary(c => c.Id);
            collections = matched.Hits.Where(h => byId.ContainsKey(h.Key)).Select(h => byId[h.Key]).ToList();
        }

        var products = await ConsoleProductQueries.LoadListItemsAsync(db, collections.SelectMany(c => c.ProductIds), time.GetUtcNow(), ct);
        return TypedResults.Ok(collections.Select(c => CollectionEditor.ToDto(c, products)).ToList());
    }
}
