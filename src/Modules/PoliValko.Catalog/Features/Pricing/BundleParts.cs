using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Features.Pricing;

internal static class BundleParts
{
    internal sealed record Row(Guid BundleId, Guid PartId, int Units, bool Frozen);

    public static Task<List<Row>> LoadAsync(PoliValkoDbContext db, Guid[] ids, CancellationToken ct) =>
        db.Database.SqlQuery<Row>($"""
            SELECT bundle_id, part_id, units, frozen
            FROM catalog.bundle_parts WHERE bundle_id = ANY({ids}) ORDER BY bundle_id, part_id
            """).ToListAsync(ct);

    // Keep the order and receipt at the advertised bundle price. Only stock movements use physical items.
    public static async Task<IReadOnlyDictionary<Guid, int>> ExpandAsync(
        PoliValkoDbContext db, IReadOnlyDictionary<Guid, int> lines, CancellationToken ct,
        bool refund = false, IReadOnlyDictionary<Guid, int>? alreadyHeld = null)
    {
        var ids = lines.Keys.ToArray();
        var parts = await LoadAsync(db, ids, ct);
        if (parts.Count == 0) return lines;
        var expanded = lines.ToDictionary();
        foreach (var part in parts)
        {
            expanded.Remove(part.BundleId);
            expanded[part.PartId] = checked(expanded.GetValueOrDefault(part.PartId) + part.Units * lines[part.BundleId]);
        }
        if (refund) return expanded;

        var components = parts.Select(x => x.PartId).Distinct().ToArray();
        var stock = await db.Set<Product>().Where(p => components.Contains(p.Id) && p.IsVisible && !p.IsArchived && !p.IsBundle
                && p.Stock.AvailabilityMode != ProductAvailabilityModes.ForceOutOfStock)
            .Select(p => new { p.Id, Free = p.Stock.Quantity - p.Stock.ReservedQuantity })
            .ToDictionaryAsync(p => p.Id, p => p.Free, ct);
        foreach (var id in components)
        {
            if (!stock.TryGetValue(id, out var free) || free + (alreadyHeld?.GetValueOrDefault(id) ?? 0) < expanded[id])
                throw new StockShortageException("Не вистачає складових набору. Зменште кількість наборів або окремих товарів.");
        }
        if (parts.Any(x => !x.Frozen))
            await db.Database.ExecuteSqlAsync($"UPDATE catalog.bundle_parts SET frozen = true WHERE bundle_id = ANY({ids}) AND NOT frozen", ct);
        return expanded;
    }
}
