using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Console.Orders;

internal static class ListOrders
{
    public static async Task<Results<Ok<PagedResponse<ConsoleOrderListItemDto>>, ValidationProblem>> HandleAsync(
        [AsParameters] ConsoleOrderQuery query,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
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

        var page = PageRequest.From(query.Page, query.PageSize);
        var total = await orders.CountAsync(ct);
        if (total == 0)
        {
            return TypedResults.Ok(PagedResponse<ConsoleOrderListItemDto>.Create([], page, 0));
        }

        var rows = await filter.ApplySort(orders)
            .Skip(page.Skip)
            .Take(page.PageSize)
            .Select(o => new
            {
                o.Id,
                o.Number,
                o.InvoiceRequested,
                o.InvoiceSentAt,
                o.CreatedAt,
                o.CustomerName,
                o.CustomerPhone,
                o.Total,
                o.PaymentMethod,
                o.NavkoloShippedAt,
                o.RefundedAmount,
                o.Status,
                o.PaymentStatus,
                o.DeliveryMethod,
                ItemsCount = o.Items.Count,
            })
            .ToListAsync(ct);

        var activeOrderIds = rows
            .Where(r => r.Status is not (OrderStatus.Cancelled or OrderStatus.Shipped or OrderStatus.Completed))
            .Select(r => r.Id)
            .ToArray();
        var reservationsByOrder = activeOrderIds.Length == 0
            ? new Dictionary<Guid, IReadOnlyList<OrderProductReservationDto>>()
            : await reservations.GetOrdersReservationsAsync(activeOrderIds, ct);

        var codIds = rows.Where(r => r.PaymentMethod == PaymentMethod.CashOnDelivery
                && r.DeliveryMethod != DeliveryMethod.Pickup && r.NavkoloShippedAt == null
                && r.Status is OrderStatus.New or OrderStatus.Confirmed)
            .Select(r => r.Id).ToArray();
        var received = await DeliveryPrepayment.ReceivedByOrderAsync(db, codIds, ct);
        var items = rows.Select(r =>
            {
                var shortageQty = r.Status is OrderStatus.Cancelled or OrderStatus.Shipped or OrderStatus.Completed
                    || !reservationsByOrder.TryGetValue(r.Id, out var orderRes)
                    ? 0
                    : orderRes.Where(x => !x.Released && !x.Consumed).Sum(x => x.ShortageQuantity);
                return new ConsoleOrderListItemDto(
                    r.Number,
                    r.CreatedAt,
                    r.CustomerName,
                    r.CustomerPhone,
                    MoneyDto.Hryvnia(r.Total),
                    r.Status,
                    r.PaymentStatus,
                    DeliveryCodes.From(r.DeliveryMethod),
                    r.ItemsCount,
                    shortageQty > 0,
                    shortageQty,
                    codIds.Contains(r.Id) && DeliveryPrepayment.Outstanding(r.Total,
                        received.GetValueOrDefault(r.Id) - r.RefundedAmount) > 0,
                    r.InvoiceRequested && r.InvoiceSentAt == null && r.Status != OrderStatus.Cancelled);
            })
            .ToList();

        return TypedResults.Ok(PagedResponse<ConsoleOrderListItemDto>.Create(items, page, total));
    }
}
