using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Accounting;
using PoliValko.Fiscal.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Web;

namespace PoliValko.Console.Features.Pos;

public static partial class PosEndpoints
{
    private static async Task<(PosFiscalReceiptDto? Receipt, string? Error)> TryIssueAndPersistFiscalReceiptAsync(
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        Guid documentId,
        string number,
        PosRegisterInfo register,
        IReadOnlyList<PosReceiptGood> goods,
        decimal cashAmount,
        decimal cardAmount,
        decimal giftCertificateAmount,
        decimal debtAmount,
        bool isReturn,
        CancellationToken ct)
    {
        var payments = new List<PosReceiptPayment>(4);
        if (cashAmount > 0) payments.Add(new PosReceiptPayment("CASH", cashAmount, "Готівка"));
        if (cardAmount > 0) payments.Add(new PosReceiptPayment("CASHLESS", cardAmount, "Картка"));
        if (giftCertificateAmount > 0) payments.Add(new PosReceiptPayment("CASHLESS", giftCertificateAmount, "Подарунковий сертифікат"));
        if (debtAmount > 0) payments.Add(new PosReceiptPayment("CASHLESS", debtAmount, "Післяоплата (борг)"));

        var request = new PosReceiptRequest(
            documentId,
            isReturn ? $"Повернення {number}" : $"Чек {number}",
            goods,
            payments);

        try
        {
            var issued = isReturn
                ? await fiscalPos.IssueReturnReceiptAsync(register.Id, request, ct)
                : await fiscalPos.IssuePosReceiptAsync(register.Id, request, ct);

            var receiptDto = new PosFiscalReceiptDto(
                issued.ProviderReceiptId,
                issued.FiscalCode,
                issued.ReceiptUrl,
                register.Label,
                register.FiscalNumber,
                issued.IsStub);

            var receiptJson = JsonSerializer.Serialize(receiptDto, Json);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.documents
                SET details = (details - 'fiscalError') || jsonb_build_object('fiscalReceipt', {receiptJson}::jsonb)
                WHERE id = {documentId}
                """, ct);

            audit.Record(
                isReturn ? "pos.return_receipt_fiscalized" : "pos.receipt_fiscalized",
                "AccountingDocument",
                documentId.ToString(),
                new
                {
                    register.Id,
                    register.Label,
                    issued.ProviderReceiptId,
                    issued.FiscalCode,
                    issued.IsStub,
                    isReturn,
                });
            await db.SaveChangesAsync(ct);

            return (receiptDto, null);
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            var message = string.IsNullOrWhiteSpace(ex.Message)
                ? isReturn
                    ? "Checkbox не відповів. Повернення збережено — натисніть «Повторити чек»."
                    : "Checkbox не відповів. Продаж збережено — натисніть «Повторити чек»."
                : ex.Message;

            try
            {
                var errorJson = JsonSerializer.Serialize(message, Json);
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.documents
                    SET details = details || jsonb_build_object('fiscalError', {errorJson}::jsonb)
                    WHERE id = {documentId}
                    """, ct);
            }
            catch
            {
                // Keep original fiscal error even if storing diagnostic metadata fails.
            }

            return (null, message);
        }
    }

    internal static async Task<Dictionary<Guid, string?>> LoadOrgTaxIdsAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var json = await db.Set<PlatformSetting>().AsNoTracking()
            .Where(s => s.Key == OrganizationRequisites.Key)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(json)) return [];

        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<Guid, StoredOrgRequisites>>(json);
            if (map is null) return [];
            return map.ToDictionary(kv => kv.Key, kv => kv.Value?.TaxId);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static async Task<List<PosRecentSaleDto>> LoadRecentSalesAsync(
        PoliValkoDbContext db,
        Dictionary<Guid, string?> orgTaxIds,
        CancellationToken ct)
    {
        var sales = await db.Database.SqlQuery<RecentPosDocRow>($"""
            WITH combined AS (
                SELECT d.id, d.source_account, d.source_id,
                       coalesce(nullif(d.number, ''), d.source_id) AS number,
                       d.day, coalesce(d.total, 0) AS total,
                       coalesce(d.native_org_id, '00000000-0000-0000-0000-000000000000'::uuid) AS org_id,
                       coalesce(d.organization, '') AS organization,
                       coalesce(d.native_store_id, '00000000-0000-0000-0000-000000000000'::uuid) AS store_id,
                       coalesce(s.title, '') AS store_title,
                       coalesce(d.native_partner_id, '00000000-0000-0000-0000-000000000000'::uuid) AS partner_id,
                       coalesce(d.partner_title, 'Кінцевий споживач') AS partner_title,
                       p.phone AS partner_phone,
                       d.parent_ref, d.details::text AS details,
                       CASE
                           WHEN (d.details->'pos'->>'createdAt') ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]' THEN (d.details->'pos'->>'createdAt')::timestamptz
                           ELSE (d.day::timestamp AT TIME ZONE 'Europe/Kyiv')
                       END AS sort_at
                FROM accounting.documents d
                LEFT JOIN accounting.references s ON s.id = d.native_store_id
                LEFT JOIN accounting.partners p ON p.id = d.native_partner_id
                WHERE d.source_account = 'polivalko-native'
                  AND d.entity_type = 'invoice'
                  AND d.kind = 'out'
                  AND d.status = 'posted'
                  AND d.details->>'origin' = 'pos'

                UNION ALL

                SELECT d.id, d.source_account, d.source_id,
                       coalesce(nullif(d.number, ''), d.source_id) AS number,
                       d.day, round(abs(d.total), 2) AS total,
                       coalesce(org_ref.id, '00000000-0000-0000-0000-000000000000'::uuid) AS org_id,
                       coalesce(org_ref.title, nullif(btrim(d.organization), ''), '') AS organization,
                       coalesce(st_ref.id, '00000000-0000-0000-0000-000000000000'::uuid) AS store_id,
                       coalesce(st_ref.title, '') AS store_title,
                       coalesce(pt.id, '00000000-0000-0000-0000-000000000000'::uuid) AS partner_id,
                       coalesce(pt.title, nullif(btrim(d.partner_title), ''), 'Кінцевий споживач') AS partner_title,
                       pt.phone AS partner_phone,
                       d.parent_ref, d.details::text AS details,
                       CASE
                           WHEN (d.details->>'date') ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]T' THEN (d.details->>'date')::timestamptz
                           WHEN (d.details->>'date') ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9] [0-9][0-9]:[0-9][0-9]' THEN (d.details->>'date')::timestamp AT TIME ZONE 'Europe/Kyiv'
                           ELSE (d.day::timestamp AT TIME ZONE 'Europe/Kyiv')
                       END AS sort_at
                FROM accounting.documents d
                LEFT JOIN accounting.references org_ref
                  ON org_ref.kind = 'organization'
                 AND org_ref.source_account = d.source_account
                 AND lower(org_ref.source_id) = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
                LEFT JOIN LATERAL (
                    SELECT sr.id, sr.title
                    FROM accounting.references sr
                    WHERE sr.kind = 'store'
                      AND sr.source_account = d.source_account
                      AND d.store_ids IS NOT NULL
                      AND EXISTS (SELECT 1 FROM unnest(d.store_ids) sid WHERE lower(sid) = lower(sr.source_id))
                    ORDER BY sr.title, sr.id
                    LIMIT 1
                ) st_ref ON true
                LEFT JOIN LATERAL (
                    SELECT coalesce(m.id, p.id) AS id,
                           coalesce(m.title, p.title) AS title,
                           coalesce(m.phone, p.phone) AS phone
                    FROM accounting.partners p
                    LEFT JOIN accounting.partners m ON m.id = p.merged_into
                    WHERE p.source_account = d.source_account
                      AND d.partner_ref IS NOT NULL
                      AND lower(p.source_id) = lower(d.partner_ref)
                    LIMIT 1
                ) pt ON true
                WHERE d.source_account = 'valko-dntrade'
                  AND d.entity_type = 'receipt'
                  AND lower(btrim(coalesce(d.status, ''))) = 'active'
                  AND d.day IS NOT NULL
                  AND d.day <= ((now() AT TIME ZONE 'Europe/Kyiv')::date + 1)
                  AND d.total IS NOT NULL
                  AND d.total > 0
            )
            SELECT id, source_account, source_id, number, day, total,
                   org_id, organization, store_id, store_title,
                   partner_id, partner_title, partner_phone,
                   parent_ref, details
            FROM combined
            ORDER BY sort_at DESC NULLS LAST, day DESC, id DESC
            LIMIT 30
            """).ToListAsync(ct);

        return await HydrateRecentSalesAsync(db, sales, orgTaxIds, ct);
    }

    internal static async Task<List<PosRecentSaleDto>> LoadSalesByIdsAsync(
        PoliValkoDbContext db,
        IReadOnlyList<Guid> saleIds,
        Dictionary<Guid, string?> orgTaxIds,
        CancellationToken ct)
    {
        if (saleIds.Count == 0) return [];
        var idArray = saleIds.ToArray();
        var sales = await db.Database.SqlQuery<RecentPosDocRow>($"""
            SELECT d.id, d.source_account, d.source_id,
                   coalesce(nullif(d.number, ''), d.source_id) AS number,
                   d.day, coalesce(d.total, 0) AS total,
                   coalesce(d.native_org_id, org_ref.id, '00000000-0000-0000-0000-000000000000'::uuid) AS org_id,
                   coalesce(org_ref.title, nullif(btrim(d.organization), ''), '') AS organization,
                   coalesce(d.native_store_id, st_ref.id, '00000000-0000-0000-0000-000000000000'::uuid) AS store_id,
                   coalesce(s.title, st_ref.title, '') AS store_title,
                   coalesce(d.native_partner_id, pt.id, '00000000-0000-0000-0000-000000000000'::uuid) AS partner_id,
                   coalesce(p.title, pt.title, nullif(btrim(d.partner_title), ''), 'Кінцевий споживач') AS partner_title,
                   coalesce(p.phone, pt.phone) AS partner_phone,
                   d.parent_ref, d.details::text AS details
            FROM accounting.documents d
            LEFT JOIN accounting.references s ON s.id = d.native_store_id
            LEFT JOIN accounting.partners p ON p.id = d.native_partner_id
            LEFT JOIN accounting.references org_ref
              ON d.native_org_id IS NULL
             AND org_ref.kind = 'organization'
             AND org_ref.source_account = d.source_account
             AND lower(org_ref.source_id) = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
            LEFT JOIN LATERAL (
                SELECT sr.id, sr.title
                FROM accounting.references sr
                WHERE d.native_store_id IS NULL
                  AND sr.kind = 'store'
                  AND sr.source_account = d.source_account
                  AND d.store_ids IS NOT NULL
                  AND EXISTS (SELECT 1 FROM unnest(d.store_ids) sid WHERE lower(sid) = lower(sr.source_id))
                ORDER BY sr.title, sr.id
                LIMIT 1
            ) st_ref ON true
            LEFT JOIN LATERAL (
                SELECT coalesce(m.id, ep.id) AS id,
                       coalesce(m.title, ep.title) AS title,
                       coalesce(m.phone, ep.phone) AS phone
                FROM accounting.partners ep
                LEFT JOIN accounting.partners m ON m.id = ep.merged_into
                WHERE d.native_partner_id IS NULL
                  AND ep.source_account = d.source_account
                  AND d.partner_ref IS NOT NULL
                  AND lower(ep.source_id) = lower(d.partner_ref)
                LIMIT 1
            ) pt ON true
            WHERE d.id = ANY({idArray})
            """).ToListAsync(ct);

        var orderMap = saleIds
            .Select((id, idx) => (id, idx))
            .ToDictionary(x => x.id, x => x.idx);
        sales = sales.OrderBy(s => orderMap.GetValueOrDefault(s.Id, int.MaxValue)).ToList();
        return await HydrateRecentSalesAsync(db, sales, orgTaxIds, ct);
    }

    internal static async Task<List<PosRecentSaleDto>> HydrateRecentSalesAsync(
        PoliValkoDbContext db,
        List<RecentPosDocRow> sales,
        Dictionary<Guid, string?> orgTaxIds,
        CancellationToken ct)
    {
        if (sales.Count == 0) return [];

        var nativeSaleIdRefs = sales
            .Where(s => s.SourceAccount == "polivalko-native")
            .Select(s => s.Id.ToString().ToLowerInvariant())
            .ToArray();

        var dnTradeSaleSourceIds = sales
            .Where(s => s.SourceAccount == "valko-dntrade" && !string.IsNullOrWhiteSpace(s.SourceId))
            .Select(s => s.SourceId.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        List<RecentPosDocRow> nativeReturns = [];
        if (nativeSaleIdRefs.Length > 0)
        {
            nativeReturns = await db.Database.SqlQuery<RecentPosDocRow>($"""
                SELECT d.id, d.source_account, d.source_id,
                       coalesce(nullif(d.number, ''), d.source_id) AS number,
                       d.day, coalesce(d.total, 0) AS total,
                       coalesce(d.native_org_id, '00000000-0000-0000-0000-000000000000'::uuid) AS org_id,
                       coalesce(d.organization, '') AS organization,
                       coalesce(d.native_store_id, '00000000-0000-0000-0000-000000000000'::uuid) AS store_id,
                       coalesce(s.title, '') AS store_title,
                       coalesce(d.native_partner_id, '00000000-0000-0000-0000-000000000000'::uuid) AS partner_id,
                       coalesce(d.partner_title, '') AS partner_title,
                       NULL::text AS partner_phone,
                       d.parent_ref, d.details::text AS details
                FROM accounting.documents d
                LEFT JOIN accounting.references s ON s.id = d.native_store_id
                WHERE d.source_account = 'polivalko-native'
                  AND d.parent_kind = 'invoice'
                  AND lower(d.parent_ref) = ANY({nativeSaleIdRefs})
                  AND d.entity_type = 'customerReturn'
                  AND d.kind = 'customerReturn'
                  AND d.status = 'posted'
                  AND d.details->>'origin' = 'pos'
                ORDER BY CASE WHEN (d.details->'pos'->>'createdAt') ~ '^[0-9][0-9][0-9][0-9]-' THEN (d.details->'pos'->>'createdAt')::timestamptz END DESC NULLS LAST, d.day DESC, d.id DESC
                """).ToListAsync(ct);
        }

        List<RecentPosDocRow> dnTradeReturns = [];
        if (dnTradeSaleSourceIds.Length > 0)
        {
            dnTradeReturns = await db.Database.SqlQuery<RecentPosDocRow>($"""
                SELECT d.id, d.source_account, d.source_id,
                       coalesce(nullif(d.number, ''), d.source_id) AS number,
                       d.day, round(abs(coalesce(d.total, 0)), 2) AS total,
                       '00000000-0000-0000-0000-000000000000'::uuid AS org_id,
                       coalesce(d.organization, '') AS organization,
                       '00000000-0000-0000-0000-000000000000'::uuid AS store_id,
                       ''::text AS store_title,
                       '00000000-0000-0000-0000-000000000000'::uuid AS partner_id,
                       coalesce(d.partner_title, '') AS partner_title,
                       NULL::text AS partner_phone,
                       coalesce(
                           nullif(btrim(d.parent_ref), ''),
                           CASE jsonb_typeof(d.details->'parent_document')
                               WHEN 'string' THEN nullif(btrim(d.details->>'parent_document'), '')
                               WHEN 'number' THEN d.details->>'parent_document'
                               WHEN 'object' THEN nullif(coalesce(
                                   nullif(btrim(d.details->'parent_document'->>'external_id'), ''),
                                   btrim(d.details->'parent_document'->>'id')
                               ), '')
                           END
                       ) AS parent_ref,
                       d.details::text AS details
                FROM accounting.documents d
                WHERE d.source_account = 'valko-dntrade'
                  AND d.entity_type = 'customerReturn'
                  AND lower(btrim(coalesce(d.status, ''))) = 'active'
                  AND d.day IS NOT NULL
                  AND lower(coalesce(
                      nullif(btrim(d.parent_ref), ''),
                      CASE jsonb_typeof(d.details->'parent_document')
                          WHEN 'string' THEN nullif(btrim(d.details->>'parent_document'), '')
                          WHEN 'number' THEN d.details->>'parent_document'
                          WHEN 'object' THEN nullif(coalesce(
                              nullif(btrim(d.details->'parent_document'->>'external_id'), ''),
                              btrim(d.details->'parent_document'->>'id')
                          ), '')
                      END,
                      ''
                  )) = ANY({dnTradeSaleSourceIds})
                ORDER BY d.day DESC, d.id DESC
                """).ToListAsync(ct);
        }

        var nativeSaleGuids = sales
            .Where(s => s.SourceAccount == "polivalko-native")
            .Select(s => s.Id)
            .ToArray();
        Dictionary<Guid, decimal> duesBySale = nativeSaleGuids.Length > 0
            ? (await db.Database.SqlQuery<SaleDueRow>($"""
                SELECT id, coalesce(due, 0) AS due
                FROM accounting.invoice_operations
                WHERE id = ANY({nativeSaleGuids})
                """).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.Due)
            : [];

        var returnsByNativeSale = nativeReturns
            .Where(r => r.ParentRef is not null && Guid.TryParse(r.ParentRef, out _))
            .GroupBy(r => Guid.Parse(r.ParentRef!))
            .ToDictionary(g => g.Key, g => g.ToList());

        var returnsByDnTradeSourceId = dnTradeReturns
            .Where(r => !string.IsNullOrWhiteSpace(r.ParentRef))
            .GroupBy(r => r.ParentRef!.Trim().ToLowerInvariant(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        // Pre-parse lines & batch-resolve catalog product IDs for DNTrade codes
        var parsedSaleLinesMap = new Dictionary<Guid, List<ParsedProductLine>>(sales.Count);
        var parsedRetLinesMap = new Dictionary<Guid, List<ParsedProductLine>>(nativeReturns.Count + dnTradeReturns.Count);
        var dnTradeCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sale in sales)
        {
            var isExternal = sale.SourceAccount != "polivalko-native";
            var lines = ParseProductLines(sale.Details, allowNonGuidIds: isExternal);
            parsedSaleLinesMap[sale.Id] = lines;
            if (isExternal)
            {
                foreach (var l in lines)
                {
                    if (!string.IsNullOrWhiteSpace(l.Code)) dnTradeCodes.Add("dntrade-code:" + l.Code.Trim());
                }
            }
        }

        foreach (var ret in nativeReturns.Concat(dnTradeReturns))
        {
            var isExternal = ret.SourceAccount != "polivalko-native";
            var lines = ParseProductLines(ret.Details, allowNonGuidIds: isExternal);
            parsedRetLinesMap[ret.Id] = lines;
            if (isExternal)
            {
                foreach (var l in lines)
                {
                    if (!string.IsNullOrWhiteSpace(l.Code)) dnTradeCodes.Add("dntrade-code:" + l.Code.Trim());
                }
            }
        }

        Dictionary<string, Guid> catalogByNavkolo = new(StringComparer.OrdinalIgnoreCase);
        if (dnTradeCodes.Count > 0)
        {
            var codeArray = dnTradeCodes.ToArray();
            var catalogRows = await db.Database.SqlQuery<CatalogCodeIdRow>($"""
                SELECT id, navkolo_id
                FROM catalog.products
                WHERE navkolo_id = ANY({codeArray})
                """).ToListAsync(ct);
            foreach (var cr in catalogRows)
            {
                catalogByNavkolo.TryAdd(cr.NavkoloId, cr.Id);
            }
        }

        Guid ResolveLineProductId(ParsedProductLine line, bool isExternal, int lineIdx, Guid docId)
        {
            if (isExternal && !string.IsNullOrWhiteSpace(line.Code)
                && catalogByNavkolo.TryGetValue("dntrade-code:" + line.Code.Trim(), out var catId))
            {
                return catId;
            }
            if (line.ProductId != Guid.Empty) return line.ProductId;
            var seed = !string.IsNullOrWhiteSpace(line.Code)
                ? $"dntrade:code:{line.Code.Trim().ToLowerInvariant()}"
                : !string.IsNullOrWhiteSpace(line.Sku)
                    ? $"dntrade:sku:{line.Sku.Trim().ToLowerInvariant()}"
                    : $"dntrade:line:{docId}:{lineIdx}:{line.Name}";
            return new Guid(MD5.HashData(System.Text.Encoding.UTF8.GetBytes(seed)));
        }

        var result = new List<PosRecentSaleDto>(sales.Count);
        foreach (var sale in sales)
        {
            var isExternal = sale.SourceAccount != "polivalko-native";
            var saleReturnsRaw = isExternal
                ? returnsByDnTradeSourceId.GetValueOrDefault(sale.SourceId.Trim().ToLowerInvariant(), [])
                : returnsByNativeSale.GetValueOrDefault(sale.Id, []);
            var returnedByProduct = new Dictionary<Guid, decimal>();
            var returnDtos = new List<PosRecentReturnDto>(saleReturnsRaw.Count);

            foreach (var ret in saleReturnsRaw)
            {
                var retIsExternal = ret.SourceAccount != "polivalko-native";
                var rawRetLines = parsedRetLinesMap.GetValueOrDefault(ret.Id, []);
                var retLines = new List<PosReturnLineDto>(rawRetLines.Count);
                for (var idx = 0; idx < rawRetLines.Count; idx++)
                {
                    var pl = rawRetLines[idx];
                    var resolvedPid = ResolveLineProductId(pl, retIsExternal, idx, ret.Id);
                    retLines.Add(new PosReturnLineDto(resolvedPid, pl.Name, pl.Sku, pl.Quantity, pl.Price, pl.Total));
                    returnedByProduct[resolvedPid] = returnedByProduct.GetValueOrDefault(resolvedPid) + pl.Quantity;
                }

                var retMeta = retIsExternal
                    ? ParseDnTradeMetadata(ret.Details, ret.Day, ret.Total, rawRetLines)
                    : ParsePosMetadata(ret.Details);
                returnDtos.Add(new PosRecentReturnDto(
                    ret.Id,
                    ret.Number,
                    ret.Day,
                    retMeta.CreatedAt,
                    ret.Total,
                    retMeta.CashAmount,
                    retMeta.CardAmount,
                    retMeta.Reason,
                    retMeta.IssueFiscalReceipt,
                    retMeta.FiscalReceipt,
                    retMeta.FiscalError,
                    retLines,
                    DebtOffsetAmount: retMeta.DebtOffsetAmount));
            }

            var parsedSaleLines = parsedSaleLinesMap.GetValueOrDefault(sale.Id, []);
            var saleMeta = isExternal
                ? ParseDnTradeMetadata(sale.Details, sale.Day, sale.Total, parsedSaleLines)
                : ParsePosMetadata(sale.Details);
            var remainingReturnedTracker = new Dictionary<Guid, decimal>(returnedByProduct);
            var saleLineDtos = new List<PosRecentSaleLineDto>(parsedSaleLines.Count);

            for (var idx = 0; idx < parsedSaleLines.Count; idx++)
            {
                var pl = parsedSaleLines[idx];
                var resolvedPid = ResolveLineProductId(pl, isExternal, idx, sale.Id);
                var alreadyRet = remainingReturnedTracker.GetValueOrDefault(resolvedPid);
                var appliedRet = Math.Min(pl.Quantity, alreadyRet);
                remainingReturnedTracker[resolvedPid] = Math.Max(0m, alreadyRet - appliedRet);
                var remaining = Math.Max(0m, pl.Quantity - appliedRet);
                saleLineDtos.Add(new PosRecentSaleLineDto(
                    resolvedPid,
                    pl.Name,
                    pl.Sku,
                    pl.Quantity,
                    appliedRet,
                    remaining,
                    pl.Price,
                    pl.ListPrice,
                    pl.Total));
            }

            var computedSubtotal = saleMeta.Subtotal > 0m
                ? saleMeta.Subtotal
                : saleLineDtos.Sum(l => decimal.Round(l.Quantity * l.ListPrice, 2, MidpointRounding.AwayFromZero));
            var computedDiscountAmount = saleMeta.DiscountAmount > 0m
                ? saleMeta.DiscountAmount
                : Math.Max(0m, computedSubtotal - sale.Total);

            result.Add(new PosRecentSaleDto(
                sale.Id,
                sale.Number,
                sale.Day,
                saleMeta.CreatedAt,
                computedSubtotal,
                saleMeta.DiscountPercent,
                computedDiscountAmount,
                sale.Total,
                saleMeta.CashAmount,
                saleMeta.CardAmount,
                sale.OrgId,
                sale.Organization,
                orgTaxIds.GetValueOrDefault(sale.OrgId),
                sale.StoreId,
                sale.StoreTitle,
                sale.PartnerTitle,
                saleMeta.RegisterId,
                saleMeta.IssueFiscalReceipt,
                saleMeta.OrderNumber,
                saleMeta.FiscalReceipt,
                saleMeta.FiscalError,
                saleLineDtos,
                returnDtos,
                PartnerId: sale.PartnerId == Guid.Empty ? null : sale.PartnerId,
                PartnerPhone: sale.PartnerPhone,
                DebtAmount: saleMeta.DebtAmount,
                GiftCertificateCode: saleMeta.GiftCertificateCode,
                GiftCertificateAmount: saleMeta.GiftCertificateAmount,
                ShiftId: saleMeta.ShiftId,
                CurrentDue: Math.Max(0m, duesBySale.GetValueOrDefault(sale.Id, 0m)),
                SourceAccount: sale.SourceAccount));
        }

        return result;
    }

    private static async Task<Guid?> ResolveFallbackOrgIdAsync(
        PoliValkoDbContext db,
        IReadOnlyList<PosRegisterInfo> registers,
        IReadOnlyList<OrgAccountRow>? activeAccounts,
        CancellationToken ct)
    {
        var fromRegister = registers.FirstOrDefault(r => r.ActiveInPos && r.Enabled && r.OrgId is { } id && id != Guid.Empty)?.OrgId
            ?? registers.FirstOrDefault(r => r.Enabled && r.OrgId is { } id && id != Guid.Empty)?.OrgId
            ?? registers.FirstOrDefault(r => r.OrgId is { } id && id != Guid.Empty)?.OrgId;
        if (fromRegister is { } regOrgId)
        {
            return regOrgId;
        }

        var orgIds = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value"
            FROM accounting.references
            WHERE kind = 'organization'
            ORDER BY title, id
            LIMIT 2
            """).ToListAsync(ct);
        if (orgIds.Count == 1)
        {
            return orgIds[0];
        }

        if (activeAccounts is not null)
        {
            var firstAccOrg = activeAccounts.FirstOrDefault(a => a.OrgId != Guid.Empty)?.OrgId;
            if (firstAccOrg is { } accOrg)
            {
                return accOrg;
            }
        }
        else
        {
            var accOrgs = await db.Database.SqlQuery<Guid>($"""
                SELECT org_id AS "Value"
                FROM accounting.money_accounts
                WHERE NOT is_archived
                ORDER BY title, id
                LIMIT 1
                """).ToListAsync(ct);
            if (accOrgs.Count == 1 && accOrgs[0] != Guid.Empty)
            {
                return accOrgs[0];
            }
        }

        return null;
    }

    internal static async Task<AccountLockInfo?> ResolveMoneyAccountAsync(
        PoliValkoDbContext db,
        Guid orgId,
        string kind,
        Guid? requestedId,
        DateOnly day,
        CancellationToken ct)
    {
        if (requestedId is { } explicitId && explicitId != Guid.Empty)
        {
            var acc = await MoneyAccounts.LoadAccountAsync(db, explicitId, forUpdate: true, ct);
            if (acc is null || acc.IsArchived || acc.OrgId != orgId || acc.Kind != kind || acc.OpeningDay > day)
                return null;
            return acc;
        }

        return (await db.Database.SqlQuery<AccountLockInfo>($"""
            SELECT id, org_id, title, kind, currency, opening_day, is_archived
            FROM accounting.money_accounts
            WHERE org_id = {orgId} AND kind = {kind} AND NOT is_archived AND opening_day <= {day}
            ORDER BY title, id
            LIMIT 1
            FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();
    }

    private static async Task<PartnerInfoRow?> ResolveOrCreatePartnerAsync(
        PoliValkoDbContext db,
        Guid? requestedPartnerId,
        IAuditLog audit,
        CancellationToken ct)
    {
        if (requestedPartnerId is { } pid && pid != Guid.Empty)
        {
            return await db.Database.SqlQuery<PartnerInfoRow>($"""
                SELECT id, title, source_id, phone
                FROM accounting.partners
                WHERE id = {pid} AND merged_into IS NULL
                """).SingleOrDefaultAsync(ct);
        }

        var existing = await db.Database.SqlQuery<PartnerInfoRow>($"""
            SELECT id, title, source_id, phone
            FROM accounting.partners
            WHERE merged_into IS NULL AND lower(trim(title)) = lower({WalkInPartnerName})
            ORDER BY id
            LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (existing is not null) return existing;

        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('pos.walkin.partner', 0))", ct);

        existing = await db.Database.SqlQuery<PartnerInfoRow>($"""
            SELECT id, title, source_id, phone
            FROM accounting.partners
            WHERE merged_into IS NULL AND lower(trim(title)) = lower({WalkInPartnerName})
            ORDER BY id
            LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (existing is not null) return existing;

        var newId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.partners(id, source_account, source_id, title, kind, details)
            VALUES ({newId}, 'polivalko-native', {newId.ToString()}, {WalkInPartnerName}, 'individual', jsonb_build_object('origin', 'pos'))
            """, ct);
        audit.Record("accounting.partner_created", "AccountingPartner", newId.ToString(), new { origin = "pos", title = WalkInPartnerName });
        return new PartnerInfoRow(newId, WalkInPartnerName, newId.ToString(), null);
    }

    private static async Task RecordPosMoneyMovementAsync(
        PoliValkoDbContext db,
        Guid documentId,
        DateOnly day,
        decimal amount,
        bool isInflow,
        string method,
        AccountLockInfo account,
        string category,
        string reference,
        string staffName,
        CancellationToken ct,
        Guid? orderId = null,
        Guid? orderRefundId = null)
    {
        var paymentId = Guid.CreateVersion7();
        await SettlementOperationKeys.ReserveAsync(db, "payment", paymentId, ct);

        var trimmedRef = reference.Length > 150 ? reference[..150] : reference;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.invoice_payments(id, document_id, opening_id, day, amount, method, account_title, reference, account_id)
            VALUES({paymentId}, {documentId}, NULL, {day}, {amount}, {method}, {account.Title}, {trimmedRef}, {account.Id})
            """, ct);

        var signedAmount = isInflow ? amount : -amount;
        var txId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_transactions(
                id, account_id, day, kind, amount, category, reference,
                invoice_payment_id, order_id, order_refund_id, created_by)
            VALUES(
                {txId}, {account.Id}, {day}, 'invoice_payment', {signedAmount}, {category}, {trimmedRef},
                {paymentId}, {orderId}, {orderRefundId}, {staffName})
            """, ct);
    }

    private static Task<ExistingPosDocRow?> LoadExistingPosSaleAsync(PoliValkoDbContext db, Guid id, bool forUpdate, CancellationToken ct) =>
        forUpdate
            ? db.Database.SqlQuery<ExistingPosDocRow>($"""
                SELECT id, number, day, status, total, native_org_id AS org_id, organization,
                       native_store_id AS store_id, native_partner_id AS partner_id, partner_title,
                       partner_ref, parent_ref, details::text AS details
                FROM accounting.documents
                WHERE id = {id}
                  AND source_account = 'polivalko-native'
                  AND entity_type = 'invoice'
                  AND kind = 'out'
                  AND details->>'origin' = 'pos'
                FOR UPDATE
                """).SingleOrDefaultAsync(ct)
            : db.Database.SqlQuery<ExistingPosDocRow>($"""
                SELECT id, number, day, status, total, native_org_id AS org_id, organization,
                       native_store_id AS store_id, native_partner_id AS partner_id, partner_title,
                       partner_ref, parent_ref, details::text AS details
                FROM accounting.documents
                WHERE id = {id}
                  AND source_account = 'polivalko-native'
                  AND entity_type = 'invoice'
                  AND kind = 'out'
                  AND details->>'origin' = 'pos'
                """).SingleOrDefaultAsync(ct);

    private static Task<ExistingPosDocRow?> LoadExistingPosReturnAsync(PoliValkoDbContext db, Guid id, bool forUpdate, CancellationToken ct) =>
        forUpdate
            ? db.Database.SqlQuery<ExistingPosDocRow>($"""
                SELECT id, number, day, status, total, native_org_id AS org_id, organization,
                       native_store_id AS store_id, native_partner_id AS partner_id, partner_title,
                       partner_ref, parent_ref, details::text AS details
                FROM accounting.documents
                WHERE id = {id}
                  AND source_account = 'polivalko-native'
                  AND entity_type = 'customerReturn'
                  AND kind = 'customerReturn'
                  AND details->>'origin' = 'pos'
                FOR UPDATE
                """).SingleOrDefaultAsync(ct)
            : db.Database.SqlQuery<ExistingPosDocRow>($"""
                SELECT id, number, day, status, total, native_org_id AS org_id, organization,
                       native_store_id AS store_id, native_partner_id AS partner_id, partner_title,
                       partner_ref, parent_ref, details::text AS details
                FROM accounting.documents
                WHERE id = {id}
                  AND source_account = 'polivalko-native'
                  AND entity_type = 'customerReturn'
                  AND kind = 'customerReturn'
                  AND details->>'origin' = 'pos'
                """).SingleOrDefaultAsync(ct);

    private sealed record SaleDueRow(Guid Id, decimal Due);

    private sealed record ParsedPosMetadata(
        decimal CashAmount,
        decimal CardAmount,
        decimal DebtAmount,
        decimal DebtOffsetAmount,
        string? GiftCertificateCode,
        decimal GiftCertificateAmount,
        Guid? ShiftId,
        decimal Subtotal,
        decimal DiscountPercent,
        decimal DiscountAmount,
        Guid? RegisterId,
        bool IssueFiscalReceipt,
        string? OrderNumber,
        string? Reason,
        DateTimeOffset? CreatedAt,
        PosFiscalReceiptDto? FiscalReceipt,
        string? FiscalError);

    private static ParsedPosMetadata ParsePosMetadata(string detailsJson)
    {
        decimal cashAmount = 0;
        decimal cardAmount = 0;
        decimal debtAmount = 0;
        decimal debtOffsetAmount = 0;
        string? giftCertificateCode = null;
        decimal giftCertificateAmount = 0;
        Guid? shiftId = null;
        decimal subtotal = 0;
        decimal discountPercent = 0;
        decimal discountAmount = 0;
        Guid? registerId = null;
        var issueFiscalReceipt = false;
        string? orderNumber = null;
        string? reason = null;
        DateTimeOffset? createdAt = null;
        PosFiscalReceiptDto? fiscalReceipt = null;
        string? fiscalError = null;

        using var parsed = JsonDocument.Parse(detailsJson);
        var root = parsed.RootElement;
        if (root.TryGetProperty("pos", out var posEl) && posEl.ValueKind == JsonValueKind.Object)
        {
            if (posEl.TryGetProperty("cashAmount", out var ca) && ca.TryGetDecimal(out var cashVal)) cashAmount = cashVal;
            if (posEl.TryGetProperty("cardAmount", out var cd) && cd.TryGetDecimal(out var cardVal)) cardAmount = cardVal;
            if (posEl.TryGetProperty("debtAmount", out var dbValEl) && dbValEl.TryGetDecimal(out var debtVal)) debtAmount = debtVal;
            if (posEl.TryGetProperty("debtOffsetAmount", out var doValEl) && doValEl.TryGetDecimal(out var debtOffVal)) debtOffsetAmount = debtOffVal;
            if (posEl.TryGetProperty("giftCertificateCode", out var gcc) && gcc.ValueKind == JsonValueKind.String)
                giftCertificateCode = gcc.GetString();
            if (posEl.TryGetProperty("giftCertificateAmount", out var gca) && gca.TryGetDecimal(out var gcaVal)) giftCertificateAmount = gcaVal;
            if (posEl.TryGetProperty("shiftId", out var shEl) && shEl.ValueKind == JsonValueKind.String && Guid.TryParse(shEl.GetString(), out var shGuid))
                shiftId = shGuid;
            if (posEl.TryGetProperty("subtotal", out var sub) && sub.TryGetDecimal(out var subVal)) subtotal = subVal;
            if (posEl.TryGetProperty("discountPercent", out var dp) && dp.TryGetDecimal(out var dpVal)) discountPercent = dpVal;
            if (posEl.TryGetProperty("discountAmount", out var da) && da.TryGetDecimal(out var daVal)) discountAmount = daVal;
            if (posEl.TryGetProperty("registerId", out var reg) && reg.ValueKind == JsonValueKind.String && Guid.TryParse(reg.GetString(), out var rid))
                registerId = rid;
            if (posEl.TryGetProperty("issueFiscalReceipt", out var ifr) && ifr.ValueKind is JsonValueKind.True or JsonValueKind.False)
                issueFiscalReceipt = ifr.GetBoolean();
            if (posEl.TryGetProperty("orderNumber", out var on) && on.ValueKind == JsonValueKind.String)
                orderNumber = on.GetString();
            if (posEl.TryGetProperty("reason", out var rs) && rs.ValueKind == JsonValueKind.String)
                reason = rs.GetString();
            if (posEl.TryGetProperty("createdAt", out var cr) && cr.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(cr.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
                createdAt = dto;
        }

        if (root.TryGetProperty("fiscalReceipt", out var frEl) && frEl.ValueKind == JsonValueKind.Object)
        {
            fiscalReceipt = JsonSerializer.Deserialize<PosFiscalReceiptDto>(frEl.GetRawText(), Json);
        }

        if (root.TryGetProperty("fiscalError", out var errEl) && errEl.ValueKind == JsonValueKind.String)
        {
            fiscalError = errEl.GetString();
        }

        return new ParsedPosMetadata(
            cashAmount,
            cardAmount,
            debtAmount,
            debtOffsetAmount,
            giftCertificateCode,
            giftCertificateAmount,
            shiftId,
            subtotal,
            discountPercent,
            discountAmount,
            registerId,
            issueFiscalReceipt,
            orderNumber,
            reason,
            createdAt,
            fiscalReceipt,
            fiscalError);
    }

    private static PosSaleResultDto ToSaleResult(ExistingPosDocRow doc, string storeTitle, string? orgTaxId)
    {
        var meta = ParsePosMetadata(doc.Details);
        var lines = ParseProductLines(doc.Details)
            .Select(l => new PosReturnLineDto(l.ProductId, l.Name, l.Sku, l.Quantity, l.Price, l.Total))
            .ToList();
        var subtotal = meta.Subtotal > 0m ? meta.Subtotal : doc.Total;

        return new PosSaleResultDto(
            doc.Id,
            doc.Number,
            doc.Day,
            doc.Total,
            meta.CashAmount,
            meta.CardAmount,
            doc.OrgId,
            doc.Organization,
            doc.StoreId,
            storeTitle,
            doc.PartnerId,
            doc.PartnerTitle,
            meta.RegisterId,
            meta.IssueFiscalReceipt,
            meta.FiscalReceipt,
            meta.FiscalError,
            Subtotal: subtotal,
            DiscountPercent: meta.DiscountPercent,
            DiscountAmount: meta.DiscountAmount,
            OrganizationTaxId: orgTaxId,
            OrderNumber: meta.OrderNumber,
            CreatedAt: meta.CreatedAt,
            Lines: lines,
            DebtAmount: meta.DebtAmount,
            GiftCertificateCode: meta.GiftCertificateCode,
            GiftCertificateAmount: meta.GiftCertificateAmount,
            ShiftId: meta.ShiftId);
    }

    private static PosReturnResultDto ToReturnResult(ExistingPosDocRow doc, string saleNumber, string storeTitle, string? orgTaxId)
    {
        var meta = ParsePosMetadata(doc.Details);
        var saleDocId = Guid.TryParse(doc.ParentRef, out var parentGuid)
            ? parentGuid
            : ExtractPosGuid(doc.Details, "saleDocumentId") ?? Guid.Empty;
        var resolvedSaleNumber = string.IsNullOrWhiteSpace(saleNumber)
            ? ExtractPosString(doc.Details, "saleNumber") ?? ""
            : saleNumber;
        var lines = ParseProductLines(doc.Details)
            .Select(l => new PosReturnLineDto(l.ProductId, l.Name, l.Sku, l.Quantity, l.Price, l.Total))
            .ToList();

        return new PosReturnResultDto(
            doc.Id,
            saleDocId,
            resolvedSaleNumber,
            doc.Number,
            doc.Day,
            doc.Total,
            meta.CashAmount,
            meta.CardAmount,
            doc.OrgId,
            doc.Organization,
            orgTaxId,
            doc.StoreId,
            storeTitle,
            doc.PartnerId,
            doc.PartnerTitle,
            meta.RegisterId,
            meta.IssueFiscalReceipt,
            meta.Reason,
            meta.CreatedAt,
            lines,
            meta.FiscalReceipt,
            meta.FiscalError,
            DebtOffsetAmount: meta.DebtOffsetAmount);
    }

    private static string? ExtractPosString(string detailsJson, string propertyName)
    {
        using var parsed = JsonDocument.Parse(detailsJson);
        if (parsed.RootElement.TryGetProperty("pos", out var posEl)
            && posEl.ValueKind == JsonValueKind.Object
            && posEl.TryGetProperty(propertyName, out var prop)
            && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        return null;
    }

    private static Guid? ExtractPosGuid(string detailsJson, string propertyName)
    {
        var raw = ExtractPosString(detailsJson, propertyName);
        return Guid.TryParse(raw, out var g) ? g : null;
    }

    private static (Dictionary<Guid, Guid> StockOrgs, Dictionary<Guid, decimal> UnlinkedDeductions) ParsePosStockMetadata(string detailsJson)
    {
        var stockOrgs = new Dictionary<Guid, Guid>();
        var unlinked = new Dictionary<Guid, decimal>();
        using var parsed = JsonDocument.Parse(detailsJson);
        if (!parsed.RootElement.TryGetProperty("pos", out var posEl) || posEl.ValueKind != JsonValueKind.Object)
            return (stockOrgs, unlinked);

        if (posEl.TryGetProperty("stockOrgs", out var soEl) && soEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in soEl.EnumerateObject())
            {
                if (Guid.TryParse(prop.Name, out var pid) && prop.Value.ValueKind == JsonValueKind.String && Guid.TryParse(prop.Value.GetString(), out var oid))
                    stockOrgs[pid] = oid;
            }
        }

        if (posEl.TryGetProperty("unlinkedDeductions", out var unEl) && unEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in unEl.EnumerateObject())
            {
                if (Guid.TryParse(prop.Name, out var pid) && prop.Value.TryGetDecimal(out var qty) && qty > 0)
                    unlinked[pid] = qty;
            }
        }

        return (stockOrgs, unlinked);
    }

    private static ParsedPosMetadata ParseDnTradeMetadata(
        string detailsJson,
        DateOnly day,
        decimal total,
        IReadOnlyList<ParsedProductLine> lines)
    {
        var tot = Math.Round(Math.Abs(total), 2, MidpointRounding.AwayFromZero);
        decimal cashAmount = tot;
        decimal cardAmount = 0m;
        string? rawDate = null;
        string? note = null;

        if (!string.IsNullOrWhiteSpace(detailsJson))
        {
            using var parsed = JsonDocument.Parse(detailsJson);
            var root = parsed.RootElement;
            var paymentType = ReadJsonString(root, "payment_type")?.Trim().ToLowerInvariant();
            if (paymentType == "cashless")
            {
                cashAmount = 0m;
                cardAmount = tot;
            }
            else if (paymentType == "mixed")
            {
                cardAmount = Math.Round(Math.Clamp(ReadJsonDecimal(root, "cashless"), 0m, tot), 2, MidpointRounding.AwayFromZero);
                cashAmount = Math.Round(Math.Max(0m, tot - cardAmount), 2, MidpointRounding.AwayFromZero);
            }

            rawDate = ReadJsonString(root, "date");
            note = ReadJsonString(root, "note") ?? ReadJsonString(root, "comment");
        }

        var discountAmount = Math.Round(lines.Sum(l => l.DiscountTotal), 2, MidpointRounding.AwayFromZero);
        var subtotal = Math.Round(tot + discountAmount, 2, MidpointRounding.AwayFromZero);
        var discountPercent = subtotal > 0m && discountAmount > 0m
            ? Math.Round(discountAmount / subtotal * 100m, 2, MidpointRounding.AwayFromZero)
            : 0m;

        var createdAt = PosOperationsEndpoints.ParseDnTradeTimestamp(rawDate, day);
        return new ParsedPosMetadata(
            CashAmount: cashAmount,
            CardAmount: cardAmount,
            DebtAmount: 0m,
            DebtOffsetAmount: 0m,
            GiftCertificateCode: null,
            GiftCertificateAmount: 0m,
            ShiftId: null,
            Subtotal: subtotal,
            DiscountPercent: discountPercent,
            DiscountAmount: discountAmount,
            RegisterId: null,
            IssueFiscalReceipt: false,
            OrderNumber: null,
            Reason: note,
            CreatedAt: createdAt,
            FiscalReceipt: null,
            FiscalError: null);
    }

    private static string? ReadJsonString(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(el.GetString()) ? null : el.GetString()!.Trim(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null,
        };
    }

    private static decimal ReadJsonDecimal(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var el)) return 0m;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var n)) return n;
        if (el.ValueKind == JsonValueKind.String)
        {
            var raw = el.GetString()?.Trim().Replace(',', '.');
            if (!string.IsNullOrEmpty(raw)
                && decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }
        return 0m;
    }

    private static List<ParsedProductLine> ParseProductLines(string detailsJson, bool allowNonGuidIds = false)
    {
        var result = new List<ParsedProductLine>();
        if (string.IsNullOrWhiteSpace(detailsJson)) return result;
        using var parsed = JsonDocument.Parse(detailsJson);
        if (!parsed.RootElement.TryGetProperty("products", out var productsEl) || productsEl.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in productsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("product", out var prodEl) || prodEl.ValueKind != JsonValueKind.Object)
                continue;
            Guid pid = Guid.Empty;
            var hasGuid = prodEl.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && Guid.TryParse(idEl.GetString(), out pid);
            if (!hasGuid && !allowNonGuidIds)
                continue;

            var code = ReadJsonString(prodEl, "code");
            var title = ReadJsonString(prodEl, "title") ?? "Товар";
            var sku = ReadJsonString(prodEl, "sku") ?? code ?? "";
            var qty = Math.Abs(ReadJsonDecimal(item, "quantity"));
            var price = Math.Abs(ReadJsonDecimal(item, "price"));
            var discountTotal = Math.Abs(ReadJsonDecimal(item, "discount_total"));
            var rawTotal = ReadJsonDecimal(item, "total");
            var lineTotal = rawTotal != 0m
                ? Math.Abs(rawTotal)
                : decimal.Round(qty * price, 2, MidpointRounding.AwayFromZero);
            var explicitListPrice = ReadJsonDecimal(item, "listPrice");
            var listPrice = explicitListPrice > 0m
                ? explicitListPrice
                : discountTotal > 0m && qty > 0m
                    ? decimal.Round((lineTotal + discountTotal) / qty, 2, MidpointRounding.AwayFromZero)
                    : price;
            var effectivePrice = price > 0m
                ? price
                : qty > 0m ? decimal.Round(lineTotal / qty, 2, MidpointRounding.AwayFromZero) : 0m;
            result.Add(new ParsedProductLine(pid, title, sku, qty, effectivePrice, listPrice > 0m ? listPrice : effectivePrice, lineTotal, code, discountTotal));
        }

        return result;
    }

    private static List<(Guid ProductId, decimal Quantity, decimal Price)> ExtractLineTuplesFromDetails(string detailsJson) =>
        ParseProductLines(detailsJson).Select(l => (l.ProductId, l.Quantity, l.Price)).ToList();

    private static List<PosReceiptGood> ExtractGoodsFromDetails(string detailsJson) =>
        ParseProductLines(detailsJson)
            .Where(l => l.Quantity > 0)
            .Select(l => new PosReceiptGood(
                string.IsNullOrWhiteSpace(l.Sku) ? l.ProductId.ToString("N")[..8] : l.Sku,
                l.Name,
                l.Quantity,
                l.Price))
            .ToList();

    internal static DateTimeOffset ToKyivTime(DateTimeOffset utc)
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
            return TimeZoneInfo.ConvertTime(utc, tz);
        }
        catch (TimeZoneNotFoundException)
        {
            return utc;
        }
    }

    internal static DateOnly KyivToday(TimeProvider time) =>
        DateOnly.FromDateTime(ToKyivTime(time.GetUtcNow()).DateTime);

    internal static bool IsProviderFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException or InvalidOperationException or TimeoutException or CryptographicException
        || ex is OperationCanceledException && !ct.IsCancellationRequested;

    internal static IResult ValidationError(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    internal static IResult Conflict(string detail) =>
        Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);

    internal static IResult ProviderError(string title, string detail) =>
        Problems.Create(StatusCodes.Status502BadGateway, "fiscal.checkbox_error", title, detail);
}
