using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Accounting;

public sealed record ExpenseCategoryRow(
    Guid Id,
    string Title,
    string GroupName,
    bool IsOwnerDraw,
    bool IsRecurring,
    string MonthlyPlan,
    Guid? DefaultAccountId,
    string? DefaultAccountTitle,
    int SortOrder,
    bool IsArchived,
    int TransactionCount);

public sealed record UpsertExpenseCategoryRequest(
    string Title,
    string? GroupName,
    bool IsOwnerDraw,
    bool IsRecurring,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal MonthlyPlan,
    Guid? DefaultAccountId,
    int? SortOrder,
    bool IsArchived = false,
    Guid? Id = null);

public sealed record AssignExpenseCategoryRequest(Guid? ExpenseCategoryId);

public sealed record CreateDirectExpenseRequest(
    Guid Id,
    DateOnly Day,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount,
    Guid ExpenseCategoryId,
    Guid? OrgId,
    string? Reference,
    string? Note);

public sealed record UpdateExpenseRequest(
    DateOnly Day,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount,
    Guid ExpenseCategoryId,
    Guid? AccountId,
    string? Reference,
    string? Note,
    Guid? OrgId = null);

public sealed record UpsertExpenseMonthPlanRequest(
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? TargetAmount,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? GrossProfitManual,
    string? Note);

public sealed record ExpenseReportTransactionRow(
    Guid Id,
    DateOnly Day,
    string Source,
    Guid? AccountId,
    string AccountTitle,
    string Organization,
    string Amount,
    string Reference,
    string? Note,
    string? CategoryText,
    string CreatedBy,
    bool CanDelete);

public sealed record ExpenseReportCategoryRow(
    Guid? CategoryId,
    string Title,
    string GroupName,
    bool IsOwnerDraw,
    bool IsRecurring,
    string MonthlyPlan,
    Guid? DefaultAccountId,
    string? DefaultAccountTitle,
    bool IsArchived,
    string Actual,
    int TransactionCount,
    string SharePercent,
    List<ExpenseReportTransactionRow> Transactions);

public sealed record ExpenseReportDto(
    DateOnly From,
    DateOnly To,
    string? Month,
    string OperatingTotal,
    string OwnerDrawTotal,
    string GrandTotal,
    string AccountExpensesTotal,
    string DirectCashTotal,
    string CategoryPlanTotal,
    string? MonthPlanTarget,
    string EffectivePlan,
    string? GrossProfitManual,
    string SalesRevenue,
    string? PlanNote,
    List<ExpenseReportCategoryRow> Rows);

internal sealed record ExpenseRawTx(
    Guid Id,
    DateOnly Day,
    string Source,
    Guid? AccountId,
    string AccountTitle,
    string Organization,
    decimal Amount,
    string Reference,
    string? Note,
    string? Category,
    Guid? ExpenseCategoryId,
    string CreatedBy,
    bool CanDelete);

internal sealed record ExistingDirectExpense(
    Guid Id,
    DateOnly Day,
    decimal Amount,
    Guid? ExpenseCategoryId,
    Guid? OrgId,
    string Reference,
    string? Note);

internal sealed record ExpenseMonthPlanRow(string Month, decimal? TargetAmount, decimal? GrossProfitManual, string? Note);
internal sealed record CategoryMeta(Guid Id, string Title, bool IsArchived);
internal sealed record EditableAccountExpense(Guid Id, Guid AccountId, Guid OrgId, DateOnly Day, Guid? ExpenseCategoryId, bool CanEdit);

internal static class ExpenseConstructor
{
    private const string DirectCashLabel = "Необоротні кошти (поза касами)";

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/expense-categories", ListCategories)
            .WithName("ConsoleListExpenseCategories")
            .RequirePermission(PermissionKeys.FinanceExpensesView)
            .Produces<List<ExpenseCategoryRow>>();
        group.MapPost("/expense-categories", CreateCategory)
            .WithName("ConsoleCreateExpenseCategory")
            .RequirePermission(PermissionKeys.FinanceExpensesManage)
            .Produces<ExpenseCategoryRow>();
        group.MapPut("/expense-categories/{id:guid}", UpdateCategory)
            .WithName("ConsoleUpdateExpenseCategory")
            .RequirePermission(PermissionKeys.FinanceExpensesManage)
            .Produces<ExpenseCategoryRow>();
        group.MapDelete("/expense-categories/{id:guid}", DeleteCategory)
            .WithName("ConsoleDeleteExpenseCategory")
            .RequirePermission(PermissionKeys.FinanceExpensesManage)
            .Produces<Guid>();
        group.MapPut("/money-transactions/{id:guid}/expense-category", AssignTransactionCategory)
            .WithName("ConsoleAssignExpenseCategory")
            .RequirePermission(PermissionKeys.FinanceExpensesManage)
            .Produces<Guid>();
        group.MapPost("/expenses/direct", CreateDirectExpense)
            .WithName("ConsoleCreateDirectExpense")
            .RequirePermission(PermissionKeys.FinanceExpensesManage)
            .Produces<Guid>();
        group.MapDelete("/expenses/direct/{id:guid}", DeleteDirectExpense)
            .WithName("ConsoleDeleteDirectExpense")
            .RequirePermission(PermissionKeys.FinanceExpensesManage)
            .Produces<Guid>();
        group.MapPut("/expenses/direct/{id:guid}/expense-category", AssignDirectExpenseCategory)
            .WithName("ConsoleAssignDirectExpenseCategory")
            .RequirePermission(PermissionKeys.FinanceExpensesManage)
            .Produces<Guid>();
        group.MapPut("/expenses/{source}/{id:guid}", UpdateExpense)
            .WithName("ConsoleUpdateExpense")
            .RequirePermission(PermissionKeys.FinanceExpensesManage)
            .Produces<Guid>();
        group.MapGet("/expenses/report", GetReport)
            .WithName("ConsoleExpenseReport")
            .RequirePermission(PermissionKeys.FinanceExpensesView)
            .Produces<ExpenseReportDto>();
        group.MapPut("/expenses/month-plan/{month}", UpsertMonthPlan)
            .WithName("ConsoleUpsertExpenseMonthPlan")
            .RequirePermission(PermissionKeys.FinanceExpensesManage)
            .Produces<string>();
    }

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static IQueryable<ExpenseCategoryRow> CategoryDefinitions(PoliValkoDbContext db) =>
        db.Database.SqlQuery<ExpenseCategoryRow>($"""
            SELECT c.id, c.title, c.group_name, c.is_owner_draw, c.is_recurring,
                c.monthly_plan::text AS monthly_plan,
                c.default_account_id, a.title AS default_account_title,
                c.sort_order, c.is_archived,
                0::int AS transaction_count
            FROM accounting.expense_categories c
            LEFT JOIN accounting.money_accounts a ON a.id = c.default_account_id
            """);

    private static IQueryable<ExpenseCategoryRow> CategoryRows(PoliValkoDbContext db) =>
        db.Database.SqlQuery<ExpenseCategoryRow>($"""
            WITH mt_counts AS (
                SELECT expense_category_id,
                       CASE WHEN expense_category_id IS NULL THEN lower(coalesce(category, '')) END AS fallback_title,
                       count(*)::int AS cnt
                FROM accounting.money_transactions
                WHERE kind = 'expense'
                GROUP BY 1, 2
            ),
            de_counts AS (
                SELECT expense_category_id,
                       CASE WHEN expense_category_id IS NULL THEN lower(coalesce(category, '')) END AS fallback_title,
                       count(*)::int AS cnt
                FROM accounting.direct_expenses
                GROUP BY 1, 2
            ),
            dn_mapped AS (
                SELECT CASE
                           WHEN d.entity_type = 'bankPayment' AND lower(coalesce(d.kind, '')) = 'salary' THEN lower('Зарплата персоналу')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%зарплат%'
                             OR lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%заплат%' THEN lower('Зарплата персоналу')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%комунал%' THEN lower('Комунальні платежі та інтернет')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%оренд%' THEN lower('Оренда приміщення')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%податк%'
                            AND lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%найм%' THEN lower('Податки за найманих')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%податк%' THEN lower('Податки ФОП')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%доставк%' THEN lower('Доставки')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%магазин%' THEN lower('Поточні витрати на магазин')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%програмн%' THEN lower('Програмне забезпечення (Навколо, Checkbox)')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%звязк%'
                             OR lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%зв''язк%'
                             OR lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%зв’язк%' THEN lower('Послуги зв’язку')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%коміс%' THEN lower('Комісія банку')
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%власн%' THEN '__owner_draw__'
                           ELSE lower(nullif(btrim(d.details->'cost'->>'title'), ''))
                       END AS mapped_title
                FROM accounting.documents d
                WHERE d.source_account = 'valko-dntrade'
                  AND d.status = 'active'
                  AND d.day IS NOT NULL
                  AND d.total IS NOT NULL
                  AND d.total > 0
                  AND (
                      (d.entity_type = 'cashOrder' AND lower(coalesce(d.kind, '')) IN ('other_cost', 'costs_out'))
                      OR (d.entity_type = 'bankPayment' AND (
                          lower(coalesce(d.kind, '')) IN ('salary', 'costs_out', 'other_cost')
                          OR (lower(coalesce(d.kind, '')) = 'out' AND nullif(btrim(d.details->'cost'->>'title'), '') IS NOT NULL)
                      ))
                  )
            ),
            dn_counts AS (
                SELECT mapped_title, count(*)::int AS cnt
                FROM dn_mapped
                WHERE mapped_title IS NOT NULL
                GROUP BY mapped_title
            ),
            default_owner_cat AS (
                SELECT id
                FROM accounting.expense_categories
                WHERE is_owner_draw
                ORDER BY is_archived ASC, sort_order ASC, title ASC, id ASC
                LIMIT 1
            )
            SELECT c.id, c.title, c.group_name, c.is_owner_draw, c.is_recurring,
                c.monthly_plan::text AS monthly_plan,
                c.default_account_id, a.title AS default_account_title,
                c.sort_order, c.is_archived,
                (
                    coalesce((SELECT sum(mt.cnt)::int FROM mt_counts mt
                              WHERE mt.expense_category_id = c.id
                                 OR (mt.expense_category_id IS NULL AND mt.fallback_title = lower(c.title))), 0)
                    +
                    coalesce((SELECT sum(de.cnt)::int FROM de_counts de
                              WHERE de.expense_category_id = c.id
                                 OR (de.expense_category_id IS NULL AND de.fallback_title = lower(c.title))), 0)
                    +
                    coalesce((SELECT sum(dn.cnt)::int FROM dn_counts dn
                              WHERE dn.mapped_title = lower(btrim(c.title))
                                 OR (dn.mapped_title = '__owner_draw__' AND c.id = (SELECT id FROM default_owner_cat))), 0)
                ) AS transaction_count
            FROM accounting.expense_categories c
            LEFT JOIN accounting.money_accounts a ON a.id = c.default_account_id
            """);

    private static async Task<IResult> ListCategories(PoliValkoDbContext db, bool includeArchived = false, CancellationToken ct = default)
    {
        var query = CategoryRows(db);
        if (!includeArchived) query = query.Where(c => !c.IsArchived);
        var items = await query
            .OrderBy(c => c.IsOwnerDraw)
            .ThenBy(c => c.SortOrder)
            .ThenBy(c => c.Title)
            .ThenBy(c => c.Id)
            .ToListAsync(ct);
        return Results.Ok(items);
    }

    private static async Task<IResult> CreateCategory(
        UpsertExpenseCategoryRequest request, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var title = request.Title?.Trim() ?? "";
        var groupName = string.IsNullOrWhiteSpace(request.GroupName)
            ? (request.IsOwnerDraw ? "Власні потреби" : "Операційні")
            : request.GroupName.Trim();
        if (title.Length is 0 or > 80 || groupName.Length > 60 ||
            request.MonthlyPlan < 0 || request.MonthlyPlan > 100_000_000m ||
            decimal.Round(request.MonthlyPlan, 2) != request.MonthlyPlan)
        {
            return Results.BadRequest(new { title = "Вкажіть назву статті (до 80 символів), групу і коректний місячний план." });
        }

        if (request.DefaultAccountId is { } accountId)
        {
            var exists = await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM accounting.money_accounts WHERE id = {accountId}").AnyAsync(ct);
            if (!exists) return Results.BadRequest(new { title = "Обрану касу або рахунок не знайдено." });
        }

        var id = request.Id is { } requested && requested != Guid.Empty ? requested : Guid.CreateVersion7();
        var sortOrder = request.SortOrder ?? await db.Database.SqlQuery<int>(
            $"SELECT coalesce(max(sort_order), 0) + 10 AS \"Value\" FROM accounting.expense_categories WHERE is_owner_draw = {request.IsOwnerDraw}").SingleAsync(ct);
        var actor = http.User.StaffName();

        try
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.expense_categories
                    (id, title, group_name, is_owner_draw, is_recurring, monthly_plan, default_account_id, sort_order, is_archived, created_by, updated_by)
                VALUES
                    ({id}, {title}, {groupName}, {request.IsOwnerDraw}, {request.IsRecurring}, {request.MonthlyPlan}, {request.DefaultAccountId}, {sortOrder}, false, {actor}, {actor})
                """, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Problem(title: "Стаття витрат із такою назвою вже існує.", statusCode: StatusCodes.Status409Conflict);
        }

        audit.Record("accounting.expense_category_created", "ExpenseCategory", id.ToString(),
            new { title, groupName, request.IsOwnerDraw, request.IsRecurring, request.MonthlyPlan, request.DefaultAccountId });
        await db.SaveChangesAsync(ct);
        var row = await CategoryRows(db).SingleAsync(c => c.Id == id, ct);
        return Results.Ok(row);
    }

    private static async Task<IResult> UpdateCategory(
        Guid id, UpsertExpenseCategoryRequest request, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var title = request.Title?.Trim() ?? "";
        var groupName = string.IsNullOrWhiteSpace(request.GroupName)
            ? (request.IsOwnerDraw ? "Власні потреби" : "Операційні")
            : request.GroupName.Trim();
        if (title.Length is 0 or > 80 || groupName.Length > 60 ||
            request.MonthlyPlan < 0 || request.MonthlyPlan > 100_000_000m ||
            decimal.Round(request.MonthlyPlan, 2) != request.MonthlyPlan)
        {
            return Results.BadRequest(new { title = "Вкажіть назву статті (до 80 символів), групу і коректний місячний план." });
        }

        if (request.DefaultAccountId is { } accountId)
        {
            var exists = await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM accounting.money_accounts WHERE id = {accountId}").AnyAsync(ct);
            if (!exists) return Results.BadRequest(new { title = "Обрану касу або рахунок не знайдено." });
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.Database.SqlQuery<CategoryMeta>(
            $"SELECT id, title, is_archived FROM accounting.expense_categories WHERE id = {id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (existing is null) return Results.NotFound();

        var actor = http.User.StaffName();
        try
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.expense_categories
                SET title = {title},
                    group_name = {groupName},
                    is_owner_draw = {request.IsOwnerDraw},
                    is_recurring = {request.IsRecurring},
                    monthly_plan = {request.MonthlyPlan},
                    default_account_id = {request.DefaultAccountId},
                    sort_order = coalesce({request.SortOrder}, sort_order),
                    is_archived = {request.IsArchived},
                    updated_at = now(),
                    updated_by = {actor}
                WHERE id = {id}
                """, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Problem(title: "Стаття витрат із такою назвою вже існує.", statusCode: StatusCodes.Status409Conflict);
        }

        if (!string.Equals(existing.Title, title, StringComparison.Ordinal))
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.money_transactions
                SET category = {title}, expense_category_id = {id}
                WHERE kind = 'expense'
                  AND (expense_category_id = {id}
                       OR (expense_category_id IS NULL AND lower(coalesce(category, '')) = lower({existing.Title})))
                """, ct);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.direct_expenses
                SET category = {title}, expense_category_id = {id}
                WHERE expense_category_id = {id}
                   OR (expense_category_id IS NULL AND lower(coalesce(category, '')) = lower({existing.Title}))
                """, ct);
        }

        audit.Record("accounting.expense_category_updated", "ExpenseCategory", id.ToString(),
            new { title, groupName, request.IsOwnerDraw, request.IsRecurring, request.MonthlyPlan, request.DefaultAccountId, request.IsArchived });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var row = await CategoryRows(db).SingleAsync(c => c.Id == id, ct);
        return Results.Ok(row);
    }

    private static async Task<IResult> DeleteCategory(
        Guid id, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.Database.SqlQuery<CategoryMeta>(
            $"SELECT id, title, is_archived FROM accounting.expense_categories WHERE id = {id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (existing is null) return Results.NotFound();

        var linkedCount = await db.Database.SqlQuery<int>($"""
            SELECT (
                (SELECT count(*)::int FROM accounting.money_transactions
                 WHERE kind = 'expense'
                   AND (expense_category_id = {id}
                        OR (expense_category_id IS NULL AND lower(coalesce(category, '')) = lower({existing.Title}))))
                +
                (SELECT count(*)::int FROM accounting.direct_expenses
                 WHERE expense_category_id = {id}
                    OR (expense_category_id IS NULL AND lower(coalesce(category, '')) = lower({existing.Title})))
            ) AS "Value"
            """).SingleAsync(ct);
        if (linkedCount > 0)
        {
            return Results.Problem(
                title: "Стаття вже має проведені витрати — перенесіть її в архів замість видалення.",
                statusCode: StatusCodes.Status409Conflict);
        }

        await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.expense_categories WHERE id = {id}", ct);
        audit.Record("accounting.expense_category_deleted", "ExpenseCategory", id.ToString(), new { existing.Title });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static async Task<IResult> AssignTransactionCategory(
        Guid id, AssignExpenseCategoryRequest request, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var exists = await db.Database.SqlQuery<int>(
            $"SELECT 1 AS \"Value\" FROM accounting.money_transactions WHERE id = {id} AND kind = 'expense' FOR UPDATE")
            .AnyAsync(ct);
        if (!exists) return Results.NotFound();

        string? categoryTitle = null;
        if (request.ExpenseCategoryId is { } catId)
        {
            var cat = await db.Database.SqlQuery<CategoryMeta>(
                $"SELECT id, title, is_archived FROM accounting.expense_categories WHERE id = {catId}")
                .SingleOrDefaultAsync(ct);
            if (cat is null) return Results.BadRequest(new { title = "Обрану статтю витрат не знайдено." });
            categoryTitle = cat.Title;
        }

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.money_transactions
            SET expense_category_id = {request.ExpenseCategoryId},
                category = {categoryTitle}
            WHERE id = {id}
            """, ct);

        audit.Record("accounting.money_transaction_categorized", "MoneyTransaction", id.ToString(),
            new { request.ExpenseCategoryId, categoryTitle });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static async Task<IResult> CreateDirectExpense(
        CreateDirectExpenseRequest request, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (request.Id == Guid.Empty || request.Day == default || request.ExpenseCategoryId == Guid.Empty ||
            request.Amount <= 0 || request.Amount > 100_000_000m || decimal.Round(request.Amount, 2) != request.Amount ||
            note is { Length: > 300 })
        {
            return Results.BadRequest(new { title = "Вкажіть статтю витрат, дату і коректну суму до копійки." });
        }

        var cat = await db.Database.SqlQuery<CategoryMeta>(
            $"SELECT id, title, is_archived FROM accounting.expense_categories WHERE id = {request.ExpenseCategoryId}")
            .SingleOrDefaultAsync(ct);
        if (cat is null) return Results.NotFound(new { title = "Статтю витрат не знайдено." });
        if (cat.IsArchived)
            return Results.Problem(title: "Цю статтю витрат перенесено до архіву.", statusCode: StatusCodes.Status409Conflict);

        if (request.OrgId is { } orgId)
        {
            var orgExists = await db.Database.SqlQuery<int>(
                $"SELECT 1 AS \"Value\" FROM accounting.references WHERE id = {orgId} AND kind = 'organization'")
                .AnyAsync(ct);
            if (!orgExists) return Results.BadRequest(new { title = "Обрану організацію (ФОП) не знайдено." });
        }

        var reference = string.IsNullOrWhiteSpace(request.Reference) ? cat.Title : request.Reference.Trim();
        if (reference.Length > 150)
            return Results.BadRequest(new { title = "Підстава не може перевищувати 150 символів." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.Database.SqlQuery<ExistingDirectExpense>($"""
            SELECT id, day, amount, expense_category_id, org_id, reference, note
            FROM accounting.direct_expenses WHERE id = {request.Id}
            """).SingleOrDefaultAsync(ct);
        if (existing is not null)
        {
            var same = existing.Day == request.Day && existing.Amount == request.Amount &&
                       existing.ExpenseCategoryId == request.ExpenseCategoryId &&
                       existing.OrgId == request.OrgId && existing.Reference == reference && existing.Note == note;
            return same
                ? Results.Ok(request.Id)
                : Results.Problem(title: "Витрату з цим кодом уже зареєстровано з іншими реквізитами.", statusCode: StatusCodes.Status409Conflict);
        }

        var actor = http.User.StaffName();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.direct_expenses
                (id, day, amount, expense_category_id, category, org_id, payment_source, reference, note, created_by)
            VALUES
                ({request.Id}, {request.Day}, {request.Amount}, {cat.Id}, {cat.Title}, {request.OrgId}, 'cash_direct', {reference}, {note}, {actor})
            """, ct);

        audit.Record("accounting.direct_expense_created", "DirectExpense", request.Id.ToString(),
            new { request.Day, request.Amount, categoryId = cat.Id, category = cat.Title, request.OrgId, reference });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(request.Id);
    }

    private static async Task<IResult> DeleteDirectExpense(
        Guid id, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var deleted = await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.direct_expenses WHERE id = {id}", ct);
        if (deleted == 0) return Results.NotFound();

        audit.Record("accounting.direct_expense_deleted", "DirectExpense", id.ToString(), new { actor = http.User.StaffName() });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static async Task<IResult> AssignDirectExpenseCategory(
        Guid id, AssignExpenseCategoryRequest request, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        if (request.ExpenseCategoryId is not { } catId)
            return Results.BadRequest(new { title = "Оберіть статтю витрат." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var exists = await db.Database.SqlQuery<int>(
            $"SELECT 1 AS \"Value\" FROM accounting.direct_expenses WHERE id = {id} FOR UPDATE")
            .AnyAsync(ct);
        if (!exists) return Results.NotFound();

        var cat = await db.Database.SqlQuery<CategoryMeta>(
            $"SELECT id, title, is_archived FROM accounting.expense_categories WHERE id = {catId}")
            .SingleOrDefaultAsync(ct);
        if (cat is null) return Results.BadRequest(new { title = "Обрану статтю витрат не знайдено." });

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.direct_expenses
            SET expense_category_id = {cat.Id}, category = {cat.Title}
            WHERE id = {id}
            """, ct);

        audit.Record("accounting.direct_expense_categorized", "DirectExpense", id.ToString(),
            new { expenseCategoryId = cat.Id, categoryTitle = cat.Title });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static async Task<IResult> UpdateExpense(
        string source,
        Guid id,
        UpdateExpenseRequest request,
        HttpContext http,
        IAuthorizationService authorization,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        if (source is not ("direct_cash" or "account"))
            return Results.BadRequest(new { title = "Редагувати можна лише ручні витрати з каси, рахунку або необоротних коштів." });

        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (request.Day == default || request.ExpenseCategoryId == Guid.Empty ||
            request.Amount <= 0 || request.Amount > 100_000_000m || decimal.Round(request.Amount, 2) != request.Amount ||
            note is { Length: > 300 })
        {
            return Results.BadRequest(new { title = "Вкажіть статтю витрат, дату і коректну суму до копійки." });
        }

        if (source == "account" || request.AccountId.HasValue)
        {
            var payCheck = await authorization.AuthorizeAsync(http.User, http,
                PermissionRequirement.PolicyName([PermissionKeys.AccountingPay]));
            if (!payCheck.Succeeded) return Results.Forbid();
        }
        if (source == "account")
        {
            var postCheck = await authorization.AuthorizeAsync(http.User, http,
                PermissionRequirement.PolicyName([PermissionKeys.AccountingPost]));
            if (!postCheck.Succeeded) return Results.Forbid();
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        Guid? currentCategoryId;
        Guid? preservedOrgId;
        if (source == "direct_cash")
        {
            var existingDirect = await db.Database.SqlQuery<ExistingDirectExpense>($"""
                SELECT id, day, amount, expense_category_id, org_id, reference, note
                FROM accounting.direct_expenses WHERE id = {id} FOR UPDATE
                """).SingleOrDefaultAsync(ct);
            if (existingDirect is null) return Results.NotFound();
            currentCategoryId = existingDirect.ExpenseCategoryId;
            preservedOrgId = existingDirect.OrgId;
        }
        else
        {
            var existingAccountTx = await db.Database.SqlQuery<EditableAccountExpense>($"""
                SELECT t.id, t.account_id, a.org_id, t.day, t.expense_category_id,
                    (t.invoice_payment_id IS NULL AND t.order_id IS NULL AND t.order_payment_id IS NULL
                     AND t.order_refund_id IS NULL AND t.transfer_pair_id IS NULL
                     AND NOT EXISTS (SELECT FROM accounting.payout_lines l WHERE l.transaction_id = t.id)) AS can_edit
                FROM accounting.money_transactions t
                JOIN accounting.money_accounts a ON a.id = t.account_id
                WHERE t.id = {id} AND t.kind = 'expense'
                FOR UPDATE OF t
                """).SingleOrDefaultAsync(ct);
            if (existingAccountTx is null) return Results.NotFound();
            if (!existingAccountTx.CanEdit)
            {
                return Results.Problem(
                    title: "Цю операцію пов’язано з документом або звірено з випискою — редагуйте її через відповідний документ.",
                    statusCode: StatusCodes.Status409Conflict);
            }
            currentCategoryId = existingAccountTx.ExpenseCategoryId;
            preservedOrgId = existingAccountTx.OrgId;
        }

        Guid? requestedOrgId = request.OrgId is { } rid && rid != Guid.Empty ? rid : null;
        if (requestedOrgId is { } explicitOrgId)
        {
            var orgExists = await db.Database.SqlQuery<int>(
                $"SELECT 1 AS \"Value\" FROM accounting.references WHERE id = {explicitOrgId} AND kind = 'organization'")
                .AnyAsync(ct);
            if (!orgExists) return Results.NotFound(new { title = "Обрану організацію не знайдено." });
        }
        var targetOrgId = requestedOrgId ?? preservedOrgId;

        var cat = await db.Database.SqlQuery<CategoryMeta>(
            $"SELECT id, title, is_archived FROM accounting.expense_categories WHERE id = {request.ExpenseCategoryId}")
            .SingleOrDefaultAsync(ct);
        if (cat is null) return Results.NotFound(new { title = "Статтю витрат не знайдено." });
        if (cat.IsArchived && currentCategoryId != cat.Id)
            return Results.Problem(title: "Цю статтю витрат перенесено до архіву.", statusCode: StatusCodes.Status409Conflict);

        var reference = string.IsNullOrWhiteSpace(request.Reference) ? cat.Title : request.Reference.Trim();
        if (reference.Length > 150)
            return Results.BadRequest(new { title = "Підстава не може перевищувати 150 символів." });

        AccountLockInfo? targetAccount = null;
        if (request.AccountId is { } targetAccountId)
        {
            targetAccount = await MoneyAccounts.LoadAccountAsync(db, targetAccountId, forUpdate: true, ct);
            if (targetAccount is null)
                return Results.NotFound(new { title = "Обрану касу або рахунок не знайдено." });
            if (targetAccount.IsArchived)
                return Results.Problem(title: "Цю касу або рахунок перенесено до архіву.", statusCode: StatusCodes.Status409Conflict);
            if (request.Day < targetAccount.OpeningDay)
            {
                return Results.Problem(
                    title: $"Дата витрати не може передувати даті початкового залишку рахунку ({targetAccount.OpeningDay:yyyy-MM-dd}).",
                    statusCode: StatusCodes.Status409Conflict);
            }
        }

        var actor = http.User.StaffName();
        var resultId = id;
        try
        {
            if (source == "direct_cash" && targetAccount is null)
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.direct_expenses
                    SET day = {request.Day},
                        amount = {request.Amount},
                        expense_category_id = {cat.Id},
                        category = {cat.Title},
                        org_id = {targetOrgId},
                        reference = {reference},
                        note = {note}
                    WHERE id = {id}
                    """, ct);
            }
            else if (source == "account" && targetAccount is not null)
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.money_transactions
                    SET account_id = {targetAccount.Id},
                        day = {request.Day},
                        amount = {-request.Amount},
                        expense_category_id = {cat.Id},
                        category = {cat.Title},
                        reference = {reference},
                        note = {note}
                    WHERE id = {id}
                    """, ct);
            }
            else if (source == "direct_cash" && targetAccount is not null)
            {
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.direct_expenses WHERE id = {id}", ct);
                resultId = Guid.CreateVersion7();
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.money_transactions
                        (id, account_id, day, kind, amount, category, expense_category_id, reference, note, created_by)
                    VALUES
                        ({resultId}, {targetAccount.Id}, {request.Day}, 'expense', {-request.Amount}, {cat.Title}, {cat.Id}, {reference}, {note}, {actor})
                    """, ct);
            }
            else
            {
                await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.money_transactions WHERE id = {id}", ct);
                resultId = Guid.CreateVersion7();
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.direct_expenses
                        (id, day, amount, expense_category_id, category, org_id, payment_source, reference, note, created_by)
                    VALUES
                        ({resultId}, {request.Day}, {request.Amount}, {cat.Id}, {cat.Title}, {targetOrgId}, 'cash_direct', {reference}, {note}, {actor})
                    """, ct);
            }
        }
        catch (PostgresException ex) when (ex.SqlState == "PV001")
        {
            return Results.Problem(
                title: "Не можна змінювати операцію в закритому податковому періоді.",
                statusCode: StatusCodes.Status409Conflict);
        }

        audit.Record("accounting.expense_updated", targetAccount is null ? "DirectExpense" : "MoneyTransaction", resultId.ToString(),
            new { fromSource = source, previousId = id, toAccountId = targetAccount?.Id, request.Day, request.Amount, categoryId = cat.Id, category = cat.Title, reference });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(resultId);
    }

    private static async Task<IResult> UpsertMonthPlan(
        string month, UpsertExpenseMonthPlanRequest request, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        if (month.Length != 7 || month[4] != '-' ||
            !int.TryParse(month[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var year) ||
            !int.TryParse(month[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var m) ||
            year is < 2000 or > 2100 || m is < 1 or > 12)
        {
            return Results.BadRequest(new { title = "Некоректний формат місяця (очікується YYYY-MM)." });
        }

        if ((request.TargetAmount is { } target && (target < 0 || target > 100_000_000m || decimal.Round(target, 2) != target)) ||
            (request.GrossProfitManual is { } gp && (gp < 0 || gp > 100_000_000m || decimal.Round(gp, 2) != gp)))
        {
            return Results.BadRequest(new { title = "Перевірте суму плану та валового прибутку (до копійки, не менше нуля)." });
        }

        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note is { Length: > 300 }) return Results.BadRequest(new { title = "Коментар до 300 символів." });

        var actor = http.User.StaffName();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.expense_month_plans (month, target_amount, gross_profit_manual, note, updated_at, updated_by)
            VALUES ({month}, {request.TargetAmount}, {request.GrossProfitManual}, {note}, now(), {actor})
            ON CONFLICT (month) DO UPDATE
            SET target_amount = EXCLUDED.target_amount,
                gross_profit_manual = EXCLUDED.gross_profit_manual,
                note = EXCLUDED.note,
                updated_at = now(),
                updated_by = EXCLUDED.updated_by
            """, ct);

        audit.Record("accounting.expense_month_plan_saved", "ExpenseMonthPlan", month,
            new { request.TargetAmount, request.GrossProfitManual, note });
        await db.SaveChangesAsync(ct);
        return Results.Ok(month);
    }

    private static async Task<IResult> GetReport(
        PoliValkoDbContext db,
        TimeProvider time,
        DateOnly? from = null,
        DateOnly? to = null,
        Guid? org = null,
        Guid? accountId = null,
        string? source = null,
        CancellationToken ct = default)
    {
        var today = KyivTime.Today(time);
        var start = from ?? new DateOnly(today.Year, today.Month, 1);
        var end = to ?? new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
        if (start.Year is < 2000 or > 2100 || end.Year is < 2000 or > 2100)
            return Results.BadRequest(new { title = "Вкажіть коректний період (2000–2100)." });
        if (end < start) return Results.BadRequest(new { title = "Дата завершення не може бути меншою за дату початку." });
        var normalizedSource = string.IsNullOrWhiteSpace(source) ? null : source.Trim().ToLowerInvariant();
        if (normalizedSource is not (null or "account" or "direct_cash" or "stock_writeoff" or "dntrade"))
            return Results.BadRequest(new { title = "Некоректний фільтр джерела витрат." });
        if (accountId is not null && normalizedSource is "direct_cash" or "stock_writeoff")
            return Results.BadRequest(new { title = "Не можна одночасно вказати рахунок і позарахункове джерело витрат." });

        string? singleMonth = start.Day == 1 &&
                              start.Year == end.Year &&
                              start.Month == end.Month &&
                              end.Day == DateTime.DaysInMonth(start.Year, start.Month)
            ? $"{start.Year:D4}-{start.Month:D2}"
            : null;

        var categories = await CategoryDefinitions(db)
            .OrderBy(c => c.IsOwnerDraw)
            .ThenBy(c => c.SortOrder)
            .ThenBy(c => c.Title)
            .ThenBy(c => c.Id)
            .ToListAsync(ct);

        var includeAccounts = normalizedSource is null or "account";
        var includeDirectCash = normalizedSource is null or "direct_cash" && accountId is null;
        var includeWriteOffs = normalizedSource is null or "stock_writeoff" && accountId is null;
        var includeDnTrade = normalizedSource is null or "dntrade" or "account";

        var txs = new List<ExpenseRawTx>();
        if (includeAccounts)
        {
            var accountTxs = await db.Database.SqlQuery<ExpenseRawTx>($"""
                SELECT t.id, t.day, 'account'::text AS source, t.account_id, a.title AS account_title, o.title AS organization,
                    abs(t.amount) AS amount, t.reference, t.note, t.category, t.expense_category_id, t.created_by,
                    (t.invoice_payment_id IS NULL AND t.order_id IS NULL AND t.order_payment_id IS NULL AND t.order_refund_id IS NULL
                     AND NOT EXISTS (SELECT FROM accounting.payout_lines l WHERE l.transaction_id = t.id)) AS can_delete
                FROM accounting.money_transactions t
                JOIN accounting.money_accounts a ON a.id = t.account_id
                JOIN accounting.references o ON o.id = a.org_id
                WHERE t.kind = 'expense'
                  AND t.day >= {start}
                  AND t.day <= {end}
                  AND ({org}::uuid IS NULL OR a.org_id = {org}::uuid)
                  AND ({accountId}::uuid IS NULL OR t.account_id = {accountId}::uuid)
                ORDER BY t.day DESC, t.created_at DESC, t.id DESC
                """).ToListAsync(ct);
            txs.AddRange(accountTxs);
        }

        if (includeDirectCash)
        {
            var directTxs = await db.Database.SqlQuery<ExpenseRawTx>($"""
                SELECT d.id, d.day, 'direct_cash'::text AS source, NULL::uuid AS account_id,
                    {DirectCashLabel}::text AS account_title,
                    coalesce(o.title, '')::text AS organization,
                    d.amount, d.reference, d.note, d.category, d.expense_category_id, d.created_by,
                    true AS can_delete
                FROM accounting.direct_expenses d
                LEFT JOIN accounting.references o ON o.id = d.org_id
                WHERE d.day >= {start}
                  AND d.day <= {end}
                  AND ({org}::uuid IS NULL OR d.org_id = {org}::uuid)
                ORDER BY d.day DESC, d.created_at DESC, d.id DESC
                """).ToListAsync(ct);
            txs.AddRange(directTxs);
        }

        if (includeWriteOffs)
        {
            var writeOffTxs = await db.Database.SqlQuery<ExpenseRawTx>($"""
                SELECT d.id, d.day, 'stock_writeoff'::text AS source, NULL::uuid AS account_id,
                    'Товар зі складу (собівартість)'::text AS account_title,
                    coalesce(d.organization, '')::text AS organization,
                    d.total AS amount,
                    CASE WHEN d.details->>'reason' = 'owner_draw'
                         THEN 'Списання № ' || coalesce(d.number, d.source_id) || ' · Вилучення власника товаром'
                         ELSE 'Списання № ' || coalesce(d.number, d.source_id) || ' · На потреби магазину'
                    END AS reference,
                    d.details->>'comment' AS note,
                    CASE WHEN d.details->>'reason' = 'owner_draw'
                         THEN '__owner_draw__'
                         ELSE 'Поточні витрати на магазин'
                    END AS category,
                    NULL::uuid AS expense_category_id,
                    'Склад'::text AS created_by,
                    false AS can_delete
                FROM accounting.documents d
                WHERE d.entity_type = 'stockOperation'
                  AND d.kind = 'writeOff'
                  AND d.status = 'posted'
                  AND d.total IS NOT NULL
                  AND d.total > 0
                  AND (d.details->>'reason') IN ('owner_draw', 'own')
                  AND d.day >= {start}
                  AND d.day <= {end}
                  AND ({org}::uuid IS NULL OR d.native_org_id = {org}::uuid)
                ORDER BY d.day DESC, d.id DESC
                """).ToListAsync(ct);
            txs.AddRange(writeOffTxs);
        }

        if (includeDnTrade)
        {
            var dnTradeTxs = await db.Database.SqlQuery<ExpenseRawTx>($"""
                WITH org_accts AS (
                    SELECT DISTINCT ON (ma.org_id, ma.kind)
                           ma.id, ma.title, ma.kind, ma.org_id,
                           lower(o.source_id) AS org_src, o.title AS org_title
                    FROM accounting.money_accounts ma
                    JOIN accounting.references o
                      ON o.id = ma.org_id AND o.kind = 'organization' AND o.source_account = 'valko-dntrade' AND o.source_id IS NOT NULL
                    WHERE NOT ma.is_archived
                    ORDER BY ma.org_id, ma.kind, ma.id
                )
                SELECT d.id,
                       d.day,
                       'dntrade'::text AS source,
                       a.id AS account_id,
                       coalesce(a.title, 'DNTrade') AS account_title,
                       coalesce(a.org_title, d.organization, '')::text AS organization,
                       round(abs(d.total), 2) AS amount,
                       CASE
                           WHEN d.entity_type = 'bankPayment' AND lower(coalesce(d.kind, '')) = 'salary'
                               THEN 'Зарплата (банк №' || coalesce(d.number, d.source_id) || ')'
                           WHEN nullif(btrim(d.details->'cost'->>'title'), '') IS NOT NULL
                               THEN btrim(d.details->'cost'->>'title') || ' · №' || coalesce(d.number, d.source_id)
                           ELSE 'Витрата DNTrade №' || coalesce(d.number, d.source_id)
                       END AS reference,
                       nullif(btrim(concat_ws(' · ',
                           CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець')
                                THEN NULL
                                ELSE nullif(btrim(d.partner_title), '')
                           END,
                           nullif(btrim(d.details->>'note'), '')
                       )), '') AS note,
                       CASE
                           WHEN d.entity_type = 'bankPayment' AND lower(coalesce(d.kind, '')) = 'salary' THEN 'Зарплата персоналу'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%зарплат%'
                             OR lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%заплат%' THEN 'Зарплата персоналу'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%комунал%' THEN 'Комунальні платежі та інтернет'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%оренд%' THEN 'Оренда приміщення'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%податк%'
                            AND lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%найм%' THEN 'Податки за найманих'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%податк%' THEN 'Податки ФОП'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%доставк%' THEN 'Доставки'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%магазин%' THEN 'Поточні витрати на магазин'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%програмн%' THEN 'Програмне забезпечення (Навколо, Checkbox)'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%звязк%'
                             OR lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%зв''язк%'
                             OR lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%зв’язк%' THEN 'Послуги зв’язку'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%коміс%' THEN 'Комісія банку'
                           WHEN lower(coalesce(d.details->'cost'->>'title', '')) LIKE '%власн%' THEN '__owner_draw__'
                           ELSE nullif(btrim(d.details->'cost'->>'title'), '')
                       END AS category,
                       NULL::uuid AS expense_category_id,
                       CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL
                            THEN btrim(d.details->'user'->>'name') || ' · DNTrade'
                            ELSE 'DNTrade'
                       END AS created_by,
                       false AS can_delete
                FROM accounting.documents d
                LEFT JOIN org_accts a
                  ON a.org_src = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
                 AND a.kind = CASE WHEN d.entity_type = 'bankPayment' THEN 'bank' ELSE 'cash' END
                WHERE d.source_account = 'valko-dntrade'
                  AND d.status = 'active'
                  AND d.day IS NOT NULL
                  AND d.total IS NOT NULL
                  AND d.total > 0
                  AND d.day >= {start}
                  AND d.day <= {end}
                  AND (
                      (d.entity_type = 'cashOrder' AND lower(coalesce(d.kind, '')) IN ('other_cost', 'costs_out'))
                      OR (d.entity_type = 'bankPayment' AND (
                          lower(coalesce(d.kind, '')) IN ('salary', 'costs_out', 'other_cost')
                          OR (lower(coalesce(d.kind, '')) = 'out' AND nullif(btrim(d.details->'cost'->>'title'), '') IS NOT NULL)
                      ))
                  )
                  AND ({org}::uuid IS NULL OR a.org_id = {org}::uuid)
                  AND ({accountId}::uuid IS NULL OR a.id = {accountId}::uuid)
                ORDER BY d.day DESC, d.id DESC
                """).ToListAsync(ct);
            txs.AddRange(dnTradeTxs);
        }

        txs = txs
            .OrderByDescending(t => t.Day)
            .ThenByDescending(t => t.Id)
            .ToList();

        var accountingSalesRevenue = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(
                CASE WHEN d.entity_type = 'customerReturn' THEN -abs(d.total) ELSE abs(d.total) END
            ), 0) AS "Value"
            FROM accounting.documents d
            WHERE d.day >= {start}
              AND d.day <= {end}
              AND d.total IS NOT NULL
              AND d.entity_type IN ('invoice', 'customerReturn', 'receipt')
              AND lower(btrim(coalesce(nullif(d.currency, ''), d.details->>'currency_iso', 'uah'))) IN ('uah', '980', '')
              AND (
                  (d.source_account = 'polivalko-native'
                   AND d.status = 'posted'
                   AND ((d.entity_type = 'invoice' AND d.kind = 'out')
                        OR (d.entity_type = 'customerReturn' AND d.kind = 'customerReturn')))
                  OR
                  (d.source_account <> 'polivalko-native'
                   AND lower(btrim(coalesce(nullif(d.status, ''), d.details->>'status', ''))) IN ('active', 'активна', 'активний', 'posted')
                   AND lower(btrim(coalesce(d.details->>'status', ''))) NOT IN (
                       'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                       'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                   )
                   AND (
                       (d.entity_type = 'invoice'
                        AND lower(btrim(coalesce(nullif(d.kind, ''), d.details->>'type', ''))) IN (
                            'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                            'видаткова накладна', 'видаткованакладна'
                        ))
                       OR d.entity_type = 'customerReturn'
                       OR (d.entity_type = 'receipt'
                           AND NOT EXISTS (
                               SELECT 1
                               FROM accounting.documents i
                               WHERE i.source_account = d.source_account
                                 AND lower(i.source_id) = lower(coalesce(
                                     nullif(btrim(d.parent_ref), ''),
                                     CASE jsonb_typeof(d.details->'parent_document')
                                         WHEN 'string' THEN nullif(btrim(d.details->>'parent_document'), '')
                                         WHEN 'number' THEN d.details->>'parent_document'
                                         WHEN 'object' THEN nullif(coalesce(
                                             nullif(btrim(d.details->'parent_document'->>'external_id'), ''),
                                             btrim(d.details->'parent_document'->>'id')
                                         ), '')
                                     END
                                 ))
                                 AND i.entity_type = 'invoice'
                                 AND lower(btrim(coalesce(nullif(i.kind, ''), i.details->>'type', ''))) IN (
                                     'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                                     'видаткова накладна', 'видаткованакладна'
                                 )
                                 AND lower(btrim(coalesce(nullif(i.status, ''), i.details->>'status', ''))) IN (
                                     'active', 'активна', 'активний', 'posted'
                                 )
                                 AND lower(btrim(coalesce(i.details->>'status', ''))) NOT IN (
                                     'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                                     'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                                 )
                           ))
                   ))
              )
              AND ({org}::uuid IS NULL
                   OR d.native_org_id = {org}::uuid
                   OR EXISTS (
                       SELECT 1 FROM accounting.references org_ref
                       WHERE org_ref.id = {org}::uuid AND org_ref.kind = 'organization'
                         AND org_ref.source_account = d.source_account
                         AND lower(org_ref.source_id) = lower(coalesce(d.organization_id, ''))
                   ))
            """).SingleAsync(ct);

        var onlineSalesRevenue = 0m;
        if (org is null)
        {
            var fromUtc = KyivTime.StartOfDay(start);
            var toUtc = KyivTime.StartOfDay(end.AddDays(1));
            onlineSalesRevenue = await db.Database.SqlQuery<decimal>($"""
                SELECT (
                    coalesce((
                        SELECT sum(o.total)
                        FROM ordering.orders o
                        WHERE o.created_at >= {fromUtc}
                          AND o.created_at < {toUtc}
                          AND (o.status IN ('Confirmed', 'Paid', 'Shipped', 'ReadyForPickup', 'Completed')
                               OR (o.status = 'Cancelled'
                                   AND EXISTS (SELECT 1 FROM ordering.order_refunds r WHERE r.order_id = o.id AND r.status = 'Succeeded')))
                          AND NOT EXISTS (
                              SELECT 1
                              FROM accounting.documents d
                              WHERE d.source_account = 'polivalko-native'
                                AND d.entity_type = 'invoice'
                                AND d.kind = 'out'
                                AND d.status = 'posted'
                                AND d.details->>'origin' = 'pos'
                                AND d.details->'pos'->>'orderId' IS NOT NULL
                                AND d.details->'pos'->>'orderId' = o.id::text
                          )
                    ), 0)
                    -
                    coalesce((
                        SELECT sum(r.amount)
                        FROM ordering.order_refunds r
                        JOIN ordering.orders o ON o.id = r.order_id
                        WHERE r.status = 'Succeeded'
                          AND r.completed_at >= {fromUtc}
                          AND r.completed_at < {toUtc}
                          AND o.status IN ('Confirmed', 'Paid', 'Shipped', 'ReadyForPickup', 'Completed', 'Cancelled')
                          AND NOT EXISTS (
                              SELECT 1
                              FROM accounting.documents d
                              WHERE d.source_account = 'polivalko-native'
                                AND d.entity_type = 'invoice'
                                AND d.kind = 'out'
                                AND d.status = 'posted'
                                AND d.details->>'origin' = 'pos'
                                AND d.details->'pos'->>'orderId' IS NOT NULL
                                AND d.details->'pos'->>'orderId' = o.id::text
                          )
                    ), 0)
                ) AS "Value"
                """).SingleAsync(ct);
        }

        var salesRevenue = accountingSalesRevenue + onlineSalesRevenue;

        ExpenseMonthPlanRow? monthPlan = null;
        if (singleMonth is not null)
        {
            monthPlan = await db.Database.SqlQuery<ExpenseMonthPlanRow>($"""
                SELECT month, target_amount, gross_profit_manual, note
                FROM accounting.expense_month_plans
                WHERE month = {singleMonth}
                """).SingleOrDefaultAsync(ct);
        }

        var byId = categories.ToDictionary(c => c.Id);
        var byLowerTitle = categories
            .GroupBy(c => c.Title.Trim().ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First());

        var buckets = new Dictionary<Guid, List<ExpenseRawTx>>();
        var uncategorized = new List<ExpenseRawTx>();

        decimal accountExpensesTotal = 0m;
        decimal directCashTotal = 0m;

        var defaultOwnerDrawCategory = categories.FirstOrDefault(c => c.IsOwnerDraw && !c.IsArchived)
            ?? categories.FirstOrDefault(c => c.IsOwnerDraw);

        foreach (var t in txs)
        {
            if (t.Source is "direct_cash" or "stock_writeoff") directCashTotal += t.Amount;
            else accountExpensesTotal += t.Amount;

            Guid? matchedId = null;
            if (t.ExpenseCategoryId is { } cid && byId.ContainsKey(cid))
            {
                matchedId = cid;
            }
            else if (t.Category == "__owner_draw__" && defaultOwnerDrawCategory is not null)
            {
                matchedId = defaultOwnerDrawCategory.Id;
            }
            else if (!string.IsNullOrWhiteSpace(t.Category) && byLowerTitle.TryGetValue(t.Category.Trim().ToLowerInvariant(), out var byTitle))
            {
                matchedId = byTitle.Id;
            }

            if (matchedId is { } id)
            {
                if (!buckets.TryGetValue(id, out var list)) buckets[id] = list = [];
                list.Add(t);
            }
            else
            {
                uncategorized.Add(t);
            }
        }

        decimal operatingTotal = 0m;
        decimal ownerDrawTotal = 0m;
        decimal categoryPlanTotal = 0m;

        var preRows = new List<(ExpenseCategoryRow? Category, decimal Actual, List<ExpenseRawTx> Items)>();
        foreach (var c in categories)
        {
            buckets.TryGetValue(c.Id, out var items);
            items ??= [];
            var actual = items.Sum(x => x.Amount);
            if (c.IsArchived && items.Count == 0) continue;

            if (c.IsOwnerDraw) ownerDrawTotal += actual;
            else
            {
                operatingTotal += actual;
                if (!c.IsArchived && decimal.TryParse(c.MonthlyPlan, NumberStyles.Number, CultureInfo.InvariantCulture, out var plan))
                    categoryPlanTotal += plan;
            }

            preRows.Add((c, actual, items));
        }

        if (uncategorized.Count > 0)
        {
            var actual = uncategorized.Sum(x => x.Amount);
            operatingTotal += actual;
            preRows.Add((null, actual, uncategorized));
        }

        var rows = new List<ExpenseReportCategoryRow>(preRows.Count);
        foreach (var (c, actual, items) in preRows)
        {
            var baseTotal = c?.IsOwnerDraw == true ? ownerDrawTotal : operatingTotal;
            var share = baseTotal > 0 ? Math.Round(actual / baseTotal * 100m, 1) : 0m;
            var txRows = items.Select(x => new ExpenseReportTransactionRow(
                x.Id,
                x.Day,
                x.Source,
                x.AccountId,
                x.AccountTitle,
                x.Organization,
                Money(x.Amount),
                x.Reference,
                x.Note,
                x.Category,
                x.CreatedBy,
                x.CanDelete)).ToList();

            if (c is not null)
            {
                rows.Add(new ExpenseReportCategoryRow(
                    c.Id,
                    c.Title,
                    c.GroupName,
                    c.IsOwnerDraw,
                    c.IsRecurring,
                    c.MonthlyPlan,
                    c.DefaultAccountId,
                    c.DefaultAccountTitle,
                    c.IsArchived,
                    Money(actual),
                    txRows.Count,
                    share.ToString("0.0", CultureInfo.InvariantCulture),
                    txRows));
            }
            else
            {
                rows.Add(new ExpenseReportCategoryRow(
                    null,
                    "Без статті витрат",
                    "Інше",
                    false,
                    false,
                    "0.00",
                    null,
                    null,
                    false,
                    Money(actual),
                    txRows.Count,
                    share.ToString("0.0", CultureInfo.InvariantCulture),
                    txRows));
            }
        }

        var effectivePlan = monthPlan?.TargetAmount ?? categoryPlanTotal;
        return Results.Ok(new ExpenseReportDto(
            start,
            end,
            singleMonth,
            Money(operatingTotal),
            Money(ownerDrawTotal),
            Money(operatingTotal + ownerDrawTotal),
            Money(accountExpensesTotal),
            Money(directCashTotal),
            Money(categoryPlanTotal),
            monthPlan?.TargetAmount is { } targetVal ? Money(targetVal) : null,
            Money(effectivePlan),
            monthPlan?.GrossProfitManual is { } gpVal ? Money(gpVal) : null,
            Money(salesRevenue),
            monthPlan?.Note,
            rows));
    }
}
