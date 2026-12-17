namespace PoliValko.Ordering.Contracts;

public sealed record OrderReportRow(
    Guid OrderId,
    DateTimeOffset CreatedAt,
    OrderStatus Status,
    PaymentMethod PaymentMethod,
    string CustomerPhone,
    decimal Total,
    decimal ItemQuantity,
    bool CountRevenueWhenCancelled,
    DeliveryMethod DeliveryMethod = default);

public sealed record OrderReportItemRow(
    Guid OrderId,
    Guid ProductId,
    string Sku,
    string Name,
    int Quantity,
    decimal LineTotal);

public sealed record OrderReportRefundLineRow(
    Guid ProductId,
    string Sku,
    string Name,
    int Quantity,
    decimal Amount);

public sealed record OrderReportRefundRow(
    Guid OrderId,
    DateTimeOffset CompletedAt,
    decimal Amount,
    PaymentMethod OrderPaymentMethod,
    IReadOnlyList<OrderReportRefundLineRow> Lines);

public sealed record OrderReportData(
    IReadOnlyList<OrderReportRow> Orders,
    IReadOnlyList<OrderReportItemRow> Items,
    IReadOnlyList<OrderReportRefundRow> Refunds);
