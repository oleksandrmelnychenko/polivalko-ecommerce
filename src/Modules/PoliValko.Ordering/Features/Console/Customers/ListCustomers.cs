using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Console.Customers;

internal static class ListCustomers
{
    private sealed record NameSortedCustomerRow(
        string Phone,
        string Name,
        string? Email,
        int Orders,
        decimal TotalSpent,
        DateTimeOffset FirstOrderAt,
        DateTimeOffset LastOrderAt,
        string LastOrderNumber);

    public static async Task<Results<Ok<PagedResponse<ConsoleCustomerDto>>, ValidationProblem>> HandleAsync(
        [AsParameters] ConsoleCustomerQuery query,
        HttpContext http,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var sort = ConsoleCustomerSorts.LastOrder;
        if (!string.IsNullOrWhiteSpace(query.Sort))
        {
            var known = ConsoleCustomerSorts.All.FirstOrDefault(s => string.Equals(s, query.Sort.Trim(), StringComparison.OrdinalIgnoreCase));
            if (known is null)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["sort"] = [$"Допустимі значення: {string.Join(", ", ConsoleCustomerSorts.All)}."],
                });
            }

            sort = known;
        }

        var showTotals = await http.IsStaffAdminAsync(ct);
        if (!showTotals && sort is ConsoleCustomerSorts.TotalSpent or ConsoleCustomerSorts.SpentDesc or ConsoleCustomerSorts.SpentAsc
            or ConsoleCustomerSorts.Orders or ConsoleCustomerSorts.OrdersAsc or ConsoleCustomerSorts.OrdersDesc)
        {
            sort = ConsoleCustomerSorts.LastOrder;
        }

        var page = PageRequest.From(query.Page, query.PageSize);
        var matchingOrders = db.Set<Order>().AsNoTracking().OfCustomersMatching(query.Q);

        if (sort is ConsoleCustomerSorts.NameAsc or ConsoleCustomerSorts.NameDesc)
        {
            var hasFilter = !string.IsNullOrWhiteSpace(query.Q);
            string[] matchingPhones = [];
            int totalByName;
            if (hasFilter)
            {
                matchingPhones = await matchingOrders
                    .Select(o => o.CustomerPhone)
                    .Distinct()
                    .ToArrayAsync(ct);
                totalByName = matchingPhones.Length;
                if (totalByName == 0)
                {
                    return TypedResults.Ok(PagedResponse<ConsoleCustomerDto>.Create([], page, 0));
                }
            }
            else
            {
                totalByName = await matchingOrders
                    .Select(o => o.CustomerPhone)
                    .Distinct()
                    .CountAsync(ct);
                if (totalByName == 0)
                {
                    return TypedResults.Ok(PagedResponse<ConsoleCustomerDto>.Create([], page, 0));
                }
            }

            var cancelledStatus = OrderStatus.Cancelled.ToString();
            var nameRows = sort == ConsoleCustomerSorts.NameAsc
                ? await db.Database.SqlQuery<NameSortedCustomerRow>($"""
                    WITH agg AS (
                        SELECT
                            o.customer_phone AS phone,
                            count(*)::int AS orders,
                            coalesce(sum(CASE WHEN o.status <> {cancelledStatus} THEN o.total - o.refunded_amount ELSE 0 END), 0) AS total_spent,
                            min(o.created_at) AS first_order_at,
                            max(o.created_at) AS last_order_at
                        FROM ordering.orders o
                        WHERE ({hasFilter} = false OR o.customer_phone = ANY({matchingPhones}))
                        GROUP BY o.customer_phone
                    ),
                    latest AS (
                        SELECT DISTINCT ON (o.customer_phone)
                            o.customer_phone AS phone,
                            o.customer_name AS name,
                            o.number AS last_order_number
                        FROM ordering.orders o
                        WHERE ({hasFilter} = false OR o.customer_phone = ANY({matchingPhones}))
                        ORDER BY o.customer_phone, o.created_at DESC, o.id DESC
                    ),
                    paged AS MATERIALIZED (
                        SELECT
                            a.phone,
                            l.name,
                            a.orders,
                            a.total_spent,
                            a.first_order_at,
                            a.last_order_at,
                            l.last_order_number
                        FROM agg a
                        JOIN latest l ON l.phone = a.phone
                        ORDER BY lower(l.name) ASC, a.last_order_at DESC, a.phone ASC
                        LIMIT {page.PageSize} OFFSET {page.Skip}
                    )
                    SELECT
                        p.phone,
                        p.name,
                        (
                            SELECT o2.customer_email
                            FROM ordering.orders o2
                            WHERE o2.customer_phone = p.phone
                              AND nullif(btrim(o2.customer_email), '') IS NOT NULL
                            ORDER BY o2.created_at DESC, o2.id DESC
                            LIMIT 1
                        ) AS email,
                        p.orders,
                        p.total_spent,
                        p.first_order_at,
                        p.last_order_at,
                        p.last_order_number
                    FROM paged p
                    ORDER BY lower(p.name) ASC, p.last_order_at DESC, p.phone ASC
                    """).ToListAsync(ct)
                : await db.Database.SqlQuery<NameSortedCustomerRow>($"""
                    WITH agg AS (
                        SELECT
                            o.customer_phone AS phone,
                            count(*)::int AS orders,
                            coalesce(sum(CASE WHEN o.status <> {cancelledStatus} THEN o.total - o.refunded_amount ELSE 0 END), 0) AS total_spent,
                            min(o.created_at) AS first_order_at,
                            max(o.created_at) AS last_order_at
                        FROM ordering.orders o
                        WHERE ({hasFilter} = false OR o.customer_phone = ANY({matchingPhones}))
                        GROUP BY o.customer_phone
                    ),
                    latest AS (
                        SELECT DISTINCT ON (o.customer_phone)
                            o.customer_phone AS phone,
                            o.customer_name AS name,
                            o.number AS last_order_number
                        FROM ordering.orders o
                        WHERE ({hasFilter} = false OR o.customer_phone = ANY({matchingPhones}))
                        ORDER BY o.customer_phone, o.created_at DESC, o.id DESC
                    ),
                    paged AS MATERIALIZED (
                        SELECT
                            a.phone,
                            l.name,
                            a.orders,
                            a.total_spent,
                            a.first_order_at,
                            a.last_order_at,
                            l.last_order_number
                        FROM agg a
                        JOIN latest l ON l.phone = a.phone
                        ORDER BY lower(l.name) DESC, a.last_order_at DESC, a.phone ASC
                        LIMIT {page.PageSize} OFFSET {page.Skip}
                    )
                    SELECT
                        p.phone,
                        p.name,
                        (
                            SELECT o2.customer_email
                            FROM ordering.orders o2
                            WHERE o2.customer_phone = p.phone
                              AND nullif(btrim(o2.customer_email), '') IS NOT NULL
                            ORDER BY o2.created_at DESC, o2.id DESC
                            LIMIT 1
                        ) AS email,
                        p.orders,
                        p.total_spent,
                        p.first_order_at,
                        p.last_order_at,
                        p.last_order_number
                    FROM paged p
                    ORDER BY lower(p.name) DESC, p.last_order_at DESC, p.phone ASC
                    """).ToListAsync(ct);

            var nameItems = nameRows.Select(r => new ConsoleCustomerDto(
                r.Phone,
                r.Name,
                r.Email,
                showTotals ? r.Orders : null,
                showTotals ? MoneyDto.Hryvnia(r.TotalSpent) : null,
                r.FirstOrderAt,
                r.LastOrderAt,
                r.LastOrderNumber)).ToList();

            return TypedResults.Ok(PagedResponse<ConsoleCustomerDto>.Create(nameItems, page, totalByName));
        }

        var customers = matchingOrders
            .GroupBy(o => o.CustomerPhone)
            .Select(g => new
            {
                Phone = g.Key,
                Orders = g.Count(),
                TotalSpent = g.Sum(o => o.Status != OrderStatus.Cancelled ? o.Total - o.RefundedAmount : 0m),
                FirstOrderAt = g.Min(o => o.CreatedAt),
                LastOrderAt = g.Max(o => o.CreatedAt),
            });

        var total = await customers.CountAsync(ct);
        if (total == 0)
        {
            return TypedResults.Ok(PagedResponse<ConsoleCustomerDto>.Create([], page, 0));
        }

        var sorted = sort switch
        {
            ConsoleCustomerSorts.TotalSpent or ConsoleCustomerSorts.SpentDesc =>
                customers.OrderByDescending(c => c.TotalSpent).ThenByDescending(c => c.LastOrderAt),
            ConsoleCustomerSorts.SpentAsc =>
                customers.OrderBy(c => c.TotalSpent).ThenByDescending(c => c.LastOrderAt),
            ConsoleCustomerSorts.Orders or ConsoleCustomerSorts.OrdersDesc =>
                customers.OrderByDescending(c => c.Orders).ThenByDescending(c => c.LastOrderAt),
            ConsoleCustomerSorts.OrdersAsc =>
                customers.OrderBy(c => c.Orders).ThenByDescending(c => c.LastOrderAt),
            ConsoleCustomerSorts.LastOrderAsc =>
                customers.OrderBy(c => c.LastOrderAt),
            _ => customers.OrderByDescending(c => c.LastOrderAt),
        };
        var rows = await sorted.ThenBy(c => c.Phone).Skip(page.Skip).Take(page.PageSize).ToListAsync(ct);
        var contacts = await CustomerContacts.LoadContactsAsync(db, rows.Select(r => r.Phone).ToList(), ct);

        var items = rows.Select(r =>
            {
                var contact = contacts[r.Phone];
                return new ConsoleCustomerDto(
                    r.Phone,
                    contact.Name,
                    contact.Email,
                    showTotals ? r.Orders : null,
                    showTotals ? MoneyDto.Hryvnia(r.TotalSpent) : null,
                    r.FirstOrderAt,
                    r.LastOrderAt,
                    contact.LastOrderNumber);
            })
            .ToList();

        return TypedResults.Ok(PagedResponse<ConsoleCustomerDto>.Create(items, page, total));
    }
}
