using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Storefront;

namespace PoliValko.Catalog.Features.Console.Products;

public sealed record BundleLine(string Code, int Units);
public sealed record BundleConfig(List<BundleLine> Parts, bool Frozen, decimal Available);

internal static class BundleEditor
{
    public static async Task<BundleConfig> ReadAsync(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        var parts = await BundleParts.LoadAsync(db, [id], ct);
        if (parts.Count == 0) return new([], false, 0);
        var ids = parts.Select(p => p.PartId).ToArray();
        var codes = await ConsoleProductQueries.LoadIdentifiersAsync(db.Set<Product>().Where(p => ids.Contains(p.Id)), ct);
        var available = await db.Set<Product>().Where(p => p.Id == id).Select(p => StorefrontProduct.BundleStock(p.Id)).SingleAsync(ct);
        return new(parts.Select(x => new BundleLine(codes.Single(c => c.Id == x.PartId).Code ?? "", x.Units)).ToList(),
            parts.Any(x => x.Frozen), available);
    }

    public static async Task<IResult> SaveAsync(Guid id, BundleLine[] parts, PoliValkoDbContext db,
        TimeProvider time, IAuditLog audit, IStorefrontCache storefront, CancellationToken ct)
    {
        static IResult Error(string message) => TypedResults.Problem(detail: message, statusCode: 400);
        if (parts.Length is 1 or > 20 || parts.Any(x => x is null || string.IsNullOrWhiteSpace(x.Code) || x.Units is < 1 or > 999))
            return Error("Вкажіть від 2 до 20 складових із кількістю від 1 до 999 або очистьте весь склад.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(913702114)", ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.product_stock WHERE product_id = {id} FOR UPDATE", ct);
        var parent = await db.Set<Product>().Include(p => p.Stock).Include(p => p.Price)
            .SingleOrDefaultAsync(p => p.Id == id && !p.IsArchived, ct);
        if (parent is null || !parent.NavkoloId.StartsWith("local:", StringComparison.Ordinal) ||
            parent.Stock.Quantity != 0 || parent.Stock.ReservedQuantity != 0 || (parts.Length > 0 && parent.Price.Amount <= 0))
            return Error("Для набору створіть окрему картку з власною ціною та нульовим залишком.");
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT 1 FROM catalog.bundle_parts WHERE (bundle_id = {id} AND frozen) OR part_id = {id})
                OR EXISTS(SELECT 1 FROM ordering.order_items WHERE product_id = {id}) AS "Value"
            """).SingleAsync(ct))
            return Error("Товар уже використано в замовленні або іншому наборі. Створіть окрему картку.");
        var index = await db.Set<Product>().AsNoTracking().Where(p => !p.IsArchived && !p.IsBundle && p.IsVisible && p.Id != id)
            .Select(p => new { p.Id, p.NavkoloId, p.SourceCode, p.Sku }).ToListAsync(ct);
        var byCode = index.ToLookup(p => ProductIdentifiers.Resolve(p.Id, p.NavkoloId, p.SourceCode, p.Sku, null).Code ?? "",
            StringComparer.OrdinalIgnoreCase);
        var resolved = new Dictionary<Guid, int>();
        foreach (var line in parts)
        {
            var candidates = byCode[line.Code.Trim()].ToArray();
            if (candidates.Length != 1 || !resolved.TryAdd(candidates[0].Id, line.Units))
                return Error($"Перевірте код «{line.Code}». Потрібен унікальний видимий товар без повторів.");
        }
        await db.Database.ExecuteSqlAsync($"DELETE FROM catalog.bundle_parts WHERE bundle_id = {id}", ct);
        foreach (var (part, units) in resolved)
            await db.Database.ExecuteSqlAsync($"INSERT INTO catalog.bundle_parts (bundle_id, part_id, units) VALUES ({id}, {part}, {units})", ct);
        parent.IsBundle = parts.Length != 0;
        if (parent.IsBundle) parent.Stock.AvailabilityMode = ProductAvailabilityModes.WarehouseOnly;
        parent.UpdatedAt = time.GetUtcNow();
        audit.Record("catalog.bundle_saved", "Product", id.ToString(), new { parts });
        await db.SaveChangesAsync(ct);
        var result = await ReadAsync(id, db, ct);
        await tx.CommitAsync(ct);
        await storefront.InvalidateAsync(ConsoleProductQueries.ProductTags, ct);
        return TypedResults.Ok(result);
    }
}
