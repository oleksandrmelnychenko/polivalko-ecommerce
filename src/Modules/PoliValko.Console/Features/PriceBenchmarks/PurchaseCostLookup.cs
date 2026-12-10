using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Console.Features.PriceBenchmarks;

internal sealed record ProductPurchaseCostInfo(
    Guid ProductId,
    decimal PurchaseCost,
    DateOnly? PurchaseDate,
    string? SupplierName);

internal static class PurchaseCostLookup
{
    public static async Task<IReadOnlyDictionary<Guid, ProductPurchaseCostInfo>> GetLatestPurchaseCostsAsync(
        PoliValkoDbContext db,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct = default)
    {
        var ids = productIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, ProductPurchaseCostInfo>();
        }

        var result = new Dictionary<Guid, ProductPurchaseCostInfo>();
        var cachedRows = await db.Database.SqlQuery<PurchaseCostRow>($"""
            SELECT lc.product_id,
                   lc.price AS purchase_cost,
                   lc.day AS purchase_date,
                   coalesce(
                       nullif(trim(dr.partner_title), ''),
                       nullif(trim(doc.details->'partner'->>'title'), '')
                   ) AS supplier_name
            FROM accounting.product_last_costs lc
            LEFT JOIN accounting.document_register dr ON dr.id = lc.document_id
            LEFT JOIN accounting.documents doc ON doc.id = lc.document_id
            WHERE lc.product_id = ANY({ids})
            """).ToListAsync(ct);

        foreach (var row in cachedRows)
        {
            result[row.ProductId] = new ProductPurchaseCostInfo(row.ProductId, row.PurchaseCost, row.PurchaseDate, row.SupplierName);
        }

        var remainingIds = ids.Where(id => !result.ContainsKey(id)).ToArray();
        if (remainingIds.Length == 0)
        {
            return result;
        }

        // Fast indexed fallback via accounting.purchase_lines_unified for products not in product_last_costs
        // (e.g. documents storing quantity + total without explicit unit price, or uncosted lines).
        var fallbackRows = await db.Database.SqlQuery<PurchaseCostRow>($"""
            SELECT DISTINCT ON (pl.product_id)
                   pl.product_id,
                   pl.effective_unit_cost AS purchase_cost,
                   pl.day AS purchase_date,
                   pl.supplier_name
            FROM accounting.purchase_lines_unified pl
            WHERE pl.product_id = ANY({remainingIds})
              AND pl.entity_type = 'invoice'
              AND pl.kind IN ('in', 'comming')
              AND pl.is_posted
              AND pl.uah
              AND pl.effective_unit_cost IS NOT NULL
              AND pl.effective_unit_cost > 0
            ORDER BY pl.product_id, pl.day DESC NULLS LAST, pl.doc_stamp DESC NULLS LAST, pl.document_id DESC, pl.position DESC
            """).ToListAsync(ct);

        foreach (var row in fallbackRows)
        {
            result[row.ProductId] = new ProductPurchaseCostInfo(row.ProductId, row.PurchaseCost, row.PurchaseDate, row.SupplierName);
        }

        return result;
    }

    private sealed record PurchaseCostRow(
        Guid ProductId,
        decimal PurchaseCost,
        DateOnly? PurchaseDate,
        string? SupplierName);
}
