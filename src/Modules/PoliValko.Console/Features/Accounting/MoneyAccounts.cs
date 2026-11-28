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
    bool IsArchived,
    int TransactionCount);

public sealed record CreateMoneyAccountRequest(
    Guid OrgId,
    string Title,
    string Kind,
    string? Iban,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal OpeningBalance,
    DateOnly OpeningDay,
    Guid? Id = null);

public sealed record UpdateMoneyAccountRequest(string Title, string? Iban, bool IsArchived);

public sealed record MoneyTransactionRow(
    Guid Id,
    Guid AccountId,
    string AccountTitle,
    string AccountKind,
    Guid OrgId,
    string Organization,
    DateOnly Day,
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
    string? Note);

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
        group.MapGet("/accounts", ListAccounts).WithName("ConsoleListMoneyAccounts").Produces<List<MoneyAccountRow>>();
        group.MapPost("/accounts", CreateAccount).WithName("ConsoleCreateMoneyAccount")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<MoneyAccountRow>();
        group.MapPut("/accounts/{id:guid}", UpdateAccount).WithName("ConsoleUpdateMoneyAccount")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<MoneyAccountRow>();
        group.MapGet("/money-transactions", ListTransactions).WithName("ConsoleListMoneyTransactions")
            .Produces<RegisterPage<MoneyTransactionRow>>();
        group.MapPost("/money-transactions", CreateTransaction).WithName("ConsoleCreateMoneyTransaction")
            .RequirePermission(PermissionKeys.AccountingPay).Produces<Guid>();
        group.MapPost("/money-transfers", CreateTransfer).WithName("ConsoleCreateMoneyTransfer")
            .RequirePermission(PermissionKeys.AccountingPay).Produces<Guid>();
        group.MapDelete("/money-transactions/{id:guid}", DeleteTransaction).WithName("ConsoleDeleteMoneyTransaction")
            .RequirePermission(PermissionKeys.AccountingPost).Produces<Guid>();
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
        PoliValkoDbContext db, Guid? org, string? kind, bool includeArchived = false, CancellationToken ct = default)
    {
        if (kind is not (null or "cash" or "bank")) return Results.BadRequest();
        var rows = await db.Database.SqlQuery<MoneyAccountRow>($"""
            SELECT a.id, a.org_id, o.title AS organization, a.title, a.kind, a.currency, a.iban,
                a.opening_balance::text, a.opening_day,
                (a.opening_balance + coalesce(t.delta, 0))::numeric(14,2)::text AS balance,
                a.is_archived, coalesce(t.cnt, 0)::int AS transaction_count
            FROM accounting.money_accounts a
            JOIN accounting.references o ON o.id = a.org_id
            LEFT JOIN LATERAL (
                SELECT sum(amount) AS delta, count(*) AS cnt
                FROM accounting.money_transactions
                WHERE account_id = a.id
            ) t ON true
            WHERE ({org}::uuid IS NULL OR a.org_id = {org}::uuid)
              AND ({kind}::text IS NULL OR a.kind = {kind}::text)
              AND ({includeArchived} OR NOT a.is_archived)
            ORDER BY a.is_archived, o.title, a.kind, a.title, a.id
            """).ToListAsync(ct);
        return Results.Ok(rows);
    }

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

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.money_accounts
            SET title={title}, iban={iban}, is_archived={request.IsArchived}
            WHERE id={id}
            """, ct);

        audit.Record("accounting.money_account_updated", "MoneyAccount", id.ToString(),
            new { title, iban, request.IsArchived });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var updated = await ReadSingleAccountAsync(db, id, ct);
        return Results.Ok(updated);
    }

    private static Task<MoneyAccountRow> ReadSingleAccountAsync(PoliValkoDbContext db, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<MoneyAccountRow>($"""
            SELECT a.id, a.org_id, o.title AS organization, a.title, a.kind, a.currency, a.iban,
                a.opening_balance::text, a.opening_day,
                (a.opening_balance + coalesce(t.delta, 0))::numeric(14,2)::text AS balance,
                a.is_archived, coalesce(t.cnt, 0)::int AS transaction_count
            FROM accounting.money_accounts a
            JOIN accounting.references o ON o.id = a.org_id
            LEFT JOIN LATERAL (
                SELECT sum(amount) AS delta, count(*) AS cnt
                FROM accounting.money_transactions
                WHERE account_id = a.id
            ) t ON true
            WHERE a.id = {id}
            """).SingleAsync(ct);

    private static async Task<IResult> ListTransactions(
        PoliValkoDbContext db,
        Guid? accountId,
        Guid? org,
        string? kind,
        DateOnly? from,
        DateOnly? to,
        string? q,
        int page = 1,
        CancellationToken ct = default)
    {
        if (page is < 1 or > 1_000_000 || q is { Length: > 160 } ||
            kind is not (null or "income" or "expense" or "transfer_in" or "transfer_out" or "invoice_payment" or "order_payment" or "order_refund"))
            return Results.BadRequest();

        var term = q?.Trim().ToLowerInvariant() ?? "";
        var query = db.Database.SqlQuery<MoneyTransactionRow>($"""
            SELECT t.id, t.account_id, a.title AS account_title, a.kind AS account_kind,
                a.org_id, o.title AS organization, t.day, t.kind, t.amount::text,
                t.category, t.reference, t.note, t.transfer_pair_id, t.invoice_payment_id, t.order_id,
                t.created_by, t.created_at,
                (t.invoice_payment_id IS NULL AND t.order_id IS NULL AND t.order_payment_id IS NULL AND t.order_refund_id IS NULL) AS can_delete
            FROM accounting.money_transactions t
            JOIN accounting.money_accounts a ON a.id = t.account_id
            JOIN accounting.references o ON o.id = a.org_id
            WHERE ({accountId}::uuid IS NULL OR t.account_id = {accountId}::uuid)
              AND ({org}::uuid IS NULL OR a.org_id = {org}::uuid)
              AND ({kind}::text IS NULL OR t.kind = {kind}::text)
              AND ({from}::date IS NULL OR t.day >= {from}::date)
              AND ({to}::date IS NULL OR t.day <= {to}::date)
              AND (strpos(lower(t.reference), {term}) > 0
                   OR strpos(lower(coalesce(t.note, '')), {term}) > 0
                   OR strpos(lower(coalesce(t.category, '')), {term}) > 0
                   OR strpos(lower(a.title), {term}) > 0)
            """);

        var items = await query
            .OrderByDescending(x => x.Day)
            .ThenByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * 50)
            .Take(50)
            .ToListAsync(ct);
        var total = await query.CountAsync(ct);
        return Results.Ok(new RegisterPage<MoneyTransactionRow>(items, total));
    }

    private static async Task<IResult> CreateTransaction(
        CreateMoneyTransactionRequest request, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var reference = request.Reference?.Trim() ?? "";
        var category = string.IsNullOrWhiteSpace(request.Category) ? null : request.Category.Trim();
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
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
            INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, note, created_by)
            VALUES({request.Id}, {request.AccountId}, {request.Day}, {request.Kind}, {signedAmount}, {category}, {reference}, {note}, {http.User.StaffName()})
            """, ct);

        audit.Record("accounting.money_transaction_created", "MoneyTransaction", request.Id.ToString(),
            new { request.AccountId, request.Day, request.Kind, amount = signedAmount, category, reference });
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
        if (fromAccount.IsArchived || toAccount.IsArchived)
            return Conflict("Не можна виконати переказ із архівною касою або рахунком.");
        if (fromAccount.Currency != toAccount.Currency)
            return Conflict("Переказ можливий лише між рахунками в одній валюті.");
        var minDay = fromAccount.OpeningDay > toAccount.OpeningDay ? fromAccount.OpeningDay : toAccount.OpeningDay;
        if (request.Day < minDay)
            return Conflict($"Дата переказу не може передувати даті відкриття рахунку ({minDay:yyyy-MM-dd}).");

        var existingCount = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM accounting.money_transactions WHERE transfer_pair_id={request.Id}
            """).SingleAsync(ct);
        if (existingCount > 0) return Results.Ok(request.Id);

        var outId = Guid.CreateVersion7();
        var inId = Guid.CreateVersion7();
        var staff = http.User.StaffName();
        var outNote = string.IsNullOrEmpty(note) ? $"На: {toAccount.Title}" : $"На: {toAccount.Title} · {note}";
        var inNote = string.IsNullOrEmpty(note) ? $"З: {fromAccount.Title}" : $"З: {fromAccount.Title} · {note}";

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, note, transfer_pair_id, created_by)
            VALUES
                ({outId}, {fromAccount.Id}, {request.Day}, 'transfer_out', {-request.Amount}, 'Переказ / інкасація', {reference}, {outNote}, {request.Id}, {staff}),
                ({inId}, {toAccount.Id}, {request.Day}, 'transfer_in', {request.Amount}, 'Переказ / інкасація', {reference}, {inNote}, {request.Id}, {staff})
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
            FROM accounting.money_transactions WHERE id={id} FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();
        if (item is null) return Results.NotFound();
        if (item.InvoicePaymentId.HasValue)
            return Conflict("Цю операцію створено оплатою накладної або початкового боргу. Сторнуйте її в картці документа чи контрагента.");
        if (item.OrderId.HasValue || item.OrderPaymentId.HasValue || item.OrderRefundId.HasValue)
            return Conflict("Цю операцію пов’язано із замовленням. Сторнуйте оплату в картці замовлення.");

        if (item.TransferPairId is Guid pairId)
        {
            await db.Database.ExecuteSqlAsync($"""
                DELETE FROM accounting.money_transactions WHERE transfer_pair_id={pairId}
                """, ct);
        }
        else
        {
            await db.Database.ExecuteSqlAsync($"""
                DELETE FROM accounting.money_transactions WHERE id={id}
                """, ct);
        }

        audit.Record("accounting.money_transaction_deleted", "MoneyTransaction", id.ToString(), item);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static IResult Conflict(string detail) => Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);
}
