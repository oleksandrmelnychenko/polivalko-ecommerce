using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record ConfirmOpening(long Position, Guid PartnerId, Guid OrgId, string Direction, string Closing);
public sealed record CurrentPartnerBalance(Guid PartnerId, string Partner, Guid OrgId, string Organization,
    string Currency, string Receivable, string Payable);
public sealed record PartnerOpening(Guid Id, Guid ReportId, long Position, string SourceId, string Account,
    string Organization, DateOnly Day, string Direction, string Amount, string Due, Guid OrgId);
internal sealed record OpeningSource(long HeadingPosition, string SourceAccount, DateOnly Day, decimal Amount, Guid PartnerId);

internal static class PartnerOpenings
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/current-balances", Current).WithName("ConsoleCurrentPartnerBalances").Produces<RegisterPage<CurrentPartnerBalance>>();
        group.MapPost("/balance-reports/{id:guid}/openings", Confirm).WithName("ConsoleConfirmPartnerOpening")
            .RequirePermission(PermissionKeys.AccountingBalanceOpening).Produces<Guid>();
        group.MapGet("/partners/{id:guid}/openings", List).WithName("ConsolePartnerOpenings");
        group.MapGet("/openings/{id:guid}/payments", Payments).WithName("ConsoleOpeningPaymentHistory");
        group.MapPost("/openings/{id:guid}/payments", InvoiceWorkflow.PayOpening).WithName("ConsolePayOpening")
            .RequirePermission(PermissionKeys.AccountingPay).Produces<Guid>();
    }

    private sealed record CurrentPartnerBalancePagedRow(
        Guid PartnerId, string Partner, Guid OrgId, string Organization, string Currency, string Receivable, string Payable,
        int TotalCount)
    {
        public CurrentPartnerBalance ToDto() => new(PartnerId, Partner, OrgId, Organization, Currency, Receivable, Payable);
    }

    private static async Task<IResult> Current(
        PoliValkoDbContext db,
        string? q = null,
        Guid? org = null,
        string? direction = null,
        int page = 1,
        int? pageSize = null,
        string? sort = null,
        CancellationToken ct = default)
    {
        direction = AccountingSearch.NullIfBlank(direction)?.ToLowerInvariant();
        sort = AccountingSearch.NullIfBlank(sort)?.ToLowerInvariant();
        if (page is < 1 or > 1_000_000 || q is { Length: > 160 } ||
            direction is not (null or "receivable" or "payable") ||
            sort is not (null or "partner_asc" or "partner_desc" or "receivable_desc" or "payable_desc" or "org_asc" or "relevance"))
            return Results.BadRequest();

        var size = AccountingSearch.ClampPageSize(pageSize);
        var offset = (page - 1) * size;
        var search = AccountingSearch.Build(q, enableBarcodeParsing: false);
        var effectiveSort = sort ?? (search.HasQuery ? "relevance" : "partner_asc");

        if (!search.HasQuery)
        {
            Task<List<CurrentPartnerBalancePagedRow>> QueryBasePageAsync(int take, int skip) =>
                db.Database.SqlQuery<CurrentPartnerBalancePagedRow>($"""
                    WITH base AS (
                        SELECT d.partner_id, p.title AS partner, d.org_id, o.title AS organization, d.currency,
                               d.receivable::text AS receivable, d.payable::text AS payable,
                               d.receivable AS receivable_numeric, d.payable AS payable_numeric
                        FROM accounting.current_partner_balances d
                        JOIN accounting.partners p ON p.id = d.partner_id
                        JOIN accounting.references o ON o.id = d.org_id
                        WHERE (d.receivable > 0 OR d.payable > 0)
                          AND ({org}::uuid IS NULL OR d.org_id = {org}::uuid)
                          AND ({direction}::text IS DISTINCT FROM 'receivable' OR d.receivable > 0)
                          AND ({direction}::text IS DISTINCT FROM 'payable' OR d.payable > 0)
                    )
                    SELECT b.partner_id, b.partner, b.org_id, b.organization, b.currency, b.receivable, b.payable,
                           count(*) OVER()::int AS total_count
                    FROM base b
                    ORDER BY
                        CASE WHEN {effectiveSort} = 'partner_desc' THEN b.partner END DESC,
                        CASE WHEN {effectiveSort} = 'partner_desc' THEN b.partner_id END DESC,
                        CASE WHEN {effectiveSort} = 'receivable_desc' THEN b.receivable_numeric END DESC,
                        CASE WHEN {effectiveSort} = 'payable_desc' THEN b.payable_numeric END DESC,
                        CASE WHEN {effectiveSort} = 'org_asc' THEN b.organization END ASC,
                        CASE WHEN {effectiveSort} = 'org_asc' THEN b.org_id END ASC,
                        b.partner ASC, b.partner_id ASC, b.organization ASC, b.org_id ASC, b.currency ASC
                    LIMIT {take} OFFSET {skip}
                    """).ToListAsync(ct);

            var baseRows = await QueryBasePageAsync(size, offset);
            var baseTotal = baseRows.Count > 0
                ? baseRows[0].TotalCount
                : (page > 1 ? ((await QueryBasePageAsync(1, 0)).FirstOrDefault()?.TotalCount ?? 0) : 0);
            return Results.Ok(new RegisterPage<CurrentPartnerBalance>(baseRows.Select(r => r.ToDto()).ToList(), baseTotal));
        }

        var lower = search.Lower;
        var layoutAlt = search.LayoutAlt;
        var compactCode = search.CompactCode;
        var altCompactCode = search.AltCompactCode;
        var homoglyphCompact = search.HomoglyphCompactCode;
        var phoneDigits = search.PhoneDigits;
        var normFrom = SqlSearch.NormalizeFrom;
        var normTo = SqlSearch.NormalizeTo;
        var homoglyphFrom = SqlSearch.HomoglyphFrom;
        var homoglyphTo = SqlSearch.HomoglyphTo;
        var tokens = search.Tokens;
        var rawTokens = search.RawTokens;
        var altTokens = search.AltTokens;
        var homoglyphTokens = search.HomoglyphTokens;
        var translitTokens = search.TranslitTokens;
        var hasTokens = search.HasTokens;
        var hasRawTokens = search.HasRawTokens;
        var hasAltTokens = search.HasAltTokens;
        var hasHomoglyphTokens = search.HasHomoglyphTokens;
        var hasTranslitTokens = search.HasTranslitTokens;
        var hasPhoneDigits = search.HasPhoneDigits;
        var hasFallbackLiteral = search.HasFallbackLiteral;
        var allowFuzzy = search.AllowFuzzy;
        var fuzzyTerm = search.FuzzyTerm;
        var altFuzzyTerm = search.AltFuzzyTerm;
        var fuzzyThreshold = search.FuzzyThreshold;

        Task<List<CurrentPartnerBalancePagedRow>> QuerySearchPageAsync(int take, int skip) =>
            db.Database.SqlQuery<CurrentPartnerBalancePagedRow>($"""
                WITH prepared AS (
                    SELECT d.partner_id, p.title AS partner, d.org_id, o.title AS organization, d.currency,
                           d.receivable::text AS receivable, d.payable::text AS payable,
                           d.receivable AS receivable_numeric, d.payable AS payable_numeric,
                           translate(regexp_replace(lower(p.title), '[[:space:]  ]+', ' ', 'g'), {normFrom}, {normTo}) AS title_norm,
                           lower(trim(p.source_id)) AS source_id_norm,
                           regexp_replace(lower(p.source_id), '[^a-zа-яіїєґ0-9]+', '', 'g') AS source_id_compact,
                           translate(regexp_replace(lower(concat_ws(' ',
                               p.title,
                               coalesce(p.source_title, ''),
                               p.source_id,
                               coalesce(p.note, ''),
                               coalesce(p.details->'category'->>'title', ''),
                               o.title,
                               coalesce((SELECT string_agg(concat_ws(' ',
                                   alias.title,
                                   coalesce(alias.source_title, ''),
                                   alias.source_id,
                                   coalesce(alias.note, ''),
                                   coalesce(alias.details->'category'->>'title', '')
                               ), ' ') FROM accounting.partners alias WHERE alias.merged_into = p.id), '')
                           )), '[[:space:]  ]+', ' ', 'g'), {normFrom}, {normTo}) AS primary_text,
                           translate(regexp_replace(lower(concat_ws(' ',
                               p.title,
                               coalesce(p.source_title, ''),
                               p.source_id,
                               coalesce(p.note, ''),
                               coalesce(p.details->'category'->>'title', ''),
                               coalesce(p.details::text, ''),
                               o.title,
                               coalesce((SELECT string_agg(concat_ws(' ',
                                   alias.title,
                                   coalesce(alias.source_title, ''),
                                   alias.source_id,
                                   coalesce(alias.note, ''),
                                   coalesce(alias.details->'category'->>'title', ''),
                                   coalesce(alias.details::text, '')
                               ), ' ') FROM accounting.partners alias WHERE alias.merged_into = p.id), '')
                           )), '[[:space:]  ]+', ' ', 'g'), {normFrom}, {normTo}) AS full_text,
                           coalesce(p.details::text, '') AS details_text
                    FROM accounting.current_partner_balances d
                    JOIN accounting.partners p ON p.id = d.partner_id
                    JOIN accounting.references o ON o.id = d.org_id
                    WHERE (d.receivable > 0 OR d.payable > 0)
                      AND ({org}::uuid IS NULL OR d.org_id = {org}::uuid)
                      AND ({direction}::text IS DISTINCT FROM 'receivable' OR d.receivable > 0)
                      AND ({direction}::text IS DISTINCT FROM 'payable' OR d.payable > 0)
                ),
                scored AS (
                    SELECT pr.*,
                           (
                               pr.title_norm = {lower}
                               OR pr.source_id_norm = {lower}
                               OR ({compactCode} <> '' AND length({compactCode}) >= 2 AND pr.source_id_compact = {compactCode})
                               OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND translate(pr.source_id_compact, {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                           ) AS exact_match,
                           (
                               strpos(pr.title_norm, {lower}) = 1
                               OR strpos(pr.source_id_norm, {lower}) = 1
                               OR ({layoutAlt} <> '' AND strpos(pr.title_norm, {layoutAlt}) = 1)
                           ) AS prefix_match,
                           (
                               ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(pr.primary_text, tok) = 0))
                               OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(pr.primary_text, tok) = 0))
                           ) AS primary_tokens_match,
                           (
                               ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(pr.full_text, tok) = 0))
                               OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0))
                               OR ({hasFallbackLiteral} AND strpos(pr.full_text, {lower}) > 0)
                           ) AS all_tokens_match,
                           ({hasAltTokens} AND NOT EXISTS (SELECT 1 FROM unnest({altTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0)) AS alt_tokens_match,
                           ({hasHomoglyphTokens} AND NOT EXISTS (SELECT 1 FROM unnest({homoglyphTokens}) AS tok WHERE strpos(translate(pr.full_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0)) AS homoglyph_tokens_match,
                           ({hasTranslitTokens} AND NOT EXISTS (SELECT 1 FROM unnest({translitTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0)) AS translit_tokens_match,
                           ({hasPhoneDigits} AND strpos(regexp_replace(pr.details_text, '[^0-9]+', '', 'g'), {phoneDigits}) > 0) AS phone_match,
                           (
                               ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(pr.source_id_compact, {compactCode}) > 0)
                               OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 3 AND strpos(pr.source_id_compact, {altCompactCode}) > 0)
                               OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(pr.source_id_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                           ) AS code_partial_match,
                           GREATEST(
                               CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.primary_text) ELSE 0::real END,
                               CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.primary_text) ELSE 0::real END
                           ) AS fuzzy_score
                    FROM prepared pr
                ),
                matched AS (
                    SELECT s.partner_id, s.partner, s.org_id, s.organization, s.currency, s.receivable, s.payable,
                           s.receivable_numeric, s.payable_numeric,
                           CASE
                               WHEN s.exact_match THEN 5
                               WHEN s.prefix_match THEN 4
                               WHEN s.primary_tokens_match THEN 3
                               WHEN s.all_tokens_match THEN 2
                               WHEN s.alt_tokens_match OR s.homoglyph_tokens_match OR s.translit_tokens_match OR s.phone_match OR s.code_partial_match THEN 1
                               ELSE 0
                           END::int AS search_rank,
                           s.fuzzy_score
                    FROM scored s
                    WHERE s.exact_match
                       OR s.prefix_match
                       OR s.primary_tokens_match
                       OR s.all_tokens_match
                       OR s.alt_tokens_match
                       OR s.homoglyph_tokens_match
                       OR s.translit_tokens_match
                       OR s.phone_match
                       OR s.code_partial_match
                       OR ({allowFuzzy} AND s.fuzzy_score >= {fuzzyThreshold})
                )
                SELECT m.partner_id, m.partner, m.org_id, m.organization, m.currency, m.receivable, m.payable,
                       count(*) OVER()::int AS total_count
                FROM matched m
                ORDER BY
                    CASE WHEN {effectiveSort} = 'relevance' THEN m.search_rank END DESC,
                    CASE WHEN {effectiveSort} = 'relevance' THEN m.fuzzy_score END DESC,
                    CASE WHEN {effectiveSort} = 'partner_desc' THEN m.partner END DESC,
                    CASE WHEN {effectiveSort} = 'partner_desc' THEN m.partner_id END DESC,
                    CASE WHEN {effectiveSort} = 'receivable_desc' THEN m.receivable_numeric END DESC,
                    CASE WHEN {effectiveSort} = 'payable_desc' THEN m.payable_numeric END DESC,
                    CASE WHEN {effectiveSort} = 'org_asc' THEN m.organization END ASC,
                    CASE WHEN {effectiveSort} = 'org_asc' THEN m.org_id END ASC,
                    m.partner ASC, m.partner_id ASC, m.organization ASC, m.org_id ASC, m.currency ASC
                LIMIT {take} OFFSET {skip}
                """).ToListAsync(ct);

        var searchRows = await QuerySearchPageAsync(size, offset);
        var total = searchRows.Count > 0
            ? searchRows[0].TotalCount
            : (page > 1 ? ((await QuerySearchPageAsync(1, 0)).FirstOrDefault()?.TotalCount ?? 0) : 0);
        return Results.Ok(new RegisterPage<CurrentPartnerBalance>(searchRows.Select(r => r.ToDto()).ToList(), total));
    }

    private static Task<List<PartnerOpening>> List(Guid id, PoliValkoDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<PartnerOpening>($"""
            SELECT o.id,o.report_id,o.position,r.source_id,r.details#>>ARRAY['tables','0',(o.position-1)::text,'cells','0','value'] AS account,
                org.title AS organization,o.day,o.direction,o.amount::text,o.due::text,o.org_id
            FROM accounting.partner_opening_balances o JOIN accounting.balance_reports r ON r.id=o.report_id
            JOIN accounting.references org ON org.id=o.org_id WHERE o.partner_id={id}
            ORDER BY o.day,org.title,o.report_id,o.position
            """).ToListAsync(ct);

    private static Task<List<RecordedPayment>> Payments(Guid id, PoliValkoDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<RecordedPayment>($"""
            SELECT p.id,p.day,p.amount::text,p.method,coalesce(a.title,p.account_title) AS account_title,p.reference,p.account_id
            FROM accounting.invoice_payments p LEFT JOIN accounting.money_accounts a ON a.id=p.account_id
            WHERE p.opening_id={id} ORDER BY p.day,p.created_at,p.id
            """).ToListAsync(ct);

    private static async Task<IResult> Confirm(Guid id, ConfirmOpening input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        if (input.Direction is not ("receivable" or "payable")) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Lock the heading link and the row link (whichever exist) so the row cannot change owner meanwhile.
        await db.Database.SqlQuery<Guid>($"""
            SELECT l.partner_id AS "Value" FROM accounting.balance_partner_links l
            JOIN accounting.settlements s USING(report_id,heading_position)
            WHERE s.report_id={id} AND s.position={input.Position} FOR UPDATE OF l
            """).ToListAsync(ct);
        await db.Database.SqlQuery<Guid>($"""
            SELECT partner_id AS "Value" FROM accounting.balance_row_links
            WHERE report_id={id} AND position={input.Position} FOR UPDATE
            """).ToListAsync(ct);
        var source = (await db.Database.SqlQuery<OpeningSource>($"""
            SELECT s.heading_position,s.source_account,s.day,abs(s.closing) AS amount,coalesce(rl.partner_id,l.partner_id) AS partner_id
            FROM accounting.settlements s
            LEFT JOIN accounting.balance_partner_links l USING(report_id,heading_position)
            LEFT JOIN accounting.balance_row_links rl ON rl.report_id=s.report_id AND rl.position=s.position
            JOIN accounting.references org ON org.id={input.OrgId} AND org.kind='organization'
            WHERE s.report_id={id} AND s.position={input.Position} AND NOT s.footer AND s.day IS NOT NULL
                AND s.closing::text={input.Closing} AND s.closing<>0 AND s.closing=s.opening+s.outgoing-s.incoming
                AND NOT EXISTS (SELECT 1 FROM unnest(s.source_amounts) v WHERE strpos(trim(v),chr(10))>0)
                AND coalesce(rl.partner_id,l.partner_id)={input.PartnerId}
            """).ToListAsync(ct)).SingleOrDefault();
        if (source == null) return Conflict("Перевірте прив’язку, організацію, валюту й арифметику вибраного рядка.");
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.opening_reports VALUES({source.SourceAccount},{id}) ON CONFLICT DO NOTHING
            """, ct);
        var selected = await db.Database.SqlQuery<Guid>($"""
            SELECT report_id AS "Value" FROM accounting.opening_reports WHERE source_account={source.SourceAccount}
            """).SingleAsync(ct);
        if (selected != id) return Conflict("Для початкових боргів цього джерела вже використано інший звіт.");
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.partner_openings(report_id,position,heading_position,partner_id,org_id,direction,amount,day)
            VALUES({id},{input.Position},{source.HeadingPosition},{input.PartnerId},{input.OrgId},{input.Direction},{source.Amount},{source.Day})
            ON CONFLICT(report_id,position) DO NOTHING
            """, ct);
        var opening = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM accounting.partner_openings WHERE report_id={id} AND position={input.Position}
                AND org_id={input.OrgId} AND direction={input.Direction} AND partner_id={input.PartnerId}
            """).SingleOrDefaultAsync(ct);
        if (opening == Guid.Empty) return Conflict("Цей рядок уже підтвердили з іншими реквізитами.");
        if (inserted > 0)
        {
            audit.Record("accounting.partner_opened","PartnerOpening",opening.ToString(),new { ReportId=id, Input=input });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(opening);
    }
    private static IResult Conflict(string detail) => Results.Problem(detail:detail,statusCode:409);
}
