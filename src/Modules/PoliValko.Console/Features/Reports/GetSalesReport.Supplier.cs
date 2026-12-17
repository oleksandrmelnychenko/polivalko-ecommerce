using PoliValko.Console.Features.Analytics;
using PoliValko.Ordering.Contracts;

namespace PoliValko.Console.Features.Reports;

internal static partial class GetSalesReport
{
    internal const string UnassignedSupplier = "__none__";

    internal static OrderReportData FilterOrders(OrderReportData data, IReadOnlySet<Guid> products)
    {
        var items = data.Items.Where(i => products.Contains(i.ProductId)).ToLookup(i => i.OrderId);
        var orders = data.Orders.Where(o => items.Contains(o.OrderId))
            .Select(o => o with
            {
                Total = items[o.OrderId].Sum(i => i.LineTotal),
                ItemQuantity = items[o.OrderId].Sum(i => i.Quantity),
            }).ToList();
        var sold = orders.Where(o => IsRecognized(o.Status) || o.CountRevenueWhenCancelled)
            .SelectMany(o => items[o.OrderId]).ToList();
        var refunds = new List<OrderReportRefundRow>();
        foreach (var refund in data.Refunds)
        {
            var lines = refund.Lines.Where(l => products.Contains(l.ProductId)).ToList();
            if (lines.Count > 0) refunds.Add(refund with { Lines = lines, Amount = lines.Sum(l => l.Amount) });
        }
        return new OrderReportData(orders, sold, refunds);
    }

    private static List<ParsedAccountingDoc> FilterDocuments(
        List<ParsedAccountingDoc> documents, ExternalCatalogResolution catalog,
        Dictionary<Guid, (decimal Cash, decimal Bank, decimal Card)> payments, BusinessAnalyticsClient.SupplierScope products)
    {
        var result = new List<ParsedAccountingDoc>();
        foreach (var doc in documents)
        {
            var lines = doc.Lines.Where(l =>
            {
                var id = ResolveProduct(doc, l, catalog, allowSkuFallback: false).Id;
                return id != Guid.Empty ? products.Ids.Contains(id) :
                    products.IncludesArchive(doc.SourceAccount == "valko-dntrade" ? l.ExternalId : null);
            }).ToList();
            if (lines.Count == 0) continue;
            var total = lines.Sum(l => l.Total);
            // Tender and discount amounts belong to the check. Keep only the selected portion.
            var share = doc.Total > 0 ? Math.Min(1m, total / doc.Total) : 0m;
            decimal Part(decimal value) => decimal.Round(value * share, 2, MidpointRounding.AwayFromZero);
            if (payments.TryGetValue(doc.Id, out var paid))
                payments[doc.Id] = (Part(paid.Cash), Part(paid.Bank), Part(paid.Card));
            result.Add(doc with
            {
                Lines = lines, Total = total, DiscountAmount = Part(doc.DiscountAmount),
                CashAmount = Part(doc.CashAmount), BankAmount = Part(doc.BankAmount), CardAmount = Part(doc.CardAmount),
            });
        }
        return result;
    }
}
