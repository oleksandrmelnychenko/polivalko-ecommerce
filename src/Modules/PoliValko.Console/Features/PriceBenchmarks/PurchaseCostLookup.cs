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

        // Primary O(1) indexed lookup via accounting.product_last_costs (maintained by trigger on accounting.documents),
        // joined with accounting.documents and accounting.partners to resolve canonical supplier title.
        var hasLastCostsTable = await db.Database.SqlQuery<bool>($"""
            SELECT (to_regclass('accounting.product_last_costs') IS NOT NULL) AS "Value"
            """).SingleAsync(ct);

        var result = new Dictionary<Guid, ProductPurchaseCostInfo>();
        if (hasLastCostsTable)
        {
            var cachedRows = await db.Database.SqlQuery<PurchaseCostRow>($"""
                SELECT lc.product_id,
                       lc.price AS purchase_cost,
                       lc.day AS purchase_date,
                       coalesce(
                           (SELECT nullif(trim(coalesce(m.title, c.title)), '')
                            FROM accounting.partners c
                            LEFT JOIN accounting.partners m ON m.id = c.merged_into
                            WHERE d.native_partner_id IS NOT NULL AND c.id = d.native_partner_id),
                           (SELECT nullif(trim(coalesce(m.title, c.title)), '')
                            FROM accounting.partners c
                            LEFT JOIN accounting.partners m ON m.id = c.merged_into
                            WHERE d.partner_ref IS NOT NULL
                              AND c.source_account = d.source_account
                              AND lower(c.source_id) = lower(d.partner_ref)
                            LIMIT 1),
                           nullif(trim(d.partner_title), ''),
                           nullif(trim(d.details->'partner'->>'title'), '')
                       ) AS supplier_name
                FROM accounting.product_last_costs lc
                LEFT JOIN accounting.documents d ON d.id = lc.document_id
                WHERE lc.product_id = ANY({ids})
                """).ToListAsync(ct);

            foreach (var row in cachedRows)
            {
                result[row.ProductId] = new ProductPurchaseCostInfo(row.ProductId, row.PurchaseCost, row.PurchaseDate, row.SupplierName);
            }
        }

        var remainingIds = ids.Where(id => !result.ContainsKey(id)).ToArray();
        if (remainingIds.Length == 0)
        {
            return result;
        }

        // Fallback to accounting.documents for rows not materialized in product_last_costs
        // (e.g. legacy/dntrade documents storing quantity + total without explicit unit price).
        var fallbackRows = await db.Database.SqlQuery<PurchaseCostRow>($"""
            WITH target_products AS (
                SELECT p.id AS product_id,
                       lower(p.id::text) AS product_id_text,
                       lower(p.navkolo_id) AS navkolo_id_lower
                FROM catalog.products p
                WHERE p.id = ANY({remainingIds})
            ),
            candidate_lines AS (
                SELECT tp.product_id,
                       d.id AS doc_id,
                       d.day AS purchase_date,
                       d.details->>'date' AS doc_stamp,
                       item.ordinality AS line_pos,
                       d.source_account,
                       d.native_partner_id,
                       d.partner_ref,
                       d.partner_title,
                       d.details->'partner'->>'title' AS details_partner_title,
                       CASE
                           WHEN accounting.stock_number(item.val->>'quantity') > 0
                            AND accounting.stock_number(item.val->>'total') > 0
                               THEN round(accounting.stock_number(item.val->>'total') / accounting.stock_number(item.val->>'quantity'), 2)
                           WHEN accounting.stock_number(item.val->>'price') > 0
                               THEN round(accounting.stock_number(item.val->>'price'), 2)
                       END AS unit_cost
                FROM accounting.documents d
                CROSS JOIN LATERAL jsonb_array_elements(
                    CASE WHEN jsonb_typeof(d.details->'products') = 'array'
                         THEN d.details->'products'
                         ELSE '[]'::jsonb
                    END
                ) WITH ORDINALITY AS item(val, ordinality)
                JOIN target_products tp ON (
                    (d.source_account = 'polivalko-native' AND lower(coalesce(item.val->'product'->>'id', '')) = tp.product_id_text)
                    OR (d.source_account = 'valko-dntrade' AND (
                        (nullif(trim(item.val->'product'->>'id'), '') IS NOT NULL AND lower(trim(item.val->'product'->>'id')) = tp.navkolo_id_lower)
                        OR (nullif(trim(item.val->'product'->>'code'), '') IS NOT NULL AND ('dntrade-code:' || lower(trim(item.val->'product'->>'code'))) = tp.navkolo_id_lower)
                        OR (nullif(trim(item.val->'product'->>'code'), '') IS NOT NULL AND lower(trim(item.val->'product'->>'code')) = tp.navkolo_id_lower)
                    ))
                )
                WHERE d.entity_type = 'invoice'
                  AND d.kind IN ('in', 'comming')
                  AND (
                      (d.source_account = 'polivalko-native' AND d.status = 'posted')
                      OR (
                          d.source_account = 'valko-dntrade'
                          AND lower(coalesce(d.status, '')) IN ('active', 'активна', 'активний', 'posted')
                          AND coalesce(lower(d.details->>'status'), 'active') IN ('active', 'активна', 'активний', 'posted')
                          AND coalesce(lower(d.details->>'type'), 'in') IN ('in', 'comming', '2')
                          AND coalesce(d.details->>'load', '1') = '1'
                      )
                  )
                  AND lower(coalesce(d.currency, 'uah')) IN ('uah', '980', '')
                  AND coalesce(lower(d.details->>'currency_iso'), 'uah') IN ('uah', '980', '')
            ),
            latest_per_product AS (
                SELECT DISTINCT ON (cl.product_id)
                       cl.product_id,
                       cl.unit_cost AS purchase_cost,
                       cl.purchase_date,
                       coalesce(
                           (SELECT nullif(trim(coalesce(m.title, c.title)), '')
                            FROM accounting.partners c
                            LEFT JOIN accounting.partners m ON m.id = c.merged_into
                            WHERE c.id = cl.native_partner_id),
                           (SELECT nullif(trim(coalesce(m.title, c.title)), '')
                            FROM accounting.partners c
                            LEFT JOIN accounting.partners m ON m.id = c.merged_into
                            WHERE c.source_account = cl.source_account
                              AND lower(c.source_id) = lower(cl.partner_ref)
                            LIMIT 1),
                           nullif(trim(cl.partner_title), ''),
                           nullif(trim(cl.details_partner_title), '')
                       ) AS supplier_name
                FROM candidate_lines cl
                WHERE cl.unit_cost IS NOT NULL AND cl.unit_cost > 0
                ORDER BY cl.product_id, cl.purchase_date DESC NULLS LAST, cl.doc_stamp DESC NULLS LAST, cl.doc_id DESC, cl.line_pos DESC
            )
            SELECT product_id, purchase_cost, purchase_date, supplier_name
            FROM latest_per_product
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
