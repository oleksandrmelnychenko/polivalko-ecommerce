using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace PoliValko.Console.Features.Audit;

public sealed record AuditEntryDto(Guid Id, DateTimeOffset At, string Actor, string Action, string EntityType, string? EntityId, JsonElement? Details);

public sealed record AuditQuery(
    [FromQuery(Name = "entityType")] string? EntityType,
    [FromQuery(Name = "q")] string? Q,
    [FromQuery(Name = "page")] int? Page,
    [FromQuery(Name = "pageSize")] int? PageSize,
    [FromQuery(Name = "from")] DateOnly? From = null,
    [FromQuery(Name = "to")] DateOnly? To = null,
    [FromQuery(Name = "actor")] string? Actor = null,
    [FromQuery(Name = "action")] string? Action = null,
    [FromQuery(Name = "sort")] string? Sort = null);

public static class AuditSorts
{
    public const string AtDesc = "at_desc";
    public const string AtAsc = "at_asc";
    public const string ActionAsc = "action_asc";
    public const string ActionDesc = "action_desc";
    public const string ActorAsc = "actor_asc";
    public const string ActorDesc = "actor_desc";

    public static readonly IReadOnlyList<string> All = [AtDesc, AtAsc, ActionAsc, ActionDesc, ActorAsc, ActorDesc];
}
