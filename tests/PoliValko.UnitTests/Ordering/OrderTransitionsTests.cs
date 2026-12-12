using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;

namespace PoliValko.UnitTests.Ordering;

public sealed class OrderTransitionsTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(OrderStatus.New, PaymentStatus.NotRequired, false, false, true)]
    [InlineData(OrderStatus.AwaitingConfirmation, PaymentStatus.Pending, false, false, true)]
    [InlineData(OrderStatus.Confirmed, PaymentStatus.NotRequired, false, false, true)]
    [InlineData(OrderStatus.AwaitingPayment, PaymentStatus.Pending, false, false, true)]
    [InlineData(OrderStatus.AwaitingPayment, PaymentStatus.Failed, false, false, true)]
    [InlineData(OrderStatus.AwaitingPayment, PaymentStatus.Pending, false, true, false)]
    [InlineData(OrderStatus.Confirmed, PaymentStatus.NotRequired, true, false, false)]
    [InlineData(OrderStatus.Paid, PaymentStatus.Succeeded, false, false, false)]
    [InlineData(OrderStatus.ReadyForPickup, PaymentStatus.NotRequired, false, false, false)]
    [InlineData(OrderStatus.Shipped, PaymentStatus.NotRequired, false, false, false)]
    [InlineData(OrderStatus.Completed, PaymentStatus.NotRequired, false, false, false)]
    [InlineData(OrderStatus.Cancelled, PaymentStatus.NotRequired, false, false, false)]
    [InlineData(OrderStatus.Confirmed, PaymentStatus.PartiallyRefunded, false, false, false)]
    public void Customer_cancel_is_allowed_only_before_payment_and_fulfilment(
        OrderStatus status,
        PaymentStatus paymentStatus,
        bool shippedExternally,
        bool hasManualPayments,
        bool expected)
    {
        OrderMapping.CanCustomerCancel(status, paymentStatus, shippedExternally, hasManualPayments).ShouldBe(expected);
    }

    [Theory]
    [InlineData(OrderStatus.Paid)]
    [InlineData(OrderStatus.Shipped)]
    [InlineData(OrderStatus.ReadyForPickup)]
    public void A_fully_refunded_order_can_only_be_cancelled(OrderStatus status)
    {
        var order = Paid(status);
        order.ApplySucceededRefund(Refund(order.Total), At);

        // Completing it would write off goods whose money went back to the buyer.
        OrderTransitions.Allowed(order).ShouldBe([OrderStatus.Cancelled]);
    }

    [Fact]
    public void A_partly_refunded_order_still_goes_on_to_completion()
    {
        var order = Paid(OrderStatus.Shipped);
        order.ApplySucceededRefund(Refund(30m), At);

        OrderTransitions.Allowed(order).ShouldBe([OrderStatus.Completed]);
    }

    private static Order Paid(OrderStatus status)
    {
        var order = new Order
        {
            Number = "PV-1", AccessTokenHash = "-", IdempotencyKey = "-", CustomerName = "Олена", CustomerPhone = "+380670000000",
            SellerName = "-", Total = 100m, PaymentMethod = PaymentMethod.Card, DeliveryMethod = DeliveryMethod.NovaPoshta,
        };
        order.InitPaymentStatus();
        order.MarkPaid(At, "test");
        order.Status = status;
        return order;
    }

    private static OrderRefund Refund(decimal amount) =>
        new() { Amount = amount, Method = RefundMethod.Provider, Reason = "Повернення", RequestedBy = "test" };
}
