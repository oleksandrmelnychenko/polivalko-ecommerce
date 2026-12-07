using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Infrastructure.Web;

namespace PoliValko.Catalog.Features.Console.Attributes;

internal static class ListAttributeDefinitions
{
    public static async Task<Results<Ok<List<AttributeDefinitionDto>>, ValidationProblem>> HandleAsync(
        [FromQuery(Name = "q")] string? q,
        [FromQuery(Name = "kind")] string? kind,
        [FromQuery(Name = "filterView")] string? filterView,
        [FromQuery(Name = "sort")] string? sort,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (!QueryEnum.TryParse<AttributeKind>(kind, out var parsedKind))
        {
            errors["kind"] = [$"Допустимі значення: {QueryEnum.Allowed<AttributeKind>()}."];
        }

        if (!QueryEnum.TryParse<AttributeFilterView>(filterView, out var parsedView))
        {
            errors["filterView"] = [$"Допустимі значення: {QueryEnum.Allowed<AttributeFilterView>()}."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var definitions = await db.Set<AttributeDefinition>().AsNoTracking().ToListAsync(ct);

        if (parsedKind is { } k)
        {
            definitions = definitions.Where(d => d.Kind == k).ToList();
        }

        if (parsedView is { } fv)
        {
            definitions = definitions.Where(d => d.FilterView == fv).ToList();
        }

        Dictionary<Guid, int>? rankOrder = null;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var docs = definitions.Select(d => new SearchDocumentInput<Guid>(
                Key: d.Id,
                SortTitle: d.Name,
                Fields:
                [
                    new(SearchFieldKind.DisplayName, d.Name),
                    new(SearchFieldKind.Attributes, d.Aliases is { Count: > 0 } ? string.Join(' ', d.Aliases) : null, WeightOverride: 210.0),
                    new(SearchFieldKind.Other, d.Unit, WeightOverride: 130.0),
                ])).ToList();
            var result = AnalyticalSearchScorer.Search(docs, q);
            rankOrder = result.Hits.Select((h, idx) => (h.Key, idx)).ToDictionary(x => x.Key, x => x.idx);
            definitions = definitions.Where(d => rankOrder.ContainsKey(d.Id)).ToList();
        }

        var usage = await AttributeUsage.LoadAsync(db, ct);
        var dtos = definitions.Select(d => AttributeDefinitionEditor.ToDto(d, usage)).ToList();

        var sortKey = sort?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(sortKey))
        {
            sortKey = rankOrder is not null ? "relevance" : "order_asc";
        }

        var ordered = sortKey switch
        {
            "relevance" when rankOrder is not null => dtos
                .OrderBy(d => rankOrder.GetValueOrDefault(d.Id, int.MaxValue))
                .ThenBy(d => d.SortOrder)
                .ThenBy(d => d.Name, UkrainianSort.NaturalIgnoreCase)
                .ThenBy(d => d.Id),
            "name_asc" => dtos.OrderBy(d => d.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(d => d.Id),
            "name_desc" => dtos.OrderByDescending(d => d.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(d => d.Id),
            "products_desc" => dtos.OrderByDescending(d => d.ProductCount).ThenBy(d => d.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(d => d.Id),
            "products_asc" => dtos.OrderBy(d => d.ProductCount).ThenBy(d => d.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(d => d.Id),
            _ => dtos.OrderBy(d => d.SortOrder).ThenBy(d => d.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(d => d.Id),
        };

        return TypedResults.Ok(ordered.ToList());
    }
}
