using System.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record TaxIncomeLine(Guid Id, DateOnly Day, string Kind, string Account, string Currency, string Amount,
    string Reference, Guid SourceId, string? OrderNumber, Guid? DocumentId, string Rule, string Treatment, string? Proof, Guid? Revision);
public sealed record TaxIncomeTotals(string Receipts, string Refunds, string Net, int Pending, int Total);
public sealed record TaxMonthClosure(DateTimeOffset ClosedAt, string ClosedBy);
public sealed record TaxIncomeMonth(TaxIncomeTotals Totals, List<TaxIncomeLine> Lines, TaxMonthClosure? Closure);
public sealed record ReviewTaxIncome(string Treatment, string Proof, Guid? ExpectedRevision);

internal static class TaxIncomeRegister
{
    internal static void Map(RouteGroupBuilder group)
    {
        var register = group.MapGroup("/organizations/{orgId:guid}/tax-income");
        register.MapGet("", List).WithName("ConsoleTaxIncomeRegister").Produces<TaxIncomeMonth>();
        register.MapPost("/close", Close).WithName("ConsoleCloseTaxMonth")
            .RequirePermission(PermissionKeys.AccountingPost).Produces<TaxMonthClosure>().ProducesProblem(409);
        register.MapPut("/{id:guid}/review", Review).WithName("ConsoleReviewTaxIncome")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
    }

    private sealed record TaxIncomePagedLine(
        Guid Id, DateOnly Day, string Kind, string Account, string Currency, string Amount,
        string Reference, Guid SourceId, string? OrderNumber, Guid? DocumentId, string Rule, string Treatment,
        string? Proof, Guid? Revision,
        string TotalReceipts, string TotalRefunds, string TotalNet, int TotalPending, int TotalCount)
    {
        public TaxIncomeLine ToLine() => new(Id, Day, Kind, Account, Currency, Amount, Reference, SourceId, OrderNumber, DocumentId, Rule, Treatment, Proof, Revision);
        public TaxIncomeTotals ToTotals() => new(TotalReceipts, TotalRefunds, TotalNet, TotalPending, TotalCount);
    }

    private static async Task<IResult> List(Guid orgId, DateOnly month, PoliValkoDbContext db, CancellationToken ct, int page = 1, int? pageSize = null)
    {
        var size = pageSize ?? 50;
        if (month.Day != 1 || month == new DateOnly(9999, 12, 1) || page is < 1 or > 1_000_000 || size is < 1 or > 200) return Results.BadRequest();
        var offset = (page - 1) * size;
        var end = month.AddMonths(1);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await AccountingEntry.Organizations(db).AnyAsync(o => o.Id == orgId.ToString(), ct)) return Results.NotFound();

        var closure = await ReadClosure(db, orgId, month, ct);
        List<TaxIncomePagedLine> paged;
        TaxIncomeTotals totals;

        if (closure is not null)
        {
            // Closed month: read directly from immutable snapshot table by PK (org_id, month) — skips tax_income_register completely.
            paged = await db.Database.SqlQuery<TaxIncomePagedLine>($"""
                WITH rows AS MATERIALIZED (
                    SELECT id, day, kind, account, currency, amount, reference, source_id, order_number, document_id,
                           rule, treatment, proof, revision
                    FROM accounting.tax_month_lines
                    WHERE org_id = {orgId} AND month = {month}
                ),
                agg AS (
                    SELECT coalesce(sum(amount) FILTER (WHERE treatment = 'receipt'), 0)::text AS total_receipts,
                           coalesce(-sum(amount) FILTER (WHERE treatment = 'refund'), 0)::text AS total_refunds,
                           coalesce(sum(amount) FILTER (WHERE treatment IN ('receipt', 'refund')), 0)::text AS total_net,
                           (count(*) FILTER (WHERE treatment IN ('review', 'profile', 'unmatched_transfer')))::int AS total_pending,
                           count(*)::int AS total_count
                    FROM rows
                )
                SELECT r.id, r.day, r.kind, r.account, r.currency, r.amount::text AS amount, r.reference, r.source_id,
                       r.order_number, r.document_id, r.rule, r.treatment, r.proof, r.revision,
                       a.total_receipts, a.total_refunds, a.total_net, a.total_pending, a.total_count
                FROM rows r
                CROSS JOIN agg a
                ORDER BY r.day DESC, r.id DESC
                LIMIT {size} OFFSET {offset}
                """).ToListAsync(ct);

            totals = paged.Count > 0
                ? paged[0].ToTotals()
                : (page > 1
                    ? await db.Database.SqlQuery<TaxIncomeTotals>($"""
                        SELECT coalesce(sum(amount) FILTER (WHERE treatment = 'receipt'), 0)::text AS receipts,
                               coalesce(-sum(amount) FILTER (WHERE treatment = 'refund'), 0)::text AS refunds,
                               coalesce(sum(amount) FILTER (WHERE treatment IN ('receipt', 'refund')), 0)::text AS net,
                               (count(*) FILTER (WHERE treatment IN ('review', 'profile', 'unmatched_transfer')))::int AS pending,
                               count(*)::int AS total
                        FROM accounting.tax_month_lines
                        WHERE org_id = {orgId} AND month = {month}
                        """).SingleAsync(ct)
                    : new TaxIncomeTotals("0", "0", "0", 0, 0));
        }
        else
        {
            // Open month: evaluate tax_income_register ONCE in a materialized CTE for both totals and page.
            paged = await db.Database.SqlQuery<TaxIncomePagedLine>($"""
                WITH rows AS MATERIALIZED (
                    SELECT id, day, kind, account, currency, amount, reference, source_id, order_number, document_id,
                           rule, treatment, proof, revision
                    FROM accounting.tax_income_register
                    WHERE org_id = {orgId} AND day >= {month} AND day < {end}
                ),
                agg AS (
                    SELECT coalesce(sum(amount) FILTER (WHERE treatment = 'receipt'), 0)::text AS total_receipts,
                           coalesce(-sum(amount) FILTER (WHERE treatment = 'refund'), 0)::text AS total_refunds,
                           coalesce(sum(amount) FILTER (WHERE treatment IN ('receipt', 'refund')), 0)::text AS total_net,
                           (count(*) FILTER (WHERE treatment IN ('review', 'profile', 'unmatched_transfer')))::int AS total_pending,
                           count(*)::int AS total_count
                    FROM rows
                )
                SELECT r.id, r.day, r.kind, r.account, r.currency, r.amount::text AS amount, r.reference, r.source_id,
                       r.order_number, r.document_id, r.rule, r.treatment, r.proof, r.revision,
                       a.total_receipts, a.total_refunds, a.total_net, a.total_pending, a.total_count
                FROM rows r
                CROSS JOIN agg a
                ORDER BY r.day DESC, r.id DESC
                LIMIT {size} OFFSET {offset}
                """).ToListAsync(ct);

            totals = paged.Count > 0
                ? paged[0].ToTotals()
                : (page > 1
                    ? await db.Database.SqlQuery<TaxIncomeTotals>($"""
                        SELECT coalesce(sum(amount) FILTER (WHERE treatment = 'receipt'), 0)::text AS receipts,
                               coalesce(-sum(amount) FILTER (WHERE treatment = 'refund'), 0)::text AS refunds,
                               coalesce(sum(amount) FILTER (WHERE treatment IN ('receipt', 'refund')), 0)::text AS net,
                               (count(*) FILTER (WHERE treatment IN ('review', 'profile', 'unmatched_transfer')))::int AS pending,
                               count(*)::int AS total
                        FROM accounting.tax_income_register
                        WHERE org_id = {orgId} AND day >= {month} AND day < {end}
                        """).SingleAsync(ct)
                    : new TaxIncomeTotals("0", "0", "0", 0, 0));
        }

        await tx.CommitAsync(ct);
        return Results.Ok(new TaxIncomeMonth(totals, paged.Select(r => r.ToLine()).ToList(), closure));
    }

    private static Task<TaxMonthClosure?> ReadClosure(PoliValkoDbContext db, Guid orgId, DateOnly month, CancellationToken ct) =>
        db.Database.SqlQuery<TaxMonthClosure>($"""
            SELECT closed_at,closed_by FROM accounting.tax_month_closures WHERE org_id={orgId} AND month={month}
            """).SingleOrDefaultAsync(ct);

    private static async Task<IResult> Close(Guid orgId, DateOnly month, HttpContext http, PoliValkoDbContext db,
        IAuditLog audit, CancellationToken ct)
    {
        if (month.Day != 1 || month == new DateOnly(9999, 12, 1)) return Results.BadRequest();
        var end = month.AddMonths(1);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await AccountingEntry.Organizations(db).AnyAsync(o => o.Id == orgId.ToString(), ct)) return Results.NotFound();
        await db.Database.ExecuteSqlAsync($"SELECT accounting.lock_tax_organization({orgId},true)", ct);
        var existing = await ReadClosure(db, orgId, month, ct);
        if (existing is not null) return Results.Ok(existing);
        if (!await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.organization_tax_profiles WHERE org_id={orgId} AND effective_from<{end}
            """).AnyAsync(ct))
            return Results.Conflict(new { title = "Спочатку вкажіть податковий профіль організації для цього місяця." });
        if (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.unallocated_money WHERE org_id={orgId} AND day>={month} AND day<{end}
            """).AnyAsync(ct))
            return Results.Conflict(new { title = "Рознесіть платежі цього ФОП за місяць перед закриттям." });
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.tax_month_closures(org_id,month,closed_by) VALUES({orgId},{month},{http.User.StaffName()})
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.tax_month_lines(month,id,org_id,day,kind,account,currency,amount,reference,source_id,
                order_number,document_id,rule,treatment,proof,revision)
            SELECT {month},id,org_id,day,kind,account,currency,amount,reference,source_id,order_number,document_id,
                rule,treatment,proof,revision FROM accounting.tax_income_register WHERE org_id={orgId} AND day>={month} AND day<{end}
            """, ct);
        if (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.tax_month_lines WHERE org_id={orgId} AND month={month}
            AND treatment IN ('review','profile','unmatched_transfer')
            """).AnyAsync(ct))
            return Results.Conflict(new { title = "Завершіть звірку рядків реєстру перед закриттям місяця." });
        var closed = await ReadClosure(db, orgId, month, ct);
        audit.Record("accounting.tax_month_closed", "Organization", orgId.ToString(), new { month, closed });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(closed);
    }

    private sealed record Reviewable(DateOnly Day, string Rule, decimal Amount, string Treatment, string? Proof, Guid? Revision, Guid? DocumentId);

    private static async Task<IResult> Review(Guid orgId, Guid id, ReviewTaxIncome input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var proof = input.Proof?.Trim();
        if (input.Treatment is not ("receipt" or "refund" or "excluded") || proof is not { Length: > 0 and <= 300 })
            return Results.BadRequest(new { title = "Вкажіть рішення й підставу за первинним документом." });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var lockedTx = await db.Database.SqlQuery<Guid>($"""
            SELECT t.id AS "Value" FROM accounting.money_transactions t JOIN accounting.money_accounts a ON a.id=t.account_id
            WHERE t.id={id} AND a.org_id={orgId} FOR UPDATE OF t
            """).ToListAsync(ct);
        var isDocumentEntry = false;
        if (lockedTx.Count == 0)
        {
            var docRow = await db.Database.SqlQuery<Guid?>($"""
                SELECT document_id AS "Value" FROM accounting.tax_income_register
                WHERE id={id} AND org_id={orgId} AND document_id IS NOT NULL
                LIMIT 1
                """).SingleOrDefaultAsync(ct);
            if (docRow is not { } docId) return Results.NotFound();
            var lockedDoc = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM accounting.documents WHERE id={docId} FOR UPDATE
                """).ToListAsync(ct);
            if (lockedDoc.Count == 0) return Results.NotFound();
            isDocumentEntry = true;
        }
        var row = await db.Database.SqlQuery<Reviewable>($"""
            SELECT day,rule,amount,treatment,proof,revision,document_id FROM accounting.tax_income_register WHERE id={id} AND org_id={orgId}
            """).SingleAsync(ct);
        if (row.Rule != "review" || (input.Treatment == "receipt" && row.Amount <= 0) || (input.Treatment == "refund" && row.Amount >= 0))
            return Results.BadRequest(new { title = "Це рішення не відповідає виду операції або напряму руху." });
        if (row.Treatment == input.Treatment && row.Proof == proof) return Results.Ok(row.Revision);
        if (row.Revision != input.ExpectedRevision) return Results.Conflict(new { title = "Рішення вже змінено. Оновіть реєстр." });
        await db.Database.ExecuteSqlAsync($"SELECT accounting.check_tax_period({orgId},{row.Day},{row.Day})", ct);
        var revision = Guid.NewGuid();
        if (isDocumentEntry)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.tax_income_document_reviews(entry_id,document_id,treatment,proof,revision)
                VALUES({id},{row.DocumentId!.Value},{input.Treatment},{proof},{revision})
                ON CONFLICT(entry_id) DO UPDATE SET treatment=EXCLUDED.treatment,proof=EXCLUDED.proof,revision=EXCLUDED.revision
                """, ct);
        }
        else
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.tax_income_reviews(transaction_id,treatment,proof,revision) VALUES({id},{input.Treatment},{proof},{revision})
                ON CONFLICT(transaction_id) DO UPDATE SET treatment=EXCLUDED.treatment,proof=EXCLUDED.proof,revision=EXCLUDED.revision
                """, ct);
        }
        audit.Record("accounting.tax_income_reviewed", isDocumentEntry ? "AccountingDocument" : "MoneyTransaction", id.ToString(),
            new { orgId, before = row, input.Treatment, proof, revision });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(revision);
    }
}
