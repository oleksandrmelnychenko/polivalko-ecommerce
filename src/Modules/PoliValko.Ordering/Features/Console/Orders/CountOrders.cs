using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;

namespace PoliValko.Ordering.Features.Console.Orders;

internal static class CountOrders
{
    public static async Task<Results<Ok<ConsoleOrderCountsDto>, ValidationProblem>> HandleAsync(
        [AsParameters] ConsoleOrderCountsQuery query,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var filter = ConsoleOrderFilter.Parse(query.Q, null, query.PaymentStatus, query.Delivery, query.From, query.To, null, errors, query.PaymentMethod);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var orders = filter.Apply(db.Set<Order>().AsNoTracking(), byStatus: false);
        if (query.InvoicePending == true) orders = InvoiceTask.Pending(orders);
        if (query.Shortage == true)
        {
            var candidateIds = await orders
                .Where(o => o.Status != OrderStatus.Cancelled && o.Status != OrderStatus.Shipped && o.Status != OrderStatus.Completed)
                .Select(o => o.Id)
                .ToListAsync(ct);
            var shortageIds = await reservations.FilterOrdersWithShortageAsync(candidateIds, ct);
            orders = orders.Where(o => shortageIds.Contains(o.Id));
        }

        var counts = await orders
            .GroupBy(o => o.Status)
            .Select(g => new { Status = g.Key, Count = g.Count(),
                Pending = g.Count(o => o.InvoiceRequested && o.InvoiceSentAt == null && o.Status != OrderStatus.Cancelled) })
            .ToListAsync(ct);

        return TypedResults.Ok(new ConsoleOrderCountsDto(counts.Sum(c => c.Count), OrderStatusCounts.From(counts.Select(c => (c.Status, c.Count))), counts.Sum(c => c.Pending)));
    }
}
