using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Console.Features.Accounting;

public static partial class AccountingRegisters
{
    private static async Task<IResult> Documents(PoliValkoDbContext db, [AsParameters] AccountingDocumentsQuery query, CancellationToken ct = default)
    {
        var register = AccountingSearch.NullIfBlank(query.Register);
        var partnerId = query.PartnerId;
        var q = query.Q;
        var status = AccountingSearch.NullIfBlank(query.Status);
        var from = query.From;
        var to = query.To;
        var queue = AccountingSearch.NullIfBlank(query.Queue);
        var page = query.Page ?? 1;
        var pageSize = query.PageSize;
        var orgId = query.OrgId ?? query.Org;
        var storeId = query.StoreId ?? query.Store;
        var paymentStatus = AccountingSearch.NullIfBlank(query.PaymentStatus);
        var sourceAccount = AccountingSearch.NullIfBlank(query.SourceAccount);
        var minAmount = query.MinAmount;
        var maxAmount = query.MaxAmount;
        var type = AccountingSearch.NullIfBlank(query.Type);
        var sort = AccountingSearch.NullIfBlank(query.Sort)?.ToLowerInvariant();

        if (InvalidPage(page, q) || from > to || minAmount > maxAmount ||
            register is not (null or "in" or "out" or "customerReturn" or "supplierReturn" or "income" or "writeOff" or "recount" or "transfer") ||
            queue is not (null or "drafts" or "postedPurchases" or "receivable" or "payable" or "settled") ||
            status is not (null or "draft" or "posted" or "cancelled" or "active" or "deactivated" or "deleted") ||
            type is not (null or "invoice" or "order" or "debtAdjustment" or "receipt" or "customerReturn" or "supplierReturn" or "bankPayment" or "cashOrder" or "stockOperation") ||
            paymentStatus is not (null or "unpaid" or "partial" or "settled") ||
            sourceAccount is { Length: > 64 } ||
            sort is not (null or "day_desc" or "day_asc" or "number_asc" or "number_desc" or "partner_asc" or "partner_desc" or "total_desc" or "total_asc" or "relevance"))
            return Invalid();

        var size = AccountingSearch.ClampPageSize(pageSize);
        var offset = (page - 1) * size;
        var orgIdText = orgId?.ToString();
        var storeIdText = storeId?.ToString();
        var search = AccountingSearch.Build(q, enableBarcodeParsing: true);
        var needDnTradeQueue = sourceAccount != "polivalko-native" && queue is not ("drafts" or "postedPurchases" or "settled");

        if (!search.HasQuery)
        {
            var baseSort = sort ?? "day_desc";
            Task<List<DocumentSearchPagedRow>> QueryBasePageAsync(int take, int skip) =>
                db.Database.SqlQuery<DocumentSearchPagedRow>($"""
                    WITH base_docs AS (
                        SELECT d.id, d.entity_type, d.kind, d.number, d.day, d.status, d.source_account, d.source_id,
                               d.organization, d.organization_id, d.partner_title, d.partner_ref, d.partner_id, d.agreement,
                               d.currency, d.amount, d.parent_ref, d.parent_kind,
                               CASE WHEN i.status = 'posted' THEN i.paid::text END AS paid,
                               coalesce(i.due, dq.due)::text AS due,
                               CASE
                                   WHEN i.id IS NOT NULL THEN CASE WHEN i.due = 0 THEN 'settled' WHEN i.paid > 0 THEN 'partial' WHEN i.due > 0 THEN 'unpaid' END
                                   WHEN dq.id IS NOT NULL THEN 'unpaid'
                               END AS payment_status,
                               dq.queue_kind AS dntrade_queue_kind,
                               doc.total AS total_numeric
                        FROM accounting.document_register d
                        JOIN accounting.documents doc ON doc.id = d.id
                        LEFT JOIN accounting.invoice_operations i ON i.id = d.id
                        LEFT JOIN accounting.dntrade_queue_documents dq ON {needDnTradeQueue} AND dq.id = d.id
                        WHERE ({partnerId}::uuid IS NULL OR d.partner_id = {partnerId}::uuid)
                          AND ({status}::text IS NULL OR d.status = {status}::text)
                          AND ({type}::text IS NULL OR d.entity_type = {type}::text)
                          AND ({from}::date IS NULL OR d.day >= {from}::date)
                          AND ({to}::date IS NULL OR d.day <= {to}::date)
                          AND ({sourceAccount}::text IS NULL OR d.source_account = {sourceAccount}::text)
                          AND ({minAmount}::numeric IS NULL OR doc.total >= {minAmount}::numeric)
                          AND ({maxAmount}::numeric IS NULL OR doc.total <= {maxAmount}::numeric)
                          AND ({register}::text IS NULL
                               OR ({register}::text = 'customerReturn' AND d.entity_type = 'customerReturn')
                               OR ({register}::text = 'supplierReturn' AND (
                                   d.entity_type = 'supplierReturn'
                                   OR (d.entity_type = 'invoice' AND lower(coalesce(d.kind, '')) = 'back_from_provider')
                               ))
                               OR ({register}::text IN ('in', 'out') AND d.entity_type = 'invoice' AND lower(coalesce(d.kind, '')) = {register}::text)
                               OR ({register}::text = 'income' AND (
                                   (d.entity_type = 'stockOperation' AND d.kind = 'income')
                                   OR (d.entity_type = 'invoice' AND lower(coalesce(d.kind, '')) = 'comming')
                               ))
                               OR ({register}::text = 'writeOff' AND (
                                   (d.entity_type = 'stockOperation' AND d.kind = 'writeOff')
                                   OR (d.entity_type = 'invoice' AND lower(coalesce(d.kind, '')) = 'writeoff')
                               ))
                               OR ({register}::text = 'recount' AND (
                                   (d.entity_type = 'stockOperation' AND d.kind = 'recount')
                                   OR (d.entity_type = 'invoice' AND lower(coalesce(d.kind, '')) = 'inventarization')
                               ))
                               OR ({register}::text = 'transfer' AND (
                                   (d.entity_type = 'stockOperation' AND d.kind = 'transfer')
                                   OR (d.entity_type = 'invoice' AND lower(coalesce(d.kind, '')) = 'move')
                               )))
                          AND ({orgId}::uuid IS NULL
                               OR doc.native_org_id = {orgId}::uuid
                               OR lower(coalesce(doc.organization_id, '')) = lower(coalesce({orgIdText}::text, ''))
                               OR EXISTS (
                                   SELECT 1 FROM accounting.references org_ref
                                   WHERE org_ref.id = {orgId}::uuid AND org_ref.kind = 'organization'
                                     AND org_ref.source_account = doc.source_account
                                     AND lower(org_ref.source_id) = lower(coalesce(doc.organization_id, ''))
                               ))
                          AND ({storeId}::uuid IS NULL
                               OR doc.native_store_id = {storeId}::uuid
                               OR coalesce({storeIdText}::text, '') = ANY(doc.store_ids)
                               OR EXISTS (
                                   SELECT 1 FROM accounting.references store_ref
                                   WHERE store_ref.id = {storeId}::uuid AND store_ref.kind = 'store'
                                     AND store_ref.source_account = doc.source_account
                                     AND EXISTS (SELECT 1 FROM unnest(doc.store_ids) sid WHERE lower(sid) = lower(store_ref.source_id))
                               ))
                    ),
                    filtered AS (
                        SELECT b.id, b.entity_type, b.kind, b.number, b.day, b.status, b.source_account, b.source_id,
                               b.organization, b.organization_id, b.partner_title, b.partner_ref, b.partner_id, b.agreement,
                               b.currency, b.amount, b.parent_ref, b.parent_kind, b.paid, b.due, b.payment_status,
                               b.total_numeric
                        FROM base_docs b
                        WHERE ({paymentStatus}::text IS NULL OR b.payment_status = {paymentStatus}::text)
                          AND ({queue}::text IS NULL OR (
                              (
                                  b.source_account = 'polivalko-native'
                                  AND b.entity_type IN ('invoice', 'customerReturn', 'supplierReturn')
                                  AND (
                                      ({queue}::text = 'drafts' AND b.status = 'draft')
                                      OR ({queue}::text = 'postedPurchases' AND b.entity_type = 'invoice' AND b.kind = 'in' AND b.status = 'posted')
                                      OR ({queue}::text = 'receivable' AND b.kind IN ('out', 'supplierReturn') AND b.payment_status IN ('partial', 'unpaid'))
                                      OR ({queue}::text = 'payable' AND b.kind IN ('in', 'customerReturn') AND b.payment_status IN ('partial', 'unpaid'))
                                      OR ({queue}::text = 'settled' AND b.payment_status = 'settled')
                                  )
                              )
                              OR ({queue}::text IN ('receivable', 'payable') AND b.dntrade_queue_kind = {queue}::text)
                          ))
                    )
                    SELECT f.id, f.entity_type, f.kind, f.number, f.day, f.status, f.source_account, f.source_id,
                           f.organization, f.organization_id, f.partner_title, f.partner_ref, f.partner_id, f.agreement,
                           f.currency, f.amount, f.parent_ref, f.parent_kind, f.paid, f.due, f.payment_status,
                           count(*) OVER()::int AS total_count
                    FROM filtered f
                    ORDER BY
                        CASE WHEN {baseSort} = 'day_asc' THEN (CASE WHEN f.day IS NULL THEN 1 ELSE 0 END) END ASC,
                        CASE WHEN {baseSort} = 'day_asc' THEN f.day END ASC,
                        CASE WHEN {baseSort} = 'day_asc' THEN f.id END ASC,
                        CASE WHEN {baseSort} IN ('number_asc', 'number_desc') THEN (CASE WHEN f.number IS NULL THEN 1 ELSE 0 END) END ASC,
                        CASE WHEN {baseSort} = 'number_asc' THEN f.number END ASC,
                        CASE WHEN {baseSort} = 'number_desc' THEN f.number END DESC,
                        CASE WHEN {baseSort} IN ('partner_asc', 'partner_desc') THEN (CASE WHEN f.partner_title IS NULL THEN 1 ELSE 0 END) END ASC,
                        CASE WHEN {baseSort} = 'partner_asc' THEN f.partner_title END ASC,
                        CASE WHEN {baseSort} = 'partner_desc' THEN f.partner_title END DESC,
                        CASE WHEN {baseSort} IN ('total_asc', 'total_desc') THEN (CASE WHEN f.total_numeric IS NULL THEN 1 ELSE 0 END) END ASC,
                        CASE WHEN {baseSort} = 'total_desc' THEN f.total_numeric END DESC,
                        CASE WHEN {baseSort} = 'total_asc' THEN f.total_numeric END ASC,
                        (CASE WHEN f.day IS NULL THEN 1 ELSE 0 END) ASC,
                        f.day DESC,
                        f.id DESC
                    LIMIT {take} OFFSET {skip}
                    """).ToListAsync(ct);

            var baseRows = await QueryBasePageAsync(size, offset);
            var baseTotal = baseRows.Count > 0
                ? baseRows[0].TotalCount
                : (page > 1 ? ((await QueryBasePageAsync(1, 0)).FirstOrDefault()?.TotalCount ?? 0) : 0);
            return Results.Ok(new RegisterPage<DocumentRow>(baseRows.Select(r => r.ToDto()).ToList(), baseTotal));
        }

        var lower = search.Lower;
        var layoutAlt = search.LayoutAlt;
        var compactCode = search.CompactCode;
        var altCompactCode = search.AltCompactCode;
        var homoglyphCompact = search.HomoglyphCompactCode;
        var phoneDigits = search.PhoneDigits;
        var barcodeCandidates = search.BarcodeCandidates;
        var barcodeAttrNames = SearchBarcodeParser.BarcodeAttributeNames;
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
        var hasPhoneDigits = search.HasPhoneDigits;
        var hasFallbackLiteral = search.HasFallbackLiteral;
        var isBarcodeOnlyIntent = search.IsBarcodeOnlyIntent;
        var allowFuzzy = search.AllowFuzzy;
        var fuzzyTerm = search.FuzzyTerm;
        var altFuzzyTerm = search.AltFuzzyTerm;
        var fuzzyThreshold = search.FuzzyThreshold;

        var (p1, p2, pAlt, pTranslit, barcodeTrgm, phoneLike, trgmFuzzy, trgmAltFuzzy) =
            AccountingSearch.BuildDocumentCandidatePatterns(search);
        var effectiveSort = sort ?? "relevance";

        Task<List<DocumentSearchPagedRow>> QuerySearchPageAsync(int take, int skip) =>
            db.Database.SqlQuery<DocumentSearchPagedRow>($"""
                WITH known_accounts AS (
                    SELECT DISTINCT source_account FROM accounting.partners
                    UNION
                    SELECT DISTINCT source_account FROM accounting.references
                    UNION
                    SELECT 'polivalko-native'::text
                    UNION
                    SELECT 'valko-dntrade'::text
                ),
                matched_partner_seeds AS (
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE p.title ILIKE {p1}
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE p.source_title IS NOT NULL AND p.source_title ILIKE {p1}
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE p.note IS NOT NULL AND p.note ILIKE {p1}
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE lower(p.source_id) = {lower}
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {p2}::text IS NOT NULL AND (
                        p.title ILIKE {p2}::text
                        OR (p.source_title IS NOT NULL AND p.source_title ILIKE {p2}::text)
                        OR (p.note IS NOT NULL AND p.note ILIKE {p2}::text)
                    )
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {pAlt}::text IS NOT NULL AND (
                        p.title ILIKE {pAlt}::text
                        OR (p.source_title IS NOT NULL AND p.source_title ILIKE {pAlt}::text)
                    )
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {pTranslit}::text IS NOT NULL AND (
                        p.title ILIKE {pTranslit}::text
                        OR (p.source_title IS NOT NULL AND p.source_title ILIKE {pTranslit}::text)
                    )
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {hasPhoneDigits} AND (
                        (p.phone_digits IS NOT NULL AND strpos(p.phone_digits, {phoneDigits}) > 0)
                        OR (p.phone IS NOT NULL AND {phoneLike}::text IS NOT NULL AND p.phone ILIKE {phoneLike}::text)
                    )
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {trgmFuzzy}::text IS NOT NULL AND {trgmFuzzy}::text <% p.title
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {trgmFuzzy}::text IS NOT NULL AND p.source_title IS NOT NULL AND {trgmFuzzy}::text <% p.source_title
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {trgmAltFuzzy}::text IS NOT NULL AND {trgmAltFuzzy}::text <% p.title
                ),
                matched_partners AS (
                    SELECT p.id, p.source_account, p.source_id
                    FROM accounting.partners p
                    WHERE p.id IN (SELECT canonical_id FROM matched_partner_seeds)
                    UNION
                    SELECT p.id, p.source_account, p.source_id
                    FROM accounting.partners p
                    WHERE p.merged_into IN (SELECT canonical_id FROM matched_partner_seeds)
                ),
                barcode_matched_products AS (
                    SELECT DISTINCT a.product_id AS id
                    FROM catalog.product_attributes a
                    WHERE {hasBarcodes}
                      AND {barcodeTrgm}::text IS NOT NULL
                      AND a.value ILIKE {barcodeTrgm}::text
                      AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                      AND replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                ),
                barcode_matched_docs AS (
                    SELECT DISTINCT l.document_id
                    FROM barcode_matched_products bp
                    JOIN catalog.products cp ON cp.id = bp.id
                    JOIN accounting.product_document_lines l
                      ON l.source_account = 'polivalko-native' AND l.product_ref = lower(cp.id::text)
                    UNION
                    SELECT DISTINCT l.document_id
                    FROM barcode_matched_products bp
                    JOIN catalog.products cp ON cp.id = bp.id
                    JOIN accounting.product_document_lines l
                      ON l.source_account = 'valko-dntrade'
                     AND l.product_ref IN (
                         lower(cp.navkolo_id),
                         lower(regexp_replace(cp.navkolo_id, '^dntrade-code:', ''))
                     )
                ),
                matched_products AS (
                    SELECT p.id, p.navkolo_id, p.name, p.display_name, p.sku, p.brand
                    FROM catalog.products p
                    WHERE p.name ILIKE {p1}
                       OR (p.display_name IS NOT NULL AND p.display_name ILIKE {p1})
                       OR p.sku ILIKE {p1}
                       OR (p.brand IS NOT NULL AND p.brand ILIKE {p1})
                    UNION
                    SELECT p.id, p.navkolo_id, p.name, p.display_name, p.sku, p.brand
                    FROM catalog.products p
                    WHERE {p2}::text IS NOT NULL AND (
                        p.name ILIKE {p2}::text
                        OR (p.display_name IS NOT NULL AND p.display_name ILIKE {p2}::text)
                        OR p.sku ILIKE {p2}::text
                    )
                    UNION
                    SELECT p.id, p.navkolo_id, p.name, p.display_name, p.sku, p.brand
                    FROM catalog.products p
                    WHERE {pAlt}::text IS NOT NULL AND (
                        p.name ILIKE {pAlt}::text
                        OR (p.display_name IS NOT NULL AND p.display_name ILIKE {pAlt}::text)
                        OR p.sku ILIKE {pAlt}::text
                    )
                    UNION
                    SELECT p.id, p.navkolo_id, p.name, p.display_name, p.sku, p.brand
                    FROM catalog.products p
                    WHERE {pTranslit}::text IS NOT NULL AND (
                        p.name ILIKE {pTranslit}::text
                        OR (p.display_name IS NOT NULL AND p.display_name ILIKE {pTranslit}::text)
                        OR p.sku ILIKE {pTranslit}::text
                    )
                ),
                product_matched_docs AS (
                    SELECT x.document_id,
                           string_agg(DISTINCT concat_ws(' ', x.name, coalesce(x.display_name, ''), x.sku, coalesce(x.brand, '')), ' ') AS matched_product_text
                    FROM (
                        SELECT l.document_id, mp.name, mp.display_name, mp.sku, mp.brand
                        FROM matched_products mp
                        JOIN accounting.product_document_lines l
                          ON l.source_account = 'polivalko-native' AND l.product_ref = lower(mp.id::text)
                        UNION ALL
                        SELECT l.document_id, mp.name, mp.display_name, mp.sku, mp.brand
                        FROM matched_products mp
                        JOIN accounting.product_document_lines l
                          ON l.source_account = 'valko-dntrade'
                         AND l.product_ref IN (
                             lower(mp.navkolo_id),
                             lower(regexp_replace(mp.navkolo_id, '^dntrade-code:', ''))
                         )
                    ) x
                    GROUP BY x.document_id
                ),
                candidate_doc_ids AS MATERIALIZED (
                    SELECT doc.id FROM accounting.documents doc
                    WHERE doc.number IS NOT NULL AND doc.number ILIKE {p1}
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {p2}::text IS NOT NULL AND doc.number IS NOT NULL AND doc.number ILIKE {p2}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {pAlt}::text IS NOT NULL AND doc.number IS NOT NULL AND doc.number ILIKE {pAlt}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {pTranslit}::text IS NOT NULL AND doc.number IS NOT NULL AND doc.number ILIKE {pTranslit}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE doc.partner_title IS NOT NULL AND doc.partner_title ILIKE {p1}
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {p2}::text IS NOT NULL AND doc.partner_title IS NOT NULL AND doc.partner_title ILIKE {p2}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {pAlt}::text IS NOT NULL AND doc.partner_title IS NOT NULL AND doc.partner_title ILIKE {pAlt}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {pTranslit}::text IS NOT NULL AND doc.partner_title IS NOT NULL AND doc.partner_title ILIKE {pTranslit}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {trgmFuzzy}::text IS NOT NULL AND doc.partner_title IS NOT NULL AND {trgmFuzzy}::text <% doc.partner_title
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {trgmFuzzy}::text IS NOT NULL AND doc.number IS NOT NULL AND {trgmFuzzy}::text <% doc.number
                    UNION
                    SELECT doc.id
                    FROM matched_partners mp
                    JOIN accounting.documents doc
                      ON doc.source_account = mp.source_account
                     AND lower(doc.partner_ref) = lower(mp.source_id)
                    UNION
                    SELECT doc.id
                    FROM matched_partners mp
                    JOIN accounting.documents doc
                      ON doc.native_partner_id IS NOT NULL
                     AND doc.native_partner_id = mp.id
                    UNION
                    SELECT document_id FROM product_matched_docs
                    UNION
                    SELECT document_id FROM barcode_matched_docs
                    UNION
                    SELECT doc.id
                    FROM known_accounts ka
                    JOIN accounting.documents doc
                      ON doc.source_account = ka.source_account
                     AND lower(doc.source_id) = {lower}
                    UNION
                    SELECT doc.id
                    FROM known_accounts ka
                    JOIN accounting.documents doc
                      ON doc.source_account = ka.source_account
                     AND lower(doc.parent_ref) = {lower}
                    UNION
                    SELECT sr.document_id
                    FROM accounting.supplier_returns sr
                    WHERE sr.reason IS NOT NULL AND sr.reason ILIKE {p1}
                    UNION
                    SELECT doc.id
                    FROM accounting.documents doc
                    WHERE doc.source_account = 'polivalko-native'
                      AND (
                          (doc.details->'supplierInvoice'->>'number') ILIKE {p1}
                          OR (doc.details->>'orderNumber') ILIKE {p1}
                          OR (doc.details->'pos'->>'orderNumber') ILIKE {p1}
                          OR (doc.details->>'trackingNumber') ILIKE {p1}
                          OR (doc.details->'dropship'->>'trackingNumber') ILIKE {p1}
                          OR (doc.details->>'comment') ILIKE {p1}
                          OR (doc.details->>'note') ILIKE {p1}
                          OR (doc.details->>'reason') ILIKE {p1}
                          OR (doc.details->'crossdockOrderNumbers')::text ILIKE {p1}
                          OR ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(
                              regexp_replace(lower(concat_ws(' ',
                                  coalesce(doc.number, ''),
                                  doc.source_id,
                                  coalesce(doc.details->'supplierInvoice'->>'number', ''),
                                  coalesce(doc.details->>'orderNumber', ''),
                                  coalesce(doc.details->'pos'->>'orderNumber', ''),
                                  coalesce(doc.details->>'trackingNumber', ''),
                                  coalesce(doc.details->'dropship'->>'trackingNumber', '')
                              )), '[^a-zа-яіїєґ0-9]+', '', 'g'), {compactCode}) > 0)
                      )
                    UNION
                    SELECT doc.id
                    FROM accounting.documents doc
                    WHERE {partnerId}::uuid IS NOT NULL
                      AND (
                          doc.native_partner_id = {partnerId}::uuid
                          OR EXISTS (
                              SELECT 1 FROM accounting.partners p
                              WHERE (p.id = {partnerId}::uuid OR p.merged_into = {partnerId}::uuid)
                                AND p.source_account = doc.source_account
                                AND lower(p.source_id) = lower(doc.partner_ref)
                          )
                      )
                ),
                base_docs AS (
                    SELECT doc.id, doc.entity_type, doc.kind, doc.number, doc.day, doc.status, doc.source_account, doc.source_id,
                           doc.organization, doc.organization_id,
                           coalesce(pt.title, doc.partner_title) AS partner_title,
                           doc.partner_ref,
                           coalesce(doc.native_partner_id, p_link.id) AS partner_id,
                           doc.agreement,
                           doc.currency,
                           doc.total::text AS amount,
                           doc.parent_ref, doc.parent_kind,
                           CASE WHEN i.status = 'posted' THEN i.paid::text END AS paid,
                           coalesce(i.due, dq.due)::text AS due,
                           CASE
                               WHEN i.id IS NOT NULL THEN CASE WHEN i.due = 0 THEN 'settled' WHEN i.paid > 0 THEN 'partial' WHEN i.due > 0 THEN 'unpaid' END
                               WHEN dq.id IS NOT NULL THEN 'unpaid'
                           END AS payment_status,
                           dq.queue_kind AS dntrade_queue_kind,
                           doc.total AS total_numeric,
                           doc.native_org_id, doc.native_store_id, doc.store_ids, doc.details,
                           pt.title AS pt_title, pt.source_title AS pt_source_title, pt.source_id AS pt_source_id,
                           pt.note AS pt_note, pt.phone_digits AS pt_phone_digits, pt.details AS pt_details
                    FROM candidate_doc_ids c
                    JOIN accounting.documents doc ON doc.id = c.id
                    LEFT JOIN LATERAL (
                        SELECT (array_agg(coalesce(p.merged_into, p.id)))[1] AS id
                        FROM accounting.partners p
                        WHERE p.source_account = doc.source_account
                          AND lower(p.source_id) = lower(doc.partner_ref)
                        HAVING count(*) = 1
                    ) p_link ON doc.native_partner_id IS NULL AND doc.partner_ref IS NOT NULL
                    LEFT JOIN accounting.partners pt ON pt.id = coalesce(doc.native_partner_id, p_link.id)
                    LEFT JOIN accounting.invoice_operations i ON i.id = doc.id
                    LEFT JOIN accounting.dntrade_queue_documents dq ON dq.id = doc.id
                    WHERE ({partnerId}::uuid IS NULL OR coalesce(doc.native_partner_id, p_link.id) = {partnerId}::uuid)
                      AND ({status}::text IS NULL OR doc.status = {status}::text)
                      AND ({type}::text IS NULL OR doc.entity_type = {type}::text)
                      AND ({from}::date IS NULL OR doc.day >= {from}::date)
                      AND ({to}::date IS NULL OR doc.day <= {to}::date)
                      AND ({sourceAccount}::text IS NULL OR doc.source_account = {sourceAccount}::text)
                      AND ({minAmount}::numeric IS NULL OR doc.total >= {minAmount}::numeric)
                      AND ({maxAmount}::numeric IS NULL OR doc.total <= {maxAmount}::numeric)
                      AND ({register}::text IS NULL
                           OR ({register}::text = 'customerReturn' AND doc.entity_type = 'customerReturn')
                           OR ({register}::text = 'supplierReturn' AND (
                               doc.entity_type = 'supplierReturn'
                               OR (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'back_from_provider')
                           ))
                           OR ({register}::text IN ('in', 'out') AND doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = {register}::text)
                           OR ({register}::text = 'income' AND (
                               (doc.entity_type = 'stockOperation' AND doc.kind = 'income')
                               OR (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'comming')
                           ))
                           OR ({register}::text = 'writeOff' AND (
                               (doc.entity_type = 'stockOperation' AND doc.kind = 'writeOff')
                               OR (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'writeoff')
                           ))
                           OR ({register}::text = 'recount' AND (
                               (doc.entity_type = 'stockOperation' AND doc.kind = 'recount')
                               OR (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'inventarization')
                           ))
                           OR ({register}::text = 'transfer' AND (
                               (doc.entity_type = 'stockOperation' AND doc.kind = 'transfer')
                               OR (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'move')
                           )))
                      AND ({orgId}::uuid IS NULL
                           OR doc.native_org_id = {orgId}::uuid
                           OR lower(coalesce(doc.organization_id, '')) = lower(coalesce({orgIdText}::text, ''))
                           OR EXISTS (
                               SELECT 1 FROM accounting.references org_ref
                               WHERE org_ref.id = {orgId}::uuid AND org_ref.kind = 'organization'
                                 AND org_ref.source_account = doc.source_account
                                 AND lower(org_ref.source_id) = lower(coalesce(doc.organization_id, ''))
                           ))
                      AND ({storeId}::uuid IS NULL
                           OR doc.native_store_id = {storeId}::uuid
                           OR coalesce({storeIdText}::text, '') = ANY(doc.store_ids)
                           OR EXISTS (
                               SELECT 1 FROM accounting.references store_ref
                               WHERE store_ref.id = {storeId}::uuid AND store_ref.kind = 'store'
                                 AND store_ref.source_account = doc.source_account
                                 AND EXISTS (SELECT 1 FROM unnest(doc.store_ids) sid WHERE lower(sid) = lower(store_ref.source_id))
                           ))
                ),
                filtered_docs AS (
                    SELECT *
                    FROM base_docs b
                    WHERE ({paymentStatus}::text IS NULL OR b.payment_status = {paymentStatus}::text)
                      AND ({queue}::text IS NULL OR (
                          (
                              b.source_account = 'polivalko-native'
                              AND b.entity_type IN ('invoice', 'customerReturn', 'supplierReturn')
                              AND (
                                  ({queue}::text = 'drafts' AND b.status = 'draft')
                                  OR ({queue}::text = 'postedPurchases' AND b.entity_type = 'invoice' AND b.kind = 'in' AND b.status = 'posted')
                                  OR ({queue}::text = 'receivable' AND b.kind IN ('out', 'supplierReturn') AND b.payment_status IN ('partial', 'unpaid'))
                                  OR ({queue}::text = 'payable' AND b.kind IN ('in', 'customerReturn') AND b.payment_status IN ('partial', 'unpaid'))
                                  OR ({queue}::text = 'settled' AND b.payment_status = 'settled')
                              )
                          )
                          OR ({queue}::text IN ('receivable', 'payable') AND b.dntrade_queue_kind = {queue}::text)
                      ))
                ),
                prepared AS (
                    SELECT
                        f.id, f.entity_type, f.kind, f.number, f.day, f.status, f.source_account, f.source_id,
                        f.organization, f.organization_id, f.partner_title, f.partner_ref, f.partner_id, f.agreement,
                        f.currency, f.amount, f.parent_ref, f.parent_kind, f.paid, f.due, f.payment_status, f.total_numeric,
                        lower(trim(coalesce(f.number, ''))) AS number_norm,
                        lower(trim(f.source_id)) AS source_id_norm,
                        lower(trim(coalesce(f.details->'supplierInvoice'->>'number', ''))) AS paper_number_norm,
                        regexp_replace(lower(concat_ws(' ',
                            coalesce(f.number, ''),
                            f.source_id,
                            coalesce(f.details->'supplierInvoice'->>'number', ''),
                            coalesce(f.details->>'orderNumber', ''),
                            coalesce(f.details->'pos'->>'orderNumber', ''),
                            coalesce(f.details->>'trackingNumber', ''),
                            coalesce(f.details->'dropship'->>'trackingNumber', ''),
                            coalesce(f.details->>'ttn', ''),
                            coalesce(f.details->>'delivery_ttn', '')
                        )), '[^a-zа-яіїєґ0-9]+', '', 'g') AS codes_compact,
                        translate(lower(concat_ws(' ',
                            coalesce(f.number, ''),
                            f.source_id,
                            coalesce(f.partner_title, ''),
                            coalesce(f.pt_title, ''),
                            coalesce(f.pt_source_title, ''),
                            coalesce(o.title, f.organization, ''),
                            coalesce(f.details->'supplierInvoice'->>'number', ''),
                            coalesce(f.details->>'orderNumber', ''),
                            coalesce(f.details->'pos'->>'orderNumber', ''),
                            coalesce(f.details->>'trackingNumber', ''),
                            coalesce(f.details->'dropship'->>'trackingNumber', ''),
                            coalesce(f.details->>'ttn', ''),
                            coalesce(f.details->>'delivery_ttn', '')
                        )), {normFrom}, {normTo}) AS primary_text,
                        translate(lower(concat_ws(' ',
                            coalesce(f.number, ''),
                            f.source_id,
                            coalesce(f.partner_title, ''),
                            coalesce(f.partner_ref, ''),
                            coalesce(f.parent_ref, ''),
                            coalesce(f.agreement, ''),
                            coalesce(f.amount, ''),
                            coalesce(f.pt_title, ''),
                            coalesce(f.pt_source_title, ''),
                            coalesce(f.pt_source_id, ''),
                            coalesce(f.pt_note, ''),
                            coalesce(o.title, f.organization, ''),
                            coalesce(st.title, ''),
                            coalesce((SELECT string_agg(sref.title, ' ') FROM accounting.references sref WHERE sref.kind = 'store' AND sref.source_account = f.source_account AND EXISTS (SELECT 1 FROM unnest(f.store_ids) sid WHERE lower(sid) = lower(sref.source_id))), ''),
                            coalesce(f.details->'supplierInvoice'->>'number', ''),
                            coalesce(f.details->>'comment', ''),
                            coalesce(f.details->>'note', ''),
                            coalesce(f.details->>'reason', ''),
                            coalesce(f.details->'dropship'->>'comment', ''),
                            coalesce(sr.reason, ''),
                            coalesce(f.details->>'orderNumber', ''),
                            coalesce(f.details->'pos'->>'orderNumber', ''),
                            coalesce(f.details->>'trackingNumber', ''),
                            coalesce(f.details->'dropship'->>'trackingNumber', ''),
                            coalesce(f.details->>'ttn', ''),
                            coalesce(f.details->>'delivery_ttn', ''),
                            coalesce((f.details->'crossdockOrderNumbers')::text, ''),
                            coalesce((SELECT string_agg(concat_ws(' ', alias.title, coalesce(alias.source_title, ''), alias.source_id, coalesce(alias.note, '')), ' ') FROM accounting.partners alias WHERE alias.merged_into = f.partner_id), ''),
                            coalesce(pmd.matched_product_text, '')
                        )), {normFrom}, {normTo}) AS full_text,
                        (bmd.document_id IS NOT NULL) AS line_barcode_match,
                        f.pt_phone_digits,
                        CASE WHEN {hasPhoneDigits} THEN coalesce(f.pt_details::text, '') || ' ' || coalesce(f.details::text, '') ELSE '' END AS phone_haystack
                    FROM filtered_docs f
                    LEFT JOIN accounting.references o ON o.id = f.native_org_id
                    LEFT JOIN accounting.references st ON st.id = f.native_store_id
                    LEFT JOIN accounting.supplier_returns sr ON sr.document_id = f.id
                    LEFT JOIN product_matched_docs pmd ON pmd.document_id = f.id
                    LEFT JOIN barcode_matched_docs bmd ON bmd.document_id = f.id
                ),
                scored AS (
                    SELECT
                        pr.id, pr.entity_type, pr.kind, pr.number, pr.day, pr.status, pr.source_account, pr.source_id,
                        pr.organization, pr.organization_id, pr.partner_title, pr.partner_ref, pr.partner_id, pr.agreement,
                        pr.currency, pr.amount, pr.parent_ref, pr.parent_kind, pr.paid, pr.due, pr.payment_status, pr.total_numeric,
                        (
                            pr.number_norm = {lower}
                            OR pr.source_id_norm = {lower}
                            OR pr.paper_number_norm = {lower}
                            OR pr.line_barcode_match
                        ) AS exact_match,
                        (
                            strpos(pr.number_norm, {lower}) = 1
                            OR strpos(pr.paper_number_norm, {lower}) = 1
                            OR strpos(pr.primary_text, {lower}) = 1
                            OR ({layoutAlt} <> '' AND strpos(pr.primary_text, {layoutAlt}) = 1)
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
                        ({hasPhoneDigits} AND (
                            (pr.pt_phone_digits IS NOT NULL AND strpos(pr.pt_phone_digits, {phoneDigits}) > 0)
                            OR strpos(regexp_replace(pr.phone_haystack, '[^0-9]+', '', 'g'), {phoneDigits}) > 0
                        )) AS phone_match,
                        (
                            ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(pr.codes_compact, {compactCode}) > 0)
                            OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 3 AND strpos(pr.codes_compact, {altCompactCode}) > 0)
                            OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(pr.codes_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                        ) AS code_partial_match,
                        GREATEST(
                            CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.primary_text) ELSE 0::real END,
                            CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.primary_text) ELSE 0::real END
                        ) AS fuzzy_score
                    FROM prepared pr
                ),
                matched AS (
                    SELECT
                        s.id, s.entity_type, s.kind, s.number, s.day, s.status, s.source_account, s.source_id,
                        s.organization, s.organization_id, s.partner_title, s.partner_ref, s.partner_id, s.agreement,
                        s.currency, s.amount, s.parent_ref, s.parent_kind, s.paid, s.due, s.payment_status, s.total_numeric,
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
                    m.id, m.entity_type, m.kind, m.number, m.day, m.status, m.source_account, m.source_id,
                    m.organization, m.organization_id, m.partner_title, m.partner_ref, m.partner_id, m.agreement,
                    m.currency, m.amount, m.parent_ref, m.parent_kind, m.paid, m.due, m.payment_status,
                    count(*) OVER()::int AS total_count
                FROM matched m
                ORDER BY
                    CASE WHEN {effectiveSort} = 'relevance' THEN m.search_rank END DESC,
                    CASE WHEN {effectiveSort} = 'relevance' THEN m.fuzzy_score END DESC,
                    CASE WHEN {effectiveSort} = 'day_asc' THEN (CASE WHEN m.day IS NULL THEN 1 ELSE 0 END) END ASC,
                    CASE WHEN {effectiveSort} = 'day_asc' THEN m.day END ASC,
                    CASE WHEN {effectiveSort} = 'day_asc' THEN m.id END ASC,
                    CASE WHEN {effectiveSort} IN ('number_asc', 'number_desc') THEN (CASE WHEN m.number IS NULL THEN 1 ELSE 0 END) END ASC,
                    CASE WHEN {effectiveSort} = 'number_asc' THEN m.number END ASC,
                    CASE WHEN {effectiveSort} = 'number_desc' THEN m.number END DESC,
                    CASE WHEN {effectiveSort} IN ('partner_asc', 'partner_desc') THEN (CASE WHEN m.partner_title IS NULL THEN 1 ELSE 0 END) END ASC,
                    CASE WHEN {effectiveSort} = 'partner_asc' THEN m.partner_title END ASC,
                    CASE WHEN {effectiveSort} = 'partner_desc' THEN m.partner_title END DESC,
                    CASE WHEN {effectiveSort} IN ('total_asc', 'total_desc') THEN (CASE WHEN m.total_numeric IS NULL THEN 1 ELSE 0 END) END ASC,
                    CASE WHEN {effectiveSort} = 'total_desc' THEN m.total_numeric END DESC,
                    CASE WHEN {effectiveSort} = 'total_asc' THEN m.total_numeric END ASC,
                    (CASE WHEN m.day IS NULL THEN 1 ELSE 0 END) ASC,
                    m.day DESC,
                    m.id DESC
                LIMIT {take} OFFSET {skip}
                """).ToListAsync(ct);

        var pageRows = await QuerySearchPageAsync(size, offset);
        int searchTotal;
        if (pageRows.Count > 0)
        {
            searchTotal = pageRows[0].TotalCount;
        }
        else if (page > 1)
        {
            var probe = await QuerySearchPageAsync(1, 0);
            searchTotal = probe.Count > 0 ? probe[0].TotalCount : 0;
        }
        else
        {
            searchTotal = 0;
        }

        return Results.Ok(new RegisterPage<DocumentRow>(pageRows.Select(r => r.ToDto()).ToList(), searchTotal));
    }
}
