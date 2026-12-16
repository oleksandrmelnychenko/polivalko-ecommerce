using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Infrastructure.Sync;

// Live feeds identify a product by UUID, older DNTrade imports by code.
// SKU is not unique. Only use it to bridge formats when the source lacks the other key.
public sealed class ProductImportExclusions
{
    private sealed record Entry(string NavkoloId, string Sku);
    private readonly HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> legacySkus = new(StringComparer.Ordinal);
    private readonly HashSet<string> liveSkus = new(StringComparer.Ordinal);

    public static async Task<ProductImportExclusions> LoadAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        await LockAsync(db, ct);
        var rows = await db.Database.SqlQuery<Entry>($"SELECT navkolo_id, sku FROM catalog.import_exclusions").ToListAsync(ct);
        var result = new ProductImportExclusions();
        foreach (var row in rows)
        {
            result.ids.Add(row.NavkoloId);
            if (row.NavkoloId.StartsWith("dntrade-code:", StringComparison.Ordinal))
                result.legacySkus.Add(row.Sku);
            else if (!row.NavkoloId.StartsWith("local:", StringComparison.Ordinal))
                result.liveSkus.Add(row.Sku);
        }
        // A nightly DNTrade row can carry only the former local code, without a Navkolo UUID.
        var retiredCodes = await db.Database.SqlQuery<string>($"""
            SELECT m.old_code AS "Value" FROM catalog.product_merges m
            WHERE m.old_code IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM catalog.products p WHERE NOT p.is_archived
                AND (lower(p.source_code) = lower(m.old_code) OR lower(p.navkolo_id) = 'dntrade-code:' || lower(m.old_code)))
            """).ToListAsync(ct);
        foreach (var code in retiredCodes) result.ids.Add("dntrade-code:" + code);
        return result;
    }

    public static Task LockAsync(PoliValkoDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"navkolo.inventory-sync"}, 0))", ct);

    public bool Contains(string? id, string? code = null, string? sku = null, bool nightly = false)
    {
        if (id != null && ids.Contains(id.Trim())) return true;
        if (!string.IsNullOrWhiteSpace(code) && ids.Contains("dntrade-code:" + code.Trim())) return true;
        if (string.IsNullOrWhiteSpace(sku)) return false;
        return nightly
            ? string.IsNullOrWhiteSpace(id) && liveSkus.Contains(sku.Trim())
            : string.IsNullOrWhiteSpace(code) && legacySkus.Contains(sku.Trim());
    }
}
