using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Console.Features.Accounting;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Console.Features.Pos;

public static partial class PosEndpoints
{
    // A size in a named product query must not match a digit inside a longer code.
    // Leave standalone code searches and partial SKU matching to the scanner rules.
    private static string[] WholeNumberTerms(string query, string[] tokens) =>
        query.Contains(' ') && tokens.Any(t => t.Any(char.IsLetter))
            ? tokens.Where(t => t.Length > 0 && t.All(char.IsAsciiDigit)).ToArray()
            : [];

    private static async Task<IResult> LookupAsync(
        PoliValkoDbContext db,
        ICatalogWarehouseSource warehouseSource,
        string? q,
        Guid? storeId = null,
        Guid? orgId = null,
        CancellationToken ct = default)
    {
        if (q is { Length: > 160 }) return Results.BadRequest(new { title = "Запит задовгий (до 160 символів)." });
        var term = q?.Trim() ?? "";
        if (term.Length == 0) return Results.Ok(new List<PosLookupItemDto>());

        var defaultWh = await warehouseSource.GetDefaultWarehouseAsync(ct);
        var effectiveStoreId = storeId ?? defaultWh?.StoreId;
        var defaultOrgId = defaultWh?.OrgId;
        var parsed = PosSearchParser.Parse(term);
        if (parsed.CleanedLower.Length == 0) return Results.Ok(new List<PosLookupItemDto>());

        var lower = parsed.CleanedLower;
        var layoutAlt = parsed.LayoutAltLower ?? string.Empty;
        var compactCode = parsed.CompactCode;
        var altCompactCode = parsed.AltCompactCode ?? string.Empty;
        var homoglyphCompact = parsed.HomoglyphCompactCode;
        var homoglyphFrom = PosSearchParser.HomoglyphFrom;
        var homoglyphTo = PosSearchParser.HomoglyphTo;
        var normFrom = PosSearchParser.NormalizeFrom;
        var normTo = PosSearchParser.NormalizeTo;
        var barcodeCandidates = parsed.BarcodeCandidates;
        var tokens = parsed.Tokens;
        var wholeNumbers = WholeNumberTerms(lower, tokens);
        var numericTokens = tokens.Where(static t => t.Any(char.IsAsciiDigit)).ToArray();
        var altTokens = parsed.AltTokens;
        var translitTokens = parsed.TranslitTokens ?? [];
        var homoglyphTokens = parsed.HomoglyphTokens;
        var hasTokens = tokens.Length > 0;
        var hasAltTokens = altTokens.Length > 0;
        var hasTranslitTokens = translitTokens.Length > 0;
        var hasHomoglyphTokens = homoglyphTokens.Length > 0;
        var fuzzyTerm = parsed.FuzzyTerm;
        var altFuzzyTerm = parsed.AltFuzzyTerm ?? string.Empty;
        var fuzzyThreshold = lower.Length >= 4 ? 0.42f : 0.55f;
        var needsTextSearch = hasTokens || hasAltTokens || hasTranslitTokens || hasHomoglyphTokens;
        var needsTitleText = fuzzyTerm.Length > 0 || altFuzzyTerm.Length > 0;
        var needsCatPaths = needsTextSearch || needsTitleText;

        List<LookupSqlRow> rows;
        if (parsed.IsBarcodeOnlyIntent)
        {
            // Collect all owners before choosing a unique match, including supplier articles.
            rows = await db.Database.SqlQuery<LookupSqlRow>($"""
                WITH exact_candidates AS MATERIALIZED (
                    SELECT a.product_id AS id, true AS exact_barcode, false AS exact_sku
                    FROM catalog.product_attributes a
                    JOIN catalog.products p ON p.id = a.product_id
                    WHERE (lower(btrim(a.name)) <> 'артикул dntrade' OR p.sku = p.source_code OR p.navkolo_id = 'dntrade-code:' || p.sku)
                      AND lower(btrim(a.name)) IN (
                              'штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc',
                              'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku'
                          )
                      AND (replace(lower(btrim(a.value)), ' ', '') = ANY({barcodeCandidates})
                           OR ({compactCode} <> '' AND lower(btrim(a.name)) = ANY({SearchBarcodeParser.CodeAttributeNames})
                               AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode}))
                    UNION ALL
                    SELECT so.product_id, false, true
                    FROM accounting.supplier_offers so
                    WHERE nullif(btrim(so.supplier_sku), '') IS NOT NULL
                      AND (replace(lower(btrim(so.supplier_sku)), ' ', '') = ANY({barcodeCandidates})
                           OR ({compactCode} <> '' AND regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode}))
                    UNION ALL
                    SELECT p.id, false, true
                    FROM catalog.products p
                    WHERE NOT p.is_archived
                      AND ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                    UNION ALL
                    SELECT p.id, false, true
                    FROM catalog.products p
                    WHERE NOT p.is_archived
                      AND ({altCompactCode} <> '' AND {altCompactCode} <> {compactCode}
                           AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                    UNION ALL
                    SELECT p.id, false, true
                    FROM catalog.products p
                    WHERE NOT p.is_archived AND {lower} <> ''
                      AND (lower(p.source_code) = {lower} OR p.navkolo_id = 'dntrade-code:' || {lower})
                ),
                grouped AS (
                    SELECT ec.id, bool_or(ec.exact_barcode) AS exact_barcode, bool_or(ec.exact_sku) AS exact_sku
                    FROM exact_candidates ec
                    GROUP BY ec.id
                ),
                top15 AS MATERIALIZED (
                    SELECT p.id, coalesce(nullif(btrim(p.display_name), ''), p.name) AS name, p.sku, g.exact_barcode, g.exact_sku
                    FROM grouped g
                    JOIN catalog.products p ON p.id = g.id AND NOT p.is_archived
                    ORDER BY g.exact_barcode DESC, g.exact_sku DESC, lower(coalesce(nullif(btrim(p.display_name), ''), p.name)) ASC, p.id ASC
                    LIMIT 15
                ),
                numbered AS (
                    SELECT t.*, row_number() OVER () AS rn
                    FROM top15 t
                )
                SELECT
                    t.id,
                    t.name,
                    t.sku,
                    (SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = t.id
                       AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                     ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                    coalesce((SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = t.id
                       AND lower(btrim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
                     ORDER BY a.sort_order, a.id LIMIT 1), 'шт') AS unit,
                    coalesce(pp.amount, 0) AS price,
                    GREATEST(0::numeric, COALESCE(
                        ss.org_avail,
                        ss.linked_avail,
                        ss.default_avail,
                        ss.max_avail,
                        CASE WHEN ps.warehouse_store_id IS NULL THEN coalesce(ps.quantity, 0) - coalesce(ps.reserved_quantity, 0) ELSE 0 END,
                        0
                    )) AS stock,
                    (SELECT img.url FROM catalog.product_images img
                     WHERE img.product_id = t.id
                     ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                    true AS exact_match
                FROM numbered t
                LEFT JOIN catalog.product_prices pp ON pp.product_id = t.id
                LEFT JOIN catalog.product_stock ps ON ps.product_id = t.id
                LEFT JOIN LATERAL (
                    SELECT
                        max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                            FILTER (WHERE {orgId}::uuid IS NOT NULL AND w.org_id = {orgId}::uuid AND w.quantity > 0) AS org_avail,
                        max(w.quantity - coalesce(ps.reserved_quantity, 0))
                            FILTER (WHERE ps.warehouse_store_id = {effectiveStoreId}::uuid AND ps.warehouse_org_id = w.org_id) AS linked_avail,
                        max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                            FILTER (WHERE {defaultOrgId}::uuid IS NOT NULL AND w.org_id = {defaultOrgId}::uuid) AS default_avail,
                        max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END) AS max_avail
                    FROM accounting.warehouse_stock w
                    WHERE {effectiveStoreId}::uuid IS NOT NULL
                      AND w.store_id = {effectiveStoreId}::uuid
                      AND w.product_id = t.id
                ) ss ON true
                ORDER BY t.rn
                """).ToListAsync(ct);

            if (rows.Count == 0)
            {
                // A truncated legacy label cannot confirm a mistyped GTIN.
                var validScan = barcodeCandidates.Any(code => SearchBarcodeParser.IsValidGtinChecksum(code));
                rows = await db.Database.SqlQuery<LookupSqlRow>($"""
                WITH prepared AS (
                    SELECT
                        p.id,
                        coalesce(nullif(btrim(p.display_name), ''), p.name) AS name,
                        p.sku,
                        regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                        EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = p.id
                              AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                              AND (
                                  replace(lower(btrim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                  OR (length(replace(btrim(a.value), ' ', '')) = 15
                                      AND left(replace(lower(btrim(a.value)), ' ', ''), 13) = ANY({barcodeCandidates}))
                                  OR (length(replace(btrim(a.value), ' ', '')) = 15
                                      AND length(btrim(p.sku)) BETWEEN 3 AND 6
                                      AND left(replace(lower(btrim(a.value)), ' ', ''), length(btrim(p.sku))) = lower(btrim(p.sku))
                                      AND EXISTS (
                                          SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                          WHERE length(bc) >= 12
                                            AND substr(replace(lower(btrim(a.value)), ' ', ''), length(btrim(p.sku)) + 1) = left(bc, 15 - length(btrim(p.sku)))
                                      ))
                              )
                        ) AS exact_barcode,
                        (
                            lower(btrim(p.sku)) = ANY({barcodeCandidates})
                            OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                            OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                            OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                            OR ({lower} <> '' AND lower(coalesce(p.source_code, '')) = {lower})
                            OR lower(p.navkolo_id) = 'dntrade-code:' || {lower}
                            OR ({compactCode} <> '' AND regexp_replace(lower(coalesce(p.navkolo_id, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                            OR EXISTS (
                                SELECT 1 FROM catalog.product_attributes a
                                WHERE a.product_id = p.id
                                  AND lower(btrim(a.name)) IN ('артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
                                  AND (lower(btrim(a.name)) <> 'артикул dntrade' OR p.sku = p.source_code OR p.navkolo_id = 'dntrade-code:' || p.sku)
                                  AND (
                                      replace(lower(btrim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                      OR ({compactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                      OR ({altCompactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                      OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                  )
                            )
                            OR EXISTS (
                                SELECT 1 FROM accounting.supplier_offers so
                                WHERE so.product_id = p.id
                                  AND nullif(btrim(so.supplier_sku), '') IS NOT NULL
                                  AND (
                                      replace(lower(btrim(so.supplier_sku)), ' ', '') = ANY({barcodeCandidates})
                                      OR ({compactCode} <> '' AND regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                      OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                  )
                            )
                        ) AS exact_sku
                    FROM catalog.products p
                    WHERE NOT p.is_archived
                ),
                scored AS (
                    SELECT
                        pr.id,
                        pr.name,
                        pr.sku,
                        pr.exact_barcode,
                        pr.exact_sku,
                        (
                            ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.sku_compact, {compactCode}) > 0)
                            OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.sku_compact, {altCompactCode}) > 0)
                            OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                            OR EXISTS (
                                SELECT 1 FROM catalog.product_attributes a
                                WHERE a.product_id = pr.id
                                  AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc', 'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
                                  AND (
                                      EXISTS (
                                          SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                          WHERE length(bc) >= 3 AND strpos(replace(lower(a.value), ' ', ''), bc) > 0
                                      )
                                      OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                                  )
                            )
                            OR EXISTS (
                                SELECT 1 FROM accounting.supplier_offers so
                                WHERE so.product_id = pr.id
                                  AND nullif(btrim(so.supplier_sku), '') IS NOT NULL
                                  AND (
                                      EXISTS (
                                          SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                          WHERE length(bc) >= 3 AND strpos(replace(lower(so.supplier_sku), ' ', ''), bc) > 0
                                      )
                                      OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                                  )
                            )
                        ) AS code_partial_match
                    FROM prepared pr
                ),
                top15 AS MATERIALIZED (
                    SELECT s.id, s.name, s.sku, s.exact_barcode, s.exact_sku
                    FROM scored s
                    WHERE s.exact_barcode OR s.exact_sku OR s.code_partial_match
                    ORDER BY
                        s.exact_barcode DESC,
                        s.exact_sku DESC,
                        (strpos(translate(lower(s.name), {normFrom}, {normTo}), {lower}) = 1 OR ({layoutAlt} <> '' AND strpos(translate(lower(s.name), {normFrom}, {normTo}), {layoutAlt}) = 1)) DESC,
                        s.code_partial_match DESC,
                        lower(s.name) ASC,
                        s.id ASC
                    LIMIT 15
                ),
                numbered AS (
                    SELECT t.*, row_number() OVER () AS rn
                    FROM top15 t
                )
                SELECT
                    t.id,
                    t.name,
                    t.sku,
                    (SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = t.id
                       AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                     ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                    coalesce((SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = t.id
                       AND lower(btrim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
                     ORDER BY a.sort_order, a.id LIMIT 1), 'шт') AS unit,
                    coalesce(pp.amount, 0) AS price,
                    GREATEST(0::numeric, COALESCE(
                        ss.org_avail,
                        ss.linked_avail,
                        ss.default_avail,
                        ss.max_avail,
                        CASE WHEN ps.warehouse_store_id IS NULL THEN coalesce(ps.quantity, 0) - coalesce(ps.reserved_quantity, 0) ELSE 0 END,
                        0
                    )) AS stock,
                    (SELECT img.url FROM catalog.product_images img
                     WHERE img.product_id = t.id
                     ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                    (({validScan} AND t.exact_barcode) OR t.exact_sku) AS exact_match
                FROM numbered t
                LEFT JOIN catalog.product_prices pp ON pp.product_id = t.id
                LEFT JOIN catalog.product_stock ps ON ps.product_id = t.id
                LEFT JOIN LATERAL (
                    SELECT
                        max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                            FILTER (WHERE {orgId}::uuid IS NOT NULL AND w.org_id = {orgId}::uuid AND w.quantity > 0) AS org_avail,
                        max(w.quantity - coalesce(ps.reserved_quantity, 0))
                            FILTER (WHERE ps.warehouse_store_id = {effectiveStoreId}::uuid AND ps.warehouse_org_id = w.org_id) AS linked_avail,
                        max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                            FILTER (WHERE {defaultOrgId}::uuid IS NOT NULL AND w.org_id = {defaultOrgId}::uuid) AS default_avail,
                        max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END) AS max_avail
                    FROM accounting.warehouse_stock w
                    WHERE {effectiveStoreId}::uuid IS NOT NULL
                      AND w.store_id = {effectiveStoreId}::uuid
                      AND w.product_id = t.id
                ) ss ON true
                ORDER BY t.rn
                """).ToListAsync(ct);
            }
        }
        else
        {
            rows = await db.Database.SqlQuery<LookupSqlRow>($"""
                WITH RECURSIVE cat_paths AS (
                    SELECT c.id, c.name::text AS full_path, ARRAY[c.id] AS visited
                    FROM catalog.categories c
                    WHERE {needsCatPaths} AND c.parent_id IS NULL
                    UNION ALL
                    SELECT c.id, (cp.full_path || ' ' || c.name)::text, cp.visited || c.id
                    FROM catalog.categories c
                    JOIN cat_paths cp ON c.parent_id = cp.id
                    WHERE NOT (c.id = ANY(cp.visited))
                ),
                prepared AS MATERIALIZED (
                    SELECT
                        p.id,
                        coalesce(nullif(btrim(p.display_name), ''), p.name) AS name,
                        p.sku,
                        regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                        EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = p.id
                              AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                              AND (
                                  replace(lower(btrim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                  OR (length(replace(btrim(a.value), ' ', '')) = 15
                                      AND left(replace(lower(btrim(a.value)), ' ', ''), 13) = ANY({barcodeCandidates}))
                                  OR (length(replace(btrim(a.value), ' ', '')) = 15
                                      AND length(btrim(p.sku)) BETWEEN 3 AND 6
                                      AND left(replace(lower(btrim(a.value)), ' ', ''), length(btrim(p.sku))) = lower(btrim(p.sku))
                                      AND EXISTS (
                                          SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                          WHERE length(bc) >= 12
                                            AND substr(replace(lower(btrim(a.value)), ' ', ''), length(btrim(p.sku)) + 1) = left(bc, 15 - length(btrim(p.sku)))
                                      ))
                              )
                        ) AS exact_barcode,
                        (
                            lower(btrim(p.sku)) = ANY({barcodeCandidates})
                            OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                            OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                            OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                            OR ({lower} <> '' AND lower(coalesce(p.source_code, '')) = {lower})
                            OR lower(p.navkolo_id) = 'dntrade-code:' || {lower}
                            OR ({compactCode} <> '' AND regexp_replace(lower(coalesce(p.navkolo_id, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                            OR EXISTS (
                                SELECT 1 FROM catalog.product_attributes a
                                WHERE a.product_id = p.id
                                  AND lower(btrim(a.name)) IN ('артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
                                  AND (lower(btrim(a.name)) <> 'артикул dntrade' OR p.sku = p.source_code OR p.navkolo_id = 'dntrade-code:' || p.sku)
                                  AND (
                                      replace(lower(btrim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                      OR ({compactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                      OR ({altCompactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                      OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                  )
                            )
                            OR EXISTS (
                                SELECT 1 FROM accounting.supplier_offers so
                                WHERE so.product_id = p.id
                                  AND nullif(btrim(so.supplier_sku), '') IS NOT NULL
                                  AND (
                                      replace(lower(btrim(so.supplier_sku)), ' ', '') = ANY({barcodeCandidates})
                                      OR ({compactCode} <> '' AND regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                      OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                  )
                            )
                        ) AS exact_sku,
                        CASE WHEN {needsTextSearch} THEN translate(lower(concat_ws(' ',
                            p.name,
                            coalesce(p.display_name, ''),
                            p.sku,
                            coalesce(p.source_code, ''),
                            coalesce(p.navkolo_id, ''),
                            coalesce(p.slug, ''),
                            coalesce(p.brand, ''),
                            coalesce(p.variant_group, ''),
                            coalesce(p.variant_label, ''),
                            coalesce(cp.full_path, cat.name, ''),
                            coalesce((SELECT string_agg(a.value, ' ') FROM catalog.product_attributes a
                                      WHERE a.product_id = p.id
                                        AND (lower(btrim(a.name)) = ANY({SearchBarcodeParser.BarcodeAttributeNames})
                                          OR lower(btrim(a.name)) = ANY({SearchBarcodeParser.CodeAttributeNames}))), ''),
                            coalesce((SELECT string_agg(coalesce(so.supplier_sku, '') || ' ' || coalesce(so.supplier_name, ''), ' ') FROM accounting.supplier_offers so WHERE so.product_id = p.id), '')
                        )), {normFrom}, {normTo}) ELSE '' END AS search_text,
                        CASE WHEN {needsTitleText} THEN translate(lower(concat_ws(' ',
                            p.name,
                            coalesce(p.display_name, ''),
                            coalesce(p.brand, ''),
                            coalesce(cp.full_path, cat.name, '')
                        )), {normFrom}, {normTo}) ELSE '' END AS title_text
                    FROM catalog.products p
                    LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                    LEFT JOIN cat_paths cp ON cp.id = p.category_id
                    WHERE NOT p.is_archived
                ),
                scored AS MATERIALIZED (
                    SELECT
                        pr.id,
                        pr.name,
                        pr.sku,
                        pr.exact_barcode,
                        pr.exact_sku,
                        ({hasTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({tokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        )) AS all_tokens_match,
                        ({hasAltTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({altTokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        )) AS alt_tokens_match,
                        ({hasTranslitTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({translitTokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        )) AS translit_tokens_match,
                        ({hasHomoglyphTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({homoglyphTokens}) AS tok
                            WHERE strpos(translate(pr.search_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0
                        )) AS homoglyph_tokens_match,
                        (
                            ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.sku_compact, {compactCode}) > 0)
                            OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.sku_compact, {altCompactCode}) > 0)
                            OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                            OR EXISTS (
                                SELECT 1 FROM catalog.product_attributes a
                                WHERE a.product_id = pr.id
                                  AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc', 'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
                                  AND (
                                      EXISTS (
                                          SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                          WHERE length(bc) >= 3 AND strpos(replace(lower(a.value), ' ', ''), bc) > 0
                                      )
                                      OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                                  )
                            )
                            OR EXISTS (
                                SELECT 1 FROM accounting.supplier_offers so
                                WHERE so.product_id = pr.id
                                  AND nullif(btrim(so.supplier_sku), '') IS NOT NULL
                                  AND (
                                      EXISTS (
                                          SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                          WHERE length(bc) >= 3 AND strpos(replace(lower(so.supplier_sku), ' ', ''), bc) > 0
                                      )
                                      OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                                  )
                            )
                        ) AS code_partial_match,
                        CASE WHEN NOT {needsTitleText} OR pr.exact_barcode OR pr.exact_sku THEN 0::real
                        WHEN EXISTS (SELECT 1 FROM unnest({numericTokens}) AS num WHERE strpos(pr.search_text, num) = 0) THEN 0::real
                        ELSE GREATEST(
                            CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.title_text) ELSE 0::real END,
                            CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.title_text) ELSE 0::real END
                        ) END AS fuzzy_score
                    FROM prepared pr
                    WHERE (pr.exact_barcode OR pr.exact_sku OR NOT EXISTS (
                        SELECT 1 FROM unnest({wholeNumbers}) AS num
                        WHERE pr.title_text !~ ('(^|[^0-9])' || num || '([^0-9]|$)')
                          AND pr.search_text !~ ('(^|[^[:alnum:]])' || num || '([^[:alnum:]]|$)')
                    ))
                ),
                top15 AS MATERIALIZED (
                    SELECT s.id, s.name, s.sku, s.exact_barcode, s.exact_sku
                    FROM scored s
                    WHERE s.exact_barcode
                       OR s.exact_sku
                       OR s.all_tokens_match
                       OR s.alt_tokens_match
                       OR s.translit_tokens_match
                       OR s.homoglyph_tokens_match
                       OR s.code_partial_match
                       OR (s.fuzzy_score >= {fuzzyThreshold} AND NOT EXISTS (
                           SELECT 1 FROM scored direct WHERE direct.all_tokens_match OR direct.exact_barcode OR direct.exact_sku
                       ))
                    ORDER BY
                        s.exact_barcode DESC,
                        s.exact_sku DESC,
                        (strpos(translate(lower(s.name), {normFrom}, {normTo}), {lower}) = 1 OR ({layoutAlt} <> '' AND strpos(translate(lower(s.name), {normFrom}, {normTo}), {layoutAlt}) = 1)) DESC,
                        s.all_tokens_match DESC,
                        s.alt_tokens_match DESC,
                        s.translit_tokens_match DESC,
                        s.homoglyph_tokens_match DESC,
                        s.code_partial_match DESC,
                        s.fuzzy_score DESC,
                        lower(s.name) ASC,
                        s.id ASC
                    LIMIT 15
                ),
                numbered AS (
                    SELECT t.*, row_number() OVER () AS rn
                    FROM top15 t
                )
                SELECT
                    t.id,
                    t.name,
                    t.sku,
                    (SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = t.id
                       AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                     ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                    coalesce((SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = t.id
                       AND lower(btrim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
                     ORDER BY a.sort_order, a.id LIMIT 1), 'шт') AS unit,
                    coalesce(pp.amount, 0) AS price,
                    GREATEST(0::numeric, COALESCE(
                        ss.org_avail,
                        ss.linked_avail,
                        ss.default_avail,
                        ss.max_avail,
                        CASE WHEN ps.warehouse_store_id IS NULL THEN coalesce(ps.quantity, 0) - coalesce(ps.reserved_quantity, 0) ELSE 0 END,
                        0
                    )) AS stock,
                    (SELECT img.url FROM catalog.product_images img
                     WHERE img.product_id = t.id
                     ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                    (t.exact_barcode OR t.exact_sku) AS exact_match
                FROM numbered t
                LEFT JOIN catalog.product_prices pp ON pp.product_id = t.id
                LEFT JOIN catalog.product_stock ps ON ps.product_id = t.id
                LEFT JOIN LATERAL (
                    SELECT
                        max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                            FILTER (WHERE {orgId}::uuid IS NOT NULL AND w.org_id = {orgId}::uuid AND w.quantity > 0) AS org_avail,
                        max(w.quantity - coalesce(ps.reserved_quantity, 0))
                            FILTER (WHERE ps.warehouse_store_id = {effectiveStoreId}::uuid AND ps.warehouse_org_id = w.org_id) AS linked_avail,
                        max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                            FILTER (WHERE {defaultOrgId}::uuid IS NOT NULL AND w.org_id = {defaultOrgId}::uuid) AS default_avail,
                        max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END) AS max_avail
                    FROM accounting.warehouse_stock w
                    WHERE {effectiveStoreId}::uuid IS NOT NULL
                      AND w.store_id = {effectiveStoreId}::uuid
                      AND w.product_id = t.id
                ) ss ON true
                ORDER BY t.rn
                """).ToListAsync(ct);
        }

        return Results.Ok(rows.Select(r => new PosLookupItemDto(
            r.Id,
            r.Name,
            r.Sku,
            r.Barcode,
            r.Unit,
            r.Price,
            r.Stock,
            r.ImageUrl,
            r.ExactMatch)).ToList());
    }

    private sealed record CategorySqlRow(
        Guid Id,
        Guid? ParentId,
        string Name,
        string Slug,
        int SortOrder,
        string? ImageUrl,
        int DirectProductCount);

    private sealed record CatalogSqlRow(
        Guid Id,
        string Name,
        string Sku,
        string? Barcode,
        string Unit,
        decimal Price,
        decimal Stock,
        string? ImageUrl,
        bool ExactMatch,
        int TotalCount);

    private static async Task<IResult> CategoriesAsync(
        PoliValkoDbContext db,
        string? q = null,
        CancellationToken ct = default)
    {
        var rows = await db.Database.SqlQuery<CategorySqlRow>($"""
            SELECT c.id,
                   c.parent_id,
                   c.name,
                   c.slug,
                   c.sort_order,
                   c.image_url,
                   count(p.id)::int AS direct_product_count
            FROM catalog.categories c
            LEFT JOIN catalog.products p ON p.category_id = c.id AND NOT p.is_archived
            GROUP BY c.id, c.parent_id, c.name, c.slug, c.sort_order, c.image_url
            ORDER BY c.sort_order, c.name, c.id
            """).ToListAsync(ct);

        var childrenByParent = rows
            .Where(r => r.ParentId.HasValue)
            .GroupBy(r => r.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        var rowById = rows.ToDictionary(r => r.Id);
        var totals = new Dictionary<Guid, int>(rows.Count);

        int ComputeTotal(Guid id, HashSet<Guid> stack)
        {
            if (totals.TryGetValue(id, out var cached)) return cached;
            if (!stack.Add(id)) return 0;
            var total = rowById.TryGetValue(id, out var row) ? row.DirectProductCount : 0;
            if (childrenByParent.TryGetValue(id, out var children))
            {
                foreach (var child in children)
                {
                    total += ComputeTotal(child.Id, stack);
                }
            }
            stack.Remove(id);
            totals[id] = total;
            return total;
        }

        foreach (var r in rows)
            ComputeTotal(r.Id, []);

        var result = rows
            .Select(r => new PosCategoryDto(
                r.Id,
                r.ParentId,
                r.Name,
                r.Slug,
                r.SortOrder,
                r.ImageUrl,
                r.DirectProductCount,
                totals.GetValueOrDefault(r.Id)))
            .Where(c => c.TotalProductCount > 0)
            .ToList();

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            string BuildAncestors(Guid id)
            {
                var names = new List<string>();
                var visited = new HashSet<Guid>();
                var cur = rowById.GetValueOrDefault(id)?.ParentId;
                while (cur is { } pid && visited.Add(pid) && rowById.TryGetValue(pid, out var parent))
                {
                    names.Add(parent.Name);
                    cur = parent.ParentId;
                }

                return string.Join(' ', names);
            }

            var docs = result.Select(c => new SearchDocumentInput<Guid>(
                Key: c.Id,
                SortTitle: c.Name,
                Slug: c.Slug,
                Fields:
                [
                    new SearchFieldInput(SearchFieldKind.DisplayName, c.Name),
                    new SearchFieldInput(SearchFieldKind.Slug, c.Slug),
                    new SearchFieldInput(SearchFieldKind.CategoryAncestors, BuildAncestors(c.Id)),
                ])).ToList();

            var searchRes = AnalyticalSearchScorer.Search(
                docs,
                term,
                new SearchQueryOptions(MaxTokens: 6, EnableBarcodeParsing: false));
            var keepIds = new HashSet<Guid>();
            foreach (var hit in searchRes.Hits)
            {
                var cur = (Guid?)hit.Key;
                while (cur is { } cid && keepIds.Add(cid))
                {
                    cur = rowById.GetValueOrDefault(cid)?.ParentId;
                }
            }

            result = result.Where(c => keepIds.Contains(c.Id)).ToList();
        }

        return Results.Ok(result);
    }

    private static async Task<IResult> CatalogAsync(
        PoliValkoDbContext db,
        ICatalogWarehouseSource warehouseSource,
        Guid? categoryId = null,
        string? q = null,
        Guid? storeId = null,
        Guid? orgId = null,
        bool inStockOnly = false,
        int page = 1,
        int pageSize = 36,
        string? sort = null,
        CancellationToken ct = default)
    {
        if (q is { Length: > 160 }) return Results.BadRequest(new { title = "Запит задовгий (до 160 символів)." });
        if (page is < 1 or > 10_000) return Results.BadRequest(new { title = "Некоректний номер сторінки." });
        if (pageSize is < 1 or > 100) return Results.BadRequest(new { title = "Некоректний розмір сторінки." });

        var hasExplicitSort = !string.IsNullOrWhiteSpace(sort);
        var normalizedSort = hasExplicitSort ? sort!.Trim().ToLowerInvariant() : "default";
        if (normalizedSort is not ("default" or "relevance" or "name_asc" or "name_desc" or "sku_asc" or "sku_desc" or "price_asc" or "price_desc" or "stock_desc" or "stock_asc"))
        {
            return ValidationError("sort", "Допустимі значення: relevance, name_asc, name_desc, sku_asc, sku_desc, price_asc, price_desc, stock_desc, stock_asc.");
        }

        var defaultWh = await warehouseSource.GetDefaultWarehouseAsync(ct);
        var effectiveStoreId = storeId ?? defaultWh?.StoreId;
        var defaultOrgId = defaultWh?.OrgId;
        var parsed = PosSearchParser.Parse(q);
        var lower = parsed.CleanedLower;
        var hasTerm = lower.Length > 0;
        var layoutAlt = parsed.LayoutAltLower ?? string.Empty;
        var compactCode = parsed.CompactCode;
        var altCompactCode = parsed.AltCompactCode ?? string.Empty;
        var homoglyphCompact = parsed.HomoglyphCompactCode;
        var homoglyphFrom = PosSearchParser.HomoglyphFrom;
        var homoglyphTo = PosSearchParser.HomoglyphTo;
        var normFrom = PosSearchParser.NormalizeFrom;
        var normTo = PosSearchParser.NormalizeTo;
        var barcodeCandidates = parsed.BarcodeCandidates;
        var tokens = parsed.Tokens;
        var wholeNumbers = WholeNumberTerms(lower, tokens);
        var numericTokens = tokens.Where(static t => t.Any(char.IsAsciiDigit)).ToArray();
        var altTokens = parsed.AltTokens;
        var translitTokens = parsed.TranslitTokens ?? [];
        var homoglyphTokens = parsed.HomoglyphTokens;
        var hasTokens = tokens.Length > 0;
        var hasAltTokens = altTokens.Length > 0;
        var hasTranslitTokens = translitTokens.Length > 0;
        var hasHomoglyphTokens = homoglyphTokens.Length > 0;
        var fuzzyTerm = parsed.FuzzyTerm;
        var altFuzzyTerm = parsed.AltFuzzyTerm ?? string.Empty;
        var fuzzyThreshold = lower.Length >= 4 ? 0.42f : 0.55f;
        var useRelevance = hasTerm && normalizedSort is "default" or "relevance";
        var sortKey = normalizedSort == "relevance" ? "default" : normalizedSort;
        var offset = (page - 1) * pageSize;
        var needsTextSearch = hasTerm && (hasTokens || hasAltTokens || hasTranslitTokens || hasHomoglyphTokens);
        var needsTitleText = hasTerm && (fuzzyTerm.Length > 0 || altFuzzyTerm.Length > 0);
        var needsCatPaths = needsTextSearch || needsTitleText;

        Task<List<CatalogSqlRow>> QueryPageAsync(int take, int skip) =>
            !hasTerm
                ? db.Database.SqlQuery<CatalogSqlRow>($"""
                    WITH RECURSIVE selected_cats AS (
                        SELECT id, ARRAY[id] AS visited FROM catalog.categories WHERE {categoryId}::uuid IS NOT NULL AND id = {categoryId}::uuid
                        UNION ALL
                        SELECT c.id, sc.visited || c.id FROM catalog.categories c JOIN selected_cats sc ON c.parent_id = sc.id WHERE NOT (c.id = ANY(sc.visited))
                    ),
                    store_stock AS (
                        SELECT
                            w.product_id,
                            max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                                FILTER (WHERE {orgId}::uuid IS NOT NULL AND w.org_id = {orgId}::uuid AND w.quantity > 0) AS org_avail,
                            max(w.quantity - coalesce(ps.reserved_quantity, 0))
                                FILTER (WHERE ps.warehouse_store_id = {effectiveStoreId}::uuid AND ps.warehouse_org_id = w.org_id) AS linked_avail,
                            max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                                FILTER (WHERE {defaultOrgId}::uuid IS NOT NULL AND w.org_id = {defaultOrgId}::uuid) AS default_avail,
                            max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END) AS max_avail
                        FROM accounting.warehouse_stock w
                        LEFT JOIN catalog.product_stock ps ON ps.product_id = w.product_id
                        WHERE {effectiveStoreId}::uuid IS NOT NULL
                          AND w.store_id = {effectiveStoreId}::uuid
                        GROUP BY w.product_id
                    ),
                    base AS (
                        SELECT
                            p.id,
                            coalesce(nullif(btrim(p.display_name), ''), p.name) AS name,
                            p.sku,
                            coalesce(pp.amount, 0) AS price,
                            GREATEST(0::numeric, COALESCE(
                                ss.org_avail,
                                ss.linked_avail,
                                ss.default_avail,
                                ss.max_avail,
                                CASE WHEN ps.warehouse_store_id IS NULL THEN coalesce(ps.quantity, 0) - coalesce(ps.reserved_quantity, 0) ELSE 0 END,
                                0
                            )) AS stock
                        FROM catalog.products p
                        LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                        LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                        LEFT JOIN store_stock ss ON ss.product_id = p.id
                        WHERE NOT p.is_archived
                          AND ({categoryId}::uuid IS NULL OR p.category_id IN (SELECT id FROM selected_cats))
                    ),
                    filtered AS (
                        SELECT b.id, b.name, b.sku, b.price, b.stock
                        FROM base b
                        WHERE NOT {inStockOnly} OR b.stock > 0
                    ),
                    paged AS MATERIALIZED (
                        SELECT
                            f.id,
                            f.name,
                            f.sku,
                            f.price,
                            f.stock,
                            count(*) OVER()::int AS total_count
                        FROM filtered f
                        ORDER BY
                            CASE WHEN {sortKey} = 'default' THEN (CASE WHEN f.stock > 0 THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {sortKey} = 'name_asc' THEN lower(f.name) END ASC,
                            CASE WHEN {sortKey} = 'name_desc' THEN lower(f.name) END DESC,
                            CASE WHEN {sortKey} = 'sku_asc' THEN lower(f.sku) END ASC,
                            CASE WHEN {sortKey} = 'sku_desc' THEN lower(f.sku) END DESC,
                            CASE WHEN {sortKey} = 'price_asc' THEN f.price END ASC,
                            CASE WHEN {sortKey} = 'price_desc' THEN f.price END DESC,
                            CASE WHEN {sortKey} = 'stock_desc' THEN f.stock END DESC,
                            CASE WHEN {sortKey} = 'stock_asc' THEN f.stock END ASC,
                            lower(f.name) ASC,
                            f.id ASC
                        LIMIT {take} OFFSET {skip}
                    ),
                    numbered AS (
                        SELECT pg.*, row_number() OVER () AS rn
                        FROM paged pg
                    )
                    SELECT
                        pg.id,
                        pg.name,
                        pg.sku,
                        (SELECT a.value FROM catalog.product_attributes a
                         WHERE a.product_id = pg.id
                           AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                         ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                        coalesce((SELECT a.value FROM catalog.product_attributes a
                         WHERE a.product_id = pg.id
                           AND lower(btrim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
                         ORDER BY a.sort_order, a.id LIMIT 1), 'шт') AS unit,
                        pg.price,
                        pg.stock,
                        (SELECT img.url FROM catalog.product_images img
                         WHERE img.product_id = pg.id
                         ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                        false AS exact_match,
                        pg.total_count
                    FROM numbered pg
                    ORDER BY pg.rn
                    """).ToListAsync(ct)
                : db.Database.SqlQuery<CatalogSqlRow>($"""
                    WITH RECURSIVE selected_cats AS (
                        SELECT id, ARRAY[id] AS visited FROM catalog.categories WHERE {categoryId}::uuid IS NOT NULL AND id = {categoryId}::uuid
                        UNION ALL
                        SELECT c.id, sc.visited || c.id FROM catalog.categories c JOIN selected_cats sc ON c.parent_id = sc.id WHERE NOT (c.id = ANY(sc.visited))
                    ),
                    cat_paths AS (
                        SELECT c.id, c.name::text AS full_path, ARRAY[c.id] AS visited
                        FROM catalog.categories c
                        WHERE {needsCatPaths} AND c.parent_id IS NULL
                        UNION ALL
                        SELECT c.id, (cp.full_path || ' ' || c.name)::text, cp.visited || c.id
                        FROM catalog.categories c
                        JOIN cat_paths cp ON c.parent_id = cp.id
                        WHERE NOT (c.id = ANY(cp.visited))
                    ),
                    store_stock AS (
                        SELECT
                            w.product_id,
                            max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                                FILTER (WHERE {orgId}::uuid IS NOT NULL AND w.org_id = {orgId}::uuid AND w.quantity > 0) AS org_avail,
                            max(w.quantity - coalesce(ps.reserved_quantity, 0))
                                FILTER (WHERE ps.warehouse_store_id = {effectiveStoreId}::uuid AND ps.warehouse_org_id = w.org_id) AS linked_avail,
                            max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                                FILTER (WHERE {defaultOrgId}::uuid IS NOT NULL AND w.org_id = {defaultOrgId}::uuid) AS default_avail,
                            max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END) AS max_avail
                        FROM accounting.warehouse_stock w
                        LEFT JOIN catalog.product_stock ps ON ps.product_id = w.product_id
                        WHERE {effectiveStoreId}::uuid IS NOT NULL
                          AND w.store_id = {effectiveStoreId}::uuid
                        GROUP BY w.product_id
                    ),
                    prepared AS MATERIALIZED (
                        SELECT
                            p.id,
                            coalesce(nullif(btrim(p.display_name), ''), p.name) AS name,
                            p.sku,
                            regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                            coalesce(pp.amount, 0) AS price,
                            EXISTS (
                                SELECT 1 FROM catalog.product_attributes a
                                WHERE a.product_id = p.id
                                  AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                                  AND (
                                      replace(lower(btrim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                      OR (length(replace(btrim(a.value), ' ', '')) = 15
                                          AND left(replace(lower(btrim(a.value)), ' ', ''), 13) = ANY({barcodeCandidates}))
                                      OR (length(replace(btrim(a.value), ' ', '')) = 15
                                          AND length(btrim(p.sku)) BETWEEN 3 AND 6
                                          AND left(replace(lower(btrim(a.value)), ' ', ''), length(btrim(p.sku))) = lower(btrim(p.sku))
                                          AND EXISTS (
                                              SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                              WHERE length(bc) >= 12
                                                AND substr(replace(lower(btrim(a.value)), ' ', ''), length(btrim(p.sku)) + 1) = left(bc, 15 - length(btrim(p.sku)))
                                          ))
                                  )
                            ) AS exact_barcode,
                            (
                                lower(btrim(p.sku)) = ANY({barcodeCandidates})
                                OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                OR ({lower} <> '' AND lower(coalesce(p.source_code, '')) = {lower})
                                OR lower(p.navkolo_id) = 'dntrade-code:' || {lower}
                                OR ({compactCode} <> '' AND regexp_replace(lower(coalesce(p.navkolo_id, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                OR EXISTS (
                                    SELECT 1 FROM catalog.product_attributes a
                                    WHERE a.product_id = p.id
                                      AND lower(btrim(a.name)) IN ('артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
                                      AND (lower(btrim(a.name)) <> 'артикул dntrade' OR p.sku = p.source_code OR p.navkolo_id = 'dntrade-code:' || p.sku)
                                      AND (
                                          replace(lower(btrim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                          OR ({compactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                          OR ({altCompactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                          OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                      )
                                )
                                OR EXISTS (
                                    SELECT 1 FROM accounting.supplier_offers so
                                    WHERE so.product_id = p.id
                                      AND nullif(btrim(so.supplier_sku), '') IS NOT NULL
                                      AND (
                                          replace(lower(btrim(so.supplier_sku)), ' ', '') = ANY({barcodeCandidates})
                                          OR ({compactCode} <> '' AND regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                          OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                      )
                                )
                            ) AS exact_sku,
                            CASE WHEN {needsTextSearch} THEN translate(lower(concat_ws(' ',
                                p.name,
                                coalesce(p.display_name, ''),
                                p.sku,
                                coalesce(p.source_code, ''),
                                coalesce(p.navkolo_id, ''),
                                coalesce(p.slug, ''),
                                coalesce(p.brand, ''),
                                coalesce(p.variant_group, ''),
                                coalesce(p.variant_label, ''),
                                coalesce(cp.full_path, cat.name, ''),
                                coalesce((SELECT string_agg(a.value, ' ') FROM catalog.product_attributes a
                                          WHERE a.product_id = p.id
                                            AND (lower(btrim(a.name)) = ANY({SearchBarcodeParser.BarcodeAttributeNames})
                                              OR lower(btrim(a.name)) = ANY({SearchBarcodeParser.CodeAttributeNames}))), ''),
                                coalesce((SELECT string_agg(coalesce(so.supplier_sku, '') || ' ' || coalesce(so.supplier_name, ''), ' ') FROM accounting.supplier_offers so WHERE so.product_id = p.id), '')
                            )), {normFrom}, {normTo}) ELSE '' END AS search_text,
                            CASE WHEN {needsTitleText} THEN translate(lower(concat_ws(' ',
                                p.name,
                                coalesce(p.display_name, ''),
                                coalesce(p.brand, ''),
                                coalesce(cp.full_path, cat.name, '')
                            )), {normFrom}, {normTo}) ELSE '' END AS title_text,
                            GREATEST(0::numeric, COALESCE(
                                ss.org_avail,
                                ss.linked_avail,
                                ss.default_avail,
                                ss.max_avail,
                                CASE WHEN ps.warehouse_store_id IS NULL THEN coalesce(ps.quantity, 0) - coalesce(ps.reserved_quantity, 0) ELSE 0 END,
                                0
                            )) AS stock
                        FROM catalog.products p
                        LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                        LEFT JOIN cat_paths cp ON cp.id = p.category_id
                        LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                        LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                        LEFT JOIN store_stock ss ON ss.product_id = p.id
                        WHERE NOT p.is_archived
                          AND ({categoryId}::uuid IS NULL OR p.category_id IN (SELECT id FROM selected_cats))
                    ),
                    scored AS MATERIALIZED (
                        SELECT
                            pr.id,
                            pr.name,
                            pr.sku,
                            pr.price,
                            pr.stock,
                            pr.exact_barcode,
                            pr.exact_sku,
                            ({needsTitleText} AND {hasTokens} AND NOT EXISTS (
                                SELECT 1 FROM unnest({tokens}) AS tok
                                WHERE CASE WHEN tok ~ '^[0-9]+$'
                                    THEN pr.title_text !~ ('(^|[^0-9])' || tok || '([^0-9]|$)')
                                    ELSE strpos(pr.title_text, tok) = 0 END
                            )) AS title_match,
                            CASE WHEN {hasTokens} THEN NOT EXISTS (
                                SELECT 1 FROM unnest({tokens}) AS tok
                                WHERE strpos(pr.search_text, tok) = 0
                            ) ELSE false END AS all_tokens_match,
                            CASE WHEN {hasAltTokens} THEN NOT EXISTS (
                                SELECT 1 FROM unnest({altTokens}) AS tok
                                WHERE strpos(pr.search_text, tok) = 0
                            ) ELSE false END AS alt_tokens_match,
                            CASE WHEN {hasTranslitTokens} THEN NOT EXISTS (
                                SELECT 1 FROM unnest({translitTokens}) AS tok
                                WHERE strpos(pr.search_text, tok) = 0
                            ) ELSE false END AS translit_tokens_match,
                            CASE WHEN {hasHomoglyphTokens} THEN NOT EXISTS (
                                SELECT 1 FROM unnest({homoglyphTokens}) AS tok
                                WHERE strpos(translate(pr.search_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0
                            ) ELSE false END AS homoglyph_tokens_match,
                            (
                                ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.sku_compact, {compactCode}) > 0)
                                OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.sku_compact, {altCompactCode}) > 0)
                                OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                                OR EXISTS (
                                    SELECT 1 FROM catalog.product_attributes a
                                    WHERE a.product_id = pr.id
                                      AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc', 'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
                                      AND (
                                          EXISTS (
                                              SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                              WHERE length(bc) >= 3 AND strpos(replace(lower(a.value), ' ', ''), bc) > 0
                                          )
                                          OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                                      )
                                )
                                OR EXISTS (
                                    SELECT 1 FROM accounting.supplier_offers so
                                    WHERE so.product_id = pr.id
                                      AND nullif(btrim(so.supplier_sku), '') IS NOT NULL
                                      AND (
                                          EXISTS (
                                              SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                              WHERE length(bc) >= 3 AND strpos(replace(lower(so.supplier_sku), ' ', ''), bc) > 0
                                          )
                                          OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                                      )
                                )
                            ) AS code_partial_match,
                            CASE WHEN NOT {needsTitleText} OR pr.exact_barcode OR pr.exact_sku THEN 0::real
                            WHEN EXISTS (SELECT 1 FROM unnest({numericTokens}) AS num WHERE strpos(pr.search_text, num) = 0) THEN 0::real
                            ELSE GREATEST(
                                CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.title_text) ELSE 0::real END,
                                CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.title_text) ELSE 0::real END
                            ) END AS fuzzy_score
                        FROM prepared pr
                        WHERE (NOT {inStockOnly} OR pr.stock > 0)
                            AND (pr.exact_barcode OR pr.exact_sku OR NOT EXISTS (
                                SELECT 1 FROM unnest({wholeNumbers}) AS num
                                WHERE pr.title_text !~ ('(^|[^0-9])' || num || '([^0-9]|$)')
                                  AND pr.search_text !~ ('(^|[^[:alnum:]])' || num || '([^[:alnum:]]|$)')
                            ))
                    ),
                    filtered AS (
                        SELECT * FROM scored s
                        WHERE s.exact_barcode
                           OR s.exact_sku
                           OR s.all_tokens_match
                           OR s.alt_tokens_match
                           OR s.translit_tokens_match
                           OR s.homoglyph_tokens_match
                           OR s.code_partial_match
                           OR (s.fuzzy_score >= {fuzzyThreshold} AND NOT EXISTS (
                               SELECT 1 FROM scored direct WHERE direct.title_match OR direct.exact_barcode OR direct.exact_sku
                           ))
                    ),
                    paged AS MATERIALIZED (
                        SELECT
                            f.id,
                            f.name,
                            f.sku,
                            f.price,
                            f.stock,
                            (f.exact_barcode OR f.exact_sku) AS exact_match,
                            count(*) OVER()::int AS total_count
                        FROM filtered f
                        ORDER BY
                            CASE WHEN {useRelevance} THEN (CASE WHEN f.exact_barcode THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {useRelevance} THEN (CASE WHEN f.exact_sku THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {useRelevance} THEN (CASE WHEN f.title_match THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {useRelevance} THEN (CASE WHEN strpos(translate(lower(f.name), {normFrom}, {normTo}), {lower}) = 1 OR ({layoutAlt} <> '' AND strpos(translate(lower(f.name), {normFrom}, {normTo}), {layoutAlt}) = 1) THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {useRelevance} THEN (CASE WHEN f.all_tokens_match THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {useRelevance} THEN (CASE WHEN f.alt_tokens_match THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {useRelevance} THEN (CASE WHEN f.translit_tokens_match THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {useRelevance} THEN (CASE WHEN f.homoglyph_tokens_match THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {useRelevance} THEN (CASE WHEN f.code_partial_match THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {useRelevance} THEN f.fuzzy_score END DESC,
                            CASE WHEN {sortKey} = 'default' THEN (CASE WHEN f.stock > 0 THEN 0 ELSE 1 END) END ASC,
                            CASE WHEN {sortKey} = 'name_asc' THEN lower(f.name) END ASC,
                            CASE WHEN {sortKey} = 'name_desc' THEN lower(f.name) END DESC,
                            CASE WHEN {sortKey} = 'sku_asc' THEN lower(f.sku) END ASC,
                            CASE WHEN {sortKey} = 'sku_desc' THEN lower(f.sku) END DESC,
                            CASE WHEN {sortKey} = 'price_asc' THEN f.price END ASC,
                            CASE WHEN {sortKey} = 'price_desc' THEN f.price END DESC,
                            CASE WHEN {sortKey} = 'stock_desc' THEN f.stock END DESC,
                            CASE WHEN {sortKey} = 'stock_asc' THEN f.stock END ASC,
                            lower(f.name) ASC,
                            f.id ASC
                        LIMIT {take} OFFSET {skip}
                    ),
                    numbered AS (
                        SELECT pg.*, row_number() OVER () AS rn
                        FROM paged pg
                    )
                    SELECT
                        pg.id,
                        pg.name,
                        pg.sku,
                        (SELECT a.value FROM catalog.product_attributes a
                         WHERE a.product_id = pg.id
                           AND lower(btrim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                         ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                        coalesce((SELECT a.value FROM catalog.product_attributes a
                         WHERE a.product_id = pg.id
                           AND lower(btrim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
                         ORDER BY a.sort_order, a.id LIMIT 1), 'шт') AS unit,
                        pg.price,
                        pg.stock,
                        (SELECT img.url FROM catalog.product_images img
                         WHERE img.product_id = pg.id
                         ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                        pg.exact_match,
                        pg.total_count
                    FROM numbered pg
                    ORDER BY pg.rn
                    """).ToListAsync(ct);

        // Compilation of the many text predicates can cost more than the search itself.
        // Scope the planner setting to this read so pooled connections keep their defaults.
        await using var searchTransaction = hasTerm ? await db.Database.BeginTransactionAsync(ct) : null;
        if (searchTransaction is not null)
        {
            await db.Database.ExecuteSqlRawAsync("SET LOCAL jit = off", ct);
        }

        var rows = await QueryPageAsync(pageSize, offset);
        int total;
        if (rows.Count > 0)
        {
            total = rows[0].TotalCount;
        }
        else if (page > 1)
        {
            var probe = await QueryPageAsync(1, 0);
            total = probe.Count > 0 ? probe[0].TotalCount : 0;
        }
        else
        {
            total = 0;
        }

        if (searchTransaction is not null) await searchTransaction.CommitAsync(ct);

        var items = rows.Select(r => new PosLookupItemDto(
            r.Id,
            r.Name,
            r.Sku,
            r.Barcode,
            r.Unit,
            r.Price,
            r.Stock,
            r.ImageUrl,
            r.ExactMatch)).ToList();

        return Results.Ok(new PosCatalogPageDto(items, total, page, pageSize));
    }

    private sealed record BarcodeOwnerRow(Guid ProductId, string Name, string Sku);

    private static async Task<IResult> BindBarcodeAsync(
        Guid productId,
        BindPosBarcodeRequest req,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var raw = (req.Barcode ?? string.Empty).Trim();
        if (raw.Length is < 4 or > 64 || raw.Any(char.IsControl) || raw.Contains(' '))
        {
            return ValidationError("barcode", "Штрихкод має містити від 4 до 64 символів без пробілів.");
        }

        var parsed = PosSearchParser.Parse(raw);
        var barcode = parsed.IsBarcodeOnlyIntent && parsed.BarcodeCandidates.Length > 0
            ? parsed.BarcodeCandidates[0]
            : raw;
        var barcodeLower = barcode.ToLowerInvariant();
        var candidates = parsed.BarcodeCandidates.Length > 0 ? parsed.BarcodeCandidates : [barcodeLower];

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var lockKey = $"pos.barcode:{barcodeLower}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);

        var targetExists = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value"
            FROM catalog.products
            WHERE id = {productId} AND NOT is_archived
            """).AnyAsync(ct);
        if (!targetExists)
        {
            return Results.NotFound(new { title = "Товар не знайдено або він в архіві." });
        }

        var owners = await db.Database.SqlQuery<BarcodeOwnerRow>($"""
            SELECT DISTINCT p.id AS product_id, coalesce(nullif(p.display_name, ''), p.name) AS name, p.sku
            FROM catalog.product_attributes a
            JOIN catalog.products p ON p.id = a.product_id
            WHERE NOT p.is_archived
              AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'upc')
              AND replace(lower(trim(a.value)), ' ', '') = ANY({candidates})
            LIMIT 2
            """).ToListAsync(ct);

        var otherOwner = owners.FirstOrDefault(o => o.ProductId != productId);
        if (otherOwner is not null)
        {
            return Conflict($"Штрихкод «{barcode}» уже прив’язано до товару «{otherOwner.Name}» (артикул {otherOwner.Sku}).");
        }

        if (owners.Any(o => o.ProductId == productId))
        {
            await tx.CommitAsync(ct);
            return Results.Ok(new BindPosBarcodeResultDto(productId, barcode, AlreadyPresent: true));
        }

        var minSortOrder = await db.Database.SqlQuery<int>($"""
            SELECT coalesce(min(sort_order), 1)::int AS "Value"
            FROM catalog.product_attributes
            WHERE product_id = {productId}
            """).SingleAsync(ct);

        var attrId = Guid.CreateVersion7();
        var nextSortOrder = minSortOrder <= 0 ? minSortOrder - 1 : 0;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO catalog.product_attributes (id, product_id, name, value, sort_order)
            VALUES ({attrId}, {productId}, 'Штрихкод', {barcode}, {nextSortOrder})
            """, ct);

        audit.Record("pos.barcode_bound", "Product", productId.ToString(), new { barcode });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(new BindPosBarcodeResultDto(productId, barcode, AlreadyPresent: false));
    }
}
