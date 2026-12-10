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
    private static volatile bool _hasLastCostsTable;
    private static volatile bool _hasPurchaseLinesTable;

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

        // Probe projection tables once; once materialized, avoid per-call regclass round-trips.
        if (!_hasLastCostsTable || !_hasPurchaseLinesTable)
        {
            var flags = await db.Database.SqlQuery<ProjectionTablesRow>($"""
                SELECT (to_regclass('accounting.product_last_costs') IS NOT NULL) AS has_last_costs,
                       (to_regclass('accounting.purchase_lines') IS NOT NULL) AS has_purchase_lines
                """).SingleAsync(ct);
            if (flags.HasLastCosts) _hasLastCostsTable = true;
            if (flags.HasPurchaseLines) _hasPurchaseLinesTable = true;
        }

        var hasLastCostsTable = _hasLastCostsTable;
        var hasPurchaseLinesTable = _hasPurchaseLinesTable;

        var result = new Dictionary<Guid, ProductPurchaseCostInfo>();
        if (hasLastCostsTable)
        {
            var cachedRows = await db.Database.SqlQuery<PurchaseCostRow>($"""
                SELECT lc.product_id,
                       lc.price AS purchase_cost,
                       lc.day AS purchase_date,
                       coalesce(
                           nullif(trim(coalesce(m_nat.title, p_nat.title)), ''),
                           p_ext.title,
                           nullif(trim(d.partner_title), ''),
                           nullif(trim(d.details->'partner'->>'title'), '')
                       ) AS supplier_name
                FROM accounting.product_last_costs lc
                LEFT JOIN accounting.documents d ON d.id = lc.document_id
                LEFT JOIN accounting.partners p_nat ON d.native_partner_id IS NOT NULL AND p_nat.id = d.native_partner_id
                LEFT JOIN accounting.partners m_nat ON m_nat.id = p_nat.merged_into
                LEFT JOIN LATERAL (
                    SELECT nullif(trim(coalesce(m.title, c.title)), '') AS title
                    FROM accounting.partners c
                    LEFT JOIN accounting.partners m ON m.id = c.merged_into
                    WHERE c.source_account = d.source_account
                      AND lower(c.source_id) = lower(d.partner_ref)
                    LIMIT 1
                ) p_ext ON nullif(trim(coalesce(m_nat.title, p_nat.title)), '') IS NULL AND d.partner_ref IS NOT NULL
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

        // Fast indexed lookup via accounting.purchase_lines for rows not materialized in product_last_costs
        // (e.g. legacy/dntrade documents storing quantity + total without explicit unit price, or unpurchased products).
        List<PurchaseCostRow> fallbackRows;
        if (hasPurchaseLinesTable)
        {
            fallbackRows = await db.Database.SqlQuery<PurchaseCostRow>($"""
                WITH target_products AS (
                    SELECT p.id AS product_id,
                           lower(p.id::text) AS product_id_text,
                           lower(trim(p.navkolo_id)) AS navkolo_id_lower,
                           CASE
                               WHEN left(lower(trim(p.navkolo_id)), 13) = 'dntrade-code:'
                                   THEN substring(lower(trim(p.navkolo_id)) from 14)
                               ELSE lower(trim(p.navkolo_id))
                           END AS navkolo_code
                    FROM catalog.products p
                    WHERE p.id = ANY({remainingIds})
                ),
                candidate_lines AS (
                    SELECT tp.product_id,
                           pl.document_id AS doc_id,
                           pl.day AS purchase_date,
                           pl.doc_stamp,
                           pl.position AS line_pos,
                           pl.source_account,
                           pl.native_partner_id,
                           pl.partner_ref,
                           pl.partner_title,
                           pl.raw_partner_title AS details_partner_title,
                           CASE
                               WHEN pl.qty > 0 AND pl.amount > 0 THEN round(pl.amount / pl.qty, 2)
                               WHEN pl.unit_price > 0 THEN round(pl.unit_price, 2)
                           END AS unit_cost
                    FROM target_products tp
                    JOIN accounting.purchase_lines pl
                      ON pl.source_account = 'polivalko-native'
                     AND nullif(pl.product_ref, '') IS NOT NULL
                     AND pl.product_ref = tp.product_id_text
                     AND pl.entity_type = 'invoice'
                     AND pl.kind IN ('in', 'comming')
                     AND pl.doc_status = 'posted'
                     AND pl.uah
                    UNION ALL
                    SELECT tp.product_id,
                           pl.document_id AS doc_id,
                           pl.day AS purchase_date,
                           pl.doc_stamp,
                           pl.position AS line_pos,
                           pl.source_account,
                           pl.native_partner_id,
                           pl.partner_ref,
                           pl.partner_title,
                           pl.raw_partner_title AS details_partner_title,
                           CASE
                               WHEN pl.qty > 0 AND pl.amount > 0 THEN round(pl.amount / pl.qty, 2)
                               WHEN pl.unit_price > 0 THEN round(pl.unit_price, 2)
                           END AS unit_cost
                    FROM target_products tp
                    JOIN accounting.purchase_lines pl
                      ON tp.navkolo_id_lower IS NOT NULL
                     AND pl.source_account = 'valko-dntrade'
                     AND nullif(pl.product_ref, '') IS NOT NULL
                     AND pl.product_ref = tp.navkolo_id_lower
                     AND pl.entity_type = 'invoice'
                     AND pl.kind IN ('in', 'comming')
                     AND pl.loaded = '1'
                     AND pl.uah
                     AND (pl.cost_eligible OR lower(coalesce(pl.doc_status, '')) IN ('active', 'активна', 'активний', 'posted'))
                    UNION ALL
                    SELECT tp.product_id,
                           pl.document_id AS doc_id,
                           pl.day AS purchase_date,
                           pl.doc_stamp,
                           pl.position AS line_pos,
                           pl.source_account,
                           pl.native_partner_id,
                           pl.partner_ref,
                           pl.partner_title,
                           pl.raw_partner_title AS details_partner_title,
                           CASE
                               WHEN pl.qty > 0 AND pl.amount > 0 THEN round(pl.amount / pl.qty, 2)
                               WHEN pl.unit_price > 0 THEN round(pl.unit_price, 2)
                           END AS unit_cost
                    FROM target_products tp
                    JOIN accounting.purchase_lines pl
                      ON nullif(tp.navkolo_code, '') IS NOT NULL
                     AND pl.source_account = 'valko-dntrade'
                     AND nullif(pl.external_code, '') IS NOT NULL
                     AND pl.external_code = tp.navkolo_code
                     AND pl.entity_type = 'invoice'
                     AND pl.kind IN ('in', 'comming')
                     AND pl.loaded = '1'
                     AND pl.uah
                     AND (pl.cost_eligible OR lower(coalesce(pl.doc_status, '')) IN ('active', 'активна', 'активний', 'posted'))
                ),
                latest_per_product AS (
                    SELECT DISTINCT ON (cl.product_id)
                           cl.product_id,
                           cl.unit_cost AS purchase_cost,
                           cl.purchase_date,
                           cl.source_account,
                           cl.native_partner_id,
                           cl.partner_ref,
                           cl.partner_title,
                           cl.details_partner_title
                    FROM candidate_lines cl
                    WHERE cl.unit_cost IS NOT NULL AND cl.unit_cost > 0
                    ORDER BY cl.product_id, cl.purchase_date DESC NULLS LAST, cl.doc_stamp DESC NULLS LAST, cl.doc_id DESC, cl.line_pos DESC
                )
                SELECT lp.product_id,
                       lp.purchase_cost,
                       lp.purchase_date,
                       coalesce(
                           nullif(trim(coalesce(m_nat.title, p_nat.title)), ''),
                           p_ext.title,
                           nullif(trim(lp.partner_title), ''),
                           nullif(trim(lp.details_partner_title), '')
                       ) AS supplier_name
                FROM latest_per_product lp
                LEFT JOIN accounting.partners p_nat ON lp.native_partner_id IS NOT NULL AND p_nat.id = lp.native_partner_id
                LEFT JOIN accounting.partners m_nat ON m_nat.id = p_nat.merged_into
                LEFT JOIN LATERAL (
                    SELECT nullif(trim(coalesce(m.title, c.title)), '') AS title
                    FROM accounting.partners c
                    LEFT JOIN accounting.partners m ON m.id = c.merged_into
                    WHERE c.source_account = lp.source_account
                      AND lower(c.source_id) = lower(lp.partner_ref)
                    LIMIT 1
                ) p_ext ON nullif(trim(coalesce(m_nat.title, p_nat.title)), '') IS NULL AND lp.partner_ref IS NOT NULL
                """).ToListAsync(ct);
        }
        else
        {
            fallbackRows = await db.Database.SqlQuery<PurchaseCostRow>($"""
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
        }

        foreach (var row in fallbackRows)
        {
            result[row.ProductId] = new ProductPurchaseCostInfo(row.ProductId, row.PurchaseCost, row.PurchaseDate, row.SupplierName);
        }

        return result;
    }

    private sealed record ProjectionTablesRow(
        bool HasLastCosts,
        bool HasPurchaseLines);

    private sealed record PurchaseCostRow(
        Guid ProductId,
        decimal PurchaseCost,
        DateOnly? PurchaseDate,
        string? SupplierName);
}
