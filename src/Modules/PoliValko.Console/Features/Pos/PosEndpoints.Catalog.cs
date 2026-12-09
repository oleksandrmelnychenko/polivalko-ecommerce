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

        var rows = await db.Database.SqlQuery<LookupSqlRow>($"""
            WITH RECURSIVE cat_paths AS (
                SELECT c.id, c.name::text AS full_path, ARRAY[c.id] AS visited
                FROM catalog.categories c
                WHERE c.parent_id IS NULL
                UNION ALL
                SELECT c.id, (cp.full_path || ' ' || c.name)::text, cp.visited || c.id
                FROM catalog.categories c
                JOIN cat_paths cp ON c.parent_id = cp.id
                WHERE NOT (c.id = ANY(cp.visited))
            ),
            prepared AS (
                SELECT
                    p.id,
                    coalesce(nullif(btrim(p.display_name), ''), p.name) AS name,
                    p.sku,
                    regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                    (SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = p.id
                       AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                     ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                    coalesce((SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = p.id
                       AND lower(trim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
                     ORDER BY a.sort_order, a.id LIMIT 1), 'шт') AS unit,
                    coalesce(pp.amount, 0) AS price,
                    (SELECT img.url FROM catalog.product_images img
                     WHERE img.product_id = p.id
                     ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                    EXISTS (
                        SELECT 1 FROM catalog.product_attributes a
                        WHERE a.product_id = p.id
                          AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                          AND (
                              replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                              OR (length(replace(trim(a.value), ' ', '')) = 15
                                  AND left(replace(lower(trim(a.value)), ' ', ''), 13) = ANY({barcodeCandidates}))
                              OR (length(replace(trim(a.value), ' ', '')) = 15
                                  AND length(trim(p.sku)) BETWEEN 3 AND 6
                                  AND left(replace(lower(trim(a.value)), ' ', ''), length(trim(p.sku))) = lower(trim(p.sku))
                                  AND EXISTS (
                                      SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                      WHERE length(bc) >= 12
                                        AND substr(replace(lower(trim(a.value)), ' ', ''), length(trim(p.sku)) + 1) = left(bc, 15 - length(trim(p.sku)))
                                  ))
                          )
                    ) AS exact_barcode,
                    (
                        lower(trim(p.sku)) = ANY({barcodeCandidates})
                        OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                        OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                        OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                        OR ({compactCode} <> '' AND regexp_replace(lower(coalesce(p.navkolo_id, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                        OR EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = p.id
                              AND lower(trim(a.name)) IN ('артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
                              AND (
                                  replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                  OR ({compactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                  OR ({altCompactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                  OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                              )
                        )
                        OR EXISTS (
                            SELECT 1 FROM accounting.supplier_offers so
                            WHERE so.product_id = p.id
                              AND nullif(trim(so.supplier_sku), '') IS NOT NULL
                              AND (
                                  replace(lower(trim(so.supplier_sku)), ' ', '') = ANY({barcodeCandidates})
                                  OR ({compactCode} <> '' AND regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                  OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                              )
                        )
                    ) AS exact_sku,
                    translate(lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.navkolo_id, ''),
                        coalesce(p.slug, ''),
                        coalesce(p.brand, ''),
                        coalesce(p.variant_group, ''),
                        coalesce(p.variant_label, ''),
                        coalesce(cp.full_path, cat.name, ''),
                        coalesce(regexp_replace(p.description_html, '<[^>]+>', ' ', 'g'), ''),
                        coalesce((SELECT string_agg(a.name || ' ' || a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = p.id), ''),
                        coalesce((SELECT string_agg(coalesce(so.supplier_sku, '') || ' ' || coalesce(so.supplier_name, ''), ' ') FROM accounting.supplier_offers so WHERE so.product_id = p.id), '')
                    )), {normFrom}, {normTo}) AS search_text,
                    translate(lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        coalesce(p.brand, ''),
                        coalesce(cp.full_path, cat.name, '')
                    )), {normFrom}, {normTo}) AS title_text,
                    ps.quantity AS cat_qty,
                    ps.reserved_quantity AS cat_reserved,
                    ps.warehouse_org_id AS linked_org_id,
                    ps.warehouse_store_id AS linked_store_id
                FROM catalog.products p
                LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                LEFT JOIN cat_paths cp ON cp.id = p.category_id
                LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                WHERE NOT p.is_archived
            ),
            scored AS (
                SELECT
                    pr.*,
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
                              AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc', 'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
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
                                  EXISTS (
                                      SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                      WHERE length(bc) >= 3 AND strpos(replace(lower(so.supplier_sku), ' ', ''), bc) > 0
                                  )
                                  OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                              )
                        )
                    ) AS code_partial_match,
                    GREATEST(
                        CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.title_text) ELSE 0::real END,
                        CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.title_text) ELSE 0::real END
                    ) AS fuzzy_score
                FROM prepared pr
            ),
            candidates AS (
                SELECT *
                FROM scored s
                WHERE s.exact_barcode
                   OR s.exact_sku
                   OR s.all_tokens_match
                   OR s.alt_tokens_match
                   OR s.translit_tokens_match
                   OR s.homoglyph_tokens_match
                   OR s.code_partial_match
                   OR s.fuzzy_score >= {fuzzyThreshold}
            )
            SELECT
                c.id,
                c.name,
                c.sku,
                c.barcode,
                c.unit,
                c.price,
                GREATEST(0::numeric, COALESCE(
                    CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND {orgId}::uuid IS NOT NULL THEN
                        (SELECT w.quantity - CASE WHEN c.linked_org_id = w.org_id AND c.linked_store_id = w.store_id THEN coalesce(c.cat_reserved, 0) ELSE 0 END
                         FROM accounting.warehouse_stock w
                         WHERE w.org_id = {orgId}::uuid AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = c.id AND w.quantity > 0)
                    END,
                    CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND c.linked_store_id = {effectiveStoreId}::uuid AND c.linked_org_id IS NOT NULL THEN
                        (SELECT w.quantity - coalesce(c.cat_reserved, 0)
                         FROM accounting.warehouse_stock w
                         WHERE w.org_id = c.linked_org_id AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = c.id)
                    END,
                    CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND {defaultOrgId}::uuid IS NOT NULL THEN
                        (SELECT w.quantity - CASE WHEN c.linked_org_id = w.org_id AND c.linked_store_id = w.store_id THEN coalesce(c.cat_reserved, 0) ELSE 0 END
                         FROM accounting.warehouse_stock w
                         WHERE w.org_id = {defaultOrgId}::uuid AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = c.id)
                    END,
                    CASE WHEN {effectiveStoreId}::uuid IS NOT NULL THEN
                        (SELECT max(w.quantity - CASE WHEN c.linked_org_id = w.org_id AND c.linked_store_id = w.store_id THEN coalesce(c.cat_reserved, 0) ELSE 0 END)
                         FROM accounting.warehouse_stock w
                         WHERE w.store_id = {effectiveStoreId}::uuid AND w.product_id = c.id)
                    END,
                    CASE WHEN c.linked_store_id IS NULL THEN coalesce(c.cat_qty, 0) - coalesce(c.cat_reserved, 0) ELSE 0 END,
                    0
                )) AS stock,
                c.image_url,
                (c.exact_barcode OR c.exact_sku) AS exact_match
            FROM candidates c
            ORDER BY
                c.exact_barcode DESC,
                c.exact_sku DESC,
                (strpos(translate(lower(c.name), {normFrom}, {normTo}), {lower}) = 1 OR ({layoutAlt} <> '' AND strpos(translate(lower(c.name), {normFrom}, {normTo}), {layoutAlt}) = 1)) DESC,
                c.all_tokens_match DESC,
                c.alt_tokens_match DESC,
                c.translit_tokens_match DESC,
                c.homoglyph_tokens_match DESC,
                c.code_partial_match DESC,
                c.fuzzy_score DESC,
                lower(c.name) ASC,
                c.id ASC
            LIMIT 15
            """).ToListAsync(ct);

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

        Task<List<CatalogSqlRow>> QueryPageAsync(int take, int skip) =>
            db.Database.SqlQuery<CatalogSqlRow>($"""
                WITH RECURSIVE selected_cats AS (
                    SELECT id, ARRAY[id] AS visited FROM catalog.categories WHERE {categoryId}::uuid IS NOT NULL AND id = {categoryId}::uuid
                    UNION ALL
                    SELECT c.id, sc.visited || c.id FROM catalog.categories c JOIN selected_cats sc ON c.parent_id = sc.id WHERE NOT (c.id = ANY(sc.visited))
                ),
                cat_paths AS (
                    SELECT c.id, c.name::text AS full_path, ARRAY[c.id] AS visited
                    FROM catalog.categories c
                    WHERE c.parent_id IS NULL
                    UNION ALL
                    SELECT c.id, (cp.full_path || ' ' || c.name)::text, cp.visited || c.id
                    FROM catalog.categories c
                    JOIN cat_paths cp ON c.parent_id = cp.id
                    WHERE NOT (c.id = ANY(cp.visited))
                ),
                prepared AS (
                    SELECT
                        p.id,
                        coalesce(nullif(btrim(p.display_name), ''), p.name) AS name,
                        p.sku,
                        regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                        (SELECT a.value FROM catalog.product_attributes a
                         WHERE a.product_id = p.id
                           AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                         ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                        coalesce((SELECT a.value FROM catalog.product_attributes a
                         WHERE a.product_id = p.id
                           AND lower(trim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
                         ORDER BY a.sort_order, a.id LIMIT 1), 'шт') AS unit,
                        coalesce(pp.amount, 0) AS price,
                        (SELECT img.url FROM catalog.product_images img
                         WHERE img.product_id = p.id
                         ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                        CASE WHEN {hasTerm} THEN EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = p.id
                              AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                              AND (
                                  replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                  OR (length(replace(trim(a.value), ' ', '')) = 15
                                      AND left(replace(lower(trim(a.value)), ' ', ''), 13) = ANY({barcodeCandidates}))
                                  OR (length(replace(trim(a.value), ' ', '')) = 15
                                      AND length(trim(p.sku)) BETWEEN 3 AND 6
                                      AND left(replace(lower(trim(a.value)), ' ', ''), length(trim(p.sku))) = lower(trim(p.sku))
                                      AND EXISTS (
                                          SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                          WHERE length(bc) >= 12
                                            AND substr(replace(lower(trim(a.value)), ' ', ''), length(trim(p.sku)) + 1) = left(bc, 15 - length(trim(p.sku)))
                                      ))
                              )
                        ) ELSE false END AS exact_barcode,
                        CASE WHEN {hasTerm} THEN (
                            lower(trim(p.sku)) = ANY({barcodeCandidates})
                            OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                            OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                            OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                            OR ({compactCode} <> '' AND regexp_replace(lower(coalesce(p.navkolo_id, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                            OR EXISTS (
                                SELECT 1 FROM catalog.product_attributes a
                                WHERE a.product_id = p.id
                                  AND lower(trim(a.name)) IN ('артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
                                  AND (
                                      replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                      OR ({compactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                      OR ({altCompactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                      OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                  )
                            )
                            OR EXISTS (
                                SELECT 1 FROM accounting.supplier_offers so
                                WHERE so.product_id = p.id
                                  AND nullif(trim(so.supplier_sku), '') IS NOT NULL
                                  AND (
                                      replace(lower(trim(so.supplier_sku)), ' ', '') = ANY({barcodeCandidates})
                                      OR ({compactCode} <> '' AND regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                      OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                  )
                            )
                        ) ELSE false END AS exact_sku,
                        CASE WHEN {hasTerm} THEN translate(lower(concat_ws(' ',
                            p.name,
                            coalesce(p.display_name, ''),
                            p.sku,
                            coalesce(p.navkolo_id, ''),
                            coalesce(p.slug, ''),
                            coalesce(p.brand, ''),
                            coalesce(p.variant_group, ''),
                            coalesce(p.variant_label, ''),
                            coalesce(cp.full_path, cat.name, ''),
                            coalesce(regexp_replace(p.description_html, '<[^>]+>', ' ', 'g'), ''),
                            coalesce((SELECT string_agg(a.name || ' ' || a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = p.id), ''),
                            coalesce((SELECT string_agg(coalesce(so.supplier_sku, '') || ' ' || coalesce(so.supplier_name, ''), ' ') FROM accounting.supplier_offers so WHERE so.product_id = p.id), '')
                        )), {normFrom}, {normTo}) ELSE '' END AS search_text,
                        CASE WHEN {hasTerm} THEN translate(lower(concat_ws(' ',
                            p.name,
                            coalesce(p.display_name, ''),
                            coalesce(p.brand, ''),
                            coalesce(cp.full_path, cat.name, '')
                        )), {normFrom}, {normTo}) ELSE '' END AS title_text,
                        GREATEST(0::numeric, COALESCE(
                            CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND {orgId}::uuid IS NOT NULL THEN
                                (SELECT w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END
                                 FROM accounting.warehouse_stock w
                                 WHERE w.org_id = {orgId}::uuid AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = p.id AND w.quantity > 0)
                            END,
                            CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND ps.warehouse_store_id = {effectiveStoreId}::uuid AND ps.warehouse_org_id IS NOT NULL THEN
                                (SELECT w.quantity - coalesce(ps.reserved_quantity, 0)
                                 FROM accounting.warehouse_stock w
                                 WHERE w.org_id = ps.warehouse_org_id AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = p.id)
                            END,
                            CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND {defaultOrgId}::uuid IS NOT NULL THEN
                                (SELECT w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END
                                 FROM accounting.warehouse_stock w
                                 WHERE w.org_id = {defaultOrgId}::uuid AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = p.id)
                            END,
                            CASE WHEN {effectiveStoreId}::uuid IS NOT NULL THEN
                                (SELECT max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                                 FROM accounting.warehouse_stock w
                                 WHERE w.store_id = {effectiveStoreId}::uuid AND w.product_id = p.id)
                            END,
                            CASE WHEN ps.warehouse_store_id IS NULL THEN coalesce(ps.quantity, 0) - coalesce(ps.reserved_quantity, 0) ELSE 0 END,
                            0
                        )) AS stock
                    FROM catalog.products p
                    LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                    LEFT JOIN cat_paths cp ON cp.id = p.category_id
                    LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                    LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                    WHERE NOT p.is_archived
                      AND ({categoryId}::uuid IS NULL OR p.category_id IN (SELECT id FROM selected_cats))
                ),
                scored AS (
                    SELECT
                        pr.*,
                        CASE WHEN {hasTerm} AND {hasTokens} THEN NOT EXISTS (
                            SELECT 1 FROM unnest({tokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        ) ELSE false END AS all_tokens_match,
                        CASE WHEN {hasTerm} AND {hasAltTokens} THEN NOT EXISTS (
                            SELECT 1 FROM unnest({altTokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        ) ELSE false END AS alt_tokens_match,
                        CASE WHEN {hasTerm} AND {hasTranslitTokens} THEN NOT EXISTS (
                            SELECT 1 FROM unnest({translitTokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        ) ELSE false END AS translit_tokens_match,
                        CASE WHEN {hasTerm} AND {hasHomoglyphTokens} THEN NOT EXISTS (
                            SELECT 1 FROM unnest({homoglyphTokens}) AS tok
                            WHERE strpos(translate(pr.search_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0
                        ) ELSE false END AS homoglyph_tokens_match,
                        CASE WHEN {hasTerm} THEN (
                            ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.sku_compact, {compactCode}) > 0)
                            OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.sku_compact, {altCompactCode}) > 0)
                            OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                            OR EXISTS (
                                SELECT 1 FROM catalog.product_attributes a
                                WHERE a.product_id = pr.id
                                  AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc', 'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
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
                                      EXISTS (
                                          SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                          WHERE length(bc) >= 3 AND strpos(replace(lower(so.supplier_sku), ' ', ''), bc) > 0
                                      )
                                      OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                                  )
                            )
                        ) ELSE false END AS code_partial_match,
                        CASE WHEN {hasTerm} THEN GREATEST(
                            CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.title_text) ELSE 0::real END,
                            CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.title_text) ELSE 0::real END
                        ) ELSE 0::real END AS fuzzy_score
                    FROM prepared pr
                ),
                filtered AS (
                    SELECT * FROM scored s
                    WHERE (NOT {inStockOnly} OR s.stock > 0)
                      AND (NOT {hasTerm}
                           OR s.exact_barcode
                           OR s.exact_sku
                           OR s.all_tokens_match
                           OR s.alt_tokens_match
                           OR s.translit_tokens_match
                           OR s.homoglyph_tokens_match
                           OR s.code_partial_match
                           OR s.fuzzy_score >= {fuzzyThreshold})
                )
                SELECT
                    f.id,
                    f.name,
                    f.sku,
                    f.barcode,
                    f.unit,
                    f.price,
                    f.stock,
                    f.image_url,
                    (f.exact_barcode OR f.exact_sku) AS exact_match,
                    count(*) OVER()::int AS total_count
                FROM filtered f
                ORDER BY
                    CASE WHEN {useRelevance} THEN (CASE WHEN f.exact_barcode THEN 0 ELSE 1 END) END ASC,
                    CASE WHEN {useRelevance} THEN (CASE WHEN f.exact_sku THEN 0 ELSE 1 END) END ASC,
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
                """).ToListAsync(ct);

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
