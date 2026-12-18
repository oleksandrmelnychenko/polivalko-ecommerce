using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Reporting;

internal sealed class WebsiteProductSales(PoliValkoDbContext db) : IWebsiteProductSales
{
    private sealed record BoundaryRow(
        DateTimeOffset? FirstSale,
        DateTimeOffset? LastSale,
        DateTimeOffset? LastReturn,
        int Ignored);

    private sealed record DailyLineRow(
        DateOnly Day,
        Guid ProductId,
        string Name,
        string Sku,
        decimal Units,
        decimal Amount,
        bool IsReturn);

    // Keep the sets of qualifying cancellations independent of the outer order scan.
    // Correlated checks inside the OR inflate the cost of the history query in PostgreSQL.
    private const string EligibleOrders = """
        WITH eligible_orders AS NOT MATERIALIZED (
            SELECT o.id, o.created_at
            FROM ordering.orders o
            WHERE o.status IN ('Confirmed', 'Paid', 'Shipped', 'ReadyForPickup', 'Completed')
               OR (o.status = 'Cancelled'
                   AND (o.payment_status IN ('Refunded', 'PartiallyRefunded')
                        OR o.id IN (SELECT h.order_id FROM ordering.order_status_changes h
                                   WHERE h."to" IN ('Confirmed', 'Paid', 'Shipped', 'ReadyForPickup', 'Completed')))
                   AND o.id IN (SELECT r.order_id FROM ordering.order_refunds r
                               JOIN ordering.order_refund_lines l ON l.refund_id = r.id
                               WHERE r.status = 'Succeeded'))
        )

        """;

    public async Task<ProductSalesData> ReadAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var start = KyivTime.StartOfDay(from);
        var end = KyivTime.StartOfDay(to.AddDays(1));

        var bounds = await db.Database.SqlQueryRaw<BoundaryRow>(EligibleOrders + """
            SELECT
                (SELECT eo.created_at
                 FROM eligible_orders eo
                 WHERE eo.created_at < {1}
                   AND EXISTS (SELECT 1 FROM ordering.order_items i WHERE i.order_id = eo.id)
                 ORDER BY eo.created_at ASC
                 LIMIT 1) AS first_sale,
                (SELECT eo.created_at
                 FROM eligible_orders eo
                 WHERE eo.created_at < {1}
                   AND EXISTS (SELECT 1 FROM ordering.order_items i WHERE i.order_id = eo.id)
                 ORDER BY eo.created_at DESC
                 LIMIT 1) AS last_sale,
                (SELECT r.completed_at
                 FROM ordering.order_refunds r
                 JOIN eligible_orders eo ON eo.id = r.order_id
                 WHERE r.status = 'Succeeded'
                   AND r.completed_at IS NOT NULL
                   AND r.completed_at < {1}
                   AND EXISTS (SELECT 1 FROM ordering.order_refund_lines l WHERE l.refund_id = r.id)
                 ORDER BY r.completed_at DESC
                 LIMIT 1) AS last_return,
                (SELECT count(*)::int
                 FROM ordering.order_refunds r
                 JOIN eligible_orders eo ON eo.id = r.order_id
                 WHERE r.status = 'Succeeded'
                   AND coalesce(r.completed_at, r.created_at) >= {0}
                   AND coalesce(r.completed_at, r.created_at) < {1}
                   AND (r.completed_at IS NULL
                        OR r.id NOT IN (SELECT l.refund_id FROM ordering.order_refund_lines l WHERE l.refund_id IS NOT NULL))) AS ignored
            """, start, end).SingleAsync(ct);

        var lines = await db.Database.SqlQueryRaw<DailyLineRow>(EligibleOrders + """
            SELECT (o.created_at AT TIME ZONE 'Europe/Kyiv')::date AS day,
                   i.product_id,
                   min(i.name) AS name,
                   min(i.sku) AS sku,
                   sum(i.quantity)::numeric AS units,
                   sum(i.line_total)::numeric AS amount,
                   false AS is_return
            FROM eligible_orders o
            JOIN ordering.order_items i ON i.order_id = o.id
            WHERE o.created_at >= {0}
              AND o.created_at < {1}
            GROUP BY 1, 2
            UNION ALL
            SELECT (r.completed_at AT TIME ZONE 'Europe/Kyiv')::date,
                   i.product_id,
                   min(i.name),
                   min(i.sku),
                   sum(l.quantity)::numeric,
                   sum(l.amount)::numeric,
                   true
            FROM ordering.order_refunds r
            JOIN eligible_orders o ON o.id = r.order_id
            JOIN ordering.order_refund_lines l ON l.refund_id = r.id
            JOIN ordering.order_items i ON i.id = l.order_item_id
            WHERE r.status = 'Succeeded'
              AND r.completed_at >= {0}
              AND r.completed_at < {1}
            GROUP BY 1, 2
            """, start, end).ToListAsync(ct);

        var rows = new Dictionary<(DateOnly, Guid), ProductSalesDay>(lines.Count);
        foreach (var item in lines)
        {
            var key = (item.Day, item.ProductId);
            rows.TryGetValue(key, out var existing);
            // UNION ALL can yield the return first. Prefer the sale's labels in either order.
            rows[key] = new ProductSalesDay(
                item.Day,
                existing?.ProductKey ?? item.ProductId.ToString(),
                item.ProductId,
                item.IsReturn ? existing?.Name ?? item.Name : item.Name,
                item.IsReturn ? existing?.Sku ?? item.Sku : item.Sku,
                item.IsReturn ? existing?.SoldUnits ?? 0m : item.Units,
                item.IsReturn ? item.Units : existing?.ReturnedUnits ?? 0m,
                item.IsReturn ? existing?.GrossRevenue ?? 0m : item.Amount,
                item.IsReturn ? item.Amount : existing?.ReturnValue ?? 0m);
        }

        var latest = bounds.LastReturn > bounds.LastSale ? bounds.LastReturn : bounds.LastSale ?? bounds.LastReturn;
        return new ProductSalesData(rows.Values.ToArray(), DayOf(bounds.FirstSale), DayOf(latest), bounds.Ignored, 0, true);
    }

    private static DateOnly? DayOf(DateTimeOffset? instant) => instant is { } value ? KyivTime.DateOf(value) : null;
}
