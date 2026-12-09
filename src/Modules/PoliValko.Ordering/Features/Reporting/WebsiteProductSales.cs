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
        decimal Amount);

    public async Task<ProductSalesData> ReadAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var start = KyivTime.StartOfDay(from);
        var end = KyivTime.StartOfDay(to.AddDays(1));

        var bounds = await db.Database.SqlQuery<BoundaryRow>($"""
            WITH eligible_orders AS (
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
            sold_orders AS (
                SELECT eo.created_at
                FROM eligible_orders eo
                WHERE eo.created_at < {end}
                  AND EXISTS (SELECT 1 FROM ordering.order_items i WHERE i.order_id = eo.id)
            ),
            succeeded_refunds AS (
                SELECT r.id, r.created_at, r.completed_at,
                       EXISTS (SELECT 1 FROM ordering.order_refund_lines l WHERE l.refund_id = r.id) AS has_lines
                FROM ordering.order_refunds r
                JOIN eligible_orders eo ON eo.id = r.order_id
                WHERE r.status = 'Succeeded'
            )
            SELECT
                (SELECT min(created_at) FROM sold_orders) AS first_sale,
                (SELECT max(created_at) FROM sold_orders) AS last_sale,
                (SELECT max(completed_at) FROM succeeded_refunds WHERE completed_at < {end} AND has_lines) AS last_return,
                (SELECT count(*)::int FROM succeeded_refunds
                 WHERE coalesce(completed_at, created_at) >= {start}
                   AND coalesce(completed_at, created_at) < {end}
                   AND (completed_at IS NULL OR NOT has_lines)) AS ignored
            """).SingleAsync(ct);

        var saleDays = await db.Database.SqlQuery<DailyLineRow>($"""
            SELECT (o.created_at AT TIME ZONE 'Europe/Kyiv')::date AS day,
                   i.product_id,
                   min(i.name) AS name,
                   min(i.sku) AS sku,
                   sum(i.quantity)::numeric AS units,
                   sum(i.line_total)::numeric AS amount
            FROM ordering.orders o
            JOIN ordering.order_items i ON i.order_id = o.id
            WHERE o.created_at >= {start}
              AND o.created_at < {end}
              AND (o.status IN ('Confirmed', 'Paid', 'Shipped', 'ReadyForPickup', 'Completed')
                   OR (o.status = 'Cancelled'
                       AND (o.payment_status IN ('Refunded', 'PartiallyRefunded')
                            OR EXISTS (SELECT 1 FROM ordering.order_status_changes h
                                       WHERE h.order_id = o.id
                                         AND h."to" IN ('Confirmed', 'Paid', 'Shipped', 'ReadyForPickup', 'Completed')))
                       AND EXISTS (SELECT 1 FROM ordering.order_refunds r
                                   WHERE r.order_id = o.id
                                     AND r.status = 'Succeeded'
                                     AND EXISTS (SELECT 1 FROM ordering.order_refund_lines l WHERE l.refund_id = r.id))))
            GROUP BY 1, 2
            """).ToListAsync(ct);

        var returnDays = await db.Database.SqlQuery<DailyLineRow>($"""
            SELECT (r.completed_at AT TIME ZONE 'Europe/Kyiv')::date AS day,
                   i.product_id,
                   min(i.name) AS name,
                   min(i.sku) AS sku,
                   sum(l.quantity)::numeric AS units,
                   sum(l.amount)::numeric AS amount
            FROM ordering.order_refunds r
            JOIN ordering.orders o ON o.id = r.order_id
            JOIN ordering.order_refund_lines l ON l.refund_id = r.id
            JOIN ordering.order_items i ON i.id = l.order_item_id
            WHERE r.status = 'Succeeded'
              AND r.completed_at >= {start}
              AND r.completed_at < {end}
              AND (o.status IN ('Confirmed', 'Paid', 'Shipped', 'ReadyForPickup', 'Completed')
                   OR (o.status = 'Cancelled'
                       AND (o.payment_status IN ('Refunded', 'PartiallyRefunded')
                            OR EXISTS (SELECT 1 FROM ordering.order_status_changes h
                                       WHERE h.order_id = o.id
                                         AND h."to" IN ('Confirmed', 'Paid', 'Shipped', 'ReadyForPickup', 'Completed')))))
            GROUP BY 1, 2
            """).ToListAsync(ct);

        var rows = new Dictionary<(DateOnly, Guid), ProductSalesDay>(saleDays.Count + returnDays.Count);
        foreach (var item in saleDays)
        {
            rows[(item.Day, item.ProductId)] = new ProductSalesDay(
                item.Day,
                item.ProductId.ToString(),
                item.ProductId,
                item.Name,
                item.Sku,
                item.Units,
                0m,
                item.Amount,
                0m);
        }

        foreach (var item in returnDays)
        {
            var key = (item.Day, item.ProductId);
            if (rows.TryGetValue(key, out var existing))
            {
                rows[key] = existing with
                {
                    ReturnedUnits = existing.ReturnedUnits + item.Units,
                    ReturnValue = existing.ReturnValue + item.Amount,
                };
            }
            else
            {
                rows[key] = new ProductSalesDay(
                    item.Day,
                    item.ProductId.ToString(),
                    item.ProductId,
                    item.Name,
                    item.Sku,
                    0m,
                    item.Units,
                    0m,
                    item.Amount);
            }
        }

        var latest = bounds.LastReturn > bounds.LastSale ? bounds.LastReturn : bounds.LastSale ?? bounds.LastReturn;
        return new ProductSalesData(rows.Values.ToArray(), DayOf(bounds.FirstSale), DayOf(latest), bounds.Ignored, 0, true);
    }

    private static DateOnly? DayOf(DateTimeOffset? instant) => instant is { } value ? KyivTime.DateOf(value) : null;
}
