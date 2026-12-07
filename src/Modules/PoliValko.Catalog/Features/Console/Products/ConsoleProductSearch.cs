using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Features.Console.Products;

/// <summary>
/// Full omni-field ranked product search for the console catalog list and quick search (Ctrl+K),
/// backed by the unified fingerprint-cached <see cref="CatalogSearchIndex"/>.
/// </summary>
internal static class ConsoleProductSearch
{
    public static async Task<List<Guid>> FindRankedIdsAsync(
        PoliValkoDbContext db,
        CatalogSearchIndex searchIndex,
        string rawQuery,
        bool archived,
        IReadOnlySet<Guid>? allowedProductIds,
        int? limit,
        CancellationToken ct)
    {
        var result = await searchIndex.SearchConsoleProductsAsync(db, rawQuery, archived, allowedProductIds, limit, ct);
        return result.Hits.Select(static h => h.Key).ToList();
    }
}
