using Microsoft.AspNetCore.Mvc;
using PoliValko.Content.Domain;

namespace PoliValko.Content.Features.ServiceRequests.Console;

public sealed record ConsoleServiceRequestDto(
    Guid Id,
    DateTimeOffset CreatedAt,
    string Name,
    string Phone,
    string DirectionCode,
    string DirectionName,
    string? Comment,
    ServiceRequestStatus Status,
    string[] DirectionNames);

public sealed record ChangeServiceRequestStatusRequest(ServiceRequestStatus? Status);

public sealed record ConsoleServiceRequestQuery(
    [FromQuery(Name = "status")] string? Status,
    [FromQuery(Name = "page")] int? Page,
    [FromQuery(Name = "pageSize")] int? PageSize,
    [FromQuery(Name = "q")] string? Q = null,
    [FromQuery(Name = "direction")] string? Direction = null,
    [FromQuery(Name = "from")] DateOnly? From = null,
    [FromQuery(Name = "to")] DateOnly? To = null,
    [FromQuery(Name = "sort")] string? Sort = null);

public static class ConsoleServiceRequestSorts
{
    public const string Newest = "newest";
    public const string Oldest = "oldest";
    public const string NameAsc = "name_asc";
    public const string NameDesc = "name_desc";

    public static readonly IReadOnlyList<string> All = [Newest, Oldest, NameAsc, NameDesc];
}
