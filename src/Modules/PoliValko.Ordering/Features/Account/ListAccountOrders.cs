using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Customers.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Account;

internal static class ListAccountOrders
{
    public static async Task<Results<Ok<PagedResponse<AccountOrderListItemDto>>, ValidationProblem>> HandleAsync(
        int? page,
        int? pageSize,
        string? q,
        string? status,
        HttpContext http,
        PoliValkoDbContext db,
        ICardPayments cards,
        CancellationToken ct)
    {
        if (!QueryEnum.TryParse<OrderStatus>(status, out var parsedStatus))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = [$"Допустимі значення: {QueryEnum.Allowed<OrderStatus>()}."],
            });
        }

        var customerId = http.User.CustomerId();
        var request = PageRequest.From(page, pageSize);
        var orders = db.Set<Order>().AsNoTracking().Where(o => o.CustomerId == customerId);
        if (parsedStatus is { } wantedStatus)
        {
            orders = orders.Where(o => o.Status == wantedStatus);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            orders = orders.MatchingNumberPhoneOrName(q);
        }

        var total = await orders.CountAsync(ct);
        if (total == 0)
        {
            return TypedResults.Ok(PagedResponse<AccountOrderListItemDto>.Create([], request, 0));
        }

        var rows = await orders
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Number)
            .ThenByDescending(o => o.Id)
            .Skip(request.Skip)
            .Take(request.PageSize)
            .Select(o => new
            {
                o.Id,
                o.Number,
                o.CreatedAt,
                o.Status,
                o.PaymentMethod,
                o.PaymentStatus,
                o.DeliveryMethod,
                o.Total,
                o.RefundedAmount,
                o.NavkoloShippedAt,
                ItemCount = o.Items.Count,
                Main = o.Items
                    .OrderByDescending(i => i.LineTotal)
                    .ThenBy(i => i.Name)
                    .ThenBy(i => i.Id)
                    .Select(i => new { i.Name, i.ImageUrl })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        var cancellableIds = rows
            .Where(r => OrderMapping.CanCustomerCancel(r.Status, r.PaymentStatus, r.NavkoloShippedAt is not null))
            .Select(r => r.Id)
            .ToArray();
        var received = await DeliveryPrepayment.ReceivedByOrderAsync(db, cancellableIds, ct);
        var due = rows.Where(r => r.PaymentMethod == PaymentMethod.CashOnDelivery
                && r.DeliveryMethod != DeliveryMethod.Pickup && r.NavkoloShippedAt == null
                && r.PaymentStatus == PaymentStatus.NotRequired && r.RefundedAmount == 0
                && r.Status is OrderStatus.New or OrderStatus.Confirmed
                && DeliveryPrepayment.Outstanding(r.Total, received.GetValueOrDefault(r.Id)) > 0)
            .Select(r => r.Id).ToHashSet();
        var online = due.Count > 0 && (await cards.GetOptionsAsync(ct)).Count > 0;

        var items = rows
            .Select(r => new AccountOrderListItemDto(
                r.Number,
                r.CreatedAt,
                r.Status,
                PaymentCodes.From(r.PaymentMethod),
                r.PaymentStatus,
                DeliveryCodes.From(r.DeliveryMethod),
                MoneyDto.Hryvnia(r.Total),
                r.ItemCount,
                r.Main?.Name ?? string.Empty,
                r.Main?.ImageUrl,
                OrderMapping.CanPay(r.PaymentMethod, r.Status, r.PaymentStatus) || (online && due.Contains(r.Id)),
                OrderMapping.CanCustomerCancel(r.Status, r.PaymentStatus, r.NavkoloShippedAt is not null, received.ContainsKey(r.Id))))
            .ToList();
        return TypedResults.Ok(PagedResponse<AccountOrderListItemDto>.Create(items, request, total));
    }
}
