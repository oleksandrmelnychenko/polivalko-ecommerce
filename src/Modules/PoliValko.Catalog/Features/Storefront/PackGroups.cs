using PoliValko.Catalog.Contracts;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;

namespace PoliValko.Catalog.Features.Storefront;

/// <summary>
/// Pack sizes of one product («0,5 г», «2 г», «10 г») are separate products sharing <see cref="Product.VariantGroup"/>;
/// a product with a <see cref="Product.VariantLabel"/> is one button of the switcher on the product page
/// (<see cref="GetProduct"/>). A listing shows the group as one card, the switcher does the rest.
/// </summary>
internal static class PackGroups
{
    public readonly record struct PackMember(
        Guid Id,
        string Group,
        decimal Free,
        string AvailabilityMode,
        decimal Amount);

    /// <summary>
    /// Leaves one product of each pack group among <paramref name="products"/>, already filtered, so a filter or a
    /// search that matches only one pack size still finds it. When <paramref name="searchScores"/> is provided,
    /// a variant that significantly better matches the query wins; ties pick a purchasable variant, then the cheapest.
    /// </summary>
    public static async Task<IQueryable<Product>> OneCardEachAsync(
        IQueryable<Product> products,
        CancellationToken ct,
        Guid[]? supplierEligibleIds = null,
        IReadOnlyDictionary<Guid, double>? searchScores = null)
    {
        var members = await products
            .Where(p => p.VariantGroup != null && p.VariantLabel != null)
            .Select(p => new PackMember(
                p.Id,
                p.VariantGroup!,
                (p.IsBundle ? StorefrontProduct.BundleStock(p.Id) : p.Stock.Quantity - p.Stock.ReservedQuantity),
                p.IsBundle && p.Stock.AvailabilityMode != ProductAvailabilityModes.ForceOutOfStock
                    ? ProductAvailabilityModes.WarehouseOnly : p.Stock.AvailabilityMode,
                p.Price.Amount))
            .ToListAsync(ct);

        var hidden = SelectHiddenVariantIds(members, supplierEligibleIds, searchScores);
        return hidden.Length == 0 ? products : products.Where(p => !hidden.Contains(p.Id));
    }

    /// <summary>
    /// Pure in-memory selector returning non-winning variant IDs for each pack group so callers that already
    /// loaded candidate rows (e.g. <see cref="ProductFacetBuilder"/>) avoid an extra SQL round-trip.
    /// </summary>
    public static Guid[] SelectHiddenVariantIds(
        IEnumerable<PackMember> members,
        Guid[]? supplierEligibleIds = null,
        IReadOnlyDictionary<Guid, double>? searchScores = null)
    {
        var supplierIds = supplierEligibleIds is { Length: > 0 }
            ? supplierEligibleIds.ToHashSet()
            : null;

        int RelevanceBucket(Guid id) =>
            searchScores is not null && searchScores.TryGetValue(id, out var score)
                ? (int)Math.Floor(score / 50.0)
                : 0;

        return members
            .GroupBy(m => m.Group)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g
                .OrderByDescending(m => RelevanceBucket(m.Id))
                .ThenByDescending(m => ProductListing.IsPurchasable(
                    m.Free,
                    m.Amount,
                    m.AvailabilityMode,
                    supplierIds?.Contains(m.Id) == true))
                .ThenByDescending(m => m.Amount > 0)
                .ThenBy(m => m.Amount)
                .ThenBy(m => m.Id)
                .Skip(1)
                .Select(m => m.Id))
            .ToArray();
    }

    /// <summary>How many pack sizes each listed product's group has on the switcher, and its lowest price.</summary>
    public static async Task<Dictionary<Guid, (int Count, decimal? PriceFrom, IReadOnlyList<Guid>? PackIds)>> SizesAsync(
        IQueryable<Product> visibleProducts,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var groups = await visibleProducts
            .Where(p => ids.Contains(p.Id) && p.VariantGroup != null && p.VariantLabel != null)
            .Select(p => p.VariantGroup!)
            .Distinct()
            .ToListAsync(ct);
        if (groups.Count == 0) return [];

        var members = await visibleProducts
            .Where(p => p.VariantGroup != null && p.VariantLabel != null && groups.Contains(p.VariantGroup))
            .Select(p => new { p.Id, Group = p.VariantGroup!, Label = p.VariantLabel!, p.Price.Amount })
            .ToListAsync(ct);
        var groupOf = members.Where(m => ids.Contains(m.Id)).ToList();
        if (groupOf.Count == 0) return [];

        var sizes = members
            .GroupBy(p => p.Group)
            .ToDictionary(g => g.Key, g =>
            {
                var count = g.Count();
                var prices = g.Select(p => p.Amount).Where(a => a > 0).ToList();
                decimal? from = prices.Count > 1 && prices.Min() != prices.Max() ? prices.Min() : null;
                IReadOnlyList<Guid>? packIds = count > 1
                    ? g.OrderBy(p => p.Label, CategoryQueries.NaturalOrder).ThenBy(p => p.Id).Select(p => p.Id).ToList()
                    : null;
                return (Count: count, PriceFrom: from, PackIds: packIds);
            });

        return groupOf
            .Where(g => sizes[g.Group].Count > 1)
            .ToDictionary(g => g.Id, g => sizes[g.Group]);
    }
}
