using PoliValko.Ordering.Contracts;

namespace PoliValko.Ordering.Domain;

internal static class OrderTransitions
{
    public static IReadOnlyList<OrderStatus> Allowed(Order order) => order.Status switch
    {
        OrderStatus.New or OrderStatus.AwaitingConfirmation => [OrderStatus.Confirmed, OrderStatus.Cancelled],
        OrderStatus.Confirmed when order.PaymentMethod is PaymentMethod.Card or PaymentMethod.BankTransfer
            && order.PaymentStatus is PaymentStatus.Pending or PaymentStatus.Failed
            => [OrderStatus.AwaitingPayment, OrderStatus.Cancelled],
        OrderStatus.Confirmed => [Fulfilment(order), OrderStatus.Cancelled],
        OrderStatus.AwaitingPayment => [OrderStatus.Cancelled],
        // All the money went back: the goods must not be written off as sold, only the order closed.
        OrderStatus.Paid or OrderStatus.Shipped or OrderStatus.ReadyForPickup when order.PaymentStatus == PaymentStatus.Refunded => [OrderStatus.Cancelled],
        OrderStatus.Paid => CanCancel(order) ? [Fulfilment(order), OrderStatus.Cancelled] : [Fulfilment(order)],
        OrderStatus.Shipped or OrderStatus.ReadyForPickup => CanCancel(order) ? [OrderStatus.Completed, OrderStatus.Cancelled] : [OrderStatus.Completed],
        _ => [],
    };

    public static bool IsAllowed(Order order, OrderStatus target) =>
        Allowed(order).Contains(target)
        || (order.Status == OrderStatus.AwaitingConfirmation
            && target == OrderStatus.AwaitingPayment
            && order.PaymentMethod is PaymentMethod.Card or PaymentMethod.BankTransfer
            && order.PaymentStatus is PaymentStatus.Pending or PaymentStatus.Failed);

    public static bool CanCancel(Order order) => order.PaymentStatus is not (PaymentStatus.Succeeded or PaymentStatus.PartiallyRefunded);

    private static OrderStatus Fulfilment(Order order) =>
        order.DeliveryMethod == DeliveryMethod.Pickup ? OrderStatus.ReadyForPickup : OrderStatus.Shipped;
}
