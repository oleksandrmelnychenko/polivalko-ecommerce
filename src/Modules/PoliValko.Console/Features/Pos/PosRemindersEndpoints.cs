using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Accounting;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Pos;

public sealed record PosClientReminderDto(
    Guid Id,
    Guid? PartnerId,
    string ClientName,
    string? Phone,
    string Title,
    string? Note,
    DateOnly RemindOn,
    int? IntervalDays,
    string Status,
    Guid? SaleDocumentId,
    string? SaleNumber,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    string? CompletedBy,
    DateTimeOffset? CompletedAt,
    int DaysUntil);

public sealed record PosRemindersSummaryDto(
    int OverdueCount,
    int TodayCount,
    int UpcomingCount,
    int TotalPendingCount,
    List<PosClientReminderDto> Items);

public sealed record CreatePosReminderRequest(
    Guid Id,
    Guid? PartnerId,
    string ClientName,
    string? Phone,
    string Title,
    DateOnly? RemindOn = null,
    int? IntervalDays = null,
    string? Note = null,
    Guid? SaleDocumentId = null,
    string? SaleNumber = null);

public sealed record UpdatePosReminderRequest(
    string ClientName,
    string? Phone,
    string Title,
    DateOnly RemindOn,
    int? IntervalDays = null,
    string? Note = null);

public sealed record CompletePosReminderRequest(
    bool CreateNext = false,
    int? NextIntervalDays = null,
    DateOnly? NextRemindOn = null);

public sealed record SnoozePosReminderRequest(
    int? AddDays = null,
    DateOnly? RemindOn = null);

public sealed record CompletePosReminderResultDto(
    PosClientReminderDto Completed,
    PosClientReminderDto? NextReminder);

internal static class PosRemindersEndpoints
{
    private sealed record ReminderCountsRow(int OverdueCount, int TodayCount, int UpcomingCount, int TotalPendingCount);

    private sealed record ReminderRow(
        Guid Id,
        Guid? PartnerId,
        string ClientName,
        string? Phone,
        string Title,
        string? Note,
        DateOnly RemindOn,
        int? IntervalDays,
        string Status,
        Guid? SaleDocumentId,
        string? SaleNumber,
        string CreatedBy,
        DateTimeOffset CreatedAt,
        string? CompletedBy,
        DateTimeOffset? CompletedAt);

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/reminders", ListAsync)
            .WithName("ConsolePosListReminders")
            .WithSummary("Список нагадувань клієнтам про повторне внесення добрив або обробки з лічильниками на сьогодні й прострочених.")
            .Produces<PosRemindersSummaryDto>();

        group.MapPost("/reminders", CreateAsync)
            .WithName("ConsolePosCreateReminder")
            .WithSummary("Створити нагадування клієнту про повторне внесення або обробку.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .Produces<PosClientReminderDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPut("/reminders/{id:guid}", UpdateAsync)
            .WithName("ConsolePosUpdateReminder")
            .WithSummary("Оновити нагадування клієнту.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .Produces<PosClientReminderDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/reminders/{id:guid}/complete", CompleteAsync)
            .WithName("ConsolePosCompleteReminder")
            .WithSummary("Позначити нагадування як виконане (клієнту нагадано) та за потреби запланувати наступне внесення.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .Produces<CompletePosReminderResultDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/reminders/{id:guid}/snooze", SnoozeAsync)
            .WithName("ConsolePosSnoozeReminder")
            .WithSummary("Перенести дату нагадування клієнту.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .Produces<PosClientReminderDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/reminders/{id:guid}/cancel", CancelAsync)
            .WithName("ConsolePosCancelReminder")
            .WithSummary("Скасувати нагадування клієнту.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .Produces<PosClientReminderDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> ListAsync(
        PoliValkoDbContext db,
        TimeProvider time,
        string? scope = "pending",
        string? q = null,
        Guid? partnerId = null,
        CancellationToken ct = default)
    {
        if (q is { Length: > 160 })
            return PosEndpoints.ValidationError("q", "Запит задовгий.");

        var today = PosEndpoints.KyivToday(time);
        var normalizedScope = (scope ?? "pending").Trim().ToLowerInvariant();
        if (normalizedScope is not ("due" or "pending" or "upcoming" or "done" or "all"))
            normalizedScope = "pending";

        var counts = await db.Database.SqlQuery<ReminderCountsRow>($"""
            SELECT
                count(*) FILTER (WHERE status = 'pending' AND remind_on < {today})::int AS overdue_count,
                count(*) FILTER (WHERE status = 'pending' AND remind_on = {today})::int AS today_count,
                count(*) FILTER (WHERE status = 'pending' AND remind_on > {today})::int AS upcoming_count,
                count(*) FILTER (WHERE status = 'pending')::int AS total_pending_count
            FROM accounting.pos_client_reminders
            """).SingleAsync(ct);

        var term = q?.Trim() ?? "";
        var rawDigits = new string(term.Where(char.IsDigit).ToArray());
        var hasQuery = term.Length > 0;
        var hasDigits = rawDigits.Length >= 3;
        var textPattern = hasQuery ? $"%{term}%" : "";
        var digitsPattern = hasDigits ? $"%{rawDigits}%" : "";

        var rows = await db.Database.SqlQuery<ReminderRow>($"""
            SELECT
                id, partner_id, client_name, phone, title, note, remind_on,
                interval_days, status, sale_document_id, sale_number,
                created_by, created_at, completed_by, completed_at
            FROM accounting.pos_client_reminders
            WHERE ({partnerId}::uuid IS NULL OR partner_id = {partnerId}::uuid)
              AND (
                  ({normalizedScope} = 'due' AND status = 'pending' AND remind_on <= {today})
                  OR ({normalizedScope} = 'pending' AND status = 'pending')
                  OR ({normalizedScope} = 'upcoming' AND status = 'pending' AND remind_on > {today})
                  OR ({normalizedScope} = 'done' AND status IN ('done', 'cancelled'))
                  OR ({normalizedScope} = 'all')
              )
              AND (
                  NOT {hasQuery}
                  OR client_name ILIKE {textPattern}
                  OR title ILIKE {textPattern}
                  OR coalesce(note, '') ILIKE {textPattern}
                  OR coalesce(phone, '') ILIKE {textPattern}
                  OR coalesce(sale_number, '') ILIKE {textPattern}
                  OR ({hasDigits} AND phone_digits IS NOT NULL AND phone_digits LIKE {digitsPattern})
              )
            ORDER BY
                CASE WHEN status = 'pending' THEN 0 ELSE 1 END ASC,
                CASE WHEN status = 'pending' THEN remind_on END ASC NULLS LAST,
                created_at DESC,
                id DESC
            LIMIT 150
            """).ToListAsync(ct);

        return Results.Ok(new PosRemindersSummaryDto(
            counts.OverdueCount,
            counts.TodayCount,
            counts.UpcomingCount,
            counts.TotalPendingCount,
            rows.Select(r => ToDto(r, today)).ToList()));
    }

    private static async Task<IResult> CreateAsync(
        CreatePosReminderRequest req,
        HttpContext http,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (req.Id == Guid.Empty)
            return PosEndpoints.ValidationError("id", "Некоректний ідентифікатор нагадування.");
        var clientName = req.ClientName?.Trim() ?? "";
        var title = req.Title?.Trim() ?? "";
        var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        var saleNumber = string.IsNullOrWhiteSpace(req.SaleNumber) ? null : req.SaleNumber.Trim();
        if (clientName.Length is 0 or > 200)
            return PosEndpoints.ValidationError("clientName", "Вкажіть ім’я клієнта (до 200 символів).");
        if (title.Length is 0 or > 300)
            return PosEndpoints.ValidationError("title", "Вкажіть назву внесення або обробки (до 300 символів).");
        if (note is { Length: > 1000 })
            return PosEndpoints.ValidationError("note", "Коментар має бути до 1000 символів.");
        if (req.Phone is { Length: > 32 })
            return PosEndpoints.ValidationError("phone", "Телефон має містити до 32 символів.");
        if (req.IntervalDays is { } idays && idays is < 1 or > 3650)
            return PosEndpoints.ValidationError("intervalDays", "Інтервал має бути від 1 до 3650 днів.");

        var today = PosEndpoints.KyivToday(time);
        var remindOn = req.RemindOn ?? (req.IntervalDays is { } days ? today.AddDays(days) : today.AddDays(14));
        var (phone, phoneDigits) = AccountingEntry.NormalizePhone(req.Phone);
        var now = time.GetUtcNow();
        var staffName = http.User.StaffName();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        if (req.PartnerId is { } pid && pid != Guid.Empty)
        {
            var partnerExists = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.partners WHERE id = {pid} AND merged_into IS NULL
                """).AnyAsync(ct);
            if (!partnerExists)
                return PosEndpoints.ValidationError("partnerId", "Обраного контрагента не знайдено.");
        }

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.pos_client_reminders(
                id, partner_id, client_name, phone, phone_digits, title, note, remind_on,
                interval_days, status, sale_document_id, sale_number, created_by, created_at)
            VALUES (
                {req.Id}, {req.PartnerId}, {clientName}, {phone}, {phoneDigits}, {title}, {note}, {remindOn},
                {req.IntervalDays}, 'pending', {req.SaleDocumentId}, {saleNumber}, {staffName}, {now})
            ON CONFLICT (id) DO NOTHING
            """, ct);

        audit.Record("pos.reminder_created", "PosClientReminder", req.Id.ToString(), new
        {
            req.PartnerId,
            clientName,
            phone,
            title,
            remindOn,
            req.IntervalDays,
            req.SaleNumber,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var saved = await LoadSingleAsync(db, req.Id, ct);
        return Results.Ok(ToDto(saved!, today));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        UpdatePosReminderRequest req,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var clientName = req.ClientName?.Trim() ?? "";
        var title = req.Title?.Trim() ?? "";
        var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        if (clientName.Length is 0 or > 200)
            return PosEndpoints.ValidationError("clientName", "Вкажіть ім’я клієнта (до 200 символів).");
        if (title.Length is 0 or > 300)
            return PosEndpoints.ValidationError("title", "Вкажіть назву внесення або обробки (до 300 символів).");
        if (note is { Length: > 1000 })
            return PosEndpoints.ValidationError("note", "Коментар має бути до 1000 символів.");
        if (req.Phone is { Length: > 32 })
            return PosEndpoints.ValidationError("phone", "Телефон має містити до 32 символів.");
        if (req.IntervalDays is { } idays && idays is < 1 or > 3650)
            return PosEndpoints.ValidationError("intervalDays", "Інтервал має бути від 1 до 3650 днів.");

        var (phone, phoneDigits) = AccountingEntry.NormalizePhone(req.Phone);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.pos_client_reminders
            SET client_name = {clientName},
                phone = {phone},
                phone_digits = {phoneDigits},
                title = {title},
                note = {note},
                remind_on = {req.RemindOn},
                interval_days = {req.IntervalDays}
            WHERE id = {id}
            """, ct);
        if (updated == 0) return Results.NotFound();

        audit.Record("pos.reminder_updated", "PosClientReminder", id.ToString(), new { clientName, phone, title, req.RemindOn, req.IntervalDays });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var saved = await LoadSingleAsync(db, id, ct);
        return saved is null ? Results.NotFound() : Results.Ok(ToDto(saved, PosEndpoints.KyivToday(time)));
    }

    private static async Task<IResult> CompleteAsync(
        Guid id,
        CompletePosReminderRequest? req,
        HttpContext http,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var body = req ?? new CompletePosReminderRequest();
        var today = PosEndpoints.KyivToday(time);
        var now = time.GetUtcNow();
        var staffName = http.User.StaffName();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await LoadSingleAsync(db, id, ct, forUpdate: true);
        if (existing is null) return Results.NotFound();

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.pos_client_reminders
            SET status = 'done', completed_by = {staffName}, completed_at = {now}
            WHERE id = {id}
            """, ct);

        Guid? nextId = null;
        if (body.CreateNext)
        {
            var nextDays = body.NextIntervalDays ?? existing.IntervalDays ?? 14;
            if (nextDays is < 1 or > 3650) nextDays = 14;
            var nextRemindOn = body.NextRemindOn ?? today.AddDays(nextDays);
            nextId = Guid.CreateVersion7(now);
            var (_, phoneDigits) = AccountingEntry.NormalizePhone(existing.Phone);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.pos_client_reminders(
                    id, partner_id, client_name, phone, phone_digits, title, note, remind_on,
                    interval_days, status, sale_document_id, sale_number, created_by, created_at)
                VALUES (
                    {nextId.Value}, {existing.PartnerId}, {existing.ClientName}, {existing.Phone}, {phoneDigits},
                    {existing.Title}, {existing.Note}, {nextRemindOn}, {nextDays}, 'pending',
                    {existing.SaleDocumentId}, {existing.SaleNumber}, {staffName}, {now})
                """, ct);
        }

        audit.Record("pos.reminder_completed", "PosClientReminder", id.ToString(), new { body.CreateNext, nextId });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var completed = await LoadSingleAsync(db, id, ct);
        var next = nextId.HasValue ? await LoadSingleAsync(db, nextId.Value, ct) : null;
        return Results.Ok(new CompletePosReminderResultDto(ToDto(completed!, today), next is not null ? ToDto(next, today) : null));
    }

    private static async Task<IResult> SnoozeAsync(
        Guid id,
        SnoozePosReminderRequest req,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var today = PosEndpoints.KyivToday(time);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await LoadSingleAsync(db, id, ct);
        if (existing is null) return Results.NotFound();

        var baseDay = existing.RemindOn > today ? existing.RemindOn : today;
        var nextDate = req.RemindOn ?? baseDay.AddDays(Math.Clamp(req.AddDays ?? 3, 1, 365));

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.pos_client_reminders
            SET remind_on = {nextDate}, status = 'pending', completed_by = NULL, completed_at = NULL
            WHERE id = {id}
            """, ct);

        audit.Record("pos.reminder_snoozed", "PosClientReminder", id.ToString(), new { remindOn = nextDate });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var saved = await LoadSingleAsync(db, id, ct);
        return saved is null ? Results.NotFound() : Results.Ok(ToDto(saved, today));
    }

    private static async Task<IResult> CancelAsync(
        Guid id,
        HttpContext http,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var today = PosEndpoints.KyivToday(time);
        var now = time.GetUtcNow();
        var staffName = http.User.StaffName();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.pos_client_reminders
            SET status = 'cancelled', completed_by = {staffName}, completed_at = {now}
            WHERE id = {id}
            """, ct);
        if (updated == 0) return Results.NotFound();

        audit.Record("pos.reminder_cancelled", "PosClientReminder", id.ToString(), new { cancelledBy = staffName });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var saved = await LoadSingleAsync(db, id, ct);
        return saved is null ? Results.NotFound() : Results.Ok(ToDto(saved, today));
    }

    private static Task<ReminderRow?> LoadSingleAsync(PoliValkoDbContext db, Guid id, CancellationToken ct, bool forUpdate = false) =>
        forUpdate
            ? db.Database.SqlQuery<ReminderRow>($"""
                SELECT
                    id, partner_id, client_name, phone, title, note, remind_on,
                    interval_days, status, sale_document_id, sale_number,
                    created_by, created_at, completed_by, completed_at
                FROM accounting.pos_client_reminders
                WHERE id = {id}
                FOR UPDATE
                """).SingleOrDefaultAsync(ct)
            : db.Database.SqlQuery<ReminderRow>($"""
                SELECT
                    id, partner_id, client_name, phone, title, note, remind_on,
                    interval_days, status, sale_document_id, sale_number,
                    created_by, created_at, completed_by, completed_at
                FROM accounting.pos_client_reminders
                WHERE id = {id}
                """).SingleOrDefaultAsync(ct);

    private static PosClientReminderDto ToDto(ReminderRow row, DateOnly today) =>
        new(
            row.Id,
            row.PartnerId,
            row.ClientName,
            row.Phone,
            row.Title,
            row.Note,
            row.RemindOn,
            row.IntervalDays,
            row.Status,
            row.SaleDocumentId,
            row.SaleNumber,
            row.CreatedBy,
            row.CreatedAt,
            row.CompletedBy,
            row.CompletedAt,
            row.RemindOn.DayNumber - today.DayNumber);
}
