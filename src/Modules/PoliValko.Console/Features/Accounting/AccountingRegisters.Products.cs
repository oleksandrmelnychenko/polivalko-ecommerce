using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Console.Features.Accounting;

public static partial class AccountingRegisters
{
    private static async Task<IResult> Products(PoliValkoDbContext db, string? search = null, string? q = null,
        string? ids = null, Guid? orgId = null, Guid? storeId = null, int? limit = null, CancellationToken ct = default)
    {
        var barcodeAttrNames = SearchBarcodeParser.BarcodeAttributeNames;
        var codeAttrNames = SearchBarcodeParser.CodeAttributeNames;
        var barcodeAndCodeAttrNames = AccountingSearch.BarcodeAndCodeAttributeNames;
        var unitAttrNames = AccountingSearch.UnitAttributeNames;

        if (!string.IsNullOrWhiteSpace(ids))
        {
            var tokens = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0) return Results.Ok(new List<AccountingProductLookupDto>());
            if (tokens.Length > 250) return Invalid();
            var parsedIds = new HashSet<Guid>(tokens.Length);
            foreach (var token in tokens)
            {
                if (!Guid.TryParse(token, out var parsed)) return Invalid();
                parsedIds.Add(parsed);
            }

            var idArray = parsedIds.ToArray();
            var byIds = await db.Database.SqlQuery<AccountingProductLookupDto>($"""
                SELECT
                    p.id,
                    coalesce(nullif(p.display_name, ''), p.name) AS name,
                    p.sku,
                    (SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = p.id
                       AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                     ORDER BY a.sort_order, a.id
                     LIMIT 1) AS barcode,
                    coalesce((SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = p.id
                       AND lower(trim(a.name)) = ANY({unitAttrNames})
                     ORDER BY a.sort_order, a.id
                     LIMIT 1), 'шт') AS unit,
                    pp.amount AS retail_price,
                    lc.price AS last_purchase_price,
                    false AS exact_match,
                    CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN coalesce(ws.quantity, 0) END AS warehouse_stock,
                    CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN
                        CASE WHEN ps.warehouse_org_id = {orgId}::uuid AND ps.warehouse_store_id = {storeId}::uuid THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END
                    END AS reserved_stock
                FROM catalog.products p
                LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                LEFT JOIN accounting.product_last_costs lc ON lc.product_id = p.id
                LEFT JOIN accounting.warehouse_stock ws ON ws.org_id = {orgId}::uuid AND ws.store_id = {storeId}::uuid AND ws.product_id = p.id
                LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                WHERE p.id = ANY({idArray})
                ORDER BY coalesce(nullif(p.display_name, ''), p.name), p.id
                """).ToListAsync(ct);
            return Results.Ok(byIds);
        }

        var term = AccountingSearch.NullIfBlank(search) ?? AccountingSearch.NullIfBlank(q);
        if (term is { Length: > 160 }) return Invalid();
        if (term is null) return Results.Ok(new List<AccountingProductLookupDto>());

        var maxRows = AccountingSearch.ClampPageSize(limit, defaultSize: 25, maxSize: 100);
        var query = AccountingSearch.Build(term, enableBarcodeParsing: true);
        if (!query.HasQuery) return Results.Ok(new List<AccountingProductLookupDto>());

        var lower = query.Lower;
        var layoutAlt = query.LayoutAlt;
        var compactCode = query.CompactCode;
        var altCompactCode = query.AltCompactCode;
        var homoglyphCompact = query.HomoglyphCompactCode;
        var normFrom = SqlSearch.NormalizeFrom;
        var normTo = SqlSearch.NormalizeTo;
        var homoglyphFrom = SqlSearch.HomoglyphFrom;
        var homoglyphTo = SqlSearch.HomoglyphTo;
        var barcodeCandidates = query.BarcodeCandidates;
        var searchTokens = query.Tokens;
        var rawTokens = query.RawTokens;
        var altTokens = query.AltTokens;
        var homoglyphTokens = query.HomoglyphTokens;
        var translitTokens = query.TranslitTokens;
        var hasTokens = query.HasTokens;
        var hasRawTokens = query.HasRawTokens;
        var hasAltTokens = query.HasAltTokens;
        var hasHomoglyphTokens = query.HasHomoglyphTokens;
        var hasTranslitTokens = query.HasTranslitTokens;
        var hasFallbackLiteral = query.HasFallbackLiteral;
        var needsPrimaryText = hasTokens || hasRawTokens;
        var needsSearchText = hasTokens || hasRawTokens || hasAltTokens || hasHomoglyphTokens || hasTranslitTokens || hasFallbackLiteral;

        var rows = await db.Database.SqlQuery<AccountingProductLookupDto>($"""
            WITH RECURSIVE cat_path AS (
                SELECT c.id, c.name::text AS path_text, 0 AS depth
                FROM catalog.categories c
                WHERE {needsSearchText} AND c.parent_id IS NULL
                UNION ALL
                SELECT c.id, cp.path_text || ' ' || c.name, cp.depth + 1
                FROM catalog.categories c
                JOIN cat_path cp ON cp.id = c.parent_id
                WHERE cp.depth < 16
            ),
            prepared AS (
                SELECT
                    p.id,
                    coalesce(nullif(p.display_name, ''), p.name) AS name,
                    translate(lower(coalesce(nullif(p.display_name, ''), p.name)), {normFrom}, {normTo}) AS name_norm,
                    p.sku,
                    lower(btrim(p.sku)) AS sku_lower,
                    lower(coalesce(nullif(p.source_code, ''), CASE WHEN p.navkolo_id LIKE 'dntrade-code:%' THEN substr(p.navkolo_id, 14) END, '')) AS internal_code,
                    regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                    EXISTS (
                        SELECT 1 FROM catalog.product_attributes a
                        WHERE a.product_id = p.id
                          AND lower(btrim(a.name)) = ANY({barcodeAttrNames})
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
                        lower(btrim(p.sku)) = {lower}
                        OR lower(btrim(p.sku)) = ANY({barcodeCandidates})
                        OR lower(btrim(coalesce(p.source_code, ''))) = {lower}
                        OR lower(btrim(p.navkolo_id)) = {lower}
                        OR lower(btrim(p.navkolo_id)) = 'dntrade-code:' || {lower}
                        OR lower(p.slug) = {lower}
                        OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                        OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                        OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                        OR EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = p.id
                              AND lower(btrim(a.name)) = ANY({codeAttrNames})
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
                                  OR ({altCompactCode} <> '' AND regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                  OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                              )
                        )
                    ) AS exact_sku,
                    CASE WHEN {needsPrimaryText} THEN translate(lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.brand, ''),
                        coalesce(cp.path_text, cat.name, ''),
                        coalesce(p.variant_group, ''),
                        coalesce(p.variant_label, '')
                    )), {normFrom}, {normTo}) ELSE '' END AS primary_text,
                    CASE WHEN {needsSearchText} THEN translate(lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.brand, ''),
                        coalesce(cp.path_text, cat.name, ''),
                        p.source_code,
                        p.navkolo_id,
                        p.slug,
                        coalesce(p.variant_group, ''),
                        coalesce(p.variant_label, ''),
                        coalesce((SELECT string_agg(a.name || ' ' || a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = p.id), ''),
                        coalesce((SELECT string_agg(l.name, ' ') FROM catalog.product_label_links pl JOIN catalog.product_labels l ON l.id = pl.label_id WHERE pl.product_id = p.id), ''),
                        coalesce((SELECT string_agg(coalesce(so.supplier_sku, '') || ' ' || coalesce(so.supplier_name, ''), ' ') FROM accounting.supplier_offers so WHERE so.product_id = p.id), '')
                    )), {normFrom}, {normTo}) ELSE '' END AS search_text
                FROM catalog.products p
                LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                LEFT JOIN cat_path cp ON cp.id = p.category_id
                WHERE NOT p.is_archived
            ),
            scored AS (
                SELECT
                    pr.*,
                    (
                        strpos(pr.sku_lower, {lower}) = 1
                        OR strpos(pr.name_norm, {lower}) = 1
                        OR ({layoutAlt} <> '' AND strpos(pr.name_norm, {layoutAlt}) = 1)
                    ) AS prefix_match,
                    (
                        ({hasTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({searchTokens}) AS tok
                            WHERE strpos(pr.primary_text, tok) = 0
                        ))
                        OR ({hasRawTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({rawTokens}) AS tok
                            WHERE strpos(pr.primary_text, tok) = 0
                        ))
                    ) AS primary_tokens_match,
                    (
                        ({hasTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({searchTokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        ))
                        OR ({hasRawTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({rawTokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        ))
                        OR ({hasFallbackLiteral} AND strpos(pr.search_text, {lower}) > 0)
                    ) AS all_tokens_match,
                    ({hasAltTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({altTokens}) AS tok
                        WHERE strpos(pr.search_text, tok) = 0
                    )) AS alt_tokens_match,
                    ({hasHomoglyphTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({homoglyphTokens}) AS tok
                        WHERE strpos(translate(pr.search_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0
                    )) AS homoglyph_tokens_match,
                    ({hasTranslitTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({translitTokens}) AS tok
                        WHERE strpos(pr.search_text, tok) = 0
                    )) AS translit_tokens_match,
                    (
                        ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.sku_compact, {compactCode}) > 0)
                        OR (length({lower}) >= 2 AND strpos(pr.internal_code, {lower}) = 1)
                        OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.sku_compact, {altCompactCode}) > 0)
                        OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                        OR EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = pr.id
                              AND lower(trim(a.name)) = ANY({barcodeAndCodeAttrNames})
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
                              AND nullif(trim(so.supplier_sku), '') IS NOT NULL
                              AND (
                                  ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {compactCode}) > 0)
                                  OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 3 AND strpos(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {altCompactCode}) > 0)
                                  OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                              )
                        )
                    ) AS code_partial_match
                FROM prepared pr
            ),
            matched AS (
                SELECT s.id, s.name, s.sku, s.exact_barcode, s.exact_sku, s.prefix_match,
                       s.primary_tokens_match, s.all_tokens_match, s.alt_tokens_match,
                       s.homoglyph_tokens_match, s.translit_tokens_match, s.code_partial_match
                FROM scored s
                WHERE s.exact_barcode
                   OR s.exact_sku
                   OR s.all_tokens_match
                   OR s.alt_tokens_match
                   OR s.homoglyph_tokens_match
                   OR s.translit_tokens_match
                   OR s.code_partial_match
                ORDER BY
                    s.exact_barcode DESC,
                    s.exact_sku DESC,
                    s.prefix_match DESC,
                    s.primary_tokens_match DESC,
                    s.all_tokens_match DESC,
                    (s.alt_tokens_match OR s.homoglyph_tokens_match OR s.translit_tokens_match) DESC,
                    s.code_partial_match DESC,
                    s.name,
                    s.id
                LIMIT {maxRows}
            )
            SELECT
                m.id,
                m.name,
                m.sku,
                (SELECT a.value FROM catalog.product_attributes a
                 WHERE a.product_id = m.id
                   AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                 ORDER BY (replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})) DESC, a.sort_order, a.id
                 LIMIT 1) AS barcode,
                coalesce((SELECT a.value FROM catalog.product_attributes a
                 WHERE a.product_id = m.id
                   AND lower(trim(a.name)) = ANY({unitAttrNames})
                 ORDER BY a.sort_order, a.id
                 LIMIT 1), 'шт') AS unit,
                pp.amount AS retail_price,
                lc.price AS last_purchase_price,
                (m.exact_barcode OR m.exact_sku) AS exact_match,
                CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN coalesce(ws.quantity, 0) END AS warehouse_stock,
                CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN
                    CASE WHEN ps.warehouse_org_id = {orgId}::uuid AND ps.warehouse_store_id = {storeId}::uuid THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END
                END AS reserved_stock
            FROM matched m
            LEFT JOIN catalog.product_prices pp ON pp.product_id = m.id
            LEFT JOIN accounting.product_last_costs lc ON lc.product_id = m.id
            LEFT JOIN accounting.warehouse_stock ws ON ws.org_id = {orgId}::uuid AND ws.store_id = {storeId}::uuid AND ws.product_id = m.id
            LEFT JOIN catalog.product_stock ps ON ps.product_id = m.id
            ORDER BY
                m.exact_barcode DESC,
                m.exact_sku DESC,
                m.prefix_match DESC,
                m.primary_tokens_match DESC,
                m.all_tokens_match DESC,
                (m.alt_tokens_match OR m.homoglyph_tokens_match OR m.translit_tokens_match) DESC,
                m.code_partial_match DESC,
                m.name,
                m.id
            """).ToListAsync(ct);

        if (rows.Count > 0 || !query.AllowFuzzy)
        {
            return Results.Ok(rows);
        }

        var fuzzyTerm = query.FuzzyTerm;
        var altFuzzyTerm = query.AltFuzzyTerm;
        var fuzzyThreshold = query.FuzzyThreshold;

        var fuzzyRows = await db.Database.SqlQuery<AccountingProductLookupDto>($"""
            WITH RECURSIVE cat_path AS (
                SELECT c.id, c.name::text AS path_text, 0 AS depth
                FROM catalog.categories c
                WHERE c.parent_id IS NULL
                UNION ALL
                SELECT c.id, cp.path_text || ' ' || c.name, cp.depth + 1
                FROM catalog.categories c
                JOIN cat_path cp ON cp.id = c.parent_id
                WHERE cp.depth < 16
            ),
            candidates AS (
                SELECT
                    p.id,
                    coalesce(nullif(p.display_name, ''), p.name) AS name,
                    p.sku,
                    GREATEST(
                        CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, translate(lower(concat_ws(' ', p.name, coalesce(p.display_name, ''), coalesce(p.brand, ''), coalesce(cp.path_text, cat.name, ''), p.sku)), {normFrom}, {normTo})) ELSE 0::real END,
                        CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, translate(lower(concat_ws(' ', p.name, coalesce(p.display_name, ''), coalesce(p.brand, ''), coalesce(cp.path_text, cat.name, ''), p.sku)), {normFrom}, {normTo})) ELSE 0::real END
                    ) AS sim
                FROM catalog.products p
                LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                LEFT JOIN cat_path cp ON cp.id = p.category_id
                WHERE NOT p.is_archived
            ),
            matched AS (
                SELECT c.id, c.name, c.sku, c.sim
                FROM candidates c
                WHERE c.sim >= {fuzzyThreshold}
                ORDER BY c.sim DESC, c.name, c.id
                LIMIT {maxRows}
            )
            SELECT
                m.id,
                m.name,
                m.sku,
                (SELECT a.value FROM catalog.product_attributes a
                 WHERE a.product_id = m.id
                   AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                 ORDER BY a.sort_order, a.id
                 LIMIT 1) AS barcode,
                coalesce((SELECT a.value FROM catalog.product_attributes a
                 WHERE a.product_id = m.id
                   AND lower(trim(a.name)) = ANY({unitAttrNames})
                 ORDER BY a.sort_order, a.id
                 LIMIT 1), 'шт') AS unit,
                pp.amount AS retail_price,
                lc.price AS last_purchase_price,
                false AS exact_match,
                CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN coalesce(ws.quantity, 0) END AS warehouse_stock,
                CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN
                    CASE WHEN ps.warehouse_org_id = {orgId}::uuid AND ps.warehouse_store_id = {storeId}::uuid THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END
                END AS reserved_stock
            FROM matched m
            LEFT JOIN catalog.product_prices pp ON pp.product_id = m.id
            LEFT JOIN accounting.product_last_costs lc ON lc.product_id = m.id
            LEFT JOIN accounting.warehouse_stock ws ON ws.org_id = {orgId}::uuid AND ws.store_id = {storeId}::uuid AND ws.product_id = m.id
            LEFT JOIN catalog.product_stock ps ON ps.product_id = m.id
            ORDER BY m.sim DESC, m.name, m.id
            """).ToListAsync(ct);

        return Results.Ok(fuzzyRows);
    }

    private sealed record ProductMovementRow(
        Guid DocumentId, int Position, DateOnly? Day, string? Number, string? EntityType,
        string? Kind, string? Status, string? Title, string? Sku, string? Store,
        string? Quantity, string? Price, string? Total, string? Currency,
        decimal? QtyNumeric, decimal? TotalNumeric)
    {
        public ProductMovement ToDto() => new(DocumentId, Position, Day, Number, EntityType, Kind, Status, Title, Sku, Store, Quantity, Price, Total, Currency);
    }

    private sealed record ProductMovementFastPagedRow(
        Guid DocumentId, int Position, DateOnly? Day, string? Number, string? EntityType,
        string? Kind, string? Status, string? Title, string? Sku, string? Store,
        string? Quantity, string? Price, string? Total, string? Currency,
        int TotalCount)
    {
        public ProductMovement ToDto() => new(DocumentId, Position, Day, Number, EntityType, Kind, Status, Title, Sku, Store, Quantity, Price, Total, Currency);
    }

    private static async Task<IResult> ProductHistory(string? account, string? productRef, PoliValkoDbContext db,
        string? q = null, DateOnly? from = null, DateOnly? to = null, string? status = null, string? sort = null,
        int page = 1, int? pageSize = null, CancellationToken ct = default)
    {
        account = AccountingSearch.NullIfBlank(account);
        productRef = AccountingSearch.NullIfBlank(productRef);
        status = AccountingSearch.NullIfBlank(status);
        sort = AccountingSearch.NullIfBlank(sort)?.ToLowerInvariant();
        if (InvalidPage(page, q) || account is null || account.Length > 64 || productRef is null || productRef.Length > 200 ||
            from > to ||
            status is not (null or "draft" or "posted" or "cancelled" or "active" or "deactivated" or "deleted") ||
            sort is not (null or "day_desc" or "day_asc" or "number_asc" or "qty_desc" or "qty_asc" or "total_desc" or "total_asc"))
            return Invalid();

        var size = AccountingSearch.ClampPageSize(pageSize);
        var search = AccountingSearch.Build(q, enableBarcodeParsing: false);
        var effectiveSort = sort ?? "day_desc";

        // Resolve canonical catalog product ID once so product history spans ALL sources (native + imported) unified.
        Guid? catalogProductId = null;
        if (Guid.TryParse(productRef, out var directProductId)
            && await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM catalog.products WHERE id = {directProductId} LIMIT 1
                """).AnyAsync(ct))
        {
            catalogProductId = directProductId;
        }
        else
        {
            catalogProductId = await db.Database.SqlQuery<Guid?>($"""
                SELECT l.catalog_product_id AS "Value"
                FROM accounting.product_document_lines l
                WHERE l.source_account = {account}
                  AND l.product_ref = lower({productRef})
                  AND l.catalog_product_id IS NOT NULL
                LIMIT 1
                """).FirstOrDefaultAsync(ct);
        }

        // The original postings keep their product IDs. Only the primary card combines both histories.
        var historyIds = catalogProductId is { } primaryId
            ? await db.Database.SqlQuery<Guid>($"""
                SELECT {primaryId} AS "Value" UNION ALL SELECT duplicate_id FROM catalog.product_merges WHERE primary_id={primaryId}
                """).ToArrayAsync(ct)
            : Array.Empty<Guid>();

        // Fast single-query path when no text search or numeric line-value sorting is requested:
        // filters and paginates using document header columns first, then extracts details->'products' JSONB
        // ONLY for the <= pageSize paged rows instead of decompressing TOASTed details blobs twice across all rows.
        if (!search.HasQuery && effectiveSort is "day_desc" or "day_asc" or "number_asc")
        {
            var offset = (page - 1) * size;
            Task<List<ProductMovementFastPagedRow>> QueryFastHistoryPageAsync(int take, int skip) =>
                catalogProductId is not null
                    ? db.Database.SqlQuery<ProductMovementFastPagedRow>($"""
                        WITH paged AS MATERIALIZED (
                            SELECT d.id AS document_id, l.position, d.day, d.number, d.entity_type, d.kind, d.status, d.currency,
                                   count(*) OVER()::int AS total_count
                            FROM accounting.product_document_lines l
                            JOIN accounting.documents d ON d.id = l.document_id
                            WHERE l.catalog_product_id = ANY({historyIds})
                              AND ({from}::date IS NULL OR d.day >= {from}::date)
                              AND ({to}::date IS NULL OR d.day <= {to}::date)
                              AND ({status}::text IS NULL OR d.status = {status}::text)
                            ORDER BY
                                CASE WHEN {effectiveSort} = 'number_asc' THEN (CASE WHEN d.number IS NULL THEN 1 ELSE 0 END) END ASC,
                                CASE WHEN {effectiveSort} = 'number_asc' THEN d.number END ASC,
                                (CASE WHEN d.day IS NULL THEN 1 ELSE 0 END) ASC,
                                CASE WHEN {effectiveSort} = 'day_asc' THEN d.day END ASC,
                                CASE WHEN {effectiveSort} <> 'day_asc' THEN d.day END DESC,
                                CASE WHEN {effectiveSort} = 'day_asc' THEN d.id END ASC,
                                CASE WHEN {effectiveSort} <> 'day_asc' THEN d.id END DESC,
                                l.position ASC
                            LIMIT {take} OFFSET {skip}
                        ),
                        numbered AS (
                            SELECT pg.*, row_number() OVER () AS rn
                            FROM paged pg
                        )
                        SELECT pg.document_id, pg.position, pg.day, pg.number, pg.entity_type, pg.kind, pg.status,
                               v.item->'product'->>'title' AS title,
                               v.item->'product'->>'sku' AS sku,
                               v.item->'store'->>'title' AS store,
                               v.item->>'quantity' AS quantity,
                               v.item->>'price' AS price,
                               v.item->>'total' AS total,
                               pg.currency,
                               pg.total_count
                        FROM numbered pg
                        JOIN accounting.documents d ON d.id = pg.document_id
                        CROSS JOIN LATERAL (SELECT d.details->'products'->(pg.position - 1) AS item) v
                        ORDER BY pg.rn
                        """).ToListAsync(ct)
                    : db.Database.SqlQuery<ProductMovementFastPagedRow>($"""
                        WITH paged AS MATERIALIZED (
                            SELECT d.id AS document_id, l.position, d.day, d.number, d.entity_type, d.kind, d.status, d.currency,
                                   count(*) OVER()::int AS total_count
                            FROM accounting.product_document_lines l
                            JOIN accounting.documents d ON d.id = l.document_id
                            WHERE l.source_account = {account}
                              AND l.product_ref = lower({productRef})
                              AND ({from}::date IS NULL OR d.day >= {from}::date)
                              AND ({to}::date IS NULL OR d.day <= {to}::date)
                              AND ({status}::text IS NULL OR d.status = {status}::text)
                            ORDER BY
                                CASE WHEN {effectiveSort} = 'number_asc' THEN (CASE WHEN d.number IS NULL THEN 1 ELSE 0 END) END ASC,
                                CASE WHEN {effectiveSort} = 'number_asc' THEN d.number END ASC,
                                (CASE WHEN d.day IS NULL THEN 1 ELSE 0 END) ASC,
                                CASE WHEN {effectiveSort} = 'day_asc' THEN d.day END ASC,
                                CASE WHEN {effectiveSort} <> 'day_asc' THEN d.day END DESC,
                                CASE WHEN {effectiveSort} = 'day_asc' THEN d.id END ASC,
                                CASE WHEN {effectiveSort} <> 'day_asc' THEN d.id END DESC,
                                l.position ASC
                            LIMIT {take} OFFSET {skip}
                        ),
                        numbered AS (
                            SELECT pg.*, row_number() OVER () AS rn
                            FROM paged pg
                        )
                        SELECT pg.document_id, pg.position, pg.day, pg.number, pg.entity_type, pg.kind, pg.status,
                               v.item->'product'->>'title' AS title,
                               v.item->'product'->>'sku' AS sku,
                               v.item->'store'->>'title' AS store,
                               v.item->>'quantity' AS quantity,
                               v.item->>'price' AS price,
                               v.item->>'total' AS total,
                               pg.currency,
                               pg.total_count
                        FROM numbered pg
                        JOIN accounting.documents d ON d.id = pg.document_id
                        CROSS JOIN LATERAL (SELECT d.details->'products'->(pg.position - 1) AS item) v
                        ORDER BY pg.rn
                        """).ToListAsync(ct);

            var fastRows = await QueryFastHistoryPageAsync(size, offset);
            int fastTotal;
            if (fastRows.Count > 0)
            {
                fastTotal = fastRows[0].TotalCount;
            }
            else if (page > 1)
            {
                var probe = await QueryFastHistoryPageAsync(1, 0);
                fastTotal = probe.Count > 0 ? probe[0].TotalCount : 0;
            }
            else
            {
                fastTotal = 0;
            }

            return Results.Ok(new RegisterPage<ProductMovement>(fastRows.Select(r => r.ToDto()).ToList(), fastTotal));
        }

        IQueryable<ProductMovementRow> rows;
        if (!search.HasQuery)
        {
            rows = db.Database.SqlQuery<ProductMovementRow>($"""
                SELECT d.id AS document_id, l.position, d.day, d.number, d.entity_type, d.kind, d.status,
                       item->'product'->>'title' AS title, item->'product'->>'sku' AS sku, item->'store'->>'title' AS store,
                       item->>'quantity' AS quantity, item->>'price' AS price, item->>'total' AS total, d.currency,
                       CASE WHEN replace(trim(coalesce(item->>'quantity', '')), ',', '.') ~ '^-?[0-9]+(\.[0-9]+)?$'
                            THEN replace(trim(item->>'quantity'), ',', '.')::numeric END AS qty_numeric,
                       CASE WHEN replace(trim(coalesce(item->>'total', '')), ',', '.') ~ '^-?[0-9]+(\.[0-9]+)?$'
                            THEN replace(trim(item->>'total'), ',', '.')::numeric END AS total_numeric
                FROM accounting.product_document_lines l
                JOIN accounting.documents d ON d.id = l.document_id
                CROSS JOIN LATERAL (SELECT d.details->'products'->(l.position - 1) AS item) v
                WHERE (({catalogProductId}::uuid IS NOT NULL AND l.catalog_product_id = ANY({historyIds}))
                       OR ({catalogProductId}::uuid IS NULL AND l.source_account = {account} AND l.product_ref = lower({productRef})))
                  AND ({from}::date IS NULL OR d.day >= {from}::date)
                  AND ({to}::date IS NULL OR d.day <= {to}::date)
                  AND ({status}::text IS NULL OR d.status = {status}::text)
                """);
        }
        else
        {
            var lower = search.Lower;
            var compactCode = search.CompactCode;
            var altCompactCode = search.AltCompactCode;
            var homoglyphCompact = search.HomoglyphCompactCode;
            var normFrom = SqlSearch.NormalizeFrom;
            var normTo = SqlSearch.NormalizeTo;
            var homoglyphFrom = SqlSearch.HomoglyphFrom;
            var homoglyphTo = SqlSearch.HomoglyphTo;
            var tokens = search.Tokens;
            var rawTokens = search.RawTokens;
            var altTokens = search.AltTokens;
            var homoglyphTokens = search.HomoglyphTokens;
            var translitTokens = search.TranslitTokens;
            var hasTokens = search.HasTokens;
            var hasRawTokens = search.HasRawTokens;
            var hasAltTokens = search.HasAltTokens;
            var hasHomoglyphTokens = search.HasHomoglyphTokens;
            var hasTranslitTokens = search.HasTranslitTokens;
            var hasFallbackLiteral = search.HasFallbackLiteral;

            rows = db.Database.SqlQuery<ProductMovementRow>($"""
                WITH prepared AS (
                    SELECT d.id AS document_id, l.position, d.day, d.number, d.entity_type, d.kind, d.status,
                           item->'product'->>'title' AS title, item->'product'->>'sku' AS sku, item->'store'->>'title' AS store,
                           item->>'quantity' AS quantity, item->>'price' AS price, item->>'total' AS total, d.currency,
                           CASE WHEN replace(trim(coalesce(item->>'quantity', '')), ',', '.') ~ '^-?[0-9]+(\.[0-9]+)?$'
                                THEN replace(trim(item->>'quantity'), ',', '.')::numeric END AS qty_numeric,
                           CASE WHEN replace(trim(coalesce(item->>'total', '')), ',', '.') ~ '^-?[0-9]+(\.[0-9]+)?$'
                                THEN replace(trim(item->>'total'), ',', '.')::numeric END AS total_numeric,
                           regexp_replace(lower(coalesce(d.number, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') AS number_compact,
                           regexp_replace(lower(coalesce(item->'product'->>'sku', '')), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                           translate(lower(concat_ws(' ',
                               coalesce(d.number, ''),
                               coalesce(item->'product'->>'title', ''),
                               coalesce(item->'product'->>'sku', ''),
                               coalesce(item->'store'->>'title', ''),
                               coalesce(d.day::text, ''),
                               coalesce(d.entity_type, ''),
                               coalesce(d.kind, ''),
                               coalesce(d.status, ''),
                               CASE
                                   WHEN d.entity_type = 'supplierReturn' OR d.kind = 'back_from_provider' THEN 'повернення постачальнику'
                                   WHEN d.entity_type = 'stockOperation' AND d.kind = 'income' THEN 'оприбуткування'
                                   WHEN d.entity_type = 'stockOperation' AND d.kind = 'writeOff' THEN 'списання'
                                   WHEN d.entity_type = 'stockOperation' AND d.kind = 'recount' THEN 'перерахунок'
                                   WHEN d.entity_type = 'stockOperation' AND d.kind = 'transfer' THEN 'переміщення'
                                   WHEN d.entity_type = 'invoice' AND d.kind IN ('in', 'comming') THEN 'прибуткова накладна'
                                   WHEN d.entity_type = 'invoice' AND d.kind = 'out' THEN 'видаткова накладна'
                                   WHEN d.entity_type = 'invoice' AND d.kind = 'start' THEN 'початкові залишки'
                                   WHEN d.entity_type = 'invoice' AND d.kind = 'move' THEN 'переміщення'
                                   WHEN d.entity_type = 'invoice' AND d.kind = 'correct' THEN 'коригування'
                                   WHEN d.entity_type = 'invoice' AND d.kind = 'order' THEN 'замовлення'
                                   WHEN d.entity_type = 'invoice' AND d.kind = 'inventarization' THEN 'інвентаризація'
                                   WHEN d.entity_type = 'invoice' AND d.kind = 'writeoff' THEN 'списання'
                                   WHEN d.entity_type = 'receipt' THEN 'чек'
                                   WHEN d.entity_type = 'customerReturn' THEN 'повернення'
                                   WHEN d.entity_type = 'cashOrder' THEN 'касовий ордер'
                                   WHEN d.entity_type = 'bankPayment' THEN 'банківський платіж'
                                   WHEN d.entity_type = 'order' THEN 'замовлення'
                                   WHEN d.entity_type = 'debtAdjustment' THEN 'коригування боргу'
                                   ELSE ''
                               END,
                               CASE d.status
                                   WHEN 'active' THEN 'активний'
                                   WHEN 'deactivated' THEN 'деактивований'
                                   WHEN 'deleted' THEN 'видалений'
                                   WHEN 'draft' THEN 'чернетка'
                                   WHEN 'posted' THEN 'проведено'
                                   WHEN 'cancelled' THEN 'скасовано'
                                   ELSE ''
                               END
                           )), {normFrom}, {normTo}) AS search_text
                    FROM accounting.product_document_lines l
                    JOIN accounting.documents d ON d.id = l.document_id
                    CROSS JOIN LATERAL (SELECT d.details->'products'->(l.position - 1) AS item) v
                    WHERE (({catalogProductId}::uuid IS NOT NULL AND l.catalog_product_id = ANY({historyIds}))
                           OR ({catalogProductId}::uuid IS NULL AND l.source_account = {account} AND l.product_ref = lower({productRef})))
                      AND ({from}::date IS NULL OR d.day >= {from}::date)
                      AND ({to}::date IS NULL OR d.day <= {to}::date)
                      AND ({status}::text IS NULL OR d.status = {status}::text)
                )
                SELECT p.document_id, p.position, p.day, p.number, p.entity_type, p.kind, p.status,
                       p.title, p.sku, p.store, p.quantity, p.price, p.total, p.currency,
                       p.qty_numeric, p.total_numeric
                FROM prepared p
                WHERE ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(p.search_text, tok) = 0))
                   OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(p.search_text, tok) = 0))
                   OR ({hasAltTokens} AND NOT EXISTS (SELECT 1 FROM unnest({altTokens}) AS tok WHERE strpos(p.search_text, tok) = 0))
                   OR ({hasHomoglyphTokens} AND NOT EXISTS (SELECT 1 FROM unnest({homoglyphTokens}) AS tok WHERE strpos(translate(p.search_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0))
                   OR ({hasTranslitTokens} AND NOT EXISTS (SELECT 1 FROM unnest({translitTokens}) AS tok WHERE strpos(p.search_text, tok) = 0))
                   OR ({hasFallbackLiteral} AND strpos(p.search_text, {lower}) > 0)
                   OR ({compactCode} <> '' AND length({compactCode}) >= 2 AND (strpos(p.number_compact, {compactCode}) > 0 OR strpos(p.sku_compact, {compactCode}) > 0))
                   OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND (strpos(p.number_compact, {altCompactCode}) > 0 OR strpos(p.sku_compact, {altCompactCode}) > 0))
                   OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND (strpos(translate(p.number_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0 OR strpos(translate(p.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0))
                """);
        }

        IOrderedQueryable<ProductMovementRow> ordered = (sort ?? "day_desc") switch
        {
            "day_asc" => rows.OrderByDescending(r => r.Day.HasValue).ThenBy(r => r.Day).ThenBy(r => r.DocumentId).ThenBy(r => r.Position),
            "number_asc" => rows.OrderBy(r => r.Number == null).ThenBy(r => r.Number).ThenByDescending(r => r.Day.HasValue).ThenByDescending(r => r.Day).ThenByDescending(r => r.DocumentId).ThenBy(r => r.Position),
            "qty_desc" => rows.OrderBy(r => r.QtyNumeric == null).ThenByDescending(r => r.QtyNumeric).ThenByDescending(r => r.Day.HasValue).ThenByDescending(r => r.Day).ThenByDescending(r => r.DocumentId).ThenBy(r => r.Position),
            "qty_asc" => rows.OrderBy(r => r.QtyNumeric == null).ThenBy(r => r.QtyNumeric).ThenByDescending(r => r.Day.HasValue).ThenByDescending(r => r.Day).ThenByDescending(r => r.DocumentId).ThenBy(r => r.Position),
            "total_desc" => rows.OrderBy(r => r.TotalNumeric == null).ThenByDescending(r => r.TotalNumeric).ThenByDescending(r => r.Day.HasValue).ThenByDescending(r => r.Day).ThenByDescending(r => r.DocumentId).ThenBy(r => r.Position),
            "total_asc" => rows.OrderBy(r => r.TotalNumeric == null).ThenBy(r => r.TotalNumeric).ThenByDescending(r => r.Day.HasValue).ThenByDescending(r => r.Day).ThenByDescending(r => r.DocumentId).ThenBy(r => r.Position),
            _ => rows.OrderByDescending(r => r.Day.HasValue).ThenByDescending(r => r.Day).ThenByDescending(r => r.DocumentId).ThenBy(r => r.Position),
        };

        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var total = await rows.CountAsync(ct);
        var items = (await ordered.Skip((page - 1) * size).Take(size).ToListAsync(ct)).Select(r => r.ToDto()).ToList();
        await tx.CommitAsync(ct);
        return Results.Ok(new RegisterPage<ProductMovement>(items, total));
    }
}
