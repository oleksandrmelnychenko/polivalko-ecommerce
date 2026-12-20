using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Features.Shop;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Checkout;

public static class QuoteIssues
{
    public const string InsufficientStock = "insufficient_stock";
    public const string Unavailable = "unavailable";
}

public sealed record CartLineRequest(Guid ProductId, int Quantity);

public sealed record QuoteRequest(IReadOnlyList<CartLineRequest>? Items);

public sealed record QuoteLineDto(
    Guid ProductId,
    string Slug,
    string Sku,
    string Name,
    string? ImageUrl,
    MoneyDto UnitPrice,
    int Quantity,
    bool InStock,
    MoneyDto LineTotal,
    string? Issue,
    string? DeliveryNote = null,
    string? InternalCode = null,
    string? SupplierSku = null, bool ByMetre = false, MoneyDto? OldPrice = null,
    StockShortageDto? Shortage = null);

/// <summary>Only the part of a purchasable line that exceeds free warehouse stock. Never a blocking issue.</summary>
public sealed record StockShortageDto(int Missing, bool RequiresConfirmation);

public sealed record PaymentMethodOptionDto(string Code, string Name, IReadOnlyList<CardPaymentOptionDto>? Providers = null);

/// <summary>A bank or wallet for online payment: <c>mono</c>, <c>liqpay</c>, <c>wallet</c> (Apple Pay / Google Pay), <c>sandbox</c>.</summary>
public sealed record CardPaymentOptionDto(string Code, string Name, string Hint);

public sealed record DeliveryMethodOptionDto(
    string Code,
    string Name,
    IReadOnlyList<PaymentMethodOptionDto> PaymentMethods,
    string? Description = null,
    string? PriceNote = null);

public sealed record QuoteDto(
    IReadOnlyList<QuoteLineDto> Items,
    MoneyDto Subtotal,
    MoneyDto Total,
    IReadOnlyList<DeliveryMethodOptionDto> DeliveryMethods,
    bool DataFresh,
    bool RequiresConfirmation = false,
    string? DeliveryNote = null,
    DeliveryPrepaymentDto? CodPrepayment = null,
    string DeliveryRestriction = PoliValko.Catalog.Contracts.DeliveryRestrictions.Standard);

public sealed record CustomerRequest(string? Name, string? Phone, string? Email);
public sealed record RecipientRequest(string? Name, string? Phone);

public sealed record DeliveryAddressRequest(string? Street, string? House, string? Apartment);

public sealed record DeliveryRequest(string? Method, string? SettlementRef, string? WarehouseRef, DeliveryAddressRequest? Address = null);

public sealed record PaymentRequest(string? Method);

public sealed record CreateOrderRequest(
    IReadOnlyList<CartLineRequest>? Items,
    string? ExpectedTotal,
    CustomerRequest? Customer,
    DeliveryRequest? Delivery,
    PaymentRequest? Payment,
    string? Comment,
    bool AcceptOffer,
    RecipientRequest? Recipient = null,
    bool NoCallback = false,
    bool InvoiceRequested = false,
    string? ConsentedPixelId = null,
    string? MetaBrowserId = null);

public sealed record OrderCreatedDto(
    string Number,
    string AccessToken,
    OrderStatus Status,
    PaymentStatus PaymentStatus,
    MoneyDto Total,
    bool PaymentRequired);

public sealed record OrderItemDto(
    Guid ProductId,
    string Slug,
    string Sku,
    string Name,
    string? ImageUrl,
    MoneyDto UnitPrice,
    int Quantity,
    MoneyDto LineTotal,
    string? InternalCode = null,
    string? SupplierSku = null);

public sealed record OrderDeliveryDto(string? SettlementName, string? WarehouseName, string? PickupAddress, string? Address, string? RecipientName = null, string? RecipientPhone = null, bool IsPostomat = false);

public sealed record OrderCustomerDto(string Name, string Phone, string? Email);

public sealed record OrderHistoryEntryDto(OrderStatus Status, DateTimeOffset At);

public sealed record OrderDto(
    string Number,
    DateTimeOffset CreatedAt,
    OrderStatus Status,
    string PaymentMethod,
    PaymentStatus PaymentStatus,
    string DeliveryMethod,
    OrderDeliveryDto Delivery,
    OrderCustomerDto Customer,
    IReadOnlyList<OrderItemDto> Items,
    MoneyDto Subtotal,
    MoneyDto Total,
    IReadOnlyList<OrderHistoryEntryDto> History,
    bool CanPay,
    MoneyDto RefundedAmount,
    string SellerName,
    BankTransferDetailsDto? BankTransfer = null,
    bool CanCancel = false,
    DeliveryPrepaymentDto? CodPrepayment = null,
    bool InvoiceRequested = false,
    DateTimeOffset? InvoiceSentAt = null);

public sealed record CancelGuestOrderRequest(string? Token, string? Reason = null);

public sealed record CancelAccountOrderRequest(string? Reason = null);

public sealed record SellerDto(string Name, string? TaxId, string? Address, string? Iban = null, string? Email = null, string? Phone = null, string? MetaPixelId = null);

public sealed record StockIssueDto(Guid ProductId, int RequestedQuantity, string Issue);
