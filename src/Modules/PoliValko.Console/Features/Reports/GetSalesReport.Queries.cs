using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Reports;

internal static partial class GetSalesReport
{
    private static async Task<HashSet<Guid>> LoadPosLinkedOrderIdsAsync(
        OrderReportData data, PoliValkoDbContext db, CancellationToken ct)
    {
        if (data.Orders.Count == 0 && data.Refunds.Count == 0) return [];

        // ANY ignores duplicates. Refunds can refer to orders outside the sale window.
        var ids = new Guid[data.Orders.Count + data.Refunds.Count];
        for (var i = 0; i < data.Orders.Count; i++) ids[i] = data.Orders[i].OrderId;
        for (var i = 0; i < data.Refunds.Count; i++) ids[data.Orders.Count + i] = data.Refunds[i].OrderId;

        return await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT linked_order_id AS "Value"
            FROM accounting.sales_ledger
            WHERE linked_order_id = ANY({ids})
            """).ToHashSetAsync(ct);
    }

    private static Task<List<AccountingDocRow>> LoadAccountingDocumentsAsync(
        DateOnly from,
        DateOnly to,
        bool includePos,
        bool includeWholesale,
        PoliValkoDbContext db,
        CancellationToken ct) =>
        db.Database.SqlQuery<AccountingDocRow>($"""
            SELECT d.id,
                   d.source_account,
                   d.source_id,
                   d.entity_type,
                   coalesce(d.kind, '') AS kind,
                   coalesce(d.status, '') AS status,
                   coalesce(d.currency, '') AS currency,
                   coalesce(d.parent_ref, '') AS parent_ref,
                   coalesce(d.parent_kind, '') AS parent_kind,
                   d.day,
                   d.total,
                   d.native_partner_id AS partner_id,
                   coalesce(d.partner_ref, '') AS partner_ref,
                   coalesce(d.partner_title, '') AS partner_title,
                   coalesce(d.details->>'origin', '') AS origin,
                   d.details::text AS details_json,
                   CASE
                       WHEN d.entity_type = 'receipt'
                        AND (d.parent_ref IS NOT NULL OR d.details ? 'parent_document') THEN EXISTS (
                           SELECT 1
                           FROM accounting.documents i
                           WHERE i.source_account = d.source_account
                             AND lower(i.source_id) = lower(coalesce(
                                 nullif(btrim(d.parent_ref), ''),
                                 CASE jsonb_typeof(d.details->'parent_document')
                                     WHEN 'string' THEN nullif(btrim(d.details->>'parent_document'), '')
                                     WHEN 'number' THEN d.details->>'parent_document'
                                     WHEN 'object' THEN nullif(coalesce(
                                         nullif(btrim(d.details->'parent_document'->>'external_id'), ''),
                                         btrim(d.details->'parent_document'->>'id')
                                     ), '')
                                 END
                             ))
                             AND i.entity_type = 'invoice'
                             AND lower(btrim(coalesce(nullif(i.kind, ''), i.details->>'type', ''))) IN (
                                 'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                                 'видаткова накладна', 'видаткованакладна'
                             )
                             AND lower(btrim(coalesce(nullif(i.status, ''), i.details->>'status', ''))) IN (
                                 'active', 'активна', 'активний', 'posted'
                             )
                             AND lower(btrim(coalesce(i.details->>'status', ''))) NOT IN (
                                 'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                                 'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                             )
                       )
                       ELSE false
                   END AS has_parent_invoice,
                   parent_rcpt.details_json IS NOT NULL AS has_parent_receipt,
                   parent_rcpt.details_json AS parent_details_json
            FROM accounting.documents d
            LEFT JOIN LATERAL (
                SELECT r.details::text AS details_json
                FROM accounting.documents r
                WHERE d.entity_type = 'customerReturn'
                  AND (d.parent_ref IS NOT NULL OR d.details ? 'parent_document')
                  AND r.source_account = d.source_account
                  AND lower(r.source_id) = lower(coalesce(
                      nullif(btrim(d.parent_ref), ''),
                      CASE jsonb_typeof(d.details->'parent_document')
                          WHEN 'string' THEN nullif(btrim(d.details->>'parent_document'), '')
                          WHEN 'number' THEN d.details->>'parent_document'
                          WHEN 'object' THEN nullif(coalesce(
                              nullif(btrim(d.details->'parent_document'->>'external_id'), ''),
                              btrim(d.details->'parent_document'->>'id')
                          ), '')
                      END
                  ))
                  AND r.entity_type = 'receipt'
                LIMIT 1
            ) parent_rcpt ON true
            WHERE d.day >= {from}
              AND d.day <= {to}
              AND d.entity_type IN ('invoice', 'customerReturn', 'receipt')
              AND ({includePos} OR d.entity_type <> 'receipt')
              AND ({includePos} OR coalesce(d.details->>'origin', '') <> 'pos')
              AND ({includeWholesale} OR d.entity_type IN ('receipt', 'customerReturn') OR coalesce(d.details->>'origin', '') = 'pos')
              AND lower(btrim(coalesce(d.status, ''))) NOT IN (
                  'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                  'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
              )
              AND NOT (
                  d.entity_type = 'invoice'
                  AND lower(btrim(coalesce(d.kind, ''))) IN (
                      'in', '2', 'comming', 'back_from_provider', 'backfromprovider',
                      'order', '1', '4', '5', '8', '9', '10', '11', '12', '13', '14', '15', '16', '17', '18',
                      'start', 'move', 'inventarization', 'correct', 'writeoff',
                      'supplierreturn', 'purchaseinvoice', 'incominginvoice'
                  )
              )
            """).ToListAsync(ct);

    private sealed record SalesSummaryRow(DateOnly? LatestSaleDate, int DraftOutgoingInvoices);

    private static async Task<SalesSummaryRow> LoadSalesSummaryAsync(
        DateOnly? latest,
        DateOnly today,
        ResolvedReportQuery query,
        bool includesAccounting,
        PoliValkoDbContext db,
        IOrderReporting ordering,
        CancellationToken ct)
    {
        var includeOnline = query.Channel is ReportChannels.All or ReportChannels.Online;
        var includePos = includesAccounting && query.Channel is ReportChannels.All or ReportChannels.Pos;
        var includeWholesale = includesAccounting && query.Channel is ReportChannels.All or ReportChannels.Wholesale;
        var needAccountingDate = latest is null && (includePos || includeWholesale);

        if (latest is null && includeOnline)
        {
            var latestOrderAt = await ordering.GetLatestRecognizedOrderAtAsync(KyivTime.StartOfDay(today.AddDays(1)), ct);
            if (latestOrderAt is { } at) latest = KyivTime.DateOf(at);
        }

        if (!needAccountingDate && !includeWholesale) return new SalesSummaryRow(latest, 0);

        // One round trip for the accounting summary. A current sale in the window
        // already provides the date, so skip the ledger lookup in that case.
        var summary = await db.Database.SqlQuery<SalesSummaryRow>($"""
            SELECT CASE WHEN {needAccountingDate} THEN (
                SELECT sl.day
                FROM accounting.sales_ledger sl
                WHERE sl.doc_kind = 'sale'
                  AND sl.counts_in_revenue
                  AND sl.is_uah
                  AND sl.day <= {today}
                  AND (({includePos} AND sl.channel = 'pos') OR ({includeWholesale} AND sl.channel = 'wholesale'))
                ORDER BY sl.day DESC, sl.document_id DESC
                LIMIT 1
            ) END AS latest_sale_date,
            CASE WHEN {includeWholesale} THEN (
                SELECT count(*)::int
                FROM accounting.documents d
                WHERE d.day >= {query.From}
                  AND d.day <= {query.To}
                  AND d.entity_type = 'invoice'
                  AND lower(btrim(coalesce(d.status, ''))) IN ('draft', 'чернетка')
                  AND lower(btrim(coalesce(d.kind, ''))) IN (
                      'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                      'видаткова накладна', 'видаткованакладна'
                  )
                  AND coalesce(lower(d.details->>'origin'), '') <> 'pos'
            ) ELSE 0 END AS draft_outgoing_invoices
            """).SingleAsync(ct);

        if (summary.LatestSaleDate is { } day && (latest is null || day > latest.Value)) latest = day;
        return summary with { LatestSaleDate = latest };
    }

    private sealed record ExternalCatalogResolution(
        Dictionary<string, AnalyticsCatalogMatch> ByExternalId,
        ILookup<string, AnalyticsCatalogMatch> BySku);

    private static async Task<ExternalCatalogResolution> ResolveExternalCatalogMatchesAsync(
        List<ParsedAccountingDoc> docs,
        ICatalogReporting catalog,
        CancellationToken ct)
    {
        var externalIds = new HashSet<string>(StringComparer.Ordinal);
        var skus = new HashSet<string>(StringComparer.Ordinal);

        foreach (var doc in docs)
        {
            if (IsNativeAccount(doc.SourceAccount)) continue;

            foreach (var line in doc.Lines)
            {
                if (!string.IsNullOrEmpty(line.Code))
                {
                    var prefixed = "dntrade-code:" + line.Code;
                    externalIds.Add(prefixed);
                    externalIds.Add(prefixed.ToLowerInvariant());
                }

                if (!string.IsNullOrEmpty(line.ExternalId))
                {
                    externalIds.Add(line.ExternalId);
                    externalIds.Add(line.ExternalId.ToLowerInvariant());
                }

                if (!string.IsNullOrEmpty(line.Sku))
                {
                    skus.Add(line.Sku);
                    skus.Add(line.Sku.ToUpperInvariant());
                    skus.Add(line.Sku.ToLowerInvariant());
                }
            }
        }

        if (externalIds.Count == 0 && skus.Count == 0)
        {
            return new ExternalCatalogResolution(
                new Dictionary<string, AnalyticsCatalogMatch>(StringComparer.OrdinalIgnoreCase),
                Enumerable.Empty<AnalyticsCatalogMatch>().ToLookup(_ => string.Empty, StringComparer.OrdinalIgnoreCase));
        }

        var matches = await catalog.FindAnalyticsProductsAsync(externalIds, skus, ct);
        var byExternalId = new Dictionary<string, AnalyticsCatalogMatch>(StringComparer.OrdinalIgnoreCase);
        var ambiguousExternalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var match in matches)
        {
            if (string.IsNullOrWhiteSpace(match.ExternalId)) continue;
            if (!byExternalId.TryAdd(match.ExternalId, match) && byExternalId[match.ExternalId].Id != match.Id)
            {
                ambiguousExternalIds.Add(match.ExternalId);
            }
        }

        foreach (var ambiguous in ambiguousExternalIds)
        {
            byExternalId.Remove(ambiguous);
        }

        var bySku = matches
            .Where(m => !string.IsNullOrWhiteSpace(m.Sku))
            .ToLookup(m => m.Sku, StringComparer.OrdinalIgnoreCase);

        return new ExternalCatalogResolution(byExternalId, bySku);
    }
}
