using System.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Console.Features.Accounting;

public sealed record InventoryReport(Guid Id,string SourceId,string Kind,DateOnly? Day,string? StoreName,int Rows,int? FirstRow);
public sealed record InventoryRow(int Position,string? Code,string? Title,string? Unit,string? QuantityText,
    decimal? Quantity,decimal? Booked,Guid? ProductId,string? ProductName,Guid? StoreId,string Status,Guid? OpeningId,Guid? OpeningOrgId);
public sealed record InventorySelection(int Position,Guid ProductId,decimal Quantity);
public sealed record ConfirmInventory(Guid OrgId,Guid StoreId,List<InventorySelection>? Lines);
public sealed record InventoryCount(string Status,int Count);
public sealed record InventoryPage(List<InventoryRow> Items,int Total,List<InventoryCount> Counts);

internal static class InventoryReview
{
    internal static void Map(RouteGroupBuilder group)
    {
        InactiveInventoryProducts.Map(group);
        group.MapGet("/inventory-reports",Reports).WithName("ConsoleInventoryReports");
        group.MapGet("/inventory-reports/{id:guid}",Rows).WithName("ConsoleInventoryRows").Produces<InventoryPage>();
        group.MapPost("/inventory-reports/{id:guid}/confirm",Confirm).WithName("ConsoleConfirmInventory")
            .RequirePermission(PermissionKeys.AccountingOpening).Produces<int>();
    }

    private static Task<List<InventoryReport>> Reports(PoliValkoDbContext db,CancellationToken ct) =>
        db.Database.SqlQuery<InventoryReport>($"""
            SELECT r.id,r.source_id,r.kind,r.day,r.store_name,count(l.position)::int AS rows,r.first_row
            FROM accounting.inventory_reports r LEFT JOIN accounting.inventory_lines l ON l.report_id=r.id
            GROUP BY r.id ORDER BY r.day DESC NULLS LAST,CASE r.kind WHEN 'cutover' THEN 0 WHEN 'balances' THEN 1 ELSE 2 END,
                r.store_name,r.first_row NULLS LAST,r.source_id,r.id
            """).ToListAsync(ct);

    private static IQueryable<InventoryRow> Review(PoliValkoDbContext db,Guid id,Guid? org) =>
        // The site name the catalog shows, not the DNTrade text the product was imported under.
        db.Database.SqlQuery<InventoryRow>($"""
            SELECT r."position",r.code,r.title,r.unit,r.quantity_text,r.quantity,r.booked,r.product_id,
                coalesce(nullif(p.display_name,''),r.product_name) AS product_name,r.store_id,r.status,r.opening_id,r.opening_org_id
            FROM accounting.inventory_review({id},{org}::uuid) r LEFT JOIN catalog.products p ON p.id=r.product_id
            """);

    private sealed record InventoryRowScored(
        int Position,
        string? Code,
        string? Title,
        string? Unit,
        string? QuantityText,
        decimal? Quantity,
        decimal? Booked,
        Guid? ProductId,
        string? ProductName,
        Guid? StoreId,
        string Status,
        Guid? OpeningId,
        Guid? OpeningOrgId,
        string SortTitle,
        int SearchRank,
        float FuzzyScore)
    {
        public InventoryRow ToDto() => new(
            Position, Code, Title, Unit, QuantityText, Quantity, Booked, ProductId, ProductName, StoreId, Status, OpeningId, OpeningOrgId);
    }

    private static async Task<IResult> Rows(
        Guid id,
        Guid? org,
        string? q,
        string? status,
        string? amount,
        PoliValkoDbContext db,
        int page = 1,
        int? pageSize = null,
        string? sort = null,
        CancellationToken ct = default)
    {
        status = AccountingSearch.NullIfBlank(status);
        amount = AccountingSearch.NullIfBlank(amount);
        sort = AccountingSearch.NullIfBlank(sort)?.ToLowerInvariant();

        if (page is < 1 or > 1_000_000 || q is { Length: > 160 } ||
            amount is not (null or "positive" or "zero" or "negative") ||
            status is not (null or "review" or "ready" or "confirmed" or "reference" or "incomplete" or "store" or "duplicate" or "unmatched" or "quantity" or "difference" or "reserved" or "existing") ||
            sort is not (null or "position_asc" or "code_asc" or "title_asc" or "title_desc" or "qty_desc" or "qty_asc" or "status_asc" or "relevance"))
            return Results.BadRequest();

        var size = AccountingSearch.ClampPageSize(pageSize);
        var search = AccountingSearch.Build(q, enableBarcodeParsing: true);

        IQueryable<InventoryRowScored> rows;
        if (!search.HasQuery)
        {
            rows = db.Database.SqlQuery<InventoryRowScored>($"""
                SELECT r."position", r.code, r.title, r.unit, r.quantity_text, r.quantity, r.booked, r.product_id,
                       coalesce(nullif(p.display_name, ''), r.product_name) AS product_name,
                       r.store_id, r.status, r.opening_id, r.opening_org_id,
                       coalesce(nullif(p.display_name, ''), r.product_name, r.title, '') AS sort_title,
                       0::int AS search_rank,
                       0::real AS fuzzy_score
                FROM accounting.inventory_review({id}, {org}::uuid) r
                LEFT JOIN catalog.products p ON p.id = r.product_id
                WHERE ({amount}::text IS NULL
                       OR ({amount}::text = 'positive' AND r.quantity > 0)
                       OR ({amount}::text = 'zero' AND r.quantity = 0)
                       OR ({amount}::text = 'negative' AND r.quantity < 0))
                """);
        }
        else
        {
            var lower = search.Lower;
            var layoutAlt = search.LayoutAlt;
            var compactCode = search.CompactCode;
            var altCompactCode = search.AltCompactCode;
            var homoglyphCompact = search.HomoglyphCompactCode;
            var barcodeCandidates = search.BarcodeCandidates;
            var barcodeAttrNames = SearchBarcodeParser.BarcodeAttributeNames;
            var codeAttrNames = SearchBarcodeParser.CodeAttributeNames;
            var barcodeAndCodeAttrNames = AccountingSearch.BarcodeAndCodeAttributeNames;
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
            var hasBarcodes = search.HasBarcodes;
            var hasFallbackLiteral = search.HasFallbackLiteral;
            var isBarcodeOnlyIntent = search.IsBarcodeOnlyIntent;
            var allowFuzzy = search.AllowFuzzy;
            var fuzzyTerm = search.FuzzyTerm;
            var altFuzzyTerm = search.AltFuzzyTerm;
            var fuzzyThreshold = search.FuzzyThreshold;

            rows = db.Database.SqlQuery<InventoryRowScored>($"""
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
                prepared AS (
                    SELECT r."position", r.code, r.title, r.unit, r.quantity_text, r.quantity, r.booked, r.product_id,
                           coalesce(nullif(p.display_name, ''), r.product_name) AS product_name,
                           r.store_id, r.status, r.opening_id, r.opening_org_id,
                           coalesce(nullif(p.display_name, ''), r.product_name, r.title, '') AS sort_title,
                           lower(trim(coalesce(r.code, ''))) AS code_norm,
                           lower(trim(coalesce(p.sku, ''))) AS sku_norm,
                           translate(lower(coalesce(nullif(p.display_name, ''), r.product_name, r.title, '')), {normFrom}, {normTo}) AS sort_title_norm,
                           lower(coalesce(nullif(p.source_code, ''), CASE WHEN p.navkolo_id LIKE 'dntrade-code:%' THEN substr(p.navkolo_id, 14) END, '')) AS internal_code,
                           regexp_replace(lower(concat_ws(' ', coalesce(r.code, ''), coalesce(p.sku, ''))), '[^a-zа-яіїєґ0-9]+', '', 'g') AS codes_compact,
                           (r.product_id IS NOT NULL AND EXISTS (
                               SELECT 1 FROM catalog.product_attributes a
                               WHERE a.product_id = r.product_id
                                 AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                                 AND (
                                     replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                     OR (length(replace(trim(a.value), ' ', '')) = 15
                                         AND left(replace(lower(trim(a.value)), ' ', ''), 13) = ANY({barcodeCandidates}))
                                     OR (length(replace(trim(a.value), ' ', '')) = 15
                                         AND length(trim(coalesce(p.sku, ''))) BETWEEN 3 AND 6
                                         AND left(replace(lower(trim(a.value)), ' ', ''), length(trim(coalesce(p.sku, '')))) = lower(trim(coalesce(p.sku, '')))
                                         AND EXISTS (
                                             SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                             WHERE length(bc) >= 12
                                               AND substr(replace(lower(trim(a.value)), ' ', ''), length(trim(coalesce(p.sku, ''))) + 1) = left(bc, 15 - length(trim(coalesce(p.sku, ''))))
                                         ))
                                 )
                           )) AS exact_barcode,
                           (
                               lower(trim(coalesce(r.code, ''))) = {lower}
                               OR (nullif(trim(r.code), '') IS NOT NULL AND replace(lower(trim(r.code)), ' ', '') = ANY({barcodeCandidates}))
                               OR (p.id IS NOT NULL AND (
                                   lower(trim(p.sku)) = {lower}
                                   OR lower(trim(p.sku)) = ANY({barcodeCandidates})
                                   OR lower(trim(coalesce(p.source_code, ''))) = {lower}
                                   OR lower(trim(p.navkolo_id)) = {lower}
                                   OR lower(trim(p.navkolo_id)) = 'dntrade-code:' || {lower}
                                   OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                   OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                   OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                   OR EXISTS (
                                       SELECT 1 FROM catalog.product_attributes a
                                       WHERE a.product_id = p.id
                                         AND lower(trim(a.name)) = ANY({codeAttrNames})
                                         AND (lower(btrim(a.name)) <> 'артикул dntrade' OR p.sku = p.source_code OR p.navkolo_id = 'dntrade-code:' || p.sku)
                                         AND (
                                             replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                             OR ({compactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                             OR ({altCompactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                             OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                         )
                                   )
                                   OR EXISTS (
                                       SELECT 1 FROM accounting.supplier_offers so
                                       WHERE so.product_id = p.id AND {compactCode} <> ''
                                         AND regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode}
                                   )
                               ))
                           ) AS exact_code,
                           translate(lower(concat_ws(' ',
                               coalesce(r.code, ''),
                               coalesce(r.title, ''),
                               coalesce(r.product_name, ''),
                               coalesce(p.name, ''),
                               coalesce(p.display_name, ''),
                               coalesce(p.sku, ''),
                               coalesce(p.brand, ''),
                               coalesce(cp.path_text, cat.name, '')
                           )), {normFrom}, {normTo}) AS primary_text,
                           translate(lower(concat_ws(' ',
                               coalesce(r.code, ''),
                               coalesce(r.title, ''),
                               coalesce(r.product_name, ''),
                               coalesce(r.unit, ''),
                               coalesce(p.name, ''),
                               coalesce(p.display_name, ''),
                               coalesce(p.sku, ''),
                               coalesce(p.brand, ''),
                               (SELECT string_agg(so.supplier_sku, ' ') FROM accounting.supplier_offers so WHERE so.product_id = p.id),
                               p.source_code,
                               coalesce(p.navkolo_id, ''),
                               coalesce(cp.path_text, cat.name, ''),
                               coalesce((SELECT string_agg(a.name || ' ' || a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = r.product_id), '')
                           )), {normFrom}, {normTo}) AS full_text
                    FROM accounting.inventory_review({id}, {org}::uuid) r
                    LEFT JOIN catalog.products p ON p.id = r.product_id
                    LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                    LEFT JOIN cat_path cp ON cp.id = p.category_id
                    WHERE ({amount}::text IS NULL
                           OR ({amount}::text = 'positive' AND r.quantity > 0)
                           OR ({amount}::text = 'zero' AND r.quantity = 0)
                           OR ({amount}::text = 'negative' AND r.quantity < 0))
                ),
                scored AS (
                    SELECT pr.*,
                           (
                               strpos(pr.code_norm, {lower}) = 1
                               OR strpos(pr.sku_norm, {lower}) = 1
                               OR strpos(pr.sort_title_norm, {lower}) = 1
                               OR ({layoutAlt} <> '' AND strpos(pr.sort_title_norm, {layoutAlt}) = 1)
                           ) AS prefix_match,
                           (
                               ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(pr.primary_text, tok) = 0))
                               OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(pr.primary_text, tok) = 0))
                           ) AS primary_tokens_match,
                           (
                               ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(pr.full_text, tok) = 0))
                               OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0))
                               OR (({hasFallbackLiteral} OR {isBarcodeOnlyIntent}) AND strpos(pr.full_text, {lower}) > 0)
                               OR ({isBarcodeOnlyIntent} AND {hasBarcodes} AND EXISTS (SELECT 1 FROM unnest({barcodeCandidates}) AS bc WHERE length(bc) >= 6 AND strpos(pr.full_text, bc) > 0))
                           ) AS all_tokens_match,
                           ({hasAltTokens} AND NOT EXISTS (SELECT 1 FROM unnest({altTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0)) AS alt_tokens_match,
                           ({hasHomoglyphTokens} AND NOT EXISTS (SELECT 1 FROM unnest({homoglyphTokens}) AS tok WHERE strpos(translate(pr.full_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0)) AS homoglyph_tokens_match,
                           ({hasTranslitTokens} AND NOT EXISTS (SELECT 1 FROM unnest({translitTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0)) AS translit_tokens_match,
                           (
                               ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.codes_compact, {compactCode}) > 0)
                               OR (length({compactCode}) >= 3 AND EXISTS (
                                   SELECT 1 FROM accounting.supplier_offers so
                                   WHERE so.product_id = pr.product_id
                                     AND strpos(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {compactCode}) > 0
                               ))
                               OR (length({lower}) >= 2 AND strpos(pr.internal_code, {lower}) = 1)
                               OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.codes_compact, {altCompactCode}) > 0)
                               OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.codes_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                               OR (pr.product_id IS NOT NULL AND EXISTS (
                                   SELECT 1 FROM catalog.product_attributes a
                                   WHERE a.product_id = pr.product_id
                                     AND lower(trim(a.name)) = ANY({barcodeAndCodeAttrNames})
                                     AND (
                                         EXISTS (
                                             SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                             WHERE length(bc) >= 3 AND strpos(replace(lower(a.value), ' ', ''), bc) > 0
                                         )
                                         OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                                     )
                               ))
                           ) AS code_partial_match,
                           GREATEST(
                               CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.primary_text) ELSE 0::real END,
                               CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.primary_text) ELSE 0::real END
                           ) AS fuzzy_score
                    FROM prepared pr
                )
                SELECT s."position", s.code, s.title, s.unit, s.quantity_text, s.quantity, s.booked, s.product_id,
                       s.product_name, s.store_id, s.status, s.opening_id, s.opening_org_id, s.sort_title,
                       CASE
                           WHEN s.exact_barcode THEN 6
                           WHEN s.exact_code THEN 5
                           WHEN s.prefix_match THEN 4
                           WHEN s.primary_tokens_match THEN 3
                           WHEN s.all_tokens_match THEN 2
                           WHEN s.alt_tokens_match OR s.homoglyph_tokens_match OR s.translit_tokens_match OR s.code_partial_match THEN 1
                           ELSE 0
                       END::int AS search_rank,
                       s.fuzzy_score
                FROM scored s
                WHERE s.exact_barcode
                   OR s.exact_code
                   OR s.prefix_match
                   OR s.primary_tokens_match
                   OR s.all_tokens_match
                   OR s.alt_tokens_match
                   OR s.homoglyph_tokens_match
                   OR s.translit_tokens_match
                   OR s.code_partial_match
                   OR ({allowFuzzy} AND s.fuzzy_score >= {fuzzyThreshold})
                """);
        }

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var counts = await rows.GroupBy(r => r.Status).Select(g => new InventoryCount(g.Key, g.Count())).ToListAsync(ct);

        var filtered = rows;
        if (status == "review") filtered = filtered.Where(r => r.Status != "ready" && r.Status != "confirmed" && r.Status != "reference");
        else if (status != null) filtered = filtered.Where(r => r.Status == status);

        var effectiveSort = sort ?? (search.HasQuery ? "relevance" : "position_asc");
        IOrderedQueryable<InventoryRowScored> ordered = effectiveSort switch
        {
            "code_asc" => filtered.OrderBy(r => r.Code == null).ThenBy(r => r.Code).ThenBy(r => r.Position),
            "title_asc" => filtered.OrderBy(r => r.SortTitle).ThenBy(r => r.Position),
            "title_desc" => filtered.OrderByDescending(r => r.SortTitle).ThenBy(r => r.Position),
            "qty_desc" => filtered.OrderBy(r => r.Quantity == null).ThenByDescending(r => r.Quantity).ThenBy(r => r.Position),
            "qty_asc" => filtered.OrderBy(r => r.Quantity == null).ThenBy(r => r.Quantity).ThenBy(r => r.Position),
            "status_asc" => filtered.OrderBy(r => r.Status).ThenBy(r => r.Position),
            "relevance" => filtered.OrderByDescending(r => r.SearchRank).ThenByDescending(r => r.FuzzyScore).ThenBy(r => r.Position),
            _ => filtered.OrderBy(r => r.Position),
        };

        var items = (await ordered.Skip((page - 1) * size).Take(size).ToListAsync(ct)).Select(r => r.ToDto()).ToList();
        var total = counts.Where(c => status == null || c.Status == status || (status == "review" && c.Status is not ("ready" or "confirmed" or "reference"))).Sum(c => c.Count);
        await tx.CommitAsync(ct);
        return Results.Ok(new InventoryPage(items, total, counts));
    }

    private static async Task<IResult> Confirm(Guid id,ConfirmInventory input,PoliValkoDbContext db,IAuditLog audit,CancellationToken ct)
    {
        if(input.Lines is not {Count:>0 and <=50} lines || lines.Any(l=>l==null || l.Position<1) ||
            lines.Select(l=>l.Position).Distinct().Count()!=lines.Count) return Results.BadRequest();
        var positions=lines.Select(l=>l.Position).ToArray();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        if(!await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM accounting.references WHERE id={input.OrgId} AND kind='organization'").AnyAsync(ct))
            return Results.BadRequest();
        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM accounting.inventory_lines WHERE report_id={id} AND position=ANY({positions}) ORDER BY position FOR UPDATE
            """,ct);
        var current=await Review(db,id,input.OrgId).Where(r=>positions.Contains(r.Position)).ToDictionaryAsync(r=>r.Position,ct);
        if(lines.Any(l=>!current.TryGetValue(l.Position,out var row) || row.StoreId!=input.StoreId || row.Quantity!=l.Quantity ||
            row.ProductId!=l.ProductId || !(row.Status=="ready" || row.Status=="confirmed" && row.OpeningOrgId==input.OrgId))) return Conflict();
        var pending=current.Values.Where(r=>r.Status=="ready").OrderBy(r=>r.ProductId).ToList();
        var productIds=pending.Select(r=>r.ProductId!.Value).ToArray();
        var amounts=pending.Select(r=>r.Quantity!.Value).ToArray();
        var rowNumbers=pending.Select(r=>r.Position).ToArray();
        if (pending.Count>0)
        {
            var added=await db.Database.ExecuteSqlAsync($"""
                WITH selected AS (SELECT * FROM unnest({productIds}::uuid[],{amounts}::numeric[],{rowNumbers}::int[]) s(product_id,quantity,position)),
                stock AS (INSERT INTO accounting.warehouse_stock(org_id,store_id,product_id,quantity)
                    SELECT {input.OrgId},{input.StoreId},product_id,quantity FROM selected ORDER BY product_id
                    ON CONFLICT DO NOTHING RETURNING *),
                openings AS (INSERT INTO accounting.stock_openings(id,org_id,store_id,product_id,quantity,day,reference)
                    SELECT gen_random_uuid(),s.org_id,s.store_id,s.product_id,s.quantity,r.day,r.source_id||' · '||v.position
                    FROM stock s JOIN selected v USING(product_id) JOIN accounting.inventory_reports r ON r.id={id}
                    RETURNING id,store_id,product_id)
                INSERT INTO accounting.inventory_confirmations(report_id,position,opening_id,source_account,store_id,product_id)
                SELECT r.id,v.position,o.id,r.source_account,o.store_id,o.product_id FROM openings o JOIN selected v USING(product_id)
                JOIN accounting.inventory_reports r ON r.id={id} ORDER BY o.product_id ON CONFLICT DO NOTHING
                """,ct);
            if(added!=pending.Count) return Conflict();
            audit.Record("accounting.inventory_openings_confirmed","InventoryReport",id.ToString(),new {input.OrgId,input.StoreId,Positions=rowNumbers});
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(lines.Count);
    }
    private static IResult Conflict()=>Results.Problem(detail:"Вибрані рядки змінилися або вже мають рух. Оновіть таблицю й перевірте організацію.",statusCode:409);
}
