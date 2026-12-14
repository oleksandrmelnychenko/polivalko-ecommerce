using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Domain;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Console.Orders;

internal static class ConsoleOrderMapping
{
    public static async Task<decimal> RefundLimitAsync(PoliValkoDbContext db, Order order, CancellationToken ct) =>
        RefundLimit(order, await ReceivedAsync(db, order, ct));

    private static Task<decimal> ReceivedAsync(PoliValkoDbContext db, Order order, CancellationToken ct) =>
        order.PaymentMethod is PaymentMethod.BankTransfer or PaymentMethod.CashOnDelivery
            ? DeliveryPrepayment.ReceivedAsync(db, order.Id, ct)
            : Task.FromResult(order.Total);

    private static decimal RefundLimit(Order order, decimal received)
    {
        // Historical completed COD sales may not have individual payment records.
        if (order.PaymentMethod == PaymentMethod.CashOnDelivery && received == 0 && order.Status == OrderStatus.Completed)
            received = order.Total;
        var completed = Math.Max(order.RefundedAmount, order.Refunds.Where(r => r.Status == RefundStatus.Succeeded).Sum(r => r.Amount));
        var pending = order.Refunds.Where(r => r.Status == RefundStatus.Pending).Sum(r => r.Amount);
        return Math.Max(0m, Math.Min(order.Total, received) - completed - pending);
    }

    public static RefundMethod? RefundMethodFor(Order order, decimal available) => available <= 0 ? null : order switch
    {
        { PaymentMethod: PaymentMethod.Card, PaymentStatus: PaymentStatus.Succeeded or PaymentStatus.PartiallyRefunded } => RefundMethod.Provider,
        // For IBAN orders, available is the amount actually received less previous refunds.
        { PaymentMethod: PaymentMethod.BankTransfer } => RefundMethod.Manual,
        _ when DeliveryPrepayment.Applies(order) => RefundMethod.Manual,
        { PaymentMethod: PaymentMethod.CashOnDelivery or PaymentMethod.PayOnPickup, PaymentStatus: PaymentStatus.Succeeded or PaymentStatus.PartiallyRefunded } => RefundMethod.Manual,
        { PaymentMethod: PaymentMethod.BankTransfer or PaymentMethod.CashOnDelivery or PaymentMethod.PayOnPickup, Status: OrderStatus.Completed } => RefundMethod.Manual,
        _ => null,
    };

    public static bool CanEditItems(Order order) =>
        order.Status is OrderStatus.New or OrderStatus.AwaitingConfirmation or OrderStatus.Confirmed or OrderStatus.AwaitingPayment
        && order.PaymentStatus is PaymentStatus.NotRequired or PaymentStatus.Pending or PaymentStatus.Failed
        && order.Refunds.Count == 0
        && order.NavkoloShippedAt is null;

    public static IEnumerable<RefundableItemDto> Refundable(Order order, decimal available)
    {
        var returned = order.Refunds
            .Where(r => r.Status != RefundStatus.Failed)
            .SelectMany(r => r.Lines)
            .GroupBy(l => l.OrderItemId)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        return order.Items
            .Select(i => new RefundableItemDto(i.ProductId, (int)Math.Min(i.Quantity - returned.GetValueOrDefault(i.Id),
                i.UnitPrice > 0 ? decimal.Floor(available / i.UnitPrice) : i.Quantity)))
            .Where(r => r.Quantity > 0);
    }

    public static async Task<ConsoleOrderDto> ToDtoAsync(
        PoliValkoDbContext db,
        Order order,
        ICatalogReservations reservations,
        CancellationToken ct)
    {
        var items = order.Items.ToDictionary(i => i.Id);
        var received = await ReceivedAsync(db, order, ct);
        var available = RefundLimit(order, received);
        var method = RefundMethodFor(order, available);
        var orderReservations = await reservations.GetOrderReservationsAsync(order.Id, ct);
        var activeByProduct = orderReservations
            .Where(r => !r.Released && !r.Consumed)
            .ToDictionary(r => r.ProductId);
        var itemDtos = order.Items.Select(i =>
        {
            var hasRes = activeByProduct.TryGetValue(i.ProductId, out var res);
            return new ConsoleOrderItemDto(
                i.ProductId,
                i.Slug,
                i.Sku,
                i.Name,
                i.ImageUrl,
                MoneyDto.Hryvnia(i.UnitPrice),
                i.Quantity,
                MoneyDto.Hryvnia(i.LineTotal),
                hasRes ? res!.ReservedQuantity : 0,
                hasRes ? res!.ShortageQuantity : 0);
        }).ToList();
        var totalShortage = order.Status == OrderStatus.Cancelled
            ? 0
            : activeByProduct.Values.Sum(r => r.ShortageQuantity);

        var prepayment = DeliveryPrepayment.FromReceived(order, received);
        var allowed = OrderTransitions.Allowed(order);
        if (prepayment is { IsDue: true })
            allowed = allowed.Where(status => status != OrderStatus.Shipped).ToArray();

        return new ConsoleOrderDto(
            order.Number,
            order.CreatedAt,
            order.Status,
            PaymentCodes.From(order.PaymentMethod),
            order.PaymentStatus,
            DeliveryCodes.From(order.DeliveryMethod),
            order.SettlementName,
            order.WarehouseName,
            order.PickupAddress,
            order.CustomerName,
            order.CustomerPhone,
            order.CustomerEmail,
            order.Comment,
            itemDtos,
            MoneyDto.Hryvnia(order.Subtotal),
            MoneyDto.Hryvnia(order.Total),
            order.History.OrderBy(h => h.At).Select(h => new ConsoleOrderHistoryDto(h.From, h.To, h.At, h.By, h.Reason)).ToList(),
            allowed,
            order.DeliveryAddress,
            order.SellerName,
            order.SellerTaxId,
            order.NavkoloOrderRef,
            order.NavkoloExportedAt,
            MoneyDto.Hryvnia(order.RefundedAmount),
            order.Refunds.OrderBy(r => r.CreatedAt).Select(r => new ConsoleRefundDto(
                r.Id,
                r.CreatedAt,
                r.Method,
                r.Status,
                MoneyDto.Hryvnia(r.Amount),
                r.Reason,
                r.RequestedBy,
                r.CompletedAt,
                r.Error,
                r.Lines.Select(l => new ConsoleRefundLineDto(
                    items[l.OrderItemId].ProductId,
                    items[l.OrderItemId].Sku,
                    items[l.OrderItemId].Name,
                    l.Quantity,
                    MoneyDto.Hryvnia(l.Amount))).ToList(),
                r.CancelOrderOnSuccess)).ToList(),
            method,
            method is null ? [] : Refundable(order, available).ToList(),
            order.InternalNote,
            order.CustomerId,
            order.NavkoloCancellationRequestedAt,
            order.NavkoloCancellationSynchronizedAt,
            order.NavkoloShippedAt,
            order.NavkoloCancelledAt,
            order.RecipientName,
            order.RecipientPhone,
            order.NoCallback,
            CanEditItems(order) && (order.PaymentMethod != PaymentMethod.CashOnDelivery || received == 0),
            MoneyDto.Hryvnia(method is null ? 0 : available),
            totalShortage > 0,
            totalShortage,
            prepayment,
            order.PaymentMethod == PaymentMethod.CashOnDelivery ? MoneyDto.Hryvnia(received) : null,
            order.DeliveryMethod == DeliveryMethod.NovaPoshta ? await CreateWaybill.ExistingAsync(db, order.Id, ct) : null,
            order.InvoiceRequested,
            order.InvoiceSentAt);
    }

    public static ProblemHttpResult NotFound(string number) =>
        Problems.NotFound("ordering.order_not_found", "Замовлення не знайдено", $"Замовлення {number} не існує.");
}
