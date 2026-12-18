using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Shop;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Checkout;

internal static class OrderMapping
{
    public static bool CanPay(Order order) => CanPay(order.PaymentMethod, order.Status, order.PaymentStatus);

    public static bool CanPay(PaymentMethod method, OrderStatus status, PaymentStatus paymentStatus) =>
        method == PaymentMethod.Card
        && status == OrderStatus.AwaitingPayment
        && paymentStatus is PaymentStatus.Pending or PaymentStatus.Failed;

    public static bool CanCustomerCancel(Order order, bool hasManualPayments = false) =>
        CanCustomerCancel(order.Status, order.PaymentStatus, order.NavkoloShippedAt is not null, hasManualPayments);

    public static bool CanCustomerCancel(
        OrderStatus status,
        PaymentStatus paymentStatus,
        bool shippedExternally = false,
        bool hasManualPayments = false) =>
        !shippedExternally
        && !hasManualPayments
        && status is OrderStatus.New or OrderStatus.AwaitingConfirmation or OrderStatus.Confirmed or OrderStatus.AwaitingPayment
        && paymentStatus is PaymentStatus.NotRequired or PaymentStatus.Pending or PaymentStatus.Failed;

    public static OrderItemDto ToDto(OrderItem i) => new(
        i.ProductId,
        i.Slug,
        i.SupplierSku ?? string.Empty,
        i.Name,
        i.ImageUrl,
        MoneyDto.Hryvnia(i.UnitPrice),
        i.Quantity,
        MoneyDto.Hryvnia(i.LineTotal), i.InternalCode, i.SupplierSku);

    public static async Task<OrderDto> CustomerViewAsync(PoliValkoDbContext db, Order order, ICardPayments cards, CancellationToken ct)
    {
        var isCod = order.PaymentMethod == PaymentMethod.CashOnDelivery;
        var received = isCod ? await DeliveryPrepayment.ReceivedAsync(db, order.Id, ct) : 0m;
        var plan = DeliveryPrepayment.FromReceived(order, received);
        BankTransferDetailsDto? bankTransfer = null;
        if (order.Status is not (OrderStatus.Cancelled or OrderStatus.AwaitingConfirmation)
            && ((order.PaymentMethod == PaymentMethod.BankTransfer && order.PaymentStatus is PaymentStatus.Pending or PaymentStatus.Failed)
                || plan is { IsDue: true }))
        {
            var settings = await BankTransferSettingsStore.LoadAsync(db, ct);
            if (plan == null || BankTransferSettingsStore.IsReady(settings))
                bankTransfer = BankTransferSettingsStore.BuildDetails(settings, order.Number);
        }

        var hasManualPayments = CanCustomerCancel(order)
            && (isCod ? received > 0 : await CancelCustomerOrder.HasManualPaymentsAsync(db, order.Id, ct));
        return ToDto(order, bankTransfer, hasManualPayments) with
        {
            CodPrepayment = plan,
            CanPay = CanPay(order) || (plan?.IsDue == true && DeliveryPrepayment.Eligible(order)
                && (await cards.GetOptionsAsync(ct)).Count > 0),
        };
    }

    public static OrderDto ToDto(Order order, BankTransferDetailsDto? bankTransfer = null, bool hasManualPayments = false) => new(
        order.Number,
        order.CreatedAt,
        order.Status,
        PaymentCodes.From(order.PaymentMethod),
        order.PaymentStatus,
        DeliveryCodes.From(order.DeliveryMethod),
        new OrderDeliveryDto(order.SettlementName, order.WarehouseName, order.PickupAddress, order.DeliveryAddress, order.RecipientName, order.RecipientPhone is { } recipientPhone ? MaskPhone(recipientPhone) : null, order.IsPostomat),
        new OrderCustomerDto(order.CustomerName, MaskPhone(order.CustomerPhone), MaskEmail(order.CustomerEmail)),
        order.Items.Select(ToDto).ToList(),
        MoneyDto.Hryvnia(order.Subtotal),
        MoneyDto.Hryvnia(order.Total),
        order.History.Where(h => h.IsStatusChange).OrderBy(h => h.At).Select(h => new OrderHistoryEntryDto(h.To, h.At)).ToList(),
        CanPay(order),
        MoneyDto.Hryvnia(order.RefundedAmount),
        order.SellerName,
        bankTransfer,
        CanCustomerCancel(order, hasManualPayments),
        InvoiceRequested: order.InvoiceRequested,
        InvoiceSentAt: order.InvoiceSentAt);

    public static string? MaskEmail(string? email)
    {
        var at = email?.IndexOf('@') ?? -1;
        return at < 1 ? null : $"{email![0]}***{email[at..]}";
    }

    public static string MaskPhone(string phone) =>
        phone.Length == 13 && phone.StartsWith("+380", StringComparison.Ordinal)
            ? $"+380 {phone[4..6]} *** ** {phone[^2..]}"
            : "***";
}
