using PoliValko.Ordering.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Reports;

public sealed record SalesReportKpisDto(
    MoneyDto NetRevenue,
    MoneyDto GrossRevenue,
    MoneyDto Refunds,
    int RefundCount,
    int Orders,
    MoneyDto AverageCheck,
    decimal ItemsSold,
    int UniqueCustomers,
    int CancelledOrders,
    MoneyDto Discounts);

public sealed record SalesReportDayDto(
    DateOnly Date,
    MoneyDto NetRevenue,
    MoneyDto GrossRevenue,
    MoneyDto Refunds,
    int Orders,
    MoneyDto AverageCheck,
    decimal ItemsSold,
    MoneyDto OnlineRevenue,
    MoneyDto PosRevenue,
    MoneyDto WholesaleRevenue,
    int OnlineOrders,
    int PosOrders,
    int WholesaleOrders,
    DateOnly? CompareDate,
    MoneyDto? CompareNetRevenue,
    int? CompareOrders,
    MoneyDto? CompareAverageCheck);

public sealed record SalesReportHourDto(
    int Hour,
    MoneyDto NetRevenue,
    int Orders,
    MoneyDto? CompareNetRevenue,
    int? CompareOrders);

public sealed record SalesReportChannelDto(
    string Channel,
    MoneyDto NetRevenue,
    MoneyDto GrossRevenue,
    MoneyDto Refunds,
    int Orders,
    MoneyDto AverageCheck,
    decimal SharePercent,
    MoneyDto? CompareNetRevenue,
    int? CompareOrders);

public sealed record SalesReportPaymentMethodDto(
    string Method,
    MoneyDto Amount,
    int Orders,
    decimal SharePercent,
    MoneyDto? CompareAmount,
    int? CompareOrders);

public sealed record SalesReportOrderStatusDto(
    OrderStatus Status,
    int Orders,
    MoneyDto Revenue,
    int? CompareOrders,
    MoneyDto? CompareRevenue);

public sealed record SalesReportTopProductDto(
    Guid ProductId,
    string Sku,
    string Name,
    decimal Quantity,
    MoneyDto Revenue,
    decimal? CompareQuantity,
    MoneyDto? CompareRevenue);

public sealed record SalesReportDto(
    string Preset,
    DateOnly From,
    DateOnly To,
    int Days,
    string Compare,
    DateOnly? CompareFrom,
    DateOnly? CompareTo,
    string Channel,
    bool IncludesAccounting,
    DateTimeOffset AsOfUtc,
    int PosLinkedPickupOrders,
    MoneyDto PosLinkedPickupRevenue,
    SalesReportKpisDto Current,
    SalesReportKpisDto? Previous,
    IReadOnlyList<SalesReportDayDto> ByDay,
    IReadOnlyList<SalesReportHourDto> ByHour,
    IReadOnlyList<SalesReportChannelDto> ByChannel,
    IReadOnlyList<SalesReportPaymentMethodDto> ByPaymentMethod,
    IReadOnlyList<SalesReportOrderStatusDto> ByOrderStatus,
    IReadOnlyList<SalesReportTopProductDto> TopProducts,
    DateOnly? LatestSaleDate = null,
    int UnconfirmedOnlineOrders = 0,
    int DraftOutgoingInvoices = 0);
