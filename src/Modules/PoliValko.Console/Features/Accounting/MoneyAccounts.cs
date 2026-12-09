using System.Data;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record MoneyAccountRow(
    Guid Id,
    Guid OrgId,
    string Organization,
    string Title,
    string Kind,
    string Currency,
    string? Iban,
    string OpeningBalance,
    DateOnly OpeningDay,
    string Balance,
    string InTransit,
    bool IsArchived,
    int TransactionCount);

public sealed record MoneyAccountOptionRow(
    Guid Id,
    Guid OrgId,
    string Organization,
    string Title,
    string Kind,
    string Currency,
    DateOnly OpeningDay,
    bool IsArchived);

public sealed record CreateMoneyAccountRequest(
    Guid OrgId,
    string Title,
    string Kind,
    string? Iban,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal OpeningBalance,
    DateOnly OpeningDay,
    Guid? Id = null);

public sealed record UpdateMoneyAccountRequest(
    string Title,
    string? Iban,
    bool IsArchived,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? OpeningBalance = null,
    DateOnly? OpeningDay = null);
public sealed record UnallocatedMoneyRow(Guid Id, DateOnly Day, string Kind, string Document, string? AccountTitle, string Reference, decimal Amount, string? AccountKind, Guid? OrgId, Guid? OrderId);
public sealed record AllocateMoneyRequest(Guid AccountId);
public sealed record UnallocatedMoneyTotals(int Count, decimal Incoming, decimal Outgoing);
public sealed record UnallocatedMoneyPage(UnallocatedMoneyTotals Totals, List<UnallocatedMoneyRow> Items);

public sealed record MoneyTransactionRow(
    Guid Id,
    Guid AccountId,
    string AccountTitle,
    string AccountKind,
    Guid OrgId,
    string Organization,
    DateOnly Day,
    DateOnly? ValueDay,
    string Kind,
    string Amount,
    string? Category,
    string Reference,
    string? Note,
    Guid? TransferPairId,
    Guid? InvoicePaymentId,
    Guid? OrderId,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    bool CanDelete);

public sealed record CreateMoneyTransactionRequest(
    Guid Id,
    Guid AccountId,
    DateOnly Day,
    string Kind,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount,
    string? Category,
    string Reference,
    string? Note,
    Guid? ExpenseCategoryId = null);

public sealed record CreateMoneyTransferRequest(
    Guid Id,
    Guid FromAccountId,
    Guid ToAccountId,
    DateOnly Day,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount,
    string Reference,
    string? Note);

internal sealed record AccountLockInfo(Guid Id, Guid OrgId, string Title, string Kind, string Currency, DateOnly OpeningDay, bool IsArchived);
internal sealed record ExistingTx(Guid Id, Guid AccountId, DateOnly Day, string Kind, decimal Amount, string? Category, string Reference, string? Note);
internal sealed record DeletableTx(Guid Id, Guid AccountId, DateOnly Day, string Kind, decimal Amount, Guid? TransferPairId,
    Guid? InvoicePaymentId, Guid? OrderId, Guid? OrderPaymentId, Guid? OrderRefundId, string Reference);

internal static class MoneyAccounts
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/accounts", ListAccounts).WithName("ConsoleListMoneyAccounts")
            .RequirePermission(PermissionKeys.FinanceAccountsView).Produces<List<MoneyAccountRow>>();
        group.MapGet("/accounts/options", ListAccountOptions).WithName("ConsoleListMoneyAccountOptions")
            .RequirePermission(PermissionKeys.AccountingPay, PermissionKeys.FinanceAccountsView)
            .Produces<List<MoneyAccountOptionRow>>();
        group.MapGet("/unallocated-money", UnallocatedMoney).WithName("ConsoleUnallocatedMoney")
            .RequirePermission(PermissionKeys.FinanceAccountsView).Produces<UnallocatedMoneyPage>();
        group.MapPost("/unallocated-money/{kind}/{id:guid}/allocate", AllocateMoney).WithName("ConsoleAllocateMoney")
            .RequirePermission(PermissionKeys.AccountingPay).Produces<Guid>().ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/accounts", CreateAccount).WithName("ConsoleCreateMoneyAccount")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<MoneyAccountRow>();
        group.MapPut("/accounts/{id:guid}", UpdateAccount).WithName("ConsoleUpdateMoneyAccount")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<MoneyAccountRow>();
        group.MapGet("/money-transactions", ListTransactions).WithName("ConsoleListMoneyTransactions")
            .RequirePermission(PermissionKeys.FinanceAccountsView).Produces<RegisterPage<MoneyTransactionRow>>();
        group.MapPost("/money-transactions", CreateTransaction).WithName("ConsoleCreateMoneyTransaction")
            .RequirePermission(PermissionKeys.AccountingPay).Produces<Guid>();
        group.MapPost("/money-transfers", CreateTransfer).WithName("ConsoleCreateMoneyTransfer")
            .RequirePermission(PermissionKeys.AccountingPay).Produces<Guid>();
        group.MapDelete("/money-transactions/{id:guid}", DeleteTransaction).WithName("ConsoleDeleteMoneyTransaction")
            .RequirePermission(PermissionKeys.AccountingPost).Produces<Guid>();
    }

    private static async Task<IResult> UnallocatedMoney(PoliValkoDbContext db, CancellationToken ct, int page = 1, int? pageSize = null)
    {
        if (page is < 1 or > 1_000_000) return Results.BadRequest();
        var size = pageSize ?? 50;
        if (size is < 1 or > 200) return Results.BadRequest();
        var offset = (page - 1) * size;
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var totals = await db.Database.SqlQuery<UnallocatedMoneyTotals>($"""
            SELECT count(*)::int AS count,coalesce(sum(amount) FILTER (WHERE amount>0),0) AS incoming,
                   coalesce(-sum(amount) FILTER (WHERE amount<0),0) AS outgoing FROM accounting.unallocated_money
            """).SingleAsync(ct);
        var items = await db.Database.SqlQuery<UnallocatedMoneyRow>($"""
            SELECT id,day,kind,document,account_title,reference,amount,account_kind,org_id,order_id FROM accounting.unallocated_money
            ORDER BY day DESC,kind,id LIMIT {size} OFFSET {offset}
            """).ToListAsync(ct);
        await snapshot.CommitAsync(ct);
        return Results.Ok(new UnallocatedMoneyPage(totals, items));
    }

    private static async Task<IResult> AllocateMoney(string kind, Guid id, AllocateMoneyRequest request, HttpContext http,
        PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var result = await AllocateInTransaction(kind, id, request, http, db, audit, ct);
        if (result is IStatusCodeHttpResult { StatusCode: 200 })
            await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<IResult> AllocateInTransaction(string kind, Guid id, AllocateMoneyRequest request, HttpContext http,
        PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        if (request.AccountId == Guid.Empty || kind is not ("order_payment" or "order_refund" or "card_payment" or "card_refund" or "invoice_payment" or "opening_payment"))
            return Results.BadRequest();
        var orderPayment = kind is "order_payment" or "card_payment";
        var orderRefund = kind is "order_refund" or "card_refund";
        var opening = kind == "opening_payment";
        var sources = kind switch
        {
            "card_payment" => db.Database.SqlQuery<Guid>($"SELECT payment_id AS \"Value\" FROM accounting.card_payment_sources WHERE payment_id={id} FOR UPDATE"),
            "order_payment" => db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM ordering.order_manual_payments WHERE id={id} FOR UPDATE"),
            "order_refund" or "card_refund" => db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM ordering.order_refunds WHERE id={id} AND method={(kind == "card_refund" ? "Provider" : "Manual")} AND status='Succeeded' FOR UPDATE"),
            _ => db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM accounting.invoice_payments WHERE id={id} AND (opening_id IS NOT NULL)={opening} FOR UPDATE"),
        };
        var found = await sources.ToListAsync(ct);
        if (found.Count == 0) return Results.NotFound();
        Guid? orderPaymentId = orderPayment ? id : null;
        Guid? orderRefundId = orderRefund ? id : null;
        Guid? invoicePaymentId = !orderPayment && !orderRefund ? id : null;
        var linked = await db.Database.SqlQuery<Guid>($"""
            SELECT account_id AS "Value" FROM accounting.money_transactions
            WHERE invoice_payment_id={invoicePaymentId}::uuid OR order_payment_id={orderPaymentId}::uuid OR order_refund_id={orderRefundId}::uuid
            """).ToListAsync(ct);
        if (linked.Count != 0)
            return linked.Single() == request.AccountId ? Results.Ok(id) : Conflict("Операцію вже віднесено до іншого рахунку.");

        var item = await db.Database.SqlQuery<UnallocatedMoneyRow>($"""
            SELECT id,day,kind,document,account_title,reference,amount,account_kind,org_id,order_id
            FROM accounting.unallocated_money WHERE id={id} AND kind={kind}
            """).SingleOrDefaultAsync(ct);
        if (item is null) return Results.NotFound();
        if (kind == "card_refund" && !item.OrgId.HasValue)
            return Conflict("Спочатку рознесіть карткову оплату й перевірте її одержувача.");
        var account = await LoadAccountAsync(db, request.AccountId, forUpdate: true, ct);
        if (account is null || account.IsArchived || account.OpeningDay > item.Day ||
            (item.OrgId.HasValue && item.OrgId != account.OrgId) || (item.AccountKind is not null && item.AccountKind != account.Kind))
            return Conflict("Оберіть активний рахунок відповідного типу та організації, відкритий на дату операції.");

        var entry = Guid.CreateVersion7();
        var ledgerKind = orderPayment ? "order_payment" : orderRefund ? "order_refund" : "invoice_payment";
        var category = kind is "card_payment" or "card_refund" ? "Рознесення карткової операції" : "Рознесення історичної операції";
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_transactions(id,account_id,day,kind,amount,category,reference,note,
                invoice_payment_id,order_id,order_payment_id,order_refund_id,created_by)
            VALUES({entry},{account.Id},{item.Day},{ledgerKind},{item.Amount},{category},
                {item.Document},{item.Reference},{invoicePaymentId},{item.OrderId},{orderPaymentId},{orderRefundId},{http.User.StaffName()})
            """, ct);
        if (kind == "order_payment")
            await db.Database.ExecuteSqlAsync($"UPDATE ordering.order_manual_payments SET account_id={account.Id} WHERE id={id}", ct);
        else if (invoicePaymentId.HasValue)
            await db.Database.ExecuteSqlAsync($"UPDATE accounting.invoice_payments SET account_id={account.Id} WHERE id={id}", ct);
        audit.Record("accounting.money_allocated", "MoneyTransaction", entry.ToString(),
            new { kind, sourceId = id, accountId = account.Id, originalAccountTitle = item.AccountTitle, item.Amount });
        await db.SaveChangesAsync(ct);
        return Results.Ok(id);
    }

    internal static async Task<AccountLockInfo?> LoadAccountAsync(PoliValkoDbContext db, Guid id, bool forUpdate, CancellationToken ct) =>
        forUpdate
            ? (await db.Database.SqlQuery<AccountLockInfo>($"""
                SELECT id,org_id,title,kind,currency,opening_day,is_archived
                FROM accounting.money_accounts WHERE id={id} FOR UPDATE
                """).ToListAsync(ct)).SingleOrDefault()
            : (await db.Database.SqlQuery<AccountLockInfo>($"""
                SELECT id,org_id,title,kind,currency,opening_day,is_archived
                FROM accounting.money_accounts WHERE id={id}
                """).ToListAsync(ct)).SingleOrDefault();

    private static async Task<IResult> ListAccounts(
        PoliValkoDbContext db, Guid? org, string? kind, DateOnly? asOf, bool includeArchived = false, CancellationToken ct = default)
    {
        if (kind is not (null or "cash" or "bank")) return Results.BadRequest();
        var rows = AccountRows(db, asOf);
        if (org.HasValue) rows = rows.Where(a => a.OrgId == org);
        if (kind is not null) rows = rows.Where(a => a.Kind == kind);
        if (!includeArchived) rows = rows.Where(a => !a.IsArchived);
        return Results.Ok(await rows.OrderBy(a => a.IsArchived).ThenBy(a => a.Organization)
            .ThenBy(a => a.Kind).ThenBy(a => a.Title).ThenBy(a => a.Id).ToListAsync(ct));
    }

    private static async Task<IResult> ListAccountOptions(
        PoliValkoDbContext db, Guid? org, string? kind, CancellationToken ct = default)
    {
        if (kind is not (null or "cash" or "bank")) return Results.BadRequest();
        var rows = db.Database.SqlQuery<MoneyAccountOptionRow>($"""
            SELECT a.id, a.org_id, o.title AS organization, a.title, a.kind, a.currency, a.opening_day, a.is_archived
            FROM accounting.money_accounts a
            JOIN accounting.references o ON o.id = a.org_id
            WHERE NOT a.is_archived
            """);
        if (org.HasValue) rows = rows.Where(a => a.OrgId == org);
        if (kind is not null) rows = rows.Where(a => a.Kind == kind);
        return Results.Ok(await rows.OrderBy(a => a.Organization)
            .ThenBy(a => a.Kind).ThenBy(a => a.Title).ThenBy(a => a.Id).ToListAsync(ct));
    }

    private static IQueryable<MoneyAccountRow> AccountRows(PoliValkoDbContext db, DateOnly? asOf) =>
        db.Database.SqlQuery<MoneyAccountRow>($"""
            WITH acct_map AS MATERIALIZED (
                SELECT DISTINCT ON (ma.org_id, ma.kind)
                       ma.id, ma.kind, ma.org_id, lower(o.source_id) AS org_src
                FROM accounting.money_accounts ma
                JOIN accounting.references o
                  ON o.id = ma.org_id AND o.kind = 'organization' AND o.source_account = 'valko-dntrade' AND o.source_id IS NOT NULL
                WHERE NOT ma.is_archived
                ORDER BY ma.org_id, ma.kind, ma.id
            ),
            dntrade_legs AS (
                SELECT a.id AS account_id,
                       d.day,
                       round(leg.amount, 2) AS amount
                FROM accounting.documents d
                CROSS JOIN LATERAL (
                    SELECT 'cash'::text AS leg_kind,
                           CASE WHEN lower(coalesce(d.details->>'payment_type', '')) = 'mixed'
                                THEN d.total - coalesce(accounting.stock_number(d.details->>'cashless'), 0)
                                ELSE d.total
                           END AS amount
                    WHERE d.entity_type = 'receipt' AND lower(coalesce(d.details->>'payment_type', 'cash')) <> 'cashless'
                    UNION ALL
                    SELECT 'bank',
                           CASE WHEN lower(coalesce(d.details->>'payment_type', '')) = 'mixed'
                                THEN coalesce(accounting.stock_number(d.details->>'cashless'), 0)
                                ELSE d.total
                           END
                    WHERE d.entity_type = 'receipt' AND lower(coalesce(d.details->>'payment_type', '')) IN ('cashless', 'mixed')
                    UNION ALL
                    SELECT CASE WHEN lower(coalesce(d.details->>'payment_type', '')) = 'cashless' THEN 'bank' ELSE 'cash' END,
                           -d.total
                    WHERE d.entity_type = 'customerReturn'
                    UNION ALL
                    SELECT 'cash', d.total
                    WHERE d.entity_type = 'cashOrder' AND lower(coalesce(d.kind, '')) IN ('in', 'in_start')
                    UNION ALL
                    SELECT 'cash', -d.total
                    WHERE d.entity_type = 'cashOrder' AND lower(coalesce(d.kind, '')) IN ('correct', 'out', 'costs_out', 'advance')
                    UNION ALL
                    SELECT 'bank', d.total
                    WHERE d.entity_type = 'bankPayment' AND lower(coalesce(d.kind, '')) = 'in'
                    UNION ALL
                    SELECT 'bank', -d.total
                    WHERE d.entity_type = 'bankPayment' AND lower(coalesce(d.kind, '')) IN ('out', 'salary', 'costs_out')
                ) leg
                JOIN acct_map a
                  ON a.org_src = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
                 AND a.kind = leg.leg_kind
                WHERE d.source_account = 'valko-dntrade'
                  AND d.status = 'active'
                  AND d.day IS NOT NULL
                  AND d.total IS NOT NULL
                  AND d.total <> 0
                  AND d.entity_type IN ('receipt', 'customerReturn', 'cashOrder', 'bankPayment')
                  AND round(leg.amount, 2) <> 0
            ),
            dntrade_stats AS (
                SELECT account_id,
                       count(*) FILTER (WHERE {asOf}::date IS NULL OR day <= {asOf})::int AS cnt_upto,
                       coalesce(sum(amount) FILTER (WHERE {asOf}::date IS NOT NULL AND day > {asOf}), 0) AS delta_after
                FROM dntrade_legs
                GROUP BY account_id
            )
            SELECT a.id, a.org_id, o.title AS organization, a.title, a.kind, a.currency, a.iban,
                a.opening_balance::text, a.opening_day,
                round(a.opening_balance + coalesce(t.delta, 0) - coalesce(dn.delta_after, 0), 2)::text AS balance,
                round(coalesce(t.pending, 0), 2)::text AS in_transit,
                a.is_archived, (coalesce(t.cnt, 0) + coalesce(dn.cnt_upto, 0))::int AS transaction_count
            FROM accounting.money_accounts a
            JOIN accounting.references o ON o.id = a.org_id
            LEFT JOIN dntrade_stats dn ON dn.account_id = a.id
            LEFT JOIN LATERAL (
                SELECT sum(amount) FILTER (WHERE value_day IS NOT NULL AND ({asOf}::date IS NULL OR value_day <= {asOf})) AS delta,
                    sum(amount) FILTER (WHERE value_day IS NULL OR value_day > {asOf}::date) AS pending,
                    count(*) AS cnt
                FROM accounting.money_value_dates
                WHERE account_id = a.id AND ({asOf}::date IS NULL OR day <= {asOf})
            ) t ON true
            WHERE ({asOf}::date IS NULL OR a.opening_day <= {asOf} OR coalesce(dn.cnt_upto, 0) > 0)
            """);

    private static async Task<IResult> CreateAccount(
        CreateMoneyAccountRequest request, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var title = request.Title?.Trim() ?? "";
        var iban = string.IsNullOrWhiteSpace(request.Iban) ? null : request.Iban.Trim().Replace(" ", "").ToUpperInvariant();
        if (request.OrgId == Guid.Empty || title.Length is 0 or > 150 || request.Kind is not ("cash" or "bank") ||
            request.OpeningDay == default || decimal.Round(request.OpeningBalance, 2) != request.OpeningBalance ||
            (iban is { Length: > 40 }))
            return Results.BadRequest(new { title = "Вкажіть організацію, назву (до 150 символів), тип (каса або банк), дату й початковий залишок." });
        if (request.Kind == "cash") iban = null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var orgExists = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.references WHERE id={request.OrgId} AND kind='organization'
            """).AnyAsync(ct);
        if (!orgExists) return Conflict("Організацію не знайдено.");

        var id = request.Id is { } provided && provided != Guid.Empty ? provided : Guid.CreateVersion7();
        var duplicate = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.money_accounts
            WHERE org_id={request.OrgId} AND lower(trim(title))=lower({title}) AND NOT is_archived
            """).AnyAsync(ct);
        if (duplicate) return Conflict("У цієї організації вже є активна каса або рахунок із такою назвою.");

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_accounts(id, org_id, title, kind, currency, iban, opening_balance, opening_day, is_archived)
            VALUES({id}, {request.OrgId}, {title}, {request.Kind}, 'UAH', {iban}, {request.OpeningBalance}, {request.OpeningDay}, false)
            """, ct);

        audit.Record("accounting.money_account_created", "MoneyAccount", id.ToString(),
            new { request.OrgId, title, request.Kind, iban, request.OpeningBalance, request.OpeningDay });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var created = await ReadSingleAccountAsync(db, id, ct);
        return Results.Ok(created);
    }

    private static async Task<IResult> UpdateAccount(
        Guid id, UpdateMoneyAccountRequest request, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var title = request.Title?.Trim() ?? "";
        var iban = string.IsNullOrWhiteSpace(request.Iban) ? null : request.Iban.Trim().Replace(" ", "").ToUpperInvariant();
        if (title.Length is 0 or > 150 || (iban is { Length: > 40 }))
            return Results.BadRequest(new { title = "Вкажіть назву (до 150 символів) і коректний IBAN (до 40 символів)." });
        if (request.OpeningBalance is { } ob && decimal.Round(ob, 2) != ob)
            return Results.BadRequest(new { title = "Початковий залишок має бути з точністю до копійки." });
        if (request.OpeningDay is { } od && od == default)
            return Results.BadRequest(new { title = "Вкажіть коректну дату початкового залишку." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var current = await LoadAccountAsync(db, id, forUpdate: true, ct);
        if (current is null) return Results.NotFound();
        if (current.Kind == "cash") iban = null;

        if (!request.IsArchived)
        {
            var duplicate = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.money_accounts
                WHERE org_id={current.OrgId} AND id<>{id} AND lower(trim(title))=lower({title}) AND NOT is_archived
                """).AnyAsync(ct);
            if (duplicate) return Conflict("У цієї організації вже є активна каса або рахунок із такою назвою.");
        }

        if (request.OpeningDay is { } newOpeningDay && newOpeningDay != current.OpeningDay)
        {
            var earliestTxDay = await db.Database.SqlQuery<DateOnly?>($"""
                SELECT min(day) AS "Value" FROM accounting.money_transactions WHERE account_id={id}
                """).SingleAsync(ct);
            if (earliestTxDay is { } firstDay && newOpeningDay > firstDay)
                return Conflict($"Дата початкового залишку не може бути пізнішою за першу операцію по рахунку ({firstDay:yyyy-MM-dd}).");
        }

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.money_accounts
            SET title={title},
                iban={iban},
                is_archived={request.IsArchived},
                opening_balance=coalesce({request.OpeningBalance}, opening_balance),
                opening_day=coalesce({request.OpeningDay}, opening_day)
            WHERE id={id}
            """, ct);

        audit.Record("accounting.money_account_updated", "MoneyAccount", id.ToString(),
            new { title, iban, request.IsArchived, request.OpeningBalance, request.OpeningDay });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var updated = await ReadSingleAccountAsync(db, id, ct);
        return Results.Ok(updated);
    }

    private static Task<MoneyAccountRow> ReadSingleAccountAsync(PoliValkoDbContext db, Guid id, CancellationToken ct) =>
        AccountRows(db, null).SingleAsync(a => a.Id == id, ct);

    private sealed record MoneyTransactionScoredRow(
        Guid Id,
        Guid AccountId,
        string AccountTitle,
        string AccountKind,
        Guid OrgId,
        string Organization,
        DateOnly Day,
        DateOnly? ValueDay,
        string Kind,
        string Amount,
        string? Category,
        string Reference,
        string? Note,
        Guid? TransferPairId,
        Guid? InvoicePaymentId,
        Guid? OrderId,
        string CreatedBy,
        DateTimeOffset CreatedAt,
        bool CanDelete,
        decimal AmountNumeric,
        int SearchRank,
        float FuzzyScore)
    {
        public MoneyTransactionRow ToDto() => new(
            Id, AccountId, AccountTitle, AccountKind, OrgId, Organization, Day, ValueDay, Kind, Amount,
            Category, Reference, Note, TransferPairId, InvoicePaymentId, OrderId, CreatedBy, CreatedAt, CanDelete);
    }

    private static async Task<IResult> ListTransactions(
        PoliValkoDbContext db,
        Guid? accountId = null,
        Guid? org = null,
        string? kind = null,
        DateOnly? from = null,
        DateOnly? to = null,
        string? q = null,
        int page = 1,
        int? pageSize = null,
        string? sort = null,
        CancellationToken ct = default)
    {
        kind = AccountingSearch.NullIfBlank(kind);
        sort = AccountingSearch.NullIfBlank(sort)?.ToLowerInvariant();
        if (page is < 1 or > 1_000_000 || q is { Length: > 160 } || from > to ||
            kind is not (null or "income" or "expense" or "transfer_in" or "transfer_out" or "invoice_payment" or "order_payment" or "order_refund") ||
            sort is not (null or "day_desc" or "day_asc" or "amount_desc" or "amount_asc" or "account_asc" or "relevance"))
            return Results.BadRequest();

        var size = AccountingSearch.ClampPageSize(pageSize);
        var search = AccountingSearch.Build(q, enableBarcodeParsing: false);

        IQueryable<MoneyTransactionScoredRow> query;
        if (!search.HasQuery)
        {
            query = db.Database.SqlQuery<MoneyTransactionScoredRow>($"""
                WITH acct_map AS MATERIALIZED (
                    SELECT DISTINCT ON (ma.org_id, ma.kind)
                           ma.id, ma.title, ma.kind, ma.org_id,
                           lower(o.source_id) AS org_src, o.title AS organization
                    FROM accounting.money_accounts ma
                    JOIN accounting.references o
                      ON o.id = ma.org_id AND o.kind = 'organization' AND o.source_account = 'valko-dntrade' AND o.source_id IS NOT NULL
                    WHERE NOT ma.is_archived
                    ORDER BY ma.org_id, ma.kind, ma.id
                ),
                dntrade_primary AS (
                    SELECT
                        d.id,
                        a.id AS account_id,
                        a.title AS account_title,
                        a.kind AS account_kind,
                        a.org_id,
                        a.organization,
                        d.day,
                        d.day AS value_day,
                        CASE
                            WHEN d.entity_type = 'receipt' THEN 'order_payment'
                            WHEN d.entity_type = 'customerReturn' THEN 'order_refund'
                            WHEN (d.entity_type = 'cashOrder' AND d.kind IN ('in', 'in_start'))
                              OR (d.entity_type = 'bankPayment' AND d.kind = 'in') THEN 'income'
                            ELSE 'expense'
                        END AS kind,
                        round(CASE
                            WHEN d.entity_type = 'receipt' AND lower(coalesce(d.details->>'payment_type', '')) = 'mixed'
                                THEN d.total - coalesce(accounting.stock_number(d.details->>'cashless'), 0)
                            WHEN d.entity_type = 'receipt' THEN d.total
                            WHEN d.entity_type = 'customerReturn' THEN -d.total
                            WHEN (d.entity_type = 'cashOrder' AND lower(coalesce(d.kind, '')) IN ('in', 'in_start'))
                              OR (d.entity_type = 'bankPayment' AND lower(coalesce(d.kind, '')) = 'in') THEN d.total
                            ELSE -d.total
                        END, 2) AS amount_numeric,
                        CASE
                            WHEN d.entity_type = 'receipt' AND d.details->>'payment_type' = 'cashless' THEN 'Продаж карткою (DNTrade)'
                            WHEN d.entity_type = 'receipt' THEN 'Продаж готівкою (DNTrade)'
                            WHEN d.entity_type = 'customerReturn' THEN 'Повернення покупцю (DNTrade)'
                            WHEN d.entity_type = 'cashOrder' AND d.kind IN ('in', 'in_start') THEN 'Внесення в касу (DNTrade)'
                            WHEN d.entity_type = 'cashOrder' AND d.kind = 'correct' THEN 'Інкасація / вилучення (DNTrade)'
                            WHEN d.entity_type = 'cashOrder' THEN coalesce(nullif(btrim(d.details->'cost'->>'title'), ''), 'Видача з каси (DNTrade)')
                            WHEN d.entity_type = 'bankPayment' AND d.kind = 'in' THEN 'Надходження на рахунок (DNTrade)'
                            WHEN d.entity_type = 'bankPayment' AND d.kind = 'salary' THEN 'Зарплата (DNTrade)'
                            ELSE 'Списання з рахунку (DNTrade)'
                        END AS category,
                        CASE
                            WHEN d.entity_type = 'receipt' THEN 'Чек №' || coalesce(d.number, d.source_id)
                            WHEN d.entity_type = 'customerReturn' THEN 'Повернення №' || coalesce(d.number, d.source_id)
                            WHEN d.entity_type = 'cashOrder' AND d.kind IN ('in', 'in_start') THEN 'ПКО №' || coalesce(d.number, d.source_id)
                            WHEN d.entity_type = 'cashOrder' AND d.kind = 'correct' THEN 'Вилучення №' || coalesce(d.number, d.source_id)
                            WHEN d.entity_type = 'cashOrder' THEN 'ВКО №' || coalesce(d.number, d.source_id)
                            ELSE 'Банк №' || coalesce(d.number, d.source_id)
                        END AS reference,
                        nullif(btrim(concat_ws(' · ',
                            CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець')
                                 THEN NULL
                                 ELSE nullif(btrim(d.partner_title), '')
                            END,
                            nullif(btrim(d.details->>'note'), '')
                        )), '') AS note,
                        CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL
                             THEN btrim(d.details->'user'->>'name') || ' · DNTrade'
                             ELSE 'DNTrade'
                        END AS created_by,
                        CASE
                            WHEN d.details->>'date' ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]T' THEN (d.details->>'date')::timestamptz
                            WHEN d.details->>'date' ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9] [0-9][0-9]:[0-9][0-9]' THEN (d.details->>'date')::timestamp AT TIME ZONE 'Europe/Kyiv'
                            ELSE (d.day::timestamp AT TIME ZONE 'Europe/Kyiv')
                        END AS created_at
                    FROM accounting.documents d
                    JOIN acct_map a
                      ON a.org_src = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
                     AND a.kind = CASE
                            WHEN d.entity_type = 'receipt' AND lower(coalesce(d.details->>'payment_type', '')) = 'cashless' THEN 'bank'
                            WHEN d.entity_type = 'customerReturn' AND lower(coalesce(d.details->>'payment_type', '')) = 'cashless' THEN 'bank'
                            WHEN d.entity_type = 'bankPayment' THEN 'bank'
                            ELSE 'cash'
                         END
                    WHERE d.source_account = 'valko-dntrade'
                      AND d.status = 'active'
                      AND d.day IS NOT NULL
                      AND d.total IS NOT NULL
                      AND d.total <> 0
                      AND (
                          d.entity_type IN ('receipt', 'customerReturn')
                          OR (d.entity_type = 'cashOrder' AND lower(coalesce(d.kind, '')) IN ('in', 'in_start', 'correct', 'out', 'costs_out', 'advance'))
                          OR (d.entity_type = 'bankPayment' AND lower(coalesce(d.kind, '')) IN ('in', 'out', 'salary', 'costs_out'))
                      )
                      AND ({accountId}::uuid IS NULL OR a.id = {accountId}::uuid)
                      AND ({org}::uuid IS NULL OR a.org_id = {org}::uuid)
                      AND ({from}::date IS NULL OR d.day >= {from}::date)
                      AND ({to}::date IS NULL OR d.day <= {to}::date)
                ),
                dntrade_mixed_bank AS (
                    SELECT
                        md5(d.id::text || ':bank')::uuid AS id,
                        a.id AS account_id,
                        a.title AS account_title,
                        a.kind AS account_kind,
                        a.org_id,
                        a.organization,
                        d.day,
                        d.day AS value_day,
                        'order_payment'::text AS kind,
                        round(coalesce(accounting.stock_number(d.details->>'cashless'), 0), 2) AS amount_numeric,
                        'Продаж карткою (DNTrade)'::text AS category,
                        'Чек №' || coalesce(d.number, d.source_id) AS reference,
                        nullif(btrim(concat_ws(' · ',
                            CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець')
                                 THEN NULL
                                 ELSE nullif(btrim(d.partner_title), '')
                            END,
                            nullif(btrim(d.details->>'note'), '')
                        )), '') AS note,
                        CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL
                             THEN btrim(d.details->'user'->>'name') || ' · DNTrade'
                             ELSE 'DNTrade'
                        END AS created_by,
                        CASE
                            WHEN d.details->>'date' ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]T' THEN (d.details->>'date')::timestamptz
                            WHEN d.details->>'date' ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9] [0-9][0-9]:[0-9][0-9]' THEN (d.details->>'date')::timestamp AT TIME ZONE 'Europe/Kyiv'
                            ELSE (d.day::timestamp AT TIME ZONE 'Europe/Kyiv')
                        END AS created_at
                    FROM accounting.documents d
                    JOIN acct_map a
                      ON a.org_src = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
                     AND a.kind = 'bank'
                    WHERE d.source_account = 'valko-dntrade'
                      AND d.status = 'active'
                      AND d.entity_type = 'receipt'
                      AND d.details->>'payment_type' = 'mixed'
                      AND d.day IS NOT NULL
                      AND ({accountId}::uuid IS NULL OR a.id = {accountId}::uuid)
                      AND ({org}::uuid IS NULL OR a.org_id = {org}::uuid)
                      AND ({kind}::text IS NULL OR {kind}::text = 'order_payment')
                      AND ({from}::date IS NULL OR d.day >= {from}::date)
                      AND ({to}::date IS NULL OR d.day <= {to}::date)
                )
                SELECT t.id, t.account_id, a.title AS account_title, a.kind AS account_kind,
                    a.org_id, o.title AS organization, t.day, t.value_day, t.kind, t.amount::text AS amount,
                    t.category, t.reference, t.note, t.transfer_pair_id, t.invoice_payment_id, t.order_id,
                    t.created_by, t.created_at,
                    (t.invoice_payment_id IS NULL AND t.order_id IS NULL AND t.order_payment_id IS NULL AND t.order_refund_id IS NULL
                      AND NOT EXISTS (SELECT FROM accounting.payout_lines l WHERE l.transaction_id = t.id)) AS can_delete,
                    t.amount AS amount_numeric,
                    0::int AS search_rank,
                    0::real AS fuzzy_score
                FROM accounting.money_value_dates t
                JOIN accounting.money_accounts a ON a.id = t.account_id
                JOIN accounting.references o ON o.id = a.org_id
                WHERE ({accountId}::uuid IS NULL OR t.account_id = {accountId}::uuid)
                  AND ({org}::uuid IS NULL OR a.org_id = {org}::uuid)
                  AND ({kind}::text IS NULL OR t.kind = {kind}::text)
                  AND ({from}::date IS NULL OR t.day >= {from}::date)
                  AND ({to}::date IS NULL OR t.day <= {to}::date)
                UNION ALL
                SELECT p.id, p.account_id, p.account_title, p.account_kind,
                    p.org_id, p.organization, p.day, p.value_day, p.kind, p.amount_numeric::text AS amount,
                    p.category, p.reference, p.note, NULL::uuid, NULL::uuid, NULL::uuid,
                    p.created_by, p.created_at, false, p.amount_numeric, 0::int, 0::real
                FROM dntrade_primary p
                WHERE p.amount_numeric <> 0
                  AND ({kind}::text IS NULL OR p.kind = {kind}::text)
                UNION ALL
                SELECT m.id, m.account_id, m.account_title, m.account_kind,
                    m.org_id, m.organization, m.day, m.value_day, m.kind, m.amount_numeric::text AS amount,
                    m.category, m.reference, m.note, NULL::uuid, NULL::uuid, NULL::uuid,
                    m.created_by, m.created_at, false, m.amount_numeric, 0::int, 0::real
                FROM dntrade_mixed_bank m
                WHERE m.amount_numeric <> 0
                """);
        }
        else
        {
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

            query = db.Database.SqlQuery<MoneyTransactionScoredRow>($"""
                WITH acct_map AS (
                    SELECT DISTINCT ON (ma.org_id, ma.kind)
                           ma.id, ma.title, ma.kind, ma.org_id, ma.iban,
                           lower(o.source_id) AS org_src, o.title AS organization
                    FROM accounting.money_accounts ma
                    JOIN accounting.references o
                      ON o.id = ma.org_id AND o.kind = 'organization' AND o.source_account = 'valko-dntrade' AND o.source_id IS NOT NULL
                    WHERE NOT ma.is_archived
                    ORDER BY ma.org_id, ma.kind, ma.id
                ),
                prepared AS (
                    SELECT t.id, t.account_id, a.title AS account_title, a.kind AS account_kind,
                        a.org_id, o.title AS organization, t.day, t.value_day, t.kind, t.amount::text AS amount,
                        t.category, t.reference, t.note, t.transfer_pair_id, t.invoice_payment_id, t.order_id,
                        t.created_by, t.created_at,
                        (t.invoice_payment_id IS NULL AND t.order_id IS NULL AND t.order_payment_id IS NULL AND t.order_refund_id IS NULL
                          AND NOT EXISTS (SELECT FROM accounting.payout_lines l WHERE l.transaction_id = t.id)) AS can_delete,
                        t.amount AS amount_numeric,
                        lower(trim(t.reference)) AS ref_norm,
                        lower(trim(coalesce(a.iban, ''))) AS iban_norm,
                        lower(trim(coalesce(ord.number, ''))) AS order_number_norm,
                        lower(trim(coalesce(doc.number, ''))) AS doc_number_norm,
                        regexp_replace(lower(concat_ws(' ',
                            t.reference,
                            coalesce(a.iban, ''),
                            coalesce(ord.number, ''),
                            coalesce(doc.number, ''),
                            coalesce(doc.source_id, ''),
                            coalesce(ip.reference, '')
                        )), '[^a-zа-яіїєґ0-9]+', '', 'g') AS codes_compact,
                        translate(lower(concat_ws(' ',
                            t.reference,
                            coalesce(t.note, ''),
                            coalesce(t.category, ''),
                            a.title,
                            o.title,
                            coalesce(ord.number, ''),
                            coalesce(ord.customer_name, ''),
                            coalesce(doc.number, ''),
                            coalesce(pt.title, doc.partner_title, '')
                        )), {normFrom}, {normTo}) AS primary_text,
                        translate(lower(concat_ws(' ',
                            t.reference,
                            coalesce(t.note, ''),
                            coalesce(t.category, ''),
                            a.title,
                            o.title,
                            t.created_by,
                            coalesce(a.iban, ''),
                            t.amount::text,
                            coalesce(ord.number, ''),
                            coalesce(ord.customer_name, ''),
                            coalesce(ord.customer_phone, ''),
                            coalesce(ord.recipient_name, ''),
                            coalesce(ip.reference, ''),
                            coalesce(ip.account_title, ''),
                            coalesce(doc.number, ''),
                            coalesce(doc.source_id, ''),
                            coalesce(doc.partner_title, ''),
                            coalesce(pt.title, ''),
                            coalesce(pt.source_title, ''),
                            coalesce(pt.source_id, ''),
                            coalesce(pt.note, ''),
                            coalesce((SELECT string_agg(concat_ws(' ', alias.title, coalesce(alias.source_title, ''), alias.source_id), ' ') FROM accounting.partners alias WHERE alias.merged_into = pt.id), '')
                        )), {normFrom}, {normTo}) AS full_text,
                        concat_ws(' ', coalesce(ord.customer_phone, ''), t.reference, coalesce(t.note, '')) AS phone_haystack
                    FROM accounting.money_value_dates t
                    JOIN accounting.money_accounts a ON a.id = t.account_id
                    JOIN accounting.references o ON o.id = a.org_id
                    LEFT JOIN ordering.orders ord ON ord.id = t.order_id
                    LEFT JOIN accounting.invoice_payments ip ON ip.id = t.invoice_payment_id
                    LEFT JOIN accounting.documents doc ON doc.id = ip.document_id
                    LEFT JOIN accounting.partner_openings po ON po.id = ip.opening_id
                    LEFT JOIN accounting.partners pt ON pt.id = coalesce(doc.native_partner_id, po.partner_id)
                    WHERE ({accountId}::uuid IS NULL OR t.account_id = {accountId}::uuid)
                      AND ({org}::uuid IS NULL OR a.org_id = {org}::uuid)
                      AND ({kind}::text IS NULL OR t.kind = {kind}::text)
                      AND ({from}::date IS NULL OR t.day >= {from}::date)
                      AND ({to}::date IS NULL OR t.day <= {to}::date)
                    UNION ALL
                    SELECT
                        CASE WHEN leg.leg_kind = 'bank' AND d.entity_type = 'receipt' AND lower(coalesce(d.details->>'payment_type','')) = 'mixed'
                             THEN md5(d.id::text || ':bank')::uuid
                             ELSE d.id
                        END AS id,
                        a.id AS account_id,
                        a.title AS account_title,
                        a.kind AS account_kind,
                        a.org_id,
                        a.organization,
                        d.day,
                        d.day AS value_day,
                        leg.tx_kind AS kind,
                        round(leg.amount, 2)::text AS amount,
                        leg.category,
                        leg.reference,
                        leg.note,
                        NULL::uuid AS transfer_pair_id,
                        NULL::uuid AS invoice_payment_id,
                        NULL::uuid AS order_id,
                        leg.created_by,
                        CASE
                            WHEN d.details->>'date' ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]T' THEN (d.details->>'date')::timestamptz
                            WHEN d.details->>'date' ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9] [0-9][0-9]:[0-9][0-9]' THEN (d.details->>'date')::timestamp AT TIME ZONE 'Europe/Kyiv'
                            ELSE (d.day::timestamp AT TIME ZONE 'Europe/Kyiv')
                        END AS created_at,
                        false AS can_delete,
                        round(leg.amount, 2) AS amount_numeric,
                        lower(trim(leg.reference)) AS ref_norm,
                        lower(trim(coalesce(a.iban, ''))) AS iban_norm,
                        ''::text AS order_number_norm,
                        lower(trim(coalesce(d.number, ''))) AS doc_number_norm,
                        regexp_replace(lower(concat_ws(' ',
                            leg.reference,
                            coalesce(a.iban, ''),
                            coalesce(d.number, ''),
                            coalesce(d.source_id, '')
                        )), '[^a-zа-яіїєґ0-9]+', '', 'g') AS codes_compact,
                        translate(lower(concat_ws(' ',
                            leg.reference,
                            coalesce(leg.note, ''),
                            coalesce(leg.category, ''),
                            a.title,
                            a.organization,
                            coalesce(d.number, ''),
                            coalesce(d.partner_title, '')
                        )), {normFrom}, {normTo}) AS primary_text,
                        translate(lower(concat_ws(' ',
                            leg.reference,
                            coalesce(leg.note, ''),
                            coalesce(leg.category, ''),
                            a.title,
                            a.organization,
                            leg.created_by,
                            coalesce(a.iban, ''),
                            round(leg.amount, 2)::text,
                            coalesce(d.number, ''),
                            coalesce(d.source_id, ''),
                            coalesce(d.partner_title, '')
                        )), {normFrom}, {normTo}) AS full_text,
                        concat_ws(' ', leg.reference, coalesce(leg.note, '')) AS phone_haystack
                    FROM accounting.documents d
                    CROSS JOIN LATERAL (
                        SELECT 'cash'::text AS leg_kind, 'order_payment'::text AS tx_kind,
                               CASE WHEN lower(coalesce(d.details->>'payment_type','')) = 'mixed'
                                    THEN d.total - coalesce(accounting.stock_number(d.details->>'cashless'), 0)
                                    ELSE d.total
                               END AS amount,
                               'Продаж готівкою (DNTrade)'::text AS category,
                               'Чек №' || coalesce(d.number, d.source_id) AS reference,
                               nullif(btrim(concat_ws(' · ',
                                   CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець') THEN NULL ELSE nullif(btrim(d.partner_title), '') END,
                                   nullif(btrim(d.details->>'note'), '')
                               )), '') AS note,
                               CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL THEN btrim(d.details->'user'->>'name') || ' · DNTrade' ELSE 'DNTrade' END AS created_by
                        WHERE d.entity_type = 'receipt' AND lower(coalesce(d.details->>'payment_type','cash')) <> 'cashless'
                        UNION ALL
                        SELECT 'bank', 'order_payment',
                               CASE WHEN lower(coalesce(d.details->>'payment_type','')) = 'mixed'
                                    THEN coalesce(accounting.stock_number(d.details->>'cashless'), 0)
                                    ELSE d.total
                               END,
                               'Продаж карткою (DNTrade)',
                               'Чек №' || coalesce(d.number, d.source_id),
                               nullif(btrim(concat_ws(' · ',
                                   CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець') THEN NULL ELSE nullif(btrim(d.partner_title), '') END,
                                   nullif(btrim(d.details->>'note'), '')
                               )), ''),
                               CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL THEN btrim(d.details->'user'->>'name') || ' · DNTrade' ELSE 'DNTrade' END
                        WHERE d.entity_type = 'receipt' AND lower(coalesce(d.details->>'payment_type','')) IN ('cashless', 'mixed')
                        UNION ALL
                        SELECT CASE WHEN lower(coalesce(d.details->>'payment_type','')) = 'cashless' THEN 'bank' ELSE 'cash' END,
                               'order_refund', -d.total,
                               'Повернення покупцю (DNTrade)',
                               'Повернення №' || coalesce(d.number, d.source_id),
                               nullif(btrim(concat_ws(' · ',
                                   CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець') THEN NULL ELSE nullif(btrim(d.partner_title), '') END,
                                   nullif(btrim(d.details->>'note'), '')
                               )), ''),
                               CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL THEN btrim(d.details->'user'->>'name') || ' · DNTrade' ELSE 'DNTrade' END
                        WHERE d.entity_type = 'customerReturn'
                        UNION ALL
                        SELECT 'cash', 'income', d.total,
                               'Внесення в касу (DNTrade)',
                               'ПКО №' || coalesce(d.number, d.source_id),
                               nullif(btrim(concat_ws(' · ',
                                   CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець') THEN NULL ELSE nullif(btrim(d.partner_title), '') END,
                                   nullif(btrim(d.details->>'note'), '')
                               )), ''),
                               CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL THEN btrim(d.details->'user'->>'name') || ' · DNTrade' ELSE 'DNTrade' END
                        WHERE d.entity_type = 'cashOrder' AND lower(coalesce(d.kind,'')) IN ('in', 'in_start')
                        UNION ALL
                        SELECT 'cash', 'expense', -d.total,
                               CASE WHEN lower(coalesce(d.kind,'')) = 'correct' THEN 'Інкасація / вилучення (DNTrade)' ELSE coalesce(nullif(btrim(d.details->'cost'->>'title'), ''), 'Видача з каси (DNTrade)') END,
                               CASE WHEN lower(coalesce(d.kind,'')) = 'correct' THEN 'Вилучення №' ELSE 'ВКО №' END || coalesce(d.number, d.source_id),
                               nullif(btrim(concat_ws(' · ',
                                   CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець') THEN NULL ELSE nullif(btrim(d.partner_title), '') END,
                                   nullif(btrim(d.details->>'note'), '')
                               )), ''),
                               CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL THEN btrim(d.details->'user'->>'name') || ' · DNTrade' ELSE 'DNTrade' END
                        WHERE d.entity_type = 'cashOrder' AND lower(coalesce(d.kind,'')) IN ('correct', 'out', 'costs_out', 'advance')
                        UNION ALL
                        SELECT 'bank', 'income', d.total,
                               'Надходження на рахунок (DNTrade)',
                               'Банк №' || coalesce(d.number, d.source_id),
                               nullif(btrim(concat_ws(' · ',
                                   CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець') THEN NULL ELSE nullif(btrim(d.partner_title), '') END,
                                   nullif(btrim(d.details->>'note'), '')
                               )), ''),
                               CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL THEN btrim(d.details->'user'->>'name') || ' · DNTrade' ELSE 'DNTrade' END
                        WHERE d.entity_type = 'bankPayment' AND lower(coalesce(d.kind,'')) = 'in'
                        UNION ALL
                        SELECT 'bank', 'expense', -d.total,
                               CASE WHEN lower(coalesce(d.kind,'')) = 'salary' THEN 'Зарплата (DNTrade)' ELSE 'Списання з рахунку (DNTrade)' END,
                               'Банк №' || coalesce(d.number, d.source_id),
                               nullif(btrim(concat_ws(' · ',
                                   CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець') THEN NULL ELSE nullif(btrim(d.partner_title), '') END,
                                   nullif(btrim(d.details->>'note'), '')
                               )), ''),
                               CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL THEN btrim(d.details->'user'->>'name') || ' · DNTrade' ELSE 'DNTrade' END
                        WHERE d.entity_type = 'bankPayment' AND lower(coalesce(d.kind,'')) IN ('out', 'salary', 'costs_out')
                    ) leg
                    JOIN acct_map a
                      ON a.org_src = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
                     AND a.kind = leg.leg_kind
                    WHERE d.source_account = 'valko-dntrade'
                      AND d.status = 'active'
                      AND d.day IS NOT NULL
                      AND d.total IS NOT NULL
                      AND d.entity_type IN ('receipt', 'customerReturn', 'cashOrder', 'bankPayment')
                      AND round(leg.amount, 2) <> 0
                      AND ({accountId}::uuid IS NULL OR a.id = {accountId}::uuid)
                      AND ({org}::uuid IS NULL OR a.org_id = {org}::uuid)
                      AND ({kind}::text IS NULL OR leg.tx_kind = {kind}::text)
                      AND ({from}::date IS NULL OR d.day >= {from}::date)
                      AND ({to}::date IS NULL OR d.day <= {to}::date)
                ),
                scored AS (
                    SELECT pr.*,
                        (
                            pr.ref_norm = {lower}
                            OR (pr.iban_norm <> '' AND pr.iban_norm = {lower})
                            OR (pr.order_number_norm <> '' AND pr.order_number_norm = {lower})
                            OR (pr.doc_number_norm <> '' AND pr.doc_number_norm = {lower})
                        ) AS exact_match,
                        (
                            strpos(pr.ref_norm, {lower}) = 1
                            OR strpos(pr.primary_text, {lower}) = 1
                            OR ({layoutAlt} <> '' AND strpos(pr.primary_text, {layoutAlt}) = 1)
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
                        ({hasPhoneDigits} AND strpos(regexp_replace(pr.phone_haystack, '[^0-9]+', '', 'g'), {phoneDigits}) > 0) AS phone_match,
                        (
                            ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(pr.codes_compact, {compactCode}) > 0)
                            OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 3 AND strpos(pr.codes_compact, {altCompactCode}) > 0)
                            OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(pr.codes_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                        ) AS code_partial_match,
                        GREATEST(
                            CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.primary_text) ELSE 0::real END,
                            CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.primary_text) ELSE 0::real END
                        ) AS fuzzy_score
                    FROM prepared pr
                )
                SELECT s.id, s.account_id, s.account_title, s.account_kind, s.org_id, s.organization, s.day, s.value_day,
                    s.kind, s.amount, s.category, s.reference, s.note, s.transfer_pair_id, s.invoice_payment_id, s.order_id,
                    s.created_by, s.created_at, s.can_delete, s.amount_numeric,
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
                """);
        }

        var effectiveSort = sort ?? (search.HasQuery ? "relevance" : "day_desc");
        IOrderedQueryable<MoneyTransactionScoredRow> ordered = effectiveSort switch
        {
            "day_asc" => query.OrderBy(x => x.Day).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id),
            "amount_desc" => query.OrderByDescending(x => x.AmountNumeric).ThenByDescending(x => x.Day).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id),
            "amount_asc" => query.OrderBy(x => x.AmountNumeric).ThenByDescending(x => x.Day).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id),
            "account_asc" => query.OrderBy(x => x.AccountTitle).ThenBy(x => x.AccountId).ThenByDescending(x => x.Day).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id),
            "relevance" => query.OrderByDescending(x => x.SearchRank).ThenByDescending(x => x.FuzzyScore).ThenByDescending(x => x.Day).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id),
            _ => query.OrderByDescending(x => x.Day).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id),
        };

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var total = await query.CountAsync(ct);
        var items = (await ordered.Skip((page - 1) * size).Take(size).ToListAsync(ct)).Select(r => r.ToDto()).ToList();
        await tx.CommitAsync(ct);
        return Results.Ok(new RegisterPage<MoneyTransactionRow>(items, total));
    }

    private static async Task<IResult> CreateTransaction(
        CreateMoneyTransactionRequest request, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var category = string.IsNullOrWhiteSpace(request.Category) ? null : request.Category.Trim();
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        Guid? expenseCategoryId = request.Kind == "expense" ? request.ExpenseCategoryId : null;

        if (expenseCategoryId is { } requestedCatId)
        {
            var cat = await db.Database.SqlQuery<CategoryMeta>(
                $"SELECT id, title, is_archived FROM accounting.expense_categories WHERE id = {requestedCatId}")
                .SingleOrDefaultAsync(ct);
            if (cat is null) return Results.NotFound(new { title = "Статтю витрат не знайдено." });
            if (cat.IsArchived) return Conflict("Цю статтю витрат перенесено до архіву.");
            category = cat.Title;
        }
        else if (request.Kind == "expense" && category is not null)
        {
            var matched = await db.Database.SqlQuery<CategoryMeta>(
                $"SELECT id, title, is_archived FROM accounting.expense_categories WHERE lower(title) = lower({category}) LIMIT 1")
                .SingleOrDefaultAsync(ct);
            if (matched is not null)
            {
                expenseCategoryId = matched.Id;
                category = matched.Title;
            }
        }

        var reference = string.IsNullOrWhiteSpace(request.Reference)
            ? (request.Kind == "expense" ? category ?? "" : "")
            : request.Reference.Trim();

        if (request.Id == Guid.Empty || request.AccountId == Guid.Empty || request.Day == default ||
            request.Kind is not ("income" or "expense") ||
            request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount ||
            reference.Length is 0 or > 150 || category is { Length: > 80 } || note is { Length: > 300 })
            return Results.BadRequest(new { title = "Вкажіть рахунок або касу, дату, тип операції, суму до копійки і підставу." });

        var signedAmount = request.Kind == "income" ? request.Amount : -request.Amount;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var account = await LoadAccountAsync(db, request.AccountId, forUpdate: true, ct);
        if (account is null) return Results.NotFound();
        if (account.IsArchived) return Conflict("Цю касу або рахунок перенесено до архіву.");
        if (request.Day < account.OpeningDay)
            return Conflict($"Дата операції не може передувати даті початкового залишку рахунку ({account.OpeningDay:yyyy-MM-dd}).");

        var existing = await db.Database.SqlQuery<ExistingTx>($"""
            SELECT id, account_id, day, kind, amount, category, reference, note
            FROM accounting.money_transactions WHERE id={request.Id}
            """).SingleOrDefaultAsync(ct);
        if (existing is not null)
        {
            var same = existing.AccountId == request.AccountId && existing.Day == request.Day &&
                       existing.Kind == request.Kind && existing.Amount == signedAmount &&
                       existing.Category == category && existing.Reference == reference && existing.Note == note;
            return same ? Results.Ok(request.Id) : Conflict("Операцію з цим кодом уже зареєстровано з іншими реквізитами.");
        }

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, expense_category_id, reference, note, created_by)
            VALUES({request.Id}, {request.AccountId}, {request.Day}, {request.Kind}, {signedAmount}, {category}, {expenseCategoryId}, {reference}, {note}, {http.User.StaffName()})
            """, ct);

        audit.Record("accounting.money_transaction_created", "MoneyTransaction", request.Id.ToString(),
            new { request.AccountId, request.Day, request.Kind, amount = signedAmount, category, expenseCategoryId, reference });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(request.Id);
    }

    private static async Task<IResult> CreateTransfer(
        CreateMoneyTransferRequest request, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var reference = request.Reference?.Trim() ?? "";
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (request.Id == Guid.Empty || request.FromAccountId == Guid.Empty || request.ToAccountId == Guid.Empty ||
            request.FromAccountId == request.ToAccountId || request.Day == default ||
            request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount ||
            reference.Length is 0 or > 150 || note is { Length: > 300 })
            return Results.BadRequest(new { title = "Оберіть два різні рахунки/каси, дату, суму до копійки і підставу переказу." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Guid[] pairIds = [request.FromAccountId, request.ToAccountId];
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({request.Id.ToString()},0))", ct);
        var locked = await db.Database.SqlQuery<AccountLockInfo>($"""
            SELECT id, org_id, title, kind, currency, opening_day, is_archived
            FROM accounting.money_accounts
            WHERE id = ANY({pairIds})
            ORDER BY id
            FOR UPDATE
            """).ToListAsync(ct);
        var fromAccount = locked.SingleOrDefault(a => a.Id == request.FromAccountId);
        var toAccount = locked.SingleOrDefault(a => a.Id == request.ToAccountId);
        if (fromAccount is null || toAccount is null) return Results.NotFound();
        if (fromAccount.OrgId != toAccount.OrgId)
            return Results.Problem(title: "Рахунки належать різним організаціям",
                detail: "Для переказу оберіть два рахунки однієї організації.", statusCode: StatusCodes.Status409Conflict);

        var memo = note ?? "";
        var existing = await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN count(*)=2 AND
                count(*) FILTER (WHERE kind='transfer_out' AND account_id={request.FromAccountId} AND amount={-request.Amount})=1 AND
                count(*) FILTER (WHERE kind='transfer_in' AND account_id={request.ToAccountId} AND amount={request.Amount})=1 AND
                bool_and(day={request.Day} AND reference={reference} AND transfer_memo IS NOT DISTINCT FROM {memo}) THEN 1
                WHEN count(*)=0 THEN 0 ELSE -1 END AS "Value"
            FROM accounting.money_transactions WHERE transfer_pair_id={request.Id}
            """).SingleAsync(ct);
        if (existing != 0)
            return existing == 1 ? Results.Ok(request.Id) : Conflict("Переказ із цим кодом уже зареєстровано з іншими реквізитами.");
        if (fromAccount.IsArchived || toAccount.IsArchived)
            return Conflict("Не можна виконати переказ із архівною касою або рахунком.");
        if (fromAccount.Currency != toAccount.Currency)
            return Conflict("Переказ можливий лише між рахунками в одній валюті.");
        var minDay = fromAccount.OpeningDay > toAccount.OpeningDay ? fromAccount.OpeningDay : toAccount.OpeningDay;
        if (request.Day < minDay)
            return Conflict($"Дата переказу не може передувати даті відкриття рахунку ({minDay:yyyy-MM-dd}).");

        if (!await SettlementOperationKeys.ReserveAsync(db, "transfer", request.Id, ct))
            return Conflict("Цей переказ уже сторновано. Для нового переказу відкрийте нову форму.");

        var outId = Guid.CreateVersion7();
        var inId = Guid.CreateVersion7();
        var staff = http.User.StaffName();
        var outNote = string.IsNullOrEmpty(note) ? $"На: {toAccount.Title}" : $"На: {toAccount.Title} · {note}";
        var inNote = string.IsNullOrEmpty(note) ? $"З: {fromAccount.Title}" : $"З: {fromAccount.Title} · {note}";

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, note, transfer_pair_id, created_by, transfer_memo)
            VALUES
                ({outId}, {fromAccount.Id}, {request.Day}, 'transfer_out', {-request.Amount}, 'Переказ / інкасація', {reference}, {outNote}, {request.Id}, {staff}, {memo}),
                ({inId}, {toAccount.Id}, {request.Day}, 'transfer_in', {request.Amount}, 'Переказ / інкасація', {reference}, {inNote}, {request.Id}, {staff}, {memo})
            """, ct);

        audit.Record("accounting.money_transfer_created", "MoneyTransfer", request.Id.ToString(),
            new { request.FromAccountId, request.ToAccountId, request.Day, request.Amount, reference });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(request.Id);
    }

    private static async Task<IResult> DeleteTransaction(
        Guid id, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var item = (await db.Database.SqlQuery<DeletableTx>($"""
            SELECT id, account_id, day, kind, amount, transfer_pair_id,
                invoice_payment_id, order_id, order_payment_id, order_refund_id, reference
            FROM accounting.money_transactions WHERE id={id}
            """).ToListAsync(ct)).SingleOrDefault();
        if (item is null) return Results.NotFound();
        if (item.InvoicePaymentId.HasValue)
            return Conflict("Цю операцію створено оплатою накладної або початкового боргу. Сторнуйте її в картці документа чи контрагента.");
        if (item.OrderId.HasValue || item.OrderPaymentId.HasValue || item.OrderRefundId.HasValue)
            return Conflict("Цю операцію пов’язано із замовленням. Сторнуйте оплату в картці замовлення.");

        int deleted;
        if (item.TransferPairId is Guid pairId)
        {
            // Serialize posting and reversal of either leg before locking individual movements.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({pairId.ToString()},0))", ct);
            deleted = await db.Database.ExecuteSqlAsync($"""
                DELETE FROM accounting.money_transactions WHERE transfer_pair_id={pairId}
                """, ct);
        }
        else
        {
            try
            {
                deleted = await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.money_transactions WHERE id={id}", ct);
            }
            catch (Npgsql.PostgresException e) when (e.ConstraintName == "fk_payout_line_transaction")
            {
                return Conflict("Операцію звірено з випискою еквайра.");
            }
        }

        if (deleted == 0) return Results.NotFound();
        audit.Record("accounting.money_transaction_deleted", "MoneyTransaction", id.ToString(), item);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static IResult Conflict(string detail) => Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);
}
