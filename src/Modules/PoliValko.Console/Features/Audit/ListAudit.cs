using System.Data;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Audit;

internal static class ListAudit
{
    private static readonly SearchQueryOptions AuditSearchOptions = new(
        MaxTokens: 8,
        EnableSynonyms: false,
        EnableTransliteration: true,
        EnableKeyboardLayout: true,
        EnableBarcodeParsing: false,
        AllowSingleLetterFallback: true);

    private sealed record AuditRow(
        Guid Id,
        DateTimeOffset At,
        string Actor,
        string Action,
        string EntityType,
        string? EntityId,
        string? Details);

    private sealed record AuditPagedRow(
        Guid Id,
        DateTimeOffset At,
        string Actor,
        string Action,
        string EntityType,
        string? EntityId,
        string? Details,
        int TotalCount)
    {
        public AuditRow ToRow() => new(Id, At, Actor, Action, EntityType, EntityId, Details);
    }

    public static async Task<Results<Ok<PagedResponse<AuditEntryDto>>, ValidationProblem>> HandleAsync(
        [AsParameters] AuditQuery query,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (query.From is { } startDay && query.To is { } endDay && startDay > endDay)
        {
            errors["from"] = ["Дата «з» не може бути пізнішою за дату «по»."];
        }

        var sort = AuditSorts.AtDesc;
        if (!string.IsNullOrWhiteSpace(query.Sort))
        {
            var knownSort = AuditSorts.All.FirstOrDefault(s => string.Equals(s, query.Sort.Trim(), StringComparison.OrdinalIgnoreCase));
            if (knownSort is null)
            {
                errors["sort"] = [$"Допустимі значення: {string.Join(", ", AuditSorts.All)}."];
            }
            else
            {
                sort = knownSort;
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var page = PageRequest.From(query.Page, query.PageSize);
        var entityTypeLower = string.IsNullOrWhiteSpace(query.EntityType) ? null : query.EntityType.Trim().ToLowerInvariant();
        var actorPattern = string.IsNullOrWhiteSpace(query.Actor) ? null : SqlLike.Contains(query.Actor.Trim());
        var actionPattern = string.IsNullOrWhiteSpace(query.Action) ? null : SqlLike.Contains(query.Action.Trim());
        DateTimeOffset? since = query.From is { } from ? KyivTime.StartOfDay(from) : null;
        DateTimeOffset? until = query.To is { } to ? KyivTime.StartOfDay(to.AddDays(1)) : null;

        List<AuditRow> rows;
        int total;

        if (string.IsNullOrWhiteSpace(query.Q))
        {
            var entries = db.Set<AuditEntry>().AsNoTracking();
            if (entityTypeLower is not null)
            {
                var entityTypePattern = SqlLike.EscapePattern(entityTypeLower);
                entries = entries.Where(e => EF.Functions.ILike(e.EntityType, entityTypePattern, SqlLike.Escape));
            }

            if (actorPattern is not null)
            {
                entries = entries.Where(e => EF.Functions.ILike(e.Actor, actorPattern, SqlLike.Escape));
            }

            if (actionPattern is not null)
            {
                entries = entries.Where(e => EF.Functions.ILike(e.Action, actionPattern, SqlLike.Escape));
            }

            if (since is { } fromBound)
            {
                entries = entries.Where(e => e.At >= fromBound);
            }

            if (until is { } toBound)
            {
                entries = entries.Where(e => e.At < toBound);
            }

            var sorted = sort switch
            {
                AuditSorts.AtAsc => entries.OrderBy(e => e.At).ThenBy(e => e.Id),
                AuditSorts.ActionAsc => entries.OrderBy(e => e.Action.ToLower()).ThenByDescending(e => e.At).ThenByDescending(e => e.Id),
                AuditSorts.ActionDesc => entries.OrderByDescending(e => e.Action.ToLower()).ThenByDescending(e => e.At).ThenByDescending(e => e.Id),
                AuditSorts.ActorAsc => entries.OrderBy(e => e.Actor.ToLower()).ThenByDescending(e => e.At).ThenByDescending(e => e.Id),
                AuditSorts.ActorDesc => entries.OrderByDescending(e => e.Actor.ToLower()).ThenByDescending(e => e.At).ThenByDescending(e => e.Id),
                _ => entries.OrderByDescending(e => e.At).ThenByDescending(e => e.Id),
            };

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            total = await entries.CountAsync(ct);
            rows = await sorted.Skip(page.Skip).Take(page.PageSize)
                .Select(e => new AuditRow(e.Id, e.At, e.Actor, e.Action, e.EntityType, e.EntityId, e.Details))
                .ToListAsync(ct);
            await tx.CommitAsync(ct);
        }
        else
        {
            var trimmed = query.Q.Trim();
            var rawLower = trimmed.ToLowerInvariant();
            var terms = SqlSearch.Build(trimmed, AuditSearchOptions);
            var requiredStems = terms.RequiredStems;
            var altStems = terms.AltStems;
            var translitStems = terms.TranslitStems;
            var homoglyphStems = terms.HomoglyphStems;
            var hasRequiredStems = requiredStems.Length > 0;
            var normFrom = SqlSearch.NormalizeFrom;
            var normTo = SqlSearch.NormalizeTo;
            var homoFrom = SqlSearch.HomoglyphFrom;
            var homoTo = SqlSearch.HomoglyphTo;
            var escape = SqlLike.Escape;
            var isAtAsc = sort == AuditSorts.AtAsc;
            var isActionAsc = sort == AuditSorts.ActionAsc;
            var isActionDesc = sort == AuditSorts.ActionDesc;
            var isActorAsc = sort == AuditSorts.ActorAsc;
            var isActorDesc = sort == AuditSorts.ActorDesc;

            Task<List<AuditPagedRow>> QueryAuditPageAsync(int take, int skip) =>
                db.Database.SqlQuery<AuditPagedRow>($"""
                    WITH base AS (
                        SELECT
                            a.id,
                            a.at,
                            a.actor,
                            a.action,
                            a.entity_type,
                            a.entity_id,
                            dt.details_text AS details,
                            h.raw_hay,
                            translate(h.raw_hay, {normFrom}, {normTo}) AS norm_hay
                        FROM integration.audit_log a
                        CROSS JOIN LATERAL (SELECT a.details::text AS details_text) dt
                        CROSS JOIN LATERAL (
                            SELECT lower(concat_ws(' ',
                                coalesce(a.entity_id, ''),
                                a.actor,
                                a.action,
                                a.entity_type,
                                coalesce(dt.details_text, '')
                            )) AS raw_hay
                        ) h
                        WHERE ({entityTypeLower}::text IS NULL OR lower(a.entity_type) = {entityTypeLower}::text)
                          AND ({actorPattern}::text IS NULL OR a.actor ILIKE {actorPattern}::text ESCAPE {escape})
                          AND ({actionPattern}::text IS NULL OR a.action ILIKE {actionPattern}::text ESCAPE {escape})
                          AND ({since}::timestamptz IS NULL OR a.at >= {since}::timestamptz)
                          AND ({until}::timestamptz IS NULL OR a.at < {until}::timestamptz)
                    )
                    SELECT
                        b.id, b.at, b.actor, b.action, b.entity_type, b.entity_id, b.details,
                        count(*) OVER()::int AS total_count
                    FROM base b
                    WHERE (
                        strpos(b.raw_hay, {rawLower}) > 0
                        OR ({hasRequiredStems} AND NOT EXISTS (
                            SELECT 1 FROM unnest({requiredStems}) AS tok
                            WHERE strpos(b.norm_hay, tok) = 0
                        ))
                        OR (cardinality({altStems}) > 0 AND NOT EXISTS (
                            SELECT 1 FROM unnest({altStems}) AS tok
                            WHERE strpos(b.norm_hay, tok) = 0
                        ))
                        OR (cardinality({translitStems}) > 0 AND NOT EXISTS (
                            SELECT 1 FROM unnest({translitStems}) AS tok
                            WHERE strpos(b.norm_hay, tok) = 0
                        ))
                        OR (cardinality({homoglyphStems}) > 0 AND NOT EXISTS (
                            SELECT 1 FROM unnest({homoglyphStems}) AS tok
                            WHERE strpos(translate(b.norm_hay, {homoFrom}, {homoTo}), tok) = 0
                        ))
                    )
                    ORDER BY
                        CASE WHEN {isActionAsc} THEN lower(b.action) END ASC,
                        CASE WHEN {isActionDesc} THEN lower(b.action) END DESC,
                        CASE WHEN {isActorAsc} THEN lower(b.actor) END ASC,
                        CASE WHEN {isActorDesc} THEN lower(b.actor) END DESC,
                        CASE WHEN {isAtAsc} THEN b.at END ASC,
                        CASE WHEN {isAtAsc} THEN b.id END ASC,
                        b.at DESC,
                        b.id DESC
                    LIMIT {take} OFFSET {skip}
                    """).ToListAsync(ct);

            var pagedRows = await QueryAuditPageAsync(page.PageSize, page.Skip);
            if (pagedRows.Count > 0)
            {
                total = pagedRows[0].TotalCount;
            }
            else if (page.Skip > 0)
            {
                var probe = await QueryAuditPageAsync(1, 0);
                total = probe.Count > 0 ? probe[0].TotalCount : 0;
            }
            else
            {
                total = 0;
            }

            rows = pagedRows.Select(r => r.ToRow()).ToList();
        }

        var items = rows.Select(e => new AuditEntryDto(
                e.Id,
                e.At,
                e.Actor,
                e.Action,
                e.EntityType,
                e.EntityId,
                e.Details is null ? null : JsonDocument.Parse(e.Details).RootElement.Clone()))
            .ToList();
        return TypedResults.Ok(PagedResponse<AuditEntryDto>.Create(items, page, total));
    }
}
