using Microsoft.AspNetCore.Mvc;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Console.Customers;

public sealed record ConsoleCustomerDto(
    string Phone,
    string Name,
    string? Email,
    int? Orders,
    MoneyDto? TotalSpent,
    DateTimeOffset FirstOrderAt,
    DateTimeOffset LastOrderAt,
    string LastOrderNumber);

public sealed record ConsoleCustomerQuery(
    [FromQuery(Name = "q")] string? Q,
    [FromQuery(Name = "sort")] string? Sort,
    [FromQuery(Name = "page")] int? Page,
    [FromQuery(Name = "pageSize")] int? PageSize);

public static class ConsoleCustomerSorts
{
    public const string LastOrder = "lastOrder";
    public const string LastOrderDesc = "last_order_desc";
    public const string LastOrderAsc = "last_order_asc";
    public const string TotalSpent = "totalSpent";
    public const string SpentDesc = "spent_desc";
    public const string SpentAsc = "spent_asc";
    public const string Orders = "orders";
    public const string OrdersDesc = "orders_desc";
    public const string OrdersAsc = "orders_asc";
    public const string NameAsc = "name_asc";
    public const string NameDesc = "name_desc";

    public static readonly IReadOnlyList<string> All =
    [
        LastOrder,
        LastOrderDesc,
        LastOrderAsc,
        TotalSpent,
        SpentDesc,
        SpentAsc,
        Orders,
        OrdersDesc,
        OrdersAsc,
        NameAsc,
        NameDesc,
    ];
}

public sealed record CustomerContact(string Name, string? Email, string LastOrderNumber);
