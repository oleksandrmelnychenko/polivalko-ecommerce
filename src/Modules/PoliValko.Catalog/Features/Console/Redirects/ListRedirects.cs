using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Console.Redirects;

internal static class ListRedirects
{
    public static async Task<Ok<List<ConsoleRedirectDto>>> HandleAsync(
        [FromQuery(Name = "q")] string? q,
        [FromQuery(Name = "isAutomatic")] bool? isAutomatic,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var query = db.Set<UrlRedirect>().AsNoTracking();
        if (isAutomatic is { } auto)
        {
            query = query.Where(r => r.IsAutomatic == auto);
        }

        var rows = await query
            .OrderByDescending(r => r.CreatedAt)
            .ThenBy(r => r.Id)
            .Select(r => new ConsoleRedirectDto(r.Id, r.FromPath, r.ToPath, r.IsAutomatic, r.CreatedAt))
            .ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(q))
        {
            var docs = rows.Select(r => new SearchDocumentInput<Guid>(
                Key: r.Id,
                SortTitle: r.FromPath,
                Slug: r.FromPath.Trim('/'),
                Fields:
                [
                    new(SearchFieldKind.DisplayName, r.FromPath.Replace('/', ' ').Replace('-', ' ')),
                    new(SearchFieldKind.Name, r.ToPath.Replace('/', ' ').Replace('-', ' ')),
                    new(SearchFieldKind.Code, r.FromPath),
                    new(SearchFieldKind.Code, r.ToPath),
                ])).ToList();
            var matched = AnalyticalSearchScorer.Search(docs, q);
            var byId = rows.ToDictionary(r => r.Id);
            rows = matched.Hits.Where(h => byId.ContainsKey(h.Key)).Select(h => byId[h.Key]).ToList();
        }

        return TypedResults.Ok(rows);
    }
}
