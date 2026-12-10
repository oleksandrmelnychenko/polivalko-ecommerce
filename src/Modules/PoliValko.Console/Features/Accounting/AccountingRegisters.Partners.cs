using System.Data;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Console.Features.Accounting;

public static partial class AccountingRegisters
{
    private static async Task<IResult> PartnerDetail(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        var partner = await AllPartners(db).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (partner == null) return Results.NotFound();
        var agreements = await db.Database.SqlQuery<AgreementRow>($"""
            SELECT a->>'external_id' AS id,a->>'title' AS title,a->>'currency_iso' AS currency
            FROM accounting.partners p CROSS JOIN LATERAL jsonb_array_elements(
                CASE WHEN jsonb_typeof(p.details->'agreements')='array' THEN p.details->'agreements' ELSE '[]' END) a
            WHERE p.id={id}
            """).ToListAsync(ct);
        var merged = await AllPartners(db).Where(p => p.MergedInto == id).OrderBy(p => p.Title).ThenBy(p => p.Id).ToListAsync(ct);
        var namesakes = await db.Database.SqlQuery<PartnerRow>($"""
            SELECT id,title,kind,source_account,source_id,details->'category'->>'title' AS category,source_title,note,merged_into,phone,discount_percent
            FROM accounting.partners WHERE id IN (SELECT second_id FROM accounting.partner_distinct WHERE first_id={id}
                UNION SELECT first_id FROM accounting.partner_distinct WHERE second_id={id})
            """).OrderBy(p => p.Title).ThenBy(p => p.Id).ToListAsync(ct);
        return Results.Ok(new PartnerCard(partner, agreements, merged, namesakes));
    }

    private static async Task<IResult> Partners(PoliValkoDbContext db, string? q = null, int page = 1,
        int? pageSize = null, int? limit = null, string? role = null, string? sort = null, CancellationToken ct = default)
    {
        role = AccountingSearch.NullIfBlank(role)?.ToLowerInvariant();
        sort = AccountingSearch.NullIfBlank(sort)?.ToLowerInvariant();
        if (InvalidPage(page, q) || role is not (null or "supplier" or "client") ||
            sort is not (null or "title_asc" or "title_desc" or "relevance"))
            return Invalid();

        var size = AccountingSearch.ClampPageSize(pageSize ?? limit);
        var search = AccountingSearch.Build(q, enableBarcodeParsing: false);

        if (!search.HasQuery)
        {
            // A merged card lives on as an alias of its main card and is no longer offered for a choice.
            var baseRows = db.Database.SqlQuery<PartnerRow>($"""
                SELECT p.id, p.title, p.kind, p.source_account, p.source_id,
                       p.details->'category'->>'title' AS category, p.source_title, p.note, p.merged_into,
                       p.phone, p.discount_percent
                FROM accounting.partners p
                WHERE p.merged_into IS NULL
                  AND ({role}::text IS NULL
                       OR ({role}::text = 'supplier' AND (
                           coalesce(p.details->'category'->>'title', '') ~* 'постачальн|supplier'
                           OR EXISTS (SELECT 1 FROM accounting.supplier_offers so WHERE so.partner_id = p.id)
                       ))
                       OR ({role}::text = 'client' AND coalesce(p.details->'category'->>'title', '') ~* 'клієнт|покупц|client|customer'))
                """);
            var orderedBase = sort == "title_desc"
                ? baseRows.OrderByDescending(p => p.Title).ThenByDescending(p => p.Id)
                : baseRows.OrderBy(p => p.Title).ThenBy(p => p.Id);
            return await Page(db, orderedBase, page, size, ct);
        }

        var lower = search.Lower;
        var layoutAlt = search.LayoutAlt;
        var compactCode = search.CompactCode;
        var altCompactCode = search.AltCompactCode;
        var homoglyphCompact = search.HomoglyphCompactCode;
        var phoneDigits = search.PhoneDigits;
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
        var hasPhoneDigits = search.HasPhoneDigits;
        var hasFallbackLiteral = search.HasFallbackLiteral;
        var allowFuzzy = search.AllowFuzzy;
        var fuzzyTerm = search.FuzzyTerm;
        var altFuzzyTerm = search.AltFuzzyTerm;
        var fuzzyThreshold = search.FuzzyThreshold;
        var isTitleAsc = sort == "title_asc";
        var isTitleDesc = sort == "title_desc";
        var computeFuzzy = allowFuzzy || (!isTitleAsc && !isTitleDesc);
        var offset = (page - 1) * size;

        Task<List<PartnerSearchPagedRow>> QueryPartnersPageAsync(int take, int skip) =>
            db.Database.SqlQuery<PartnerSearchPagedRow>($"""
                WITH alias_agg AS (
                    SELECT
                        alias.merged_into AS main_id,
                        string_agg(concat_ws(' ',
                            alias.title,
                            coalesce(alias.source_title, ''),
                            alias.source_id,
                            coalesce(alias.phone, ''),
                            coalesce(alias.note, ''),
                            coalesce(alias.details->'category'->>'title', '')
                        ), ' ') AS primary_alias,
                        string_agg(concat_ws(' ',
                            alias.title,
                            coalesce(alias.source_title, ''),
                            alias.source_id,
                            coalesce(alias.phone, ''),
                            coalesce(alias.note, ''),
                            coalesce(alias.details->'category'->>'title', ''),
                            coalesce(alias.details::text, '')
                        ), ' ') AS full_alias
                    FROM accounting.partners alias
                    WHERE alias.merged_into IS NOT NULL
                    GROUP BY alias.merged_into
                ),
                prepared AS (
                    SELECT
                        p.id, p.title, p.kind, p.source_account, p.source_id,
                        p.details->'category'->>'title' AS category, p.source_title, p.note, p.merged_into,
                        p.phone, p.phone_digits, p.discount_percent,
                        translate(regexp_replace(lower(p.title), '[[:space:]  ]+', ' ', 'g'), {normFrom}, {normTo}) AS title_norm,
                        lower(trim(p.source_id)) AS source_id_norm,
                        regexp_replace(lower(p.source_id), '[^a-zа-яіїєґ0-9]+', '', 'g') AS source_id_compact,
                        translate(regexp_replace(lower(concat_ws(' ',
                            p.title,
                            coalesce(p.source_title, ''),
                            p.source_id,
                            coalesce(p.phone, ''),
                            coalesce(p.note, ''),
                            coalesce(p.details->'category'->>'title', ''),
                            coalesce(aa.primary_alias, '')
                        )), '[[:space:]  ]+', ' ', 'g'), {normFrom}, {normTo}) AS primary_text,
                        translate(regexp_replace(lower(concat_ws(' ',
                            p.title,
                            coalesce(p.source_title, ''),
                            p.source_id,
                            coalesce(p.phone, ''),
                            coalesce(p.note, ''),
                            coalesce(p.details->'category'->>'title', ''),
                            coalesce(p.details::text, ''),
                            coalesce(aa.full_alias, '')
                        )), '[[:space:]  ]+', ' ', 'g'), {normFrom}, {normTo}) AS full_text,
                        coalesce(p.details::text, '') AS details_text
                    FROM accounting.partners p
                    LEFT JOIN alias_agg aa ON aa.main_id = p.id
                    WHERE p.merged_into IS NULL
                      AND ({role}::text IS NULL
                           OR ({role}::text = 'supplier' AND (
                               coalesce(p.details->'category'->>'title', '') ~* 'постачальн|supplier'
                               OR EXISTS (SELECT 1 FROM accounting.supplier_offers so WHERE so.partner_id = p.id)
                           ))
                           OR ({role}::text = 'client' AND coalesce(p.details->'category'->>'title', '') ~* 'клієнт|покупц|client|customer'))
                ),
                scored AS (
                    SELECT
                        pr.id, pr.title, pr.kind, pr.source_account, pr.source_id, pr.category, pr.source_title, pr.note, pr.merged_into, pr.phone, pr.discount_percent,
                        (
                            pr.title_norm = {lower}
                            OR pr.source_id_norm = {lower}
                            OR ({hasPhoneDigits} AND pr.phone_digits IS NOT NULL AND (pr.phone_digits = {phoneDigits} OR right(pr.phone_digits, 9) = right({phoneDigits}, 9)))
                            OR ({compactCode} <> '' AND length({compactCode}) >= 2 AND pr.source_id_compact = {compactCode})
                            OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND translate(pr.source_id_compact, {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                        ) AS exact_match,
                        (
                            strpos(pr.title_norm, {lower}) = 1
                            OR strpos(pr.source_id_norm, {lower}) = 1
                            OR ({layoutAlt} <> '' AND strpos(pr.title_norm, {layoutAlt}) = 1)
                        ) AS prefix_match,
                        (
                            ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(pr.primary_text, tok) = 0))
                            OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(pr.primary_text, tok) = 0))
                        ) AS primary_tokens_match,
                        (
                            ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(pr.full_text, tok) = 0))
                            OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0))
                            OR ({hasFallbackLiteral} AND strpos(pr.full_text, {lower}) > 0)
                        ) AS all_tokens_match,
                        ({hasAltTokens} AND NOT EXISTS (SELECT 1 FROM unnest({altTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0)) AS alt_tokens_match,
                        ({hasHomoglyphTokens} AND NOT EXISTS (SELECT 1 FROM unnest({homoglyphTokens}) AS tok WHERE strpos(translate(pr.full_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0)) AS homoglyph_tokens_match,
                        ({hasTranslitTokens} AND NOT EXISTS (SELECT 1 FROM unnest({translitTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0)) AS translit_tokens_match,
                        ({hasPhoneDigits} AND (
                            (pr.phone_digits IS NOT NULL AND strpos(pr.phone_digits, {phoneDigits}) > 0)
                            OR strpos(regexp_replace(pr.details_text, '[^0-9]+', '', 'g'), {phoneDigits}) > 0
                        )) AS phone_match,
                        (
                            ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(pr.source_id_compact, {compactCode}) > 0)
                            OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 3 AND strpos(pr.source_id_compact, {altCompactCode}) > 0)
                            OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(pr.source_id_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                        ) AS code_partial_match,
                        CASE WHEN {computeFuzzy} THEN
                            GREATEST(
                                CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.primary_text) ELSE 0::real END,
                                CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.primary_text) ELSE 0::real END
                            )
                        ELSE 0::real END AS fuzzy_score
                    FROM prepared pr
                ),
                filtered AS (
                    SELECT
                        s.id, s.title, s.kind, s.source_account, s.source_id, s.category, s.source_title, s.note, s.merged_into, s.phone, s.discount_percent,
                        CASE
                            WHEN s.exact_match THEN 5
                            WHEN s.prefix_match THEN 4
                            WHEN s.primary_tokens_match THEN 3
                            WHEN s.all_tokens_match THEN 2
                            WHEN s.alt_tokens_match OR s.homoglyph_tokens_match OR s.translit_tokens_match OR s.phone_match OR s.code_partial_match THEN 1
                            ELSE 0
                        END::int AS search_rank,
                        s.fuzzy_score
                    FROM scored s
                    WHERE s.exact_match
                       OR s.prefix_match
                       OR s.primary_tokens_match
                       OR s.all_tokens_match
                       OR s.alt_tokens_match
                       OR s.homoglyph_tokens_match
                       OR s.translit_tokens_match
                       OR s.phone_match
                       OR s.code_partial_match
                       OR ({allowFuzzy} AND s.fuzzy_score >= {fuzzyThreshold})
                )
                SELECT
                    f.id, f.title, f.kind, f.source_account, f.source_id, f.category, f.source_title, f.note, f.merged_into, f.phone, f.discount_percent,
                    count(*) OVER()::int AS total_count
                FROM filtered f
                ORDER BY
                    CASE WHEN NOT {isTitleAsc} AND NOT {isTitleDesc} THEN f.search_rank END DESC,
                    CASE WHEN NOT {isTitleAsc} AND NOT {isTitleDesc} THEN f.fuzzy_score END DESC,
                    CASE WHEN {isTitleDesc} THEN f.title END DESC,
                    CASE WHEN {isTitleDesc} THEN f.id END DESC,
                    f.title ASC,
                    f.id ASC
                LIMIT {take} OFFSET {skip}
                """).ToListAsync(ct);

        var pagedRows = await QueryPartnersPageAsync(size, offset);
        int total;
        if (pagedRows.Count > 0)
        {
            total = pagedRows[0].TotalCount;
        }
        else if (page > 1)
        {
            var probe = await QueryPartnersPageAsync(1, 0);
            total = probe.Count > 0 ? probe[0].TotalCount : 0;
        }
        else
        {
            total = 0;
        }

        return Results.Ok(new RegisterPage<PartnerRow>(pagedRows.Select(r => r.ToDto()).ToList(), total));
    }

    private sealed record PartnerReconciliationEntry(
        Guid? OrgId,
        string Organization,
        string Currency,
        DateOnly Day,
        int SortOrder,
        Guid RowId,
        string Title,
        decimal Debit,
        decimal Credit);

    private static string FormatMoney(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static async Task<IResult> PartnerReconciliation(
        Guid id,
        PoliValkoDbContext db,
        DateOnly? from = null,
        DateOnly? to = null,
        CancellationToken ct = default)
    {
        if (from.HasValue && to.HasValue && from.Value > to.Value)
            return Invalid();

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var partner = await AllPartners(db).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (partner is null) return Results.NotFound();

        var effectiveId = partner.MergedInto ?? partner.Id;
        var effectiveTitle = partner.MergedInto is null
            ? partner.Title
            : (await AllPartners(db).SingleOrDefaultAsync(p => p.Id == effectiveId, ct))?.Title ?? partner.Title;

        var entries = await db.Database.SqlQuery<PartnerReconciliationEntry>($"""
            WITH partner_aliases AS (
                SELECT p.source_account, lower(p.source_id) AS source_id_lower
                FROM accounting.partners p
                WHERE (p.id = {effectiveId} OR p.merged_into = {effectiveId})
                  AND p.source_account <> 'polivalko-native'
                  AND (
                      SELECT count(*)
                      FROM accounting.partners p2
                      WHERE p2.source_account = p.source_account
                        AND lower(p2.source_id) = lower(p.source_id)
                  ) = 1
            ),
            legacy_docs AS (
                SELECT doc.id, doc.entity_type, doc.kind, doc.number, doc.day, doc.status,
                       doc.source_account, doc.source_id, doc.organization, doc.organization_id,
                       doc.currency, doc.total, doc.details
                FROM partner_aliases pa
                JOIN accounting.documents doc
                  ON doc.source_account = pa.source_account
                 AND lower(doc.partner_ref) = pa.source_id_lower
                WHERE doc.native_partner_id IS NULL
                UNION ALL
                SELECT doc.id, doc.entity_type, doc.kind, doc.number, doc.day, doc.status,
                       doc.source_account, doc.source_id, doc.organization, doc.organization_id,
                       doc.currency, doc.total, doc.details
                FROM accounting.documents doc
                WHERE doc.native_partner_id = {effectiveId}
                  AND doc.source_account <> 'polivalko-native'
            ),
            raw_entries AS (
                -- 1. Confirmed opening balances (native)
                SELECT o.org_id AS org_id,
                       org.title AS organization,
                       'UAH'::text AS currency,
                       o.day,
                       10 AS sort_order,
                       o.id AS row_id,
                       ('Початковий борг (рядок ' || o.position::text || ')')::text AS title,
                       CASE WHEN o.direction = 'receivable' THEN o.amount ELSE 0::numeric END AS debit,
                       CASE WHEN o.direction = 'payable' THEN o.amount ELSE 0::numeric END AS credit
                FROM accounting.partner_openings o
                JOIN accounting.references org ON org.id = o.org_id
                WHERE o.partner_id = {effectiveId}

                UNION ALL

                -- 2. Native posted invoices & returns
                SELECT d.native_org_id AS org_id,
                       coalesce(org.title, nullif(trim(d.organization), ''), '—') AS organization,
                       CASE lower(btrim(coalesce(d.currency, '')))
                           WHEN '' THEN 'UAH'
                           WHEN '980' THEN 'UAH'
                           WHEN 'uah' THEN 'UAH'
                           WHEN '840' THEN 'USD'
                           WHEN '978' THEN 'EUR'
                           ELSE upper(btrim(d.currency))
                       END AS currency,
                       d.day,
                       20 AS sort_order,
                       d.id AS row_id,
                       ((CASE
                           WHEN d.entity_type = 'supplierReturn' THEN 'Повернення постачальнику'
                           WHEN d.entity_type = 'customerReturn' THEN 'Повернення'
                           WHEN d.kind = 'out' THEN 'Видаткова накладна'
                           ELSE 'Прибуткова накладна'
                         END) || ' № ' || coalesce(nullif(d.number, ''), d.source_id))::text AS title,
                       CASE WHEN d.kind IN ('out', 'supplierReturn') THEN d.total ELSE 0::numeric END AS debit,
                       CASE WHEN d.kind IN ('in', 'customerReturn') THEN d.total ELSE 0::numeric END AS credit
                FROM accounting.documents d
                LEFT JOIN accounting.references org ON org.id = d.native_org_id
                WHERE d.source_account = 'polivalko-native'
                  AND d.native_partner_id = {effectiveId}
                  AND d.status = 'posted'
                  AND d.day IS NOT NULL
                  AND d.total IS NOT NULL
                  AND ((d.entity_type = 'invoice' AND d.kind IN ('in', 'out'))
                       OR (d.entity_type IN ('customerReturn', 'supplierReturn') AND d.kind = d.entity_type))

                UNION ALL

                -- 3. Native payments against posted documents
                SELECT d.native_org_id AS org_id,
                       coalesce(org.title, nullif(trim(d.organization), ''), '—') AS organization,
                       CASE lower(btrim(coalesce(d.currency, '')))
                           WHEN '' THEN 'UAH'
                           WHEN '980' THEN 'UAH'
                           WHEN 'uah' THEN 'UAH'
                           WHEN '840' THEN 'USD'
                           WHEN '978' THEN 'EUR'
                           ELSE upper(btrim(d.currency))
                       END AS currency,
                       p.day,
                       30 AS sort_order,
                       p.id AS row_id,
                       ('Оплата (' || (CASE WHEN p.method = 'bank' THEN 'банк' WHEN p.method = 'cash' THEN 'каса' WHEN p.method IN ('card', 'terminal') THEN 'картка' ELSE p.method END)
                        || ') за '
                        || (CASE
                              WHEN d.entity_type = 'supplierReturn' THEN 'поверненням постачальнику'
                              WHEN d.entity_type = 'customerReturn' THEN 'поверненням'
                              WHEN d.kind = 'out' THEN 'видатковою'
                              ELSE 'прибутковою'
                            END)
                        || ' № ' || coalesce(nullif(d.number, ''), d.source_id)
                        || CASE WHEN nullif(trim(coalesce(p.reference, '')), '') IS NOT NULL THEN ' · ' || trim(p.reference) ELSE '' END)::text AS title,
                       CASE WHEN d.kind IN ('in', 'customerReturn') THEN p.amount ELSE 0::numeric END AS debit,
                       CASE WHEN d.kind IN ('out', 'supplierReturn') THEN p.amount ELSE 0::numeric END AS credit
                FROM accounting.invoice_payments p
                JOIN accounting.documents d ON d.id = p.document_id
                LEFT JOIN accounting.references org ON org.id = d.native_org_id
                WHERE d.source_account = 'polivalko-native'
                  AND d.native_partner_id = {effectiveId}
                  AND d.status = 'posted'
                  AND ((d.entity_type = 'invoice' AND d.kind IN ('in', 'out'))
                       OR (d.entity_type IN ('customerReturn', 'supplierReturn') AND d.kind = d.entity_type))

                UNION ALL

                -- 4. Native payments against opening balances
                SELECT o.org_id AS org_id,
                       org.title AS organization,
                       'UAH'::text AS currency,
                       p.day,
                       31 AS sort_order,
                       p.id AS row_id,
                       ('Оплата (' || (CASE WHEN p.method = 'bank' THEN 'банк' WHEN p.method = 'cash' THEN 'каса' WHEN p.method IN ('card', 'terminal') THEN 'картка' ELSE p.method END)
                        || ') початкового боргу'
                        || CASE WHEN nullif(trim(coalesce(p.reference, '')), '') IS NOT NULL THEN ' · ' || trim(p.reference) ELSE '' END)::text AS title,
                       CASE WHEN o.direction = 'payable' THEN p.amount ELSE 0::numeric END AS debit,
                       CASE WHEN o.direction = 'receivable' THEN p.amount ELSE 0::numeric END AS credit
                FROM accounting.invoice_payments p
                JOIN accounting.partner_openings o ON o.id = p.opening_id
                JOIN accounting.references org ON org.id = o.org_id
                WHERE o.partner_id = {effectiveId}

                UNION ALL

                -- 5. Gift certificate redemptions on posted native outgoing invoices
                SELECT d.native_org_id AS org_id,
                       coalesce(org.title, nullif(trim(d.organization), ''), '—') AS organization,
                       CASE lower(btrim(coalesce(d.currency, '')))
                           WHEN '' THEN 'UAH'
                           WHEN '980' THEN 'UAH'
                           WHEN 'uah' THEN 'UAH'
                           WHEN '840' THEN 'USD'
                           WHEN '978' THEN 'EUR'
                           ELSE upper(btrim(d.currency))
                       END AS currency,
                       coalesce(d.day, (g.redeemed_at AT TIME ZONE 'Europe/Kyiv')::date) AS day,
                       35 AS sort_order,
                       g.id AS row_id,
                       ('Оплата сертифікатом ' || gc.code || ' за видатковою № ' || coalesce(nullif(d.number, ''), d.source_id))::text AS title,
                       0::numeric AS debit,
                       g.amount AS credit
                FROM accounting.gift_certificate_redemptions g
                JOIN accounting.gift_certificates gc ON gc.id = g.certificate_id
                JOIN accounting.documents d ON d.id = g.sale_document_id
                LEFT JOIN accounting.references org ON org.id = d.native_org_id
                WHERE d.source_account = 'polivalko-native'
                  AND d.native_partner_id = {effectiveId}
                  AND d.status = 'posted'
                  AND d.entity_type = 'invoice'
                  AND d.kind = 'out'

                UNION ALL

                -- 6. Legacy active/posted settlement documents (DNTrade)
                SELECT org.id AS org_id,
                       coalesce(org.title, nullif(trim(doc.organization), ''), '—') AS organization,
                       CASE lower(btrim(coalesce(doc.currency, '')))
                           WHEN '' THEN 'UAH'
                           WHEN '980' THEN 'UAH'
                           WHEN 'uah' THEN 'UAH'
                           WHEN '840' THEN 'USD'
                           WHEN '978' THEN 'EUR'
                           ELSE upper(btrim(doc.currency))
                       END AS currency,
                       doc.day,
                       CASE WHEN doc.entity_type IN ('bankPayment', 'cashOrder') THEN 30 ELSE 20 END AS sort_order,
                       doc.id AS row_id,
                       ((CASE
                           WHEN doc.entity_type = 'supplierReturn'
                                OR (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'back_from_provider')
                           THEN 'Повернення постачальнику'
                           WHEN doc.entity_type = 'customerReturn' THEN 'Повернення'
                           WHEN doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'out' THEN 'Видаткова накладна'
                           WHEN doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming') THEN 'Прибуткова накладна'
                           WHEN doc.entity_type = 'bankPayment' AND lower(coalesce(doc.kind, '')) = 'out' THEN 'Банківський платіж (вихідний)'
                           WHEN doc.entity_type = 'bankPayment' THEN 'Банківський платіж (вхідний)'
                           WHEN doc.entity_type = 'cashOrder' AND lower(coalesce(doc.kind, '')) = 'out' THEN 'Видатковий касовий ордер'
                           ELSE 'Прибутковий касовий ордер'
                         END) || ' № ' || coalesce(nullif(doc.number, ''), doc.source_id))::text AS title,
                       CASE
                           WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('out', 'back_from_provider'))
                                OR doc.entity_type = 'supplierReturn'
                                OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) = 'out')
                           THEN abs(doc.total)
                           ELSE 0::numeric
                       END AS debit,
                       CASE
                           WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming'))
                                OR doc.entity_type = 'customerReturn'
                                OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) = 'in')
                           THEN abs(doc.total)
                           ELSE 0::numeric
                       END AS credit
                FROM legacy_docs doc
                LEFT JOIN accounting.references org
                    ON org.kind = 'organization'
                   AND org.source_account = doc.source_account
                   AND nullif(doc.organization_id, '') IS NOT NULL
                   AND lower(org.source_id) = lower(doc.organization_id)
                WHERE doc.day IS NOT NULL
                  AND doc.total IS NOT NULL
                  AND lower(btrim(coalesce(nullif(btrim(doc.status), ''), doc.details->>'status', ''))) IN ('active', 'posted', 'активний', 'активна')
                  AND ((doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming', 'out', 'back_from_provider'))
                       OR doc.entity_type IN ('supplierReturn', 'customerReturn')
                       OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) IN ('in', 'out')))
                  AND NOT (
                      lower(btrim(coalesce(doc.currency, ''))) IN ('', '980', 'uah')
                      AND EXISTS (
                          SELECT 1
                          FROM accounting.partner_openings po
                          JOIN accounting.references po_org ON po_org.id = po.org_id
                          WHERE po.partner_id = {effectiveId}
                            AND doc.day <= po.day
                            AND (
                                (org.id IS NOT NULL AND po.org_id = org.id)
                                OR lower(btrim(po_org.title)) = lower(btrim(coalesce(org.title, doc.organization, '')))
                            )
                      )
                  )
            )
            SELECT org_id, organization, currency, day, sort_order, row_id, title, debit, credit
            FROM raw_entries
            WHERE ({to}::date IS NULL OR day <= {to}::date)
            ORDER BY organization, currency, org_id NULLS LAST, day, sort_order, row_id
            """).ToListAsync(ct);

        await tx.CommitAsync(ct);

        var sections = new List<PartnerReconciliationSection>();
        foreach (var group in entries.GroupBy(e => (e.OrgId, e.Organization, e.Currency)))
        {
            var opening = 0m;
            var totalDebit = 0m;
            var totalCredit = 0m;
            var rows = new List<PartnerReconciliationRow>();

            foreach (var entry in group.OrderBy(e => e.Day).ThenBy(e => e.SortOrder).ThenBy(e => e.RowId))
            {
                if (from.HasValue && entry.Day < from.Value)
                {
                    opening += entry.Debit - entry.Credit;
                }
                else
                {
                    totalDebit += entry.Debit;
                    totalCredit += entry.Credit;
                    rows.Add(new PartnerReconciliationRow(
                        entry.Day,
                        entry.Title,
                        FormatMoney(entry.Debit),
                        FormatMoney(entry.Credit)));
                }
            }

            if (opening == 0m && rows.Count == 0) continue;

            var closing = opening + totalDebit - totalCredit;
            sections.Add(new PartnerReconciliationSection(
                group.Key.OrgId,
                group.Key.Organization,
                group.Key.Currency,
                FormatMoney(opening),
                FormatMoney(totalDebit),
                FormatMoney(totalCredit),
                FormatMoney(closing),
                rows));
        }

        return Results.Ok(new PartnerReconciliationDto(effectiveId, effectiveTitle, from, to, sections));
    }
}
