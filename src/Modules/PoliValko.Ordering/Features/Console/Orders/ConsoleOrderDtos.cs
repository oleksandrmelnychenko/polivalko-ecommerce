using Microsoft.AspNetCore.Mvc;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Console.Orders;

public sealed record ConsoleOrderListItemDto(
    string Number,
    DateTimeOffset CreatedAt,
    string CustomerName,
    string Phone,
    MoneyDto Total,
    OrderStatus Status,
    PaymentStatus PaymentStatus,
    string DeliveryMethod,
    int ItemsCount,
    bool HasShortage = false,
    int ShortageQuantity = 0,
    bool AwaitingPrepayment = false,
    bool InvoicePending = false);

public sealed record ConsoleOrderItemDto(
    Guid ProductId,
    string Slug,
    string Sku,
    string Name,
    string? ImageUrl,
    MoneyDto UnitPrice,
    int Quantity,
    MoneyDto LineTotal,
    int ReservedQuantity = 0,
    int ShortageQuantity = 0);

public sealed record ConsoleOrderHistoryDto(OrderStatus? From, OrderStatus To, DateTimeOffset At, string By, string? Reason);

public sealed record ConsoleRefundLineDto(Guid ProductId, string Sku, string Name, int Quantity, MoneyDto Amount);

public sealed record ConsoleRefundDto(
    Guid Id,
    DateTimeOffset CreatedAt,
    RefundMethod Method,
    RefundStatus Status,
    MoneyDto Amount,
    string Reason,
    string RequestedBy,
    DateTimeOffset? CompletedAt,
    string? Error,
    IReadOnlyList<ConsoleRefundLineDto> Lines,
    bool CancelOrderOnSuccess = false);

public sealed record RefundableItemDto(Guid ProductId, int Quantity);

public sealed record ConsoleOrderDto(
    string Number,
    DateTimeOffset CreatedAt,
    OrderStatus Status,
    string PaymentMethod,
    PaymentStatus PaymentStatus,
    string DeliveryMethod,
    string? SettlementName,
    string? WarehouseName,
    string? PickupAddress,
    string CustomerName,
    string Phone,
    string? Email,
    string? Comment,
    IReadOnlyList<ConsoleOrderItemDto> Items,
    MoneyDto Subtotal,
    MoneyDto Total,
    IReadOnlyList<ConsoleOrderHistoryDto> History,
    IReadOnlyList<OrderStatus> AllowedTransitions,
    string? DeliveryAddress,
    string SellerName,
    string? SellerTaxId,
    string? NavkoloOrderRef,
    DateTimeOffset? NavkoloExportedAt,
    MoneyDto RefundedAmount,
    IReadOnlyList<ConsoleRefundDto> Refunds,
    RefundMethod? RefundMethod,
    IReadOnlyList<RefundableItemDto> Refundable,
    string? InternalNote,
    Guid? CustomerAccountId,
    DateTimeOffset? NavkoloCancellationRequestedAt = null,
    DateTimeOffset? NavkoloCancellationSynchronizedAt = null,
    DateTimeOffset? NavkoloShippedAt = null,
    DateTimeOffset? NavkoloCancelledAt = null,
    string? RecipientName = null,
    string? RecipientPhone = null,
    bool NoCallback = false,
    bool CanEditItems = false,
    MoneyDto? RefundLimit = null,
    bool HasShortage = false,
    int ShortageQuantity = 0,
    DeliveryPrepaymentDto? CodPrepayment = null,
    MoneyDto? ReceivedPayments = null,
    string? LocalWaybill = null,
    bool InvoiceRequested = false,
    DateTimeOffset? InvoiceSentAt = null);

public sealed record InvoiceTaskRequest(bool Sent);

public sealed record ChangeOrderStatusRequest(OrderStatus? Status, string? Reason, bool ReturnToStock = true);

public sealed record UpdateOrderNoteRequest(string? Note, string? ExpectedNote = null);

public sealed record RefundLineRequest(Guid ProductId, int Quantity);

public sealed record CreateRefundRequest(IReadOnlyList<RefundLineRequest>? Lines, string? Reason, bool ReturnToStock = true,
    Guid? AccountId = null, DateOnly? PaymentDay = null, bool CancelOrderOnSuccess = false);

public sealed record ConsoleOrderQuery(
    [FromQuery(Name = "q")] string? Q,
    [FromQuery(Name = "status")] string? Status,
    [FromQuery(Name = "paymentStatus")] string? PaymentStatus,
    [FromQuery(Name = "delivery")] string? Delivery,
    [FromQuery(Name = "from")] DateOnly? From,
    [FromQuery(Name = "to")] DateOnly? To,
    [FromQuery(Name = "sort")] string? Sort,
    [FromQuery(Name = "page")] int? Page,
    [FromQuery(Name = "pageSize")] int? PageSize,
    [FromQuery(Name = "shortage")] bool? Shortage = null,
    [FromQuery(Name = "paymentMethod")] string? PaymentMethod = null,
    [FromQuery(Name = "invoicePending")] bool? InvoicePending = null);

public sealed record ConsoleOrderCountsQuery(
    [FromQuery(Name = "q")] string? Q,
    [FromQuery(Name = "paymentStatus")] string? PaymentStatus,
    [FromQuery(Name = "delivery")] string? Delivery,
    [FromQuery(Name = "from")] DateOnly? From,
    [FromQuery(Name = "to")] DateOnly? To,
    [FromQuery(Name = "shortage")] bool? Shortage = null,
    [FromQuery(Name = "paymentMethod")] string? PaymentMethod = null,
    [FromQuery(Name = "invoicePending")] bool? InvoicePending = null);

public sealed record ConsoleOrderExportQuery(
    [FromQuery(Name = "q")] string? Q,
    [FromQuery(Name = "status")] string? Status,
    [FromQuery(Name = "paymentStatus")] string? PaymentStatus,
    [FromQuery(Name = "delivery")] string? Delivery,
    [FromQuery(Name = "from")] DateOnly? From,
    [FromQuery(Name = "to")] DateOnly? To,
    [FromQuery(Name = "sort")] string? Sort,
    [FromQuery(Name = "shortage")] bool? Shortage = null,
    [FromQuery(Name = "paymentMethod")] string? PaymentMethod = null,
    [FromQuery(Name = "invoicePending")] bool? InvoicePending = null);

public sealed record ConsoleOrderCountsDto(int All, IReadOnlyList<OrderStatusCountDto> ByStatus, int InvoicePending = 0);
