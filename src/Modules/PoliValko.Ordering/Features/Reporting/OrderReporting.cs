using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Console.Customers;
using PoliValko.Ordering.Features.Console.Orders;

namespace PoliValko.Ordering.Features.Reporting;

internal sealed class OrderReporting(PoliValkoDbContext db) : IOrderReporting
{
    public async Task<IReadOnlyList<OrderPeriodRow>> ListForPeriodAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        await db.Set<Order>().AsNoTracking()
            .Where(o => o.CreatedAt >= from && o.CreatedAt < to)
            .Select(o => new OrderPeriodRow(
                o.CreatedAt,
                o.Status,
                o.DeliveryMethod,
                o.CustomerPhone,
                o.Total,
                o.RefundedAmount,
                o.Status == OrderStatus.Cancelled
                    && o.History.Any(h => h.To == OrderStatus.Paid)
                    && o.Refunds.Any(r => r.Status == RefundStatus.Succeeded)))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<RefundPeriodRow>> ListRefundsForPeriodAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var rows = await db.Set<Order>().AsNoTracking()
            .Where(o => ProductSalesSource.SoldStatuses.Contains(o.Status)
                || (o.Status == OrderStatus.Cancelled && o.History.Any(h => h.To == OrderStatus.Paid)))
            .SelectMany(o => o.Refunds)
            .Where(r => r.Status == RefundStatus.Succeeded && r.CompletedAt >= from && r.CompletedAt < to)
            .Select(r => new { r.CompletedAt, r.Amount })
            .ToListAsync(ct);
        return rows.Select(r => new RefundPeriodRow(r.CompletedAt!.Value, r.Amount)).ToList();
    }

    public async Task<OrderReportData> GetReportDataAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var orders = await db.Set<Order>().AsNoTracking()
            .Where(o => o.CreatedAt >= from && o.CreatedAt < to)
            .Select(o => new OrderReportRow(
                o.Id,
                o.CreatedAt,
                o.Status,
                o.PaymentMethod,
                o.CustomerPhone,
                o.Total,
                o.Items.Sum(i => (decimal?)i.Quantity) ?? 0m,
                o.Status == OrderStatus.Cancelled
                    && o.History.Any(h => h.To == OrderStatus.Paid)
                    && o.Refunds.Any(r => r.Status == RefundStatus.Succeeded)))
            .ToListAsync(ct);

        var items = await db.Set<Order>().AsNoTracking()
            .Where(o => o.CreatedAt >= from && o.CreatedAt < to
                && (ProductSalesSource.SoldStatuses.Contains(o.Status)
                    || (o.Status == OrderStatus.Cancelled
                        && o.History.Any(h => h.To == OrderStatus.Paid)
                        && o.Refunds.Any(r => r.Status == RefundStatus.Succeeded && r.Lines.Any()))))
            .SelectMany(o => o.Items.Select(i => new OrderReportItemRow(
                o.Id,
                i.ProductId,
                i.Sku,
                i.Name,
                i.Quantity,
                i.LineTotal)))
            .ToListAsync(ct);

        var refundRows = await db.Set<Order>().AsNoTracking()
            .Where(o => ProductSalesSource.SoldStatuses.Contains(o.Status)
                || (o.Status == OrderStatus.Cancelled && o.History.Any(h => h.To == OrderStatus.Paid)))
            .SelectMany(o => o.Refunds.Select(r => new
            {
                r.Id,
                r.OrderId,
                r.Status,
                r.CompletedAt,
                r.Amount,
                OrderPaymentMethod = o.PaymentMethod,
            }))
            .Where(r => r.Status == RefundStatus.Succeeded && r.CompletedAt >= from && r.CompletedAt < to)
            .ToListAsync(ct);

        var refundIds = refundRows.Select(r => r.Id).ToList();
        Dictionary<Guid, List<OrderReportRefundLineRow>> linesByRefund = [];
        if (refundIds.Count > 0)
        {
            var rawLines = await db.Set<OrderRefundLine>().AsNoTracking()
                .Where(l => refundIds.Contains(l.RefundId))
                .Join(
                    db.Set<OrderItem>().AsNoTracking(),
                    l => l.OrderItemId,
                    i => i.Id,
                    (l, i) => new { l.RefundId, i.ProductId, i.Sku, i.Name, l.Quantity, l.Amount })
                .ToListAsync(ct);

            foreach (var line in rawLines)
            {
                if (!linesByRefund.TryGetValue(line.RefundId, out var list))
                {
                    linesByRefund[line.RefundId] = list = [];
                }

                list.Add(new OrderReportRefundLineRow(line.ProductId, line.Sku, line.Name, line.Quantity, line.Amount));
            }
        }

        var refunds = refundRows
            .Select(r => new OrderReportRefundRow(
                r.OrderId,
                r.CompletedAt!.Value,
                r.Amount,
                r.OrderPaymentMethod,
                linesByRefund.TryGetValue(r.Id, out var list) ? list : []))
            .ToList();

        return new OrderReportData(orders, items, refunds);
    }

    public Task<DateTimeOffset?> GetLatestRecognizedOrderAtAsync(DateTimeOffset beforeUtc, CancellationToken ct) =>
        db.Set<Order>().AsNoTracking()
            .Where(o => o.CreatedAt < beforeUtc && ProductSalesSource.SoldStatuses.Contains(o.Status))
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => (DateTimeOffset?)o.CreatedAt)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ProductSalesRow>> TopProductsAsync(DateTimeOffset from, DateTimeOffset to, int take, CancellationToken ct)
    {
        var eligibleOrders = db.Set<Order>().AsNoTracking()
            .Where(o => ProductSalesSource.SoldStatuses.Contains(o.Status)
                || (o.Status == OrderStatus.Cancelled && o.History.Any(h => h.To == OrderStatus.Paid)
                    && o.Refunds.Any(r => r.Status == RefundStatus.Succeeded && r.Lines.Any())));
        var sold = await eligibleOrders
            .Where(o => o.CreatedAt >= from && o.CreatedAt < to)
            .SelectMany(o => o.Items)
            .GroupBy(i => i.ProductId)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(i => i.Quantity), Revenue = g.Sum(i => i.LineTotal) })
            .ToListAsync(ct);

        // The revenue of the period is net of refunds completed in the same window, consistent with WebsiteProductSales.
        // A refund recorded without product lines cannot be assigned to a product and stays out of the ranking.
        var refunded = await eligibleOrders
            .SelectMany(o => o.Refunds)
            .Where(r => r.Status == RefundStatus.Succeeded && r.CompletedAt >= from && r.CompletedAt < to)
            .SelectMany(r => r.Lines)
            .Join(db.Set<OrderItem>().AsNoTracking(), l => l.OrderItemId, i => i.Id, (l, i) => new { i.ProductId, l.Quantity, l.Amount })
            .GroupBy(l => l.ProductId)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.Amount) })
            .ToDictionaryAsync(g => g.ProductId, ct);

        return sold
            .Select(s => refunded.TryGetValue(s.ProductId, out var back)
                ? new ProductSalesRow(s.ProductId, s.Quantity - back.Quantity, s.Revenue - back.Amount)
                : new ProductSalesRow(s.ProductId, s.Quantity, s.Revenue))
            .Where(row => row.Quantity > 0 || row.Revenue > 0)
            .OrderByDescending(row => row.Revenue)
            .ThenByDescending(row => row.Quantity)
            .ThenBy(row => row.ProductId)
            .Take(take)
            .ToList();
    }

    public async Task<IReadOnlyList<OrderedProductSnapshot>> OrderedProductSnapshotsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct) =>
        productIds.Count == 0
            ? []
            : await db.Set<OrderItem>().AsNoTracking()
                .Where(i => productIds.Contains(i.ProductId))
                .Select(i => new OrderedProductSnapshot(i.ProductId, i.Name, i.Sku, i.ImageUrl))
                .Distinct()
                .ToListAsync(ct);

    public async Task<IReadOnlyList<OrderSearchHit>> SearchOrdersAsync(string term, int limit, CancellationToken ct)
    {
        var orders = await db.Set<Order>().AsNoTracking()
            .MatchingNumberPhoneOrName(term)
            .OrderByRelevance(term)
            .Take(limit)
            .Select(o => new { o.Number, o.CustomerName, o.CustomerPhone, o.Status, o.Total, o.CreatedAt })
            .ToListAsync(ct);
        return orders.Select(o => new OrderSearchHit(o.Number, o.CustomerName, o.CustomerPhone, o.Status, o.Total, o.CreatedAt)).ToList();
    }

    public async Task<IReadOnlyList<CustomerSearchHit>> SearchCustomersAsync(string term, int limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit, 1, 50);
        var candidates = await db.Set<Order>().AsNoTracking()
            .OfCustomersMatching(term)
            .GroupBy(o => o.CustomerPhone)
            .Select(g => new { Phone = g.Key, Orders = g.Count(), LastOrderAt = g.Max(o => o.CreatedAt) })
            .OrderByDescending(c => c.LastOrderAt)
            .ThenBy(c => c.Phone)
            .Take(Math.Min(take * 4, 100))
            .ToListAsync(ct);
        var contacts = await CustomerContacts.LoadContactsAsync(db, candidates.Select(c => c.Phone).ToList(), ct);
        var normalized = PoliValko.Infrastructure.Text.Search.SearchTextNormalizer.Normalize(term);
        var phoneDigits = PoliValko.Infrastructure.Text.Search.SearchTextNormalizer.ExtractPhoneSearchDigits(term);
        return candidates
            .Select(c =>
            {
                var contact = contacts[c.Phone];
                var normName = PoliValko.Infrastructure.Text.Search.SearchTextNormalizer.Normalize(contact.Name);
                var rank = phoneDigits is not null && c.Phone.Contains(phoneDigits, StringComparison.Ordinal)
                    ? (c.Phone.EndsWith(phoneDigits, StringComparison.Ordinal) ? 0 : 1)
                    : normalized.Length > 0 && string.Equals(normName, normalized, StringComparison.Ordinal)
                        ? 0
                        : normalized.Length > 0 && normName.StartsWith(normalized, StringComparison.Ordinal)
                            ? 1
                            : normalized.Length > 0 && normName.Contains(normalized, StringComparison.Ordinal)
                                ? 2
                                : 3;
                return (c.Phone, contact.Name, c.Orders, c.LastOrderAt, Rank: rank);
            })
            .OrderBy(c => c.Rank)
            .ThenByDescending(c => c.LastOrderAt)
            .ThenBy(c => c.Phone, StringComparer.Ordinal)
            .Take(take)
            .Select(c => new CustomerSearchHit(c.Phone, c.Name, c.Orders))
            .ToList();
    }

    public async Task<IReadOnlyDictionary<OrderStatus, int>> CountOpenByStatusAsync(CancellationToken ct) =>
        await db.Set<Order>()
            .Where(o => o.Status == OrderStatus.New || o.Status == OrderStatus.AwaitingPayment || o.Status == OrderStatus.AwaitingConfirmation)
            .GroupBy(o => o.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);

    public Task<int> CountPendingRefundsAsync(CancellationToken ct) =>
        db.Set<OrderRefund>().CountAsync(r => r.Status == RefundStatus.Pending, ct);
}
