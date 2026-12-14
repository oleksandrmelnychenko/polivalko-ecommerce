using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Checkout;

public sealed record DeliveryPrepaymentDto(MoneyDto Required, MoneyDto Received, MoneyDto Due, MoneyDto OnDelivery, bool IsDue);

internal static class DeliveryPrepayment
{
    public static bool Applies(Order order) =>
        order.PaymentMethod == PaymentMethod.CashOnDelivery && order.DeliveryMethod != DeliveryMethod.Pickup
        && order.Status is not (OrderStatus.Cancelled or OrderStatus.Completed or OrderStatus.Shipped)
        && order.NavkoloShippedAt == null;

    public static Task<decimal> ReceivedAsync(PoliValkoDbContext db, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount),0) AS "Value" FROM ordering.order_manual_payments WHERE order_id={id}
            """).SingleAsync(ct);

    public static DeliveryPrepaymentDto Calculate(decimal total, decimal received = 0)
    {
        var required = Math.Min(200m, total);
        var due = Math.Max(0m, required - received);
        return new(MoneyDto.Hryvnia(required), MoneyDto.Hryvnia(received), MoneyDto.Hryvnia(due),
            MoneyDto.Hryvnia(Math.Max(0m, total - received - due)), due > 0);
    }

    public static async Task<DeliveryPrepaymentDto?> ReadAsync(PoliValkoDbContext db, Order order, CancellationToken ct)
    {
        if (!Applies(order)) return null;
        return FromReceived(order, await ReceivedAsync(db, order.Id, ct));
    }

    public static DeliveryPrepaymentDto? FromReceived(Order order, decimal received)
    {
        if (order.PaymentMethod != PaymentMethod.CashOnDelivery || order.DeliveryMethod == DeliveryMethod.Pickup)
            return null;
        var plan = Calculate(order.Total, Math.Max(0m, received - order.RefundedAmount));
        if (Applies(order)) return plan;
        // A completed external shipment cannot retroactively require a deposit.
        return order.Status == OrderStatus.Shipped && !plan.IsDue ? plan : null;
    }
}
