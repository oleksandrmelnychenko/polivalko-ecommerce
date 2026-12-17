using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Console.Features.Analytics;
using PoliValko.Console.Features.Reports;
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
        CancellationToken ct,
        string? supplier = null,
        [FromServices] BusinessAnalyticsClient? analytics = null)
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

        var selected = string.IsNullOrWhiteSpace(supplier)
            ? null : await analytics!.SupplierProductsAsync(supplier, lastDay, ct);
        var productIds = selected?.ToArray();
        if (selected is not null)
        {
            async Task<(List<OrderRow>, IReadOnlyList<RefundPeriodRow>)> SelectedOrders(DateTimeOffset start, DateTimeOffset end)
            {
                var data = GetSalesReport.FilterOrders(await orders.GetReportDataAsync(start, end, ct, true), selected);
                return (data.Orders.Select(o => new OrderRow(o.CreatedAt, o.Status, o.DeliveryMethod, o.CustomerPhone,
                            o.Total, o.CountRevenueWhenCancelled)).ToList(),
                        data.Refunds.Select(r => new RefundPeriodRow(r.CompletedAt, r.Amount)).ToList());
            }
            (current, currentRefunds) = await SelectedOrders(currentFrom, currentTo);
            (previous, previousRefunds) = await SelectedOrders(previousFrom, previousTo);
        }
        else if (previousTo == currentFrom)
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
            var combined = await LoadAccountingDaysAsync(db, prevFirstDay, lastDay, productIds, ct);
            currentAccounting = combined.Where(d => d.Day >= firstDay).ToList();
            previousAccounting = combined.Where(d => d.Day < firstDay).ToList();
        }
        else
        {
            currentAccounting = await LoadAccountingDaysAsync(db, firstDay, lastDay, productIds, ct);
            previousAccounting = await LoadAccountingDaysAsync(db, prevFirstDay, prevLastDay, productIds, ct);
        }

        var (currentAccountingCustomers, previousAccountingCustomers) =
            await LoadAccountingDistinctCustomersPairAsync(db, firstDay, lastDay, prevFirstDay, prevLastDay, productIds, ct);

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
            await TopProductsAsync(orders, catalog, db, currentFrom, currentTo, firstDay, lastDay, productIds, ct),
            await LowStockAsync(catalog, productIds, ct),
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
        Guid[]? productIds,
        CancellationToken ct) =>
        productIds is not null
        ? db.Database.SqlQuery<AccountingDayRow>($"""
            SELECT l.day, count(DISTINCT l.document_id) FILTER (WHERE l.doc_kind='sale')::int AS sales_count,
                   round(sum(CASE WHEN l.doc_kind='return' THEN -abs(l.line_total) ELSE l.line_total END),2) AS net_revenue
            FROM accounting.sales_lines_view l
            WHERE l.counts_in_revenue AND l.is_uah AND l.linked_order_id IS NULL
              AND l.day BETWEEN {from} AND {to} AND l.catalog_product_id=ANY({productIds})
            GROUP BY l.day ORDER BY l.day
            """).ToListAsync(ct)
        : db.Database.SqlQuery<AccountingDayRow>($"""
            SELECT sl.day,
                   count(*) FILTER (WHERE sl.doc_kind = 'sale')::int AS sales_count,
                   round(coalesce(sum(CASE WHEN sl.doc_kind = 'return' THEN -sl.total ELSE sl.total END), 0), 2) AS net_revenue
            FROM accounting.sales_ledger sl
            WHERE sl.counts_in_revenue
              AND sl.is_uah
              AND sl.linked_order_id IS NULL
              AND sl.day >= {from}
              AND sl.day <= {to}
            GROUP BY sl.day
            ORDER BY sl.day
            """).ToListAsync(ct);

    private sealed record DistinctCustomersPairRow(int CurrentCount, int PreviousCount);

    private static async Task<(int Current, int Previous)> LoadAccountingDistinctCustomersPairAsync(
        PoliValkoDbContext db,
        DateOnly currentFrom,
        DateOnly currentTo,
        DateOnly prevFrom,
        DateOnly prevTo,
        Guid[]? productIds,
        CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<DistinctCustomersPairRow>($"""
            SELECT
                count(DISTINCT sl.partner_key)
                    FILTER (WHERE sl.day >= {currentFrom} AND sl.day <= {currentTo})::int AS current_count,
                count(DISTINCT sl.partner_key)
                    FILTER (WHERE sl.day >= {prevFrom} AND sl.day <= {prevTo})::int AS previous_count
            FROM accounting.sales_ledger sl
            WHERE sl.doc_kind = 'sale'
              AND ({productIds}::uuid[] IS NULL OR EXISTS (
                  SELECT 1 FROM accounting.sales_lines_view l
                  WHERE l.document_id=sl.document_id AND l.catalog_product_id=ANY({productIds}::uuid[])))
              AND sl.counts_in_revenue
              AND sl.is_uah
              AND sl.linked_order_id IS NULL
              AND ((sl.day >= {currentFrom} AND sl.day <= {currentTo}) OR (sl.day >= {prevFrom} AND sl.day <= {prevTo}))
            """).SingleAsync(ct);
        return (row.CurrentCount, row.PreviousCount);
    }

    private static Task<List<AccountingTopProductRow>> LoadAccountingTopProductsAsync(
        PoliValkoDbContext db,
        DateOnly from,
        DateOnly to,
        Guid[]? productIds,
        CancellationToken ct) =>
        db.Database.SqlQuery<AccountingTopProductRow>($"""
            SELECT l.catalog_product_id AS product_id,
                   greatest(1, round(sum(l.quantity))::int) AS quantity,
                   round(sum(l.line_total), 2) AS revenue
            FROM accounting.sales_lines_view l
            WHERE l.doc_kind = 'sale'
              AND l.counts_in_revenue
              AND l.is_uah
              AND l.linked_order_id IS NULL
              AND l.catalog_product_id IS NOT NULL
              AND ({productIds}::uuid[] IS NULL OR l.catalog_product_id=ANY({productIds}::uuid[]))
              AND l.day >= {from}
              AND l.day <= {to}
              AND l.quantity > 0
              AND l.line_total > 0
            GROUP BY l.catalog_product_id
            ORDER BY sum(l.line_total) DESC, sum(l.quantity) DESC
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
        Guid[]? productIds,
        CancellationToken ct)
    {
        var onlineTop = await orders.TopProductsAsync(from, to, 10, ct, productIds);
        var accountingTop = await LoadAccountingTopProductsAsync(db, firstDay, lastDay, productIds, ct);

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

    private static async Task<List<DashboardLowStockDto>> LowStockAsync(ICatalogReporting catalog, Guid[]? productIds, CancellationToken ct) =>
        (await catalog.GetLowStockAsync(8, ct, productIds))
            .Select(p => new DashboardLowStockDto(p.Id, p.Name, p.Sku, p.Stock))
            .ToList();
}
