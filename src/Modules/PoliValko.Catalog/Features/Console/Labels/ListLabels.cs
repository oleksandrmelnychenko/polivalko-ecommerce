using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Console.Labels;

internal static class ListLabels
{
    public static async Task<Ok<List<LabelDto>>> HandleAsync(
        [FromQuery(Name = "q")] string? q,
        [FromQuery(Name = "active")] bool? active,
        PoliValkoDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var query = db.Set<ProductLabel>().AsNoTracking();
        if (active is { } isActive)
        {
            query = query.Where(l => l.IsActive == isActive);
        }

        var labels = (await query.ToListAsync(ct))
            .OrderBy(l => l.SortOrder)
            .ThenBy(l => l.Name, UkrainianSort.NaturalIgnoreCase)
            .ThenBy(l => l.Id)
            .ToList();

        if (!string.IsNullOrWhiteSpace(q))
        {
            var docs = labels.Select(l => new SearchDocumentInput<Guid>(
                Key: l.Id,
                SortTitle: l.Name,
                Fields: [new(SearchFieldKind.DisplayName, l.Name)])).ToList();
            var matched = AnalyticalSearchScorer.Search(docs, q);
            var byId = labels.ToDictionary(l => l.Id);
            labels = matched.Hits.Where(h => byId.ContainsKey(h.Key)).Select(h => byId[h.Key]).ToList();
        }

        var links = await db.Set<ProductLabelLink>().AsNoTracking()
            .Join(db.Set<Product>().AsNoTracking().Where(p => !p.IsArchived), l => l.ProductId, p => p.Id, (l, _) => l)
            .GroupBy(l => l.LabelId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        var result = new List<LabelDto>(labels.Count);
        foreach (var label in labels)
        {
            var count = label.Kind == LabelKind.Manual
                ? links.GetValueOrDefault(label.Id)
                : await LabelEditor.CountProductsAsync(db, label, now, ct);
            result.Add(LabelEditor.ToDto(label, count));
        }

        return TypedResults.Ok(result);
    }
}
