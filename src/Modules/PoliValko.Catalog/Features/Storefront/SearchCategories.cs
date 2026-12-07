using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Features.Storefront;

internal static class SearchCategories
{
    public static async Task<Ok<IReadOnlyList<CategorySearchHitDto>>> HandleAsync(
        [FromQuery(Name = "q")] string? q,
        [FromQuery(Name = "limit")] int? limit,
        PoliValkoDbContext db,
        CatalogSearchIndex searchIndex,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return TypedResults.Ok<IReadOnlyList<CategorySearchHitDto>>([]);
        }

        var hits = await searchIndex.SearchStorefrontCategoriesAsync(db, q, limit ?? 10, ct);
        return TypedResults.Ok(hits);
    }
}
