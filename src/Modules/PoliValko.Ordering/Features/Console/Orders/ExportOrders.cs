using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Console.Orders;

internal static class ExportOrders
{
    public static async Task<Results<FileContentHttpResult, ValidationProblem>> HandleAsync(
        [AsParameters] ConsoleOrderExportQuery query,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var filter = ConsoleOrderFilter.Parse(query.Q, query.Status, query.PaymentStatus, query.Delivery, query.From, query.To, query.Sort, errors, query.PaymentMethod);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var orders = filter.Apply(db.Set<Order>().AsNoTracking());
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

        var rows = await filter.ApplySort(orders)
            .Take(OrderCsv.MaxRows)
            .Select(o => new OrderCsv.Row(
                o.Number,
                o.CreatedAt,
                o.CustomerName,
                o.CustomerPhone,
                o.CustomerEmail,
                o.Status,
                o.PaymentStatus,
                o.PaymentMethod,
                o.DeliveryMethod,
                o.Items.Count,
                o.Total,
                o.RefundedAmount))
            .ToListAsync(ct);

        return TypedResults.File(
            OrderCsv.Build(rows),
            OrderCsv.ContentType,
            OrderCsv.FileName(KyivTime.Today(time)));
    }
}
