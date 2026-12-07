using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Features.Console.Products;

/// <summary>
/// Full omni-field ranked product search for the console catalog list and quick search (Ctrl+K).
/// Searches across SKU, name, display name, brand, category &amp; parent category, slug, Navkolo IDs,
/// variant group/label, SEO title/description, HTML-stripped description, ALL product attributes
/// (including EAN/UPC/GTIN barcodes &amp; manufacturer SKUs), manual labels, and supplier offers
/// (supplier SKU &amp; supplier name), with automatic pg_trgm typo fallback for human-word queries.
/// </summary>
internal static class ConsoleProductSearch
{
    private const int DefaultFuzzyCap = 200;
    private const float FuzzyThreshold = 0.35f;

    public static async Task<List<Guid>> FindRankedIdsAsync(
        PoliValkoDbContext db,
        string rawQuery,
        bool archived,
        int? limit,
        CancellationToken ct)
    {
        var parsed = ConsoleProductSearchParser.Parse(rawQuery);
        if (parsed.CleanedLower.Length == 0)
        {
            return [];
        }

        var lower = parsed.CleanedLower;
        var layoutAlt = parsed.LayoutAltLower ?? string.Empty;
        var slugCandidate = parsed.SlugCandidate ?? string.Empty;
        var compactCode = parsed.CompactCode;
        var altCompactCode = parsed.AltCompactCode ?? string.Empty;
        var homoglyphCompact = parsed.HomoglyphCompactCode;
        var homoglyphFrom = ConsoleProductSearchParser.HomoglyphFrom;
        var homoglyphTo = ConsoleProductSearchParser.HomoglyphTo;
        var apostropheFrom = ConsoleProductSearchParser.ApostropheFrom;
        var apostropheTo = ConsoleProductSearchParser.ApostropheTo;
        var barcodeCandidates = parsed.BarcodeCandidates;
        var tokens = parsed.Tokens;
        var altTokens = parsed.AltTokens;
        var homoglyphTokens = parsed.HomoglyphTokens;
        var translitTokens = parsed.TranslitTokens;
        var hasTokens = tokens.Length > 0;
        var hasAltTokens = altTokens.Length > 0;
        var hasHomoglyphTokens = homoglyphTokens.Length > 0;
        var hasTranslitTokens = translitTokens.Length > 0;
        var maxRows = limit is > 0 ? limit.Value : 100_000;

        var ids = await db.Database.SqlQuery<Guid>($"""
            WITH prepared AS (
                SELECT
                    p.id,
                    coalesce(nullif(p.display_name, ''), p.name) AS sort_name,
                    lower(translate(coalesce(nullif(p.display_name, ''), p.name), {apostropheFrom}, {apostropheTo})) AS title_lower,
                    lower(trim(p.sku)) AS sku_lower,
                    regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                    EXISTS (
                        SELECT 1 FROM catalog.product_attributes a
                        WHERE a.product_id = p.id
                          AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'upc')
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
                        OR ({slugCandidate} <> '' AND lower(p.slug) = {slugCandidate})
                        OR lower(trim(p.navkolo_id)) = {lower}
                        OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                        OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                        OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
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
                    ) AS exact_code,
                    lower(translate(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.brand, ''),
                        coalesce(c.name, ''),
                        coalesce(pc.name, ''),
                        coalesce(p.variant_group, ''),
                        coalesce(p.variant_label, '')
                    ), {apostropheFrom}, {apostropheTo})) AS primary_text,
                    lower(translate(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.brand, ''),
                        coalesce(c.name, ''),
                        coalesce(pc.name, ''),
                        p.slug,
                        p.navkolo_id,
                        coalesce(p.navkolo_group_ref, ''),
                        coalesce(p.variant_group, ''),
                        coalesce(p.variant_label, ''),
                        coalesce(p.seo_title, ''),
                        coalesce(p.seo_description, ''),
                        regexp_replace(coalesce(p.description_html, ''), '<[^>]+>', ' ', 'g'),
                        coalesce((SELECT string_agg(a.name || ' ' || a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = p.id), ''),
                        coalesce((SELECT string_agg(l.name, ' ') FROM catalog.product_label_links pl JOIN catalog.product_labels l ON l.id = pl.label_id WHERE pl.product_id = p.id), ''),
                        coalesce((SELECT string_agg(coalesce(so.supplier_sku, '') || ' ' || coalesce(so.supplier_name, ''), ' ') FROM accounting.supplier_offers so WHERE so.product_id = p.id), '')
                    ), {apostropheFrom}, {apostropheTo})) AS full_text
                FROM catalog.products p
                LEFT JOIN catalog.categories c ON c.id = p.category_id
                LEFT JOIN catalog.categories pc ON pc.id = c.parent_id
                WHERE p.is_archived = {archived}
            ),
            scored AS (
                SELECT
                    pr.id,
                    pr.sort_name,
                    pr.exact_barcode,
                    pr.exact_code,
                    (
                        strpos(pr.sku_lower, {lower}) = 1
                        OR strpos(pr.title_lower, {lower}) = 1
                        OR ({layoutAlt} <> '' AND strpos(pr.title_lower, {layoutAlt}) = 1)
                    ) AS prefix_match,
                    ({hasTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({tokens}) AS tok
                        WHERE strpos(pr.primary_text, tok) = 0
                    )) AS primary_tokens_match,
                    ({hasTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({tokens}) AS tok
                        WHERE strpos(pr.full_text, tok) = 0
                    )) AS all_tokens_match,
                    ({hasAltTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({altTokens}) AS tok
                        WHERE strpos(pr.full_text, tok) = 0
                    )) AS alt_tokens_match,
                    ({hasHomoglyphTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({homoglyphTokens}) AS tok
                        WHERE strpos(translate(pr.full_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0
                    )) AS homoglyph_tokens_match,
                    ({hasTranslitTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({translitTokens}) AS tok
                        WHERE strpos(pr.full_text, tok) = 0
                    )) AS translit_tokens_match,
                    (
                        ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.sku_compact, {compactCode}) > 0)
                        OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.sku_compact, {altCompactCode}) > 0)
                        OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                        OR EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = pr.id
                              AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'upc', 'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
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
                                  OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                              )
                        )
                    ) AS code_partial_match
                FROM prepared pr
            )
            SELECT s.id AS "Value"
            FROM scored s
            WHERE s.exact_barcode
               OR s.exact_code
               OR s.all_tokens_match
               OR s.alt_tokens_match
               OR s.homoglyph_tokens_match
               OR s.translit_tokens_match
               OR s.code_partial_match
            ORDER BY
                s.exact_barcode DESC,
                s.exact_code DESC,
                s.prefix_match DESC,
                s.primary_tokens_match DESC,
                s.all_tokens_match DESC,
                (s.alt_tokens_match OR s.homoglyph_tokens_match OR s.translit_tokens_match) DESC,
                s.code_partial_match DESC,
                s.sort_name,
                s.id
            LIMIT {maxRows}
            """).ToListAsync(ct);

        if (ids.Count > 0 || !parsed.AllowFuzzyFallback)
        {
            return ids;
        }

        // Typo-tolerant pg_trgm fallback when strict/token/layout/homoglyph search found nothing for human words.
        var fuzzyTerm = parsed.FuzzyTerm;
        var altFuzzyTerm = parsed.AltFuzzyTerm ?? string.Empty;
        var fuzzyLimit = limit is > 0 ? limit.Value : DefaultFuzzyCap;

        return await db.Database.SqlQuery<Guid>($"""
            WITH candidates AS (
                SELECT
                    p.id,
                    coalesce(nullif(p.display_name, ''), p.name) AS sort_name,
                    greatest(
                        word_similarity({fuzzyTerm}, lower(translate(concat_ws(' ', p.name, coalesce(p.display_name, ''), coalesce(p.brand, ''), coalesce(c.name, ''), p.sku), {apostropheFrom}, {apostropheTo}))),
                        CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, lower(translate(concat_ws(' ', p.name, coalesce(p.display_name, ''), coalesce(p.brand, ''), coalesce(c.name, ''), p.sku), {apostropheFrom}, {apostropheTo}))) ELSE 0::real END
                    ) AS sim
                FROM catalog.products p
                LEFT JOIN catalog.categories c ON c.id = p.category_id
                WHERE p.is_archived = {archived}
            )
            SELECT id AS "Value"
            FROM candidates
            WHERE sim >= {FuzzyThreshold}
            ORDER BY sim DESC, sort_name, id
            LIMIT {fuzzyLimit}
            """).ToListAsync(ct);
    }
}
