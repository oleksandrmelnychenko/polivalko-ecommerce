using System.Text.Json.Serialization;

namespace PoliValko.Console.Features.Pos;

public sealed record PosRegisterContextDto(
    Guid Id,
    Guid? OrgId,
    string? Organization,
    string Label,
    bool IsEcommerce,
    bool ActiveInPos,
    bool Enabled,
    bool HasKeys,
    string? FiscalNumber,
    Guid? CashAccountId,
    string? CashAccountTitle,
    Guid? BankAccountId,
    string? BankAccountTitle,
    string? OrganizationTaxId = null);

public sealed record PosStoreOptionDto(Guid Id, string Title);

public sealed record PosReturnLineDto(
    Guid ProductId,
    string Name,
    string Sku,
    decimal Quantity,
    decimal Price,
    decimal Total);

public sealed record PosRecentSaleLineDto(
    Guid ProductId,
    string Name,
    string Sku,
    decimal Quantity,
    decimal ReturnedQuantity,
    decimal RemainingQuantity,
    decimal Price,
    decimal ListPrice,
    decimal Total);

public sealed record PosRecentReturnDto(
    Guid DocumentId,
    string Number,
    DateOnly Day,
    DateTimeOffset? CreatedAt,
    decimal Total,
    decimal CashAmount,
    decimal CardAmount,
    string? Reason,
    bool IssueFiscalReceipt,
    PosFiscalReceiptDto? FiscalReceipt,
    string? FiscalError,
    List<PosReturnLineDto> Lines,
    decimal DebtOffsetAmount = 0m);

public sealed record PosRecentSaleDto(
    Guid DocumentId,
    string Number,
    DateOnly Day,
    DateTimeOffset? CreatedAt,
    decimal Subtotal,
    decimal DiscountPercent,
    decimal DiscountAmount,
    decimal Total,
    decimal CashAmount,
    decimal CardAmount,
    Guid OrgId,
    string Organization,
    string? OrganizationTaxId,
    Guid StoreId,
    string Store,
    string PartnerTitle,
    Guid? RegisterId,
    bool IssueFiscalReceipt,
    string? OrderNumber,
    PosFiscalReceiptDto? FiscalReceipt,
    string? FiscalError,
    List<PosRecentSaleLineDto> Lines,
    List<PosRecentReturnDto> Returns,
    Guid? PartnerId = null,
    string? PartnerPhone = null,
    decimal DebtAmount = 0m,
    string? GiftCertificateCode = null,
    decimal GiftCertificateAmount = 0m,
    Guid? ShiftId = null,
    decimal CurrentDue = 0m,
    string SourceAccount = "polivalko-native");

public sealed record PosContextDto(
    List<PosRegisterContextDto> Registers,
    List<PosStoreOptionDto> Stores,
    Guid? DefaultStoreId,
    string? DefaultStoreTitle,
    Guid? DefaultStockOrgId,
    Guid? WalkInPartnerId,
    string WalkInPartnerTitle,
    List<PosRecentSaleDto> RecentSales);

public sealed record PosLookupItemDto(
    Guid Id,
    string Name,
    string Sku,
    string? Barcode,
    string Unit,
    decimal Price,
    decimal Stock,
    string? ImageUrl,
    bool ExactMatch);

public sealed record PosCategoryDto(
    Guid Id,
    Guid? ParentId,
    string Name,
    string Slug,
    int SortOrder,
    string? ImageUrl,
    int DirectProductCount,
    int TotalProductCount);

public sealed record PosCatalogPageDto(
    List<PosLookupItemDto> Items,
    int Total,
    int Page,
    int PageSize);

public sealed record BindPosBarcodeRequest(string Barcode);

public sealed record BindPosBarcodeResultDto(Guid ProductId, string Barcode, bool AlreadyPresent);

public sealed record PosSaleLineRequest(
    Guid ProductId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Quantity,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Price);

public sealed record CreatePosSaleRequest(
    Guid Id,
    Guid? RegisterId,
    Guid StoreId,
    List<PosSaleLineRequest> Lines,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CashAmount,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CardAmount,
    bool IssueFiscalReceipt = true,
    Guid? PartnerId = null,
    Guid? OrgId = null,
    Guid? CashAccountId = null,
    Guid? BankAccountId = null,
    string? Comment = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal DiscountPercent = 0m,
    string? OrderNumber = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal DebtAmount = 0m,
    string? GiftCertificateCode = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal GiftCertificateAmount = 0m,
    Guid? ShiftId = null);

public sealed record PosFiscalReceiptDto(
    string ProviderReceiptId,
    string? FiscalCode,
    string? ReceiptUrl,
    string? RegisterLabel,
    string? FiscalNumber,
    bool IsStub);

public sealed record PosSaleResultDto(
    Guid DocumentId,
    string Number,
    DateOnly Day,
    decimal Total,
    decimal CashAmount,
    decimal CardAmount,
    Guid OrgId,
    string Organization,
    Guid StoreId,
    string Store,
    Guid PartnerId,
    string PartnerTitle,
    Guid? RegisterId,
    bool IssueFiscalReceipt,
    PosFiscalReceiptDto? FiscalReceipt,
    string? FiscalError,
    decimal Subtotal = 0m,
    decimal DiscountPercent = 0m,
    decimal DiscountAmount = 0m,
    string? OrganizationTaxId = null,
    string? OrderNumber = null,
    DateTimeOffset? CreatedAt = null,
    List<PosReturnLineDto>? Lines = null,
    string? PartnerPhone = null,
    decimal DebtAmount = 0m,
    string? GiftCertificateCode = null,
    decimal GiftCertificateAmount = 0m,
    Guid? ShiftId = null);

public sealed record PosReturnLineRequest(
    Guid ProductId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Quantity);

public sealed record CreatePosReturnRequest(
    Guid Id,
    List<PosReturnLineRequest> Lines,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CashAmount,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CardAmount,
    bool IssueFiscalReceipt = true,
    string? Reason = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal DebtOffsetAmount = 0m);

public sealed record PosReturnResultDto(
    Guid DocumentId,
    Guid SaleDocumentId,
    string SaleNumber,
    string Number,
    DateOnly Day,
    decimal Total,
    decimal CashAmount,
    decimal CardAmount,
    Guid OrgId,
    string Organization,
    string? OrganizationTaxId,
    Guid StoreId,
    string Store,
    Guid PartnerId,
    string PartnerTitle,
    Guid? RegisterId,
    bool IssueFiscalReceipt,
    string? Reason,
    DateTimeOffset? CreatedAt,
    List<PosReturnLineDto> Lines,
    PosFiscalReceiptDto? FiscalReceipt,
    string? FiscalError,
    decimal DebtOffsetAmount = 0m);
