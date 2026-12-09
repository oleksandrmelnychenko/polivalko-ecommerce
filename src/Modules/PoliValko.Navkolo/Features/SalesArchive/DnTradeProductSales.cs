using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Navkolo.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Navkolo.Features.SalesArchive;

internal sealed class DnTradeProductSales(PoliValkoDbContext db, ICatalogReporting catalog) : IDnTradeProductSales
{
    private sealed record AccountingSalesRow(Guid Id, string SourceAccount, string SourceId, string EntityType,
        string? Kind, DateOnly Day, string? Status, string? Currency, string? ParentRef, string Details);

    private IQueryable<AccountingSalesRow> SalesDocuments() =>
        db.Database.SqlQuery<AccountingSalesRow>($"""
            SELECT id, source_account, source_id, entity_type, kind, day, status, currency, parent_ref, details::text AS details
            FROM accounting.documents
            WHERE entity_type IN ('invoice', 'receipt', 'customerReturn')
              AND day IS NOT NULL
              AND lower(btrim(coalesce(status, ''))) NOT IN (
                  'deactivated', 'deleted', 'inactive', 'draft', 'cancelled', 'canceled',
                  'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
              )
              AND NOT (
                  entity_type = 'invoice'
                  AND lower(btrim(coalesce(kind, ''))) IN (
                      '1', '2', '4', '5', '8', '9', '10', '11', '12', '13', '14', '15', '16', '17', '18',
                      'start', 'in', 'comming', 'move', 'inventarization', 'backfromprovider', 'back_from_provider',
                      'correct', 'order', 'paymentinvoice', 'purchaseinvoice', 'incominginvoice', 'stockreceipt',
                      'stocktransfer', 'writeoff', 'employeesale', 'inventory', 'employeereturn', 'supplierreturn',
                      'purchaseorder', 'onlineorder'
                  )
                  AND lower(btrim(coalesce(details->>'providerTypeCode', ''))) NOT IN ('3', '6', '7')
              )
            """);

    public async Task<ProductSalesData> ReadAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var docs = SalesDocuments();
        var firstDay = await BoundaryAsync(docs.OrderBy(r => r.Day).ThenBy(r => r.Id), ct);
        var lastDay = firstDay is null ? null : await BoundaryAsync(docs.OrderByDescending(r => r.Day).ThenByDescending(r => r.Id), ct);
        var documentKeys = new HashSet<string>(StringComparer.Ordinal);
        var invoiceKeys = new HashSet<string>(StringComparer.Ordinal);
        var linkedReceipts = new List<DnTradeSalesDocument>();
        var daily = new Dictionary<(DateOnly, string, string), ArchivedProductDay>();
        var accounts = new HashSet<string>(StringComparer.Ordinal);
        var ignored = 0;
        var returnsAvailable = false;

        await foreach (var record in docs.Where(r => r.Day >= from && r.Day <= to)
            .OrderBy(r => r.Day).ThenBy(r => r.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            var document = DnTradeSalesDocument.ReadDocument(record.SourceAccount, record.SourceId, record.Kind,
                record.Status, record.Currency, record.ParentRef, record.Details, record.Day, out var incomplete);
            if (incomplete) ignored++;
            if (document is null) continue;

            var key = DocumentKey(document.Account, document.Id);
            if (document.Kind == DnTradeSalesKind.Invoice)
            {
                invoiceKeys.Add(key);
                invoiceKeys.Add(DocumentKey(record.SourceAccount, record.SourceId));
            }

            if (!documentKeys.Add(key)) continue;
            if (document.Kind == DnTradeSalesKind.Receipt && document.ParentId is not null)
            {
                linkedReceipts.Add(document);
                continue;
            }

            if (document.Kind == DnTradeSalesKind.Return) returnsAvailable = true;
            AddLines(document, daily, accounts);
        }

        // A receipt explicitly tied to a recognized invoice is not a second product sale.
        await FindReferencedInvoicesAsync(docs, invoiceKeys, linkedReceipts, ct);
        foreach (var receipt in linkedReceipts.Where(x => !invoiceKeys.Contains(DocumentKey(x.Account, x.ParentId!))))
        {
            AddLines(receipt, daily, accounts);
        }

        var externalAccounts = accounts.Count(a => !IsNativeAccount(a));
        var (rows, unmatchedLines) = await MatchProductsAsync(daily.Values, externalAccounts == 1, ct);
        return new ProductSalesData(rows, firstDay, lastDay, ignored, unmatchedLines, returnsAvailable);
    }

    // The day of the first record, in the given order, that reads as a sales document.
    private static async Task<DateOnly?> BoundaryAsync(IQueryable<AccountingSalesRow> ordered, CancellationToken ct)
    {
        const int batchSize = 64;
        for (var skip = 0; ; skip += batchSize)
        {
            var batch = await ordered.Skip(skip).Take(batchSize).ToListAsync(ct);
            if (batch.Count == 0)
            {
                return null;
            }

            foreach (var record in batch)
            {
                if (DnTradeSalesDocument.ReadDocument(record.SourceAccount, record.SourceId, record.Kind,
                    record.Status, record.Currency, record.ParentRef, record.Details, record.Day, out _) is not null)
                {
                    return record.Day;
                }
            }

            if (batch.Count < batchSize)
            {
                return null;
            }
        }
    }

    private static async Task FindReferencedInvoicesAsync(IQueryable<AccountingSalesRow> docs, HashSet<string> invoiceKeys,
        IReadOnlyList<DnTradeSalesDocument> receipts, CancellationToken ct)
    {
        foreach (var account in receipts.Where(r => !invoiceKeys.Contains(DocumentKey(r.Account, r.ParentId!))).GroupBy(r => r.Account))
        {
            var references = account.Select(r => r.ParentId!).Distinct(StringComparer.Ordinal).ToArray();
            var candidates = docs.Where(r => r.SourceAccount == account.Key && r.EntityType == "invoice" && references.Contains(r.SourceId));
            await foreach (var candidate in candidates.AsAsyncEnumerable().WithCancellation(ct))
            {
                if (DnTradeSalesDocument.ReadDocument(candidate.SourceAccount, candidate.SourceId, candidate.Kind,
                    candidate.Status, candidate.Currency, candidate.ParentRef, candidate.Details, candidate.Day, out _) is { Kind: DnTradeSalesKind.Invoice } invoice)
                {
                    invoiceKeys.Add(DocumentKey(invoice.Account, invoice.Id));
                    invoiceKeys.Add(DocumentKey(candidate.SourceAccount, candidate.SourceId));
                }
            }
        }
    }

    private static void AddLines(DnTradeSalesDocument document, Dictionary<(DateOnly, string, string), ArchivedProductDay> daily,
        HashSet<string> accounts)
    {
        accounts.Add(document.Account);
        var isReturn = document.Kind == DnTradeSalesKind.Return;
        foreach (var line in document.Lines)
        {
            var key = (document.Day, document.Account, ProductKey(document.Account, line));
            if (!daily.TryGetValue(key, out var aggregate))
            {
                aggregate = new ArchivedProductDay(document.Day, document.Account, key.Item3, line);
                daily.Add(key, aggregate);
            }

            aggregate.Lines++;
            if (isReturn)
            {
                aggregate.ReturnedUnits += line.Quantity;
                aggregate.ReturnValue += line.Total;
            }
            else
            {
                aggregate.SoldUnits += line.Quantity;
                aggregate.GrossRevenue += line.Total;
            }
        }
    }

    internal async Task<(ProductSalesDay[] Rows, int UnmatchedLines)> MatchProductsAsync(IEnumerable<ArchivedProductDay> daily,
        bool singleExternalAccount, CancellationToken ct)
    {
        var nativeCatalogIds = new HashSet<Guid>();
        var externalIds = new HashSet<string>(StringComparer.Ordinal);
        var skus = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in daily)
        {
            if (IsNativeAccount(item.Account))
            {
                if (Guid.TryParse(item.Product.ProviderId, out var nativeId) && nativeId != Guid.Empty)
                {
                    nativeCatalogIds.Add(nativeId);
                }
                else if (item.Product.Sku is { } nativeSku)
                {
                    skus.Add(nativeSku);
                }
                continue;
            }

            if (item.Product.ProviderId is { } providerId) externalIds.Add(providerId);
            if (singleExternalAccount && item.Product.Code is { } code) externalIds.Add(ImportedCode(code));
            if (singleExternalAccount && item.Product.ProviderId is null && item.Product.Code is null && item.Product.Sku is { } sku) skus.Add(sku);
        }

        var nativeById = nativeCatalogIds.Count > 0
            ? (await catalog.GetAnalyticsProductsAsync(nativeCatalogIds, ct)).ToDictionary(p => p.Id)
            : new Dictionary<Guid, AnalyticsCatalogProduct>();
        IReadOnlyList<AnalyticsCatalogMatch> products = externalIds.Count > 0 || skus.Count > 0
            ? await catalog.FindAnalyticsProductsAsync(externalIds, skus, ct)
            : [];
        var byExternalId = products.ToDictionary(p => p.ExternalId, StringComparer.Ordinal);
        var bySku = products.ToLookup(p => p.Sku, StringComparer.Ordinal);
        var rows = new Dictionary<(DateOnly, string), ProductSalesDay>();
        var unmatched = 0;
        foreach (var item in daily)
        {
            var line = item.Product;
            Guid? matchedId = null;
            string? matchedName = null;
            string? matchedSku = null;

            if (IsNativeAccount(item.Account))
            {
                if (Guid.TryParse(line.ProviderId, out var nativeId)
                    && nativeById.TryGetValue(nativeId, out var nativeMatch))
                {
                    matchedId = nativeMatch.Id;
                    matchedName = nativeMatch.Name;
                    matchedSku = nativeMatch.Sku;
                }
                else if (line.ProviderId is null && line.Sku is { } nativeSku && bySku[nativeSku].Count() == 1)
                {
                    var skuMatch = bySku[nativeSku].Single();
                    matchedId = skuMatch.Id;
                    matchedName = skuMatch.Name;
                    matchedSku = skuMatch.Sku;
                }
            }
            else
            {
                var match = line.ProviderId is { } id ? byExternalId.GetValueOrDefault(id) : null;
                if (match is null && singleExternalAccount)
                {
                    if (line.Code is { } code) match = byExternalId.GetValueOrDefault(ImportedCode(code));
                    else if (line.ProviderId is null && line.Sku is { } sku && bySku[sku].Count() == 1) match = bySku[sku].Single();
                }

                if (match is not null)
                {
                    matchedId = match.Id;
                    matchedName = match.Name;
                    matchedSku = match.Sku;
                }
            }

            if (matchedId is null) unmatched += item.Lines;
            var key = (item.Day, matchedId?.ToString() ?? item.ProductKey);
            var row = rows.GetValueOrDefault(key) ?? new ProductSalesDay(item.Day, key.Item2, matchedId, matchedName ?? line.Name,
                matchedSku ?? line.Sku ?? line.Code ?? string.Empty, 0, 0, 0, 0);
            rows[key] = row with
            {
                SoldUnits = row.SoldUnits + item.SoldUnits,
                ReturnedUnits = row.ReturnedUnits + item.ReturnedUnits,
                GrossRevenue = row.GrossRevenue + item.GrossRevenue,
                ReturnValue = row.ReturnValue + item.ReturnValue,
            };
        }

        return (rows.Values.ToArray(), unmatched);
    }

    private static bool IsNativeAccount(string account) =>
        string.Equals(account, "polivalko-native", StringComparison.OrdinalIgnoreCase);

    private static string DocumentKey(string account, string id) => Guid.TryParse(id, out var guid)
        ? guid.ToString() : $"{account}:{id}";

    private static string ProductKey(string account, DnTradeSalesLine line) => line.ProviderId is { } id
        ? (IsNativeAccount(account) ? $"native:{id}" : $"dntrade:{id}")
        : line.Code is { } code ? $"dntrade:{account}:code:{code}" : $"dntrade:{account}:sku:{line.Sku}";

    private static string ImportedCode(string code) => "dntrade-code:" + code;

    internal sealed class ArchivedProductDay(DateOnly day, string account, string productKey, DnTradeSalesLine product)
    {
        public DateOnly Day { get; } = day;
        public string Account { get; } = account;
        public string ProductKey { get; } = productKey;
        public DnTradeSalesLine Product { get; } = product;
        public int Lines { get; set; }
        public decimal SoldUnits { get; set; }
        public decimal ReturnedUnits { get; set; }
        public decimal GrossRevenue { get; set; }
        public decimal ReturnValue { get; set; }
    }
}
