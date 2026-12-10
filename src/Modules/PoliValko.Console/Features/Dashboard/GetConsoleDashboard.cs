using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Dashboard;

internal static class GetConsoleDashboard
{
    private const int MinYear = 2000;
    private const int MaxYear = 2100;
    private static readonly int[] AllowedDays = [7, 30, 90];

    private sealed record OrderRow(
        DateTimeOffset CreatedAt,
        OrderStatus Status,
        DeliveryMethod DeliveryMethod,
        string Phone,
        decimal Total,
        bool CountRevenueWhenCancelled)
    {
        public bool Counts => Status is OrderStatus.Confirmed
            or OrderStatus.Paid
            or OrderStatus.Shipped
            or OrderStatus.ReadyForPickup
            or OrderStatus.Completed;

        public bool CountsForGrossRevenue => Counts || CountRevenueWhenCancelled;
    }

    private sealed record AccountingDayRow(DateOnly Day, int SalesCount, decimal NetRevenue);
    private sealed record AccountingTopProductRow(Guid ProductId, int Quantity, decimal Revenue);

    public static async Task<Results<Ok<ConsoleDashboardDto>, ValidationProblem>> HandleAsync(
        int? days,
        DateOnly? from,
        DateOnly? to,
        string? compare,
        DateOnly? compareFrom,
        DateOnly? compareTo,
        [FromServices] IOrderReporting orders,
        [FromServices] ICatalogReporting catalog,
        [FromServices] PoliValkoDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var today = KyivTime.Today(time);
        DateOnly firstDay;
        DateOnly lastDay;
        int n;

        if (from.HasValue || to.HasValue)
        {
            if (!from.HasValue || !to.HasValue || to.Value < from.Value)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["from"] = ["Вкажіть коректний діапазон дат (початкова дата не пізніше кінцевої)."],
                });
            }

            if (from.Value.Year is < MinYear or > MaxYear || to.Value.Year is < MinYear or > MaxYear)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["from"] = [$"Дати мають бути в межах {MinYear}–{MaxYear} років."],
                });
            }

            firstDay = from.Value;
            lastDay = to.Value;
            n = lastDay.DayNumber - firstDay.DayNumber + 1;
            if (n is < 1 or > 366)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["from"] = ["Період має містити від 1 до 366 днів."],
                });
            }
        }
        else
        {
            n = days ?? 30;
            if (!AllowedDays.Contains(n))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["days"] = [$"Допустимі значення: {string.Join(", ", AllowedDays)}."],
                });
            }

            lastDay = today;
            firstDay = lastDay.AddDays(1 - n);
        }

        var compareMode = string.IsNullOrWhiteSpace(compare) ? "previous" : compare.Trim().ToLowerInvariant();
        if (compareMode is not ("previous" or "yoy" or "custom"))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["compare"] = ["Некоректний режим порівняння періодів."],
            });
        }

        DateOnly prevFirstDay;
        DateOnly prevLastDay;
        if (compareMode == "yoy")
        {
            prevFirstDay = firstDay.AddYears(-1);
            prevLastDay = lastDay.AddYears(-1);
        }
        else if (compareMode == "custom")
        {
            if (!compareFrom.HasValue || !compareTo.HasValue || compareTo.Value < compareFrom.Value
                || compareFrom.Value.Year is < MinYear or > MaxYear
                || compareTo.Value.Year is < MinYear or > MaxYear
                || compareTo.Value.DayNumber - compareFrom.Value.DayNumber + 1 > 366)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["compareFrom"] = [$"Вкажіть коректний період порівняння (до 366 днів у межах {MinYear}–{MaxYear} років)."],
                });
            }

            prevFirstDay = compareFrom.Value;
            prevLastDay = compareTo.Value;
        }
        else
        {
            prevLastDay = firstDay.AddDays(-1);
            prevFirstDay = prevLastDay.AddDays(1 - n);
        }

        var currentFrom = KyivTime.StartOfDay(firstDay);
        var currentTo = KyivTime.StartOfDay(lastDay.AddDays(1));
        var previousFrom = KyivTime.StartOfDay(prevFirstDay);
        var previousTo = KyivTime.StartOfDay(prevLastDay.AddDays(1));

        List<OrderRow> current;
        List<OrderRow> previous;
        IReadOnlyList<RefundPeriodRow> currentRefunds;
        IReadOnlyList<RefundPeriodRow> previousRefunds;

        if (previousTo == currentFrom)
        {
            var rows = (await orders.ListForPeriodAsync(previousFrom, currentTo, ct))
                .Select(r => new OrderRow(r.CreatedAt, r.Status, r.DeliveryMethod, r.Phone, r.Total, r.CountRevenueWhenCancelled))
                .ToList();
            var refunds = await orders.ListRefundsForPeriodAsync(previousFrom, currentTo, ct);
            current = rows.Where(r => r.CreatedAt >= currentFrom).ToList();
            previous = rows.Where(r => r.CreatedAt < currentFrom).ToList();
            currentRefunds = refunds.Where(r => r.CompletedAt >= currentFrom).ToList();
            previousRefunds = refunds.Where(r => r.CompletedAt < currentFrom).ToList();
        }
        else
        {
            current = (await orders.ListForPeriodAsync(currentFrom, currentTo, ct))
                .Select(r => new OrderRow(r.CreatedAt, r.Status, r.DeliveryMethod, r.Phone, r.Total, r.CountRevenueWhenCancelled))
                .ToList();
            previous = (await orders.ListForPeriodAsync(previousFrom, previousTo, ct))
                .Select(r => new OrderRow(r.CreatedAt, r.Status, r.DeliveryMethod, r.Phone, r.Total, r.CountRevenueWhenCancelled))
                .ToList();
            currentRefunds = await orders.ListRefundsForPeriodAsync(currentFrom, currentTo, ct);
            previousRefunds = await orders.ListRefundsForPeriodAsync(previousFrom, previousTo, ct);
        }

        List<AccountingDayRow> currentAccounting;
        List<AccountingDayRow> previousAccounting;
        if (prevLastDay.AddDays(1) == firstDay)
        {
            var combined = await LoadAccountingDaysAsync(db, prevFirstDay, lastDay, ct);
            currentAccounting = combined.Where(d => d.Day >= firstDay).ToList();
            previousAccounting = combined.Where(d => d.Day < firstDay).ToList();
        }
        else
        {
            currentAccounting = await LoadAccountingDaysAsync(db, firstDay, lastDay, ct);
            previousAccounting = await LoadAccountingDaysAsync(db, prevFirstDay, prevLastDay, ct);
        }

        var (currentAccountingCustomers, previousAccountingCustomers) =
            await LoadAccountingDistinctCustomersPairAsync(db, firstDay, lastDay, prevFirstDay, prevLastDay, ct);

        var byDay = BuildByDay(firstDay, n, current, currentRefunds, currentAccounting);
        var prevDays = prevLastDay.DayNumber - prevFirstDay.DayNumber + 1;
        var compareByDay = BuildByDay(prevFirstDay, prevDays, previous, previousRefunds, previousAccounting);

        var counted = current.Where(r => r.Counts).ToList();
        var byStatus = OrderStatusCounts.From(current.GroupBy(r => r.Status).Select(g => (g.Key, g.Count())));

        var byDelivery = counted
            .GroupBy(r => DeliveryCodes.From(r.DeliveryMethod))
            .Select(g => new DashboardDeliveryDto(g.Key, g.Count()))
            .OrderByDescending(d => d.Count)
            .ThenBy(d => d.Method, StringComparer.Ordinal)
            .ToList();

        return TypedResults.Ok(new ConsoleDashboardDto(
            n,
            Totals(current, currentRefunds, currentAccounting, currentAccountingCustomers),
            Totals(previous, previousRefunds, previousAccounting, previousAccountingCustomers),
            byDay,
            byStatus,
            await TopProductsAsync(orders, catalog, db, currentFrom, currentTo, firstDay, lastDay, ct),
            await LowStockAsync(catalog, ct),
            byDelivery,
            firstDay,
            lastDay,
            prevFirstDay,
            prevLastDay,
            compareMode,
            compareByDay));
    }

    private static Task<List<AccountingDayRow>> LoadAccountingDaysAsync(
        PoliValkoDbContext db,
        DateOnly from,
        DateOnly to,
        CancellationToken ct) =>
        db.Database.SqlQuery<AccountingDayRow>($"""
            SELECT d.day,
                   count(*) FILTER (WHERE d.entity_type <> 'customerReturn')::int AS sales_count,
                   round(coalesce(sum(CASE WHEN d.entity_type = 'customerReturn' THEN -abs(d.total) ELSE abs(d.total) END), 0), 2) AS net_revenue
            FROM accounting.documents d
            WHERE d.day >= {from}
              AND d.day <= {to}
              AND d.total IS NOT NULL
              AND d.entity_type IN ('invoice', 'customerReturn', 'receipt')
              AND lower(btrim(coalesce(nullif(d.currency, ''), d.details->>'currency_iso', 'uah'))) IN ('uah', '980', '')
              AND (
                  (d.source_account = 'polivalko-native'
                   AND d.status = 'posted'
                   AND NOT (d.details->>'origin' = 'pos' AND nullif(d.details->'pos'->>'orderId', '') IS NOT NULL)
                   AND ((d.entity_type = 'invoice' AND d.kind = 'out')
                        OR (d.entity_type = 'customerReturn' AND d.kind = 'customerReturn')))
                  OR
                  (d.source_account <> 'polivalko-native'
                   AND lower(btrim(coalesce(nullif(d.status, ''), d.details->>'status', ''))) IN ('active', 'активна', 'активний', 'posted')
                   AND lower(btrim(coalesce(d.details->>'status', ''))) NOT IN (
                       'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                       'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                   )
                   AND (
                       (d.entity_type = 'invoice'
                        AND lower(btrim(coalesce(nullif(d.kind, ''), d.details->>'type', ''))) IN (
                            'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                            'видаткова накладна', 'видаткованакладна'
                        ))
                       OR d.entity_type = 'customerReturn'
                       OR (d.entity_type = 'receipt'
                           AND (
                               (nullif(btrim(d.parent_ref), '') IS NULL AND (d.details IS NULL OR NOT (d.details ? 'parent_document')))
                               OR NOT EXISTS (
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
                           ))
                   ))
              )
            GROUP BY d.day
            ORDER BY d.day
            """).ToListAsync(ct);

    private sealed record DistinctCustomersPairRow(int CurrentCount, int PreviousCount);

    private static async Task<(int Current, int Previous)> LoadAccountingDistinctCustomersPairAsync(
        PoliValkoDbContext db,
        DateOnly currentFrom,
        DateOnly currentTo,
        DateOnly prevFrom,
        DateOnly prevTo,
        CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<DistinctCustomersPairRow>($"""
            SELECT
                count(DISTINCT coalesce(d.native_partner_id::text, lower(nullif(btrim(d.partner_ref), ''))))
                    FILTER (WHERE d.day >= {currentFrom} AND d.day <= {currentTo})::int AS current_count,
                count(DISTINCT coalesce(d.native_partner_id::text, lower(nullif(btrim(d.partner_ref), ''))))
                    FILTER (WHERE d.day >= {prevFrom} AND d.day <= {prevTo})::int AS previous_count
            FROM accounting.documents d
            WHERE ((d.day >= {currentFrom} AND d.day <= {currentTo}) OR (d.day >= {prevFrom} AND d.day <= {prevTo}))
              AND d.total IS NOT NULL
              AND d.entity_type IN ('invoice', 'receipt')
              AND lower(btrim(coalesce(nullif(d.currency, ''), d.details->>'currency_iso', 'uah'))) IN ('uah', '980', '')
              AND (
                  (d.source_account = 'polivalko-native'
                   AND d.status = 'posted'
                   AND d.entity_type = 'invoice'
                   AND d.kind = 'out'
                   AND NOT (d.details->>'origin' = 'pos' AND nullif(d.details->'pos'->>'orderId', '') IS NOT NULL))
                  OR
                  (d.source_account <> 'polivalko-native'
                   AND lower(btrim(coalesce(nullif(d.status, ''), d.details->>'status', ''))) IN ('active', 'активна', 'активний', 'posted')
                   AND lower(btrim(coalesce(d.details->>'status', ''))) NOT IN (
                       'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                       'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                   )
                   AND (
                       (d.entity_type = 'invoice'
                        AND lower(btrim(coalesce(nullif(d.kind, ''), d.details->>'type', ''))) IN (
                            'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                            'видаткова накладна', 'видаткованакладна'
                        ))
                       OR d.entity_type = 'receipt'
                   ))
              )
            """).SingleAsync(ct);
        return (row.CurrentCount, row.PreviousCount);
    }

    private static Task<List<AccountingTopProductRow>> LoadAccountingTopProductsAsync(
        PoliValkoDbContext db,
        DateOnly from,
        DateOnly to,
        CancellationToken ct) =>
        db.Database.SqlQuery<AccountingTopProductRow>($"""
            WITH sale_docs AS (
                SELECT d.id, d.source_account, d.details->'products' AS products
                FROM accounting.documents d
                WHERE d.day >= {from}
                  AND d.day <= {to}
                  AND d.total IS NOT NULL
                  AND jsonb_typeof(d.details->'products') = 'array'
                  AND d.entity_type IN ('invoice', 'receipt')
                  AND lower(btrim(coalesce(nullif(d.currency, ''), d.details->>'currency_iso', 'uah'))) IN ('uah', '980', '')
                  AND (
                      (d.source_account = 'polivalko-native'
                       AND d.status = 'posted'
                       AND d.entity_type = 'invoice'
                       AND d.kind = 'out'
                       AND NOT (d.details->>'origin' = 'pos' AND nullif(d.details->'pos'->>'orderId', '') IS NOT NULL))
                      OR
                      (d.source_account <> 'polivalko-native'
                       AND lower(btrim(coalesce(nullif(d.status, ''), d.details->>'status', ''))) IN ('active', 'активна', 'активний', 'posted')
                       AND lower(btrim(coalesce(d.details->>'status', ''))) NOT IN (
                           'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                           'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                       )
                       AND (
                           (d.entity_type = 'invoice'
                            AND lower(btrim(coalesce(nullif(d.kind, ''), d.details->>'type', ''))) IN (
                                'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                                'видаткова накладна', 'видаткованакладна'
                            ))
                           OR (d.entity_type = 'receipt'
                               AND (
                                   (nullif(btrim(d.parent_ref), '') IS NULL AND (d.details IS NULL OR NOT (d.details ? 'parent_document')))
                                   OR NOT EXISTS (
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
                               ))
                       ))
                  )
            ),
            lines AS (
                SELECT p.id AS product_id,
                       coalesce(accounting.stock_number(l->>'quantity'), 0) AS qty,
                       coalesce(accounting.stock_number(l->>'total'), 0) AS rev
                FROM sale_docs sd
                CROSS JOIN LATERAL jsonb_array_elements(sd.products) AS l
                JOIN catalog.products p
                  ON p.navkolo_id = 'dntrade-code:' || btrim(l->'product'->>'code')
                WHERE sd.source_account <> 'polivalko-native'
                  AND nullif(btrim(l->'product'->>'code'), '') IS NOT NULL
                UNION ALL
                SELECT p.id AS product_id,
                       coalesce(accounting.stock_number(l->>'quantity'), 0) AS qty,
                       coalesce(accounting.stock_number(l->>'total'), 0) AS rev
                FROM sale_docs sd
                CROSS JOIN LATERAL jsonb_array_elements(sd.products) AS l
                JOIN catalog.products p
                  ON p.id = CASE
                      WHEN sd.source_account = 'polivalko-native'
                       AND length(l->'product'->>'id') = 36
                       AND lower(l->'product'->>'id') ~ '^[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]$'
                      THEN (l->'product'->>'id')::uuid
                  END
                WHERE sd.source_account = 'polivalko-native'
                  AND length(l->'product'->>'id') = 36
                  AND lower(l->'product'->>'id') ~ '^[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]$'
            )
            SELECT product_id,
                   greatest(1, round(sum(qty))::int) AS quantity,
                   round(sum(rev), 2) AS revenue
            FROM lines
            WHERE qty > 0 AND rev > 0
            GROUP BY product_id
            ORDER BY sum(rev) DESC, sum(qty) DESC
            LIMIT 10
            """).ToListAsync(ct);

    private static List<DashboardDayDto> BuildByDay(
        DateOnly startDay,
        int count,
        IReadOnlyCollection<OrderRow> rows,
        IReadOnlyCollection<RefundPeriodRow> refunds,
        IReadOnlyCollection<AccountingDayRow> accounting)
    {
        var perDayOrders = rows.Where(r => r.Counts).ToLookup(r => KyivTime.DateOf(r.CreatedAt));
        var perDayGross = rows.Where(r => r.CountsForGrossRevenue).ToLookup(r => KyivTime.DateOf(r.CreatedAt));
        var perDayRefunds = refunds.ToLookup(r => KyivTime.DateOf(r.CompletedAt));
        var perDayAccounting = accounting.ToDictionary(a => a.Day);
        return Enumerable.Range(0, count)
            .Select(i => startDay.AddDays(i))
            .Select(day =>
            {
                var acct = perDayAccounting.GetValueOrDefault(day);
                var dayCount = perDayOrders[day].Count() + (acct?.SalesCount ?? 0);
                var dayRevenue = perDayGross[day].Sum(r => r.Total) - perDayRefunds[day].Sum(r => r.Amount) + (acct?.NetRevenue ?? 0m);
                return new DashboardDayDto(day, dayCount, MoneyDto.Hryvnia(dayRevenue));
            })
            .ToList();
    }

    private static DashboardTotalsDto Totals(
        IReadOnlyCollection<OrderRow> rows,
        IReadOnlyCollection<RefundPeriodRow> refunds,
        IReadOnlyCollection<AccountingDayRow> accounting,
        int accountingCustomers)
    {
        var counted = rows.Where(r => r.Counts).ToList();
        var totalSalesCount = counted.Count + accounting.Sum(a => a.SalesCount);
        var revenue = rows.Where(r => r.CountsForGrossRevenue).Sum(r => r.Total)
            - refunds.Sum(r => r.Amount)
            + accounting.Sum(a => a.NetRevenue);
        var cancelled = rows.Count(r => r.Status == OrderStatus.Cancelled);
        var customers = counted.Select(r => r.Phone).Distinct(StringComparer.Ordinal).Count() + accountingCustomers;
        return new DashboardTotalsDto(
            MoneyDto.Hryvnia(revenue),
            totalSalesCount,
            MoneyDto.Hryvnia(totalSalesCount == 0 ? 0m : revenue / totalSalesCount),
            customers,
            cancelled);
    }

    private static async Task<List<DashboardTopProductDto>> TopProductsAsync(
        IOrderReporting orders,
        ICatalogReporting products,
        PoliValkoDbContext db,
        DateTimeOffset from,
        DateTimeOffset to,
        DateOnly firstDay,
        DateOnly lastDay,
        CancellationToken ct)
    {
        var onlineTop = await orders.TopProductsAsync(from, to, 10, ct);
        var accountingTop = await LoadAccountingTopProductsAsync(db, firstDay, lastDay, ct);

        var merged = new Dictionary<Guid, (int Quantity, decimal Revenue)>();
        foreach (var item in onlineTop)
        {
            merged[item.ProductId] = (item.Quantity, item.Revenue);
        }
        foreach (var item in accountingTop)
        {
            if (merged.TryGetValue(item.ProductId, out var prev))
            {
                merged[item.ProductId] = (prev.Quantity + item.Quantity, prev.Revenue + item.Revenue);
            }
            else
            {
                merged[item.ProductId] = (item.Quantity, item.Revenue);
            }
        }

        if (merged.Count == 0)
        {
            return [];
        }

        var top = merged
            .OrderByDescending(kv => kv.Value.Revenue)
            .ThenByDescending(kv => kv.Value.Quantity)
            .Take(5)
            .Select(kv => (ProductId: kv.Key, kv.Value.Quantity, kv.Value.Revenue))
            .ToList();

        var ids = top.Select(t => t.ProductId).ToList();
        var catalog = (await products.GetProductCardsAsync(ids, ct))
            .Select(p => new ProductInfo(p.Id, p.Name, p.Sku, p.ImageUrl))
            .ToDictionary(p => p.Id);

        var missing = ids.Where(id => !catalog.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            var snapshots = (await orders.OrderedProductSnapshotsAsync(missing, ct))
                .Select(i => new ProductInfo(i.ProductId, i.Name, i.Sku, i.ImageUrl))
                .ToList();
            foreach (var s in snapshots.DistinctBy(s => s.Id))
            {
                catalog[s.Id] = s;
            }
        }

        return top
            .Select(t =>
            {
                var info = catalog.GetValueOrDefault(t.ProductId) ?? new ProductInfo(t.ProductId, string.Empty, string.Empty, null);
                return new DashboardTopProductDto(t.ProductId, info.Name, info.Sku, info.ImageUrl, t.Quantity, MoneyDto.Hryvnia(t.Revenue));
            })
            .ToList();
    }

    private sealed record ProductInfo(Guid Id, string Name, string Sku, string? ImageUrl);

    private static async Task<List<DashboardLowStockDto>> LowStockAsync(ICatalogReporting catalog, CancellationToken ct) =>
        (await catalog.GetLowStockAsync(8, ct))
            .Select(p => new DashboardLowStockDto(p.Id, p.Name, p.Sku, p.Stock))
            .ToList();
}
