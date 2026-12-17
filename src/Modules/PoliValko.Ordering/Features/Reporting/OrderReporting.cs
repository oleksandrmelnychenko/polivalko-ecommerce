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
                    && (o.PaymentStatus == PaymentStatus.Refunded
                        || o.PaymentStatus == PaymentStatus.PartiallyRefunded
                        || o.History.Any(h => ProductSalesSource.SoldStatuses.Contains(h.To)))
                    && o.Refunds.Any(r => r.Status == RefundStatus.Succeeded)))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<RefundPeriodRow>> ListRefundsForPeriodAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var rows = await db.Set<Order>().AsNoTracking()
            .Where(o => ProductSalesSource.SoldStatuses.Contains(o.Status)
                || (o.Status == OrderStatus.Cancelled
                    && (o.PaymentStatus == PaymentStatus.Refunded
                        || o.PaymentStatus == PaymentStatus.PartiallyRefunded
                        || o.History.Any(h => ProductSalesSource.SoldStatuses.Contains(h.To)))))
            .SelectMany(o => o.Refunds)
            .Where(r => r.Status == RefundStatus.Succeeded && r.CompletedAt >= from && r.CompletedAt < to)
            .Select(r => new { r.CompletedAt, r.Amount })
            .ToListAsync(ct);
        return rows.Select(r => new RefundPeriodRow(r.CompletedAt!.Value, r.Amount)).ToList();
    }

    public async Task<OrderReportData> GetReportDataAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct, bool includeAllItems = false)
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
                0m,
                o.Status == OrderStatus.Cancelled
                    && (o.PaymentStatus == PaymentStatus.Refunded
                        || o.PaymentStatus == PaymentStatus.PartiallyRefunded
                        || o.History.Any(h => ProductSalesSource.SoldStatuses.Contains(h.To)))
                    && o.Refunds.Any(r => r.Status == RefundStatus.Succeeded),
                o.DeliveryMethod))
            .ToListAsync(ct);

        var items = await db.Set<Order>().AsNoTracking()
            .Where(o => o.CreatedAt >= from && o.CreatedAt < to
                && (includeAllItems || ProductSalesSource.SoldStatuses.Contains(o.Status)
                    || (o.Status == OrderStatus.Cancelled
                        && (o.PaymentStatus == PaymentStatus.Refunded
                            || o.PaymentStatus == PaymentStatus.PartiallyRefunded
                            || o.History.Any(h => ProductSalesSource.SoldStatuses.Contains(h.To)))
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
                || (o.Status == OrderStatus.Cancelled
                    && (o.PaymentStatus == PaymentStatus.Refunded
                        || o.PaymentStatus == PaymentStatus.PartiallyRefunded
                        || o.History.Any(h => ProductSalesSource.SoldStatuses.Contains(h.To)))))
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

    public async Task<IReadOnlyList<ProductSalesRow>> TopProductsAsync(DateTimeOffset from, DateTimeOffset to, int take, CancellationToken ct, Guid[]? productIds = null) =>
        await db.Database.SqlQuery<ProductSalesRow>($"""
            WITH eligible_orders AS NOT MATERIALIZED (
                SELECT o.id, o.created_at
                FROM ordering.orders o
                WHERE o.status IN ('Confirmed', 'Paid', 'Shipped', 'ReadyForPickup', 'Completed')
                   OR (o.status = 'Cancelled'
                       AND (o.payment_status IN ('Refunded', 'PartiallyRefunded')
                            OR EXISTS (SELECT 1 FROM ordering.order_status_changes h
                                       WHERE h.order_id = o.id
                                         AND h."to" IN ('Confirmed', 'Paid', 'Shipped', 'ReadyForPickup', 'Completed')))
                       AND EXISTS (SELECT 1 FROM ordering.order_refunds r
                                   WHERE r.order_id = o.id
                                     AND r.status = 'Succeeded'
                                     AND EXISTS (SELECT 1 FROM ordering.order_refund_lines l WHERE l.refund_id = r.id)))
            ),
            sold AS (
                SELECT i.product_id,
                       sum(i.quantity)::int AS quantity,
                       sum(i.line_total)::numeric AS revenue
                FROM eligible_orders eo
                JOIN ordering.order_items i ON i.order_id = eo.id
                WHERE eo.created_at >= {from}
                  AND eo.created_at < {to}
                  AND ({productIds}::uuid[] IS NULL OR i.product_id = ANY({productIds}::uuid[]))
                GROUP BY i.product_id
            ),
            refunded AS (
                SELECT i.product_id,
                       sum(l.quantity)::int AS quantity,
                       sum(l.amount)::numeric AS amount
                FROM ordering.order_refunds r
                JOIN eligible_orders eo ON eo.id = r.order_id
                JOIN ordering.order_refund_lines l ON l.refund_id = r.id
                JOIN ordering.order_items i ON i.id = l.order_item_id
                WHERE r.status = 'Succeeded'
                  AND r.completed_at >= {from}
                  AND r.completed_at < {to}
                GROUP BY i.product_id
            )
            SELECT s.product_id,
                   (s.quantity - coalesce(rf.quantity, 0))::int AS quantity,
                   (s.revenue - coalesce(rf.amount, 0))::numeric AS revenue
            FROM sold s
            LEFT JOIN refunded rf ON rf.product_id = s.product_id
            WHERE (s.quantity - coalesce(rf.quantity, 0)) > 0
               OR (s.revenue - coalesce(rf.amount, 0)) > 0
            ORDER BY (s.revenue - coalesce(rf.amount, 0)) DESC,
                     (s.quantity - coalesce(rf.quantity, 0)) DESC,
                     s.product_id ASC
            LIMIT {take}
            """).ToListAsync(ct);

    public async Task<IReadOnlyList<OrderedProductSnapshot>> OrderedProductSnapshotsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct) =>
        productIds.Count == 0
            ? []
            : await db.Set<OrderItem>().AsNoTracking()
                .Where(i => productIds.Contains(i.ProductId))
                .Select(i => new OrderedProductSnapshot(i.ProductId, i.Name, i.Sku, i.ImageUrl))
                .Distinct()
                .ToListAsync(ct);

    private IQueryable<Order> MatchingNames(string[] words)
    {
        var ids = db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM ordering.orders
            WHERE ({words[0]} <% customer_name AND customer_name %> ALL ({words}))
               OR (recipient_name IS NOT NULL AND {words[0]} <% recipient_name AND recipient_name %> ALL ({words}))
            """);
        return db.Set<Order>().AsNoTracking().Where(o => ids.Contains(o.Id));
    }

    public async Task<IReadOnlyList<OrderSearchHit>> SearchOrdersAsync(string term, int limit, CancellationToken ct)
    {
        IQueryable<OrderSearchHit> TopOrders(IQueryable<Order> source) => source
            .OrderByRelevance(term)
            .Take(limit)
            .Select(o => new OrderSearchHit(o.Number, o.CustomerName, o.CustomerPhone, o.Status, o.Total, o.CreatedAt));

        var orders = await TopOrders(db.Set<Order>().AsNoTracking().MatchingNumberPhoneOrName(term)).ToListAsync(ct);
        if (orders.Count == 0 && SqlSearch.FuzzyNameWords(term) is { Length: > 0 } words)
        {
            return await TopOrders(MatchingNames(words)).ToListAsync(ct);
        }

        return orders;
    }

    private sealed record CustomerCandidate(string Phone, int Orders, DateTimeOffset LastOrderAt);

    public async Task<IReadOnlyList<CustomerSearchHit>> SearchCustomersAsync(string term, int limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit, 1, 50);
        Task<List<CustomerCandidate>> RecentCustomers(IQueryable<Order> source) => source
            .GroupBy(o => o.CustomerPhone)
            .Select(g => new { Phone = g.Key, Orders = g.Count(), LastOrderAt = g.Max(o => o.CreatedAt) })
            .OrderByDescending(c => c.LastOrderAt)
            .ThenBy(c => c.Phone)
            .Take(Math.Min(take * 4, 100))
            .Select(c => new CustomerCandidate(c.Phone, c.Orders, c.LastOrderAt))
            .ToListAsync(ct);

        var orders = db.Set<Order>().AsNoTracking();
        var candidates = await RecentCustomers(orders.OfCustomersMatching(term));
        if (candidates.Count == 0 && SqlSearch.FuzzyNameWords(term) is { Length: > 0 } words)
        {
            var phones = MatchingNames(words).Select(o => o.CustomerPhone);
            candidates = await RecentCustomers(orders.Where(o => phones.Contains(o.CustomerPhone)));
        }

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
        await db.Set<Order>().AsNoTracking()
            .Where(o => o.Status == OrderStatus.New || o.Status == OrderStatus.AwaitingPayment || o.Status == OrderStatus.AwaitingConfirmation)
            .GroupBy(o => o.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);

    public Task<int> CountPendingRefundsAsync(CancellationToken ct) =>
        db.Set<OrderRefund>().AsNoTracking().CountAsync(r => r.Status == RefundStatus.Pending, ct);
}
