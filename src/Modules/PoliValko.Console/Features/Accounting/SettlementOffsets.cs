using System.Globalization;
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

public sealed record OffsetTargetItem(
    Guid Id,
    string TargetType,
    Guid OrgId,
    string Organization,
    DateOnly Day,
    string Label,
    string Total,
    string Due);

public sealed record SettlementOffsetRow(
    Guid Id,
    Guid OrgId,
    string Organization,
    DateOnly Day,
    string Amount,
    string ReceivableLabel,
    string PayableLabel,
    string? Note,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    bool IsAutomatic);

public sealed record PartnerOffsetsState(
    List<OffsetTargetItem> Receivables,
    List<OffsetTargetItem> Payables,
    List<SettlementOffsetRow> Offsets);

public sealed record CreateSettlementOffsetRequest(
    Guid Id,
    Guid OrgId,
    DateOnly Day,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount,
    string ReceivableType,
    Guid ReceivableId,
    string PayableType,
    Guid PayableId,
    string? Note);

internal sealed record OffsetTargetLock(Guid Id, Guid PartnerId, Guid OrgId, DateOnly Day, string Currency, string Direction, decimal? Due, string Status);
internal sealed record ExistingOffset(Guid Id, Guid OrgId, Guid PartnerId, DateOnly Day, decimal Amount,
    Guid? ReceivableDocumentId, Guid? ReceivableOpeningId, Guid? PayableDocumentId, Guid? PayableOpeningId, string? Note, bool IsAutomatic);

internal static class SettlementOffsets
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/partners/{id:guid}/offsets", ListPartnerOffsets).WithName("ConsolePartnerSettlementOffsets")
            .Produces<PartnerOffsetsState>();
        group.MapPost("/partners/{id:guid}/offsets", CreateOffset).WithName("ConsoleCreateSettlementOffset")
            .RequirePermission(PermissionKeys.AccountingPay).Produces<Guid>();
        group.MapDelete("/offsets/{id:guid}", DeleteOffset).WithName("ConsoleDeleteSettlementOffset")
            .RequirePermission(PermissionKeys.AccountingPost).Produces<Guid>();
    }

    private static async Task<IResult> ListPartnerOffsets(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        var partnerExists = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.partners WHERE id={id}
            """).AnyAsync(ct);
        if (!partnerExists) return Results.NotFound();

        var receivables = await db.Database.SqlQuery<OffsetTargetItem>($"""
            SELECT i.id, 'document' AS target_type, i.org_id, o.title AS organization, i.day,
                (CASE WHEN i.kind='supplierReturn' THEN 'Повернення постачальнику № ' ELSE 'Видаткова № ' END)
                    || coalesce(nullif(d.number, ''), d.source_id) AS label,
                round(i.total,2)::text AS total, round(i.due,2)::text AS due
            FROM accounting.invoice_operations i
            JOIN accounting.documents d ON d.id = i.id
            JOIN accounting.references o ON o.id = i.org_id
            WHERE i.partner_id = {id} AND i.status = 'posted' AND i.kind IN ('out','supplierReturn') AND i.currency = 'UAH' AND i.due > 0
            UNION ALL
            SELECT po.id, 'opening' AS target_type, po.org_id, o.title AS organization, po.day,
                'Початковий борг (рядок ' || po.position::text || ')' AS label,
                round(po.amount,2)::text AS total, round(po.due,2)::text AS due
            FROM accounting.partner_opening_balances po
            JOIN accounting.references o ON o.id = po.org_id
            WHERE po.partner_id = {id} AND po.direction = 'receivable' AND po.due > 0
            ORDER BY day, label, id
            """).ToListAsync(ct);

        var payables = await db.Database.SqlQuery<OffsetTargetItem>($"""
            SELECT i.id, 'document' AS target_type, i.org_id, o.title AS organization, i.day,
                (CASE WHEN i.kind = 'customerReturn' THEN 'Повернення № ' ELSE 'Прибуткова № ' END)
                    || coalesce(nullif(d.number, ''), d.source_id) AS label,
                round(i.total,2)::text AS total, round(i.due,2)::text AS due
            FROM accounting.invoice_operations i
            JOIN accounting.documents d ON d.id = i.id
            JOIN accounting.references o ON o.id = i.org_id
            WHERE i.partner_id = {id} AND i.status = 'posted' AND i.kind IN ('in', 'customerReturn') AND i.currency = 'UAH' AND i.due > 0
            UNION ALL
            SELECT po.id, 'opening' AS target_type, po.org_id, o.title AS organization, po.day,
                'Початковий борг (рядок ' || po.position::text || ')' AS label,
                round(po.amount,2)::text AS total, round(po.due,2)::text AS due
            FROM accounting.partner_opening_balances po
            JOIN accounting.references o ON o.id = po.org_id
            WHERE po.partner_id = {id} AND po.direction = 'payable' AND po.due > 0
            ORDER BY day, label, id
            """).ToListAsync(ct);

        var offsets = await db.Database.SqlQuery<SettlementOffsetRow>($"""
            SELECT s.id, s.org_id, o.title AS organization, s.day, s.amount::text,
                CASE
                    WHEN s.receivable_document_id IS NOT NULL THEN
                        (CASE WHEN rd.kind='supplierReturn' THEN 'Повернення постачальнику № ' ELSE 'Видаткова № ' END)
                        || coalesce(nullif(rd.number, ''), rd.source_id)
                    ELSE 'Початковий борг від ' || to_char(ro.day, 'DD.MM.YYYY') || ' (рядок ' || ro.position::text || ')'
                END AS receivable_label,
                CASE
                    WHEN s.payable_document_id IS NOT NULL THEN
                        (CASE WHEN pd.kind = 'customerReturn' THEN 'Повернення № ' ELSE 'Прибуткова № ' END)
                        || coalesce(nullif(pd.number, ''), pd.source_id)
                    ELSE 'Початковий борг від ' || to_char(po.day, 'DD.MM.YYYY') || ' (рядок ' || po.position::text || ')'
                END AS payable_label,
                s.note, s.created_by, s.created_at,s.is_automatic
            FROM accounting.settlement_offsets s
            JOIN accounting.references o ON o.id = s.org_id
            LEFT JOIN accounting.documents rd ON rd.id = s.receivable_document_id
            LEFT JOIN accounting.partner_openings ro ON ro.id = s.receivable_opening_id
            LEFT JOIN accounting.documents pd ON pd.id = s.payable_document_id
            LEFT JOIN accounting.partner_openings po ON po.id = s.payable_opening_id
            WHERE s.partner_id = {id}
            ORDER BY s.day DESC, s.created_at DESC, s.id DESC
            """).ToListAsync(ct);

        return Results.Ok(new PartnerOffsetsState(receivables, payables, offsets));
    }

    private static async Task<IResult> CreateOffset(
        Guid id,
        CreateSettlementOffsetRequest request,
        HttpContext http,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (request.Id == Guid.Empty || request.OrgId == Guid.Empty || request.Day == default ||
            request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount ||
            request.ReceivableType is not ("document" or "opening") ||
            request.PayableType is not ("document" or "opening") ||
            request.ReceivableId == Guid.Empty || request.PayableId == Guid.Empty ||
            note is { Length: > 300 })
            return Results.BadRequest(new { title = "Вкажіть організацію, дату, суму до копійки та обидва документи для взаємозаліку." });

        Guid? recDocId = request.ReceivableType == "document" ? request.ReceivableId : null;
        Guid? recOpenId = request.ReceivableType == "opening" ? request.ReceivableId : null;
        Guid? payDocId = request.PayableType == "document" ? request.PayableId : null;
        Guid? payOpenId = request.PayableType == "opening" ? request.PayableId : null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var partnerValid = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.partners WHERE id={id} AND merged_into IS NULL FOR SHARE
            """).AnyAsync(ct);
        if (!partnerValid) return Conflict("Контрагента не знайдено або картку об’єднано з іншою.");

        // Lock documents and openings in deterministic UUID order to prevent deadlocks.
        Guid[] docIds = new[] { recDocId, payDocId }.Where(x => x.HasValue).Select(x => x!.Value).Distinct().Order().ToArray();
        if (docIds.Length > 0)
        {
            await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM accounting.documents WHERE id = ANY({docIds}) ORDER BY id FOR UPDATE
                """).ToListAsync(ct);
        }

        Guid[] openIds = new[] { recOpenId, payOpenId }.Where(x => x.HasValue).Select(x => x!.Value).Distinct().Order().ToArray();
        if (openIds.Length > 0)
        {
            await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM accounting.partner_openings WHERE id = ANY({openIds}) ORDER BY id FOR UPDATE
                """).ToListAsync(ct);
        }

        var existing = await db.Database.SqlQuery<ExistingOffset>($"""
            SELECT id, org_id, partner_id, day, amount, note, is_automatic,
                receivable_document_id, receivable_opening_id, payable_document_id, payable_opening_id
            FROM accounting.settlement_offsets WHERE id={request.Id}
            """).SingleOrDefaultAsync(ct);
        if (existing is not null)
        {
            if (existing.IsAutomatic) return Conflict("Цей взаємозалік створено проведенням повернення постачальнику.");
            var same = existing.PartnerId == id && existing.OrgId == request.OrgId && existing.Day == request.Day &&
                       existing.Amount == request.Amount && existing.Note == note &&
                       existing.ReceivableDocumentId == recDocId && existing.ReceivableOpeningId == recOpenId &&
                       existing.PayableDocumentId == payDocId && existing.PayableOpeningId == payOpenId;
            return same ? Results.Ok(request.Id) : Conflict("Взаємозалік із цим кодом уже зареєстровано з іншими реквізитами.");
        }

        if (!await SettlementOperationKeys.ReserveAsync(db, "offset", request.Id, ct))
            return Conflict("Взаємозалік із цим кодом вже зареєстровано або сторновано. Для нового взаємозаліку відкрийте нову форму.");

        var rec = await LoadTargetAsync(db, request.ReceivableType, request.ReceivableId, ct);
        var pay = await LoadTargetAsync(db, request.PayableType, request.PayableId, ct);
        if (rec is null || pay is null) return Results.NotFound();
        if (rec.PartnerId != id || pay.PartnerId != id)
            return Conflict("Обидва документи мають належати одному контрагенту.");
        if (rec.OrgId != request.OrgId || pay.OrgId != request.OrgId)
            return Conflict("Взаємозалік можливий лише в межах однієї організації.");
        if (rec.Status == "cancelled") return Conflict("Документ «До отримання» вже сторновано. Взаємозалік не проведено.");
        if (pay.Status == "cancelled") return Conflict("Документ «До сплати» вже сторновано. Взаємозалік не проведено.");
        if (rec.Due is not decimal receivableDue || pay.Due is not decimal payableDue)
            return Conflict("Для взаємозаліку оберіть проведені документи.");
        if (rec.Currency != "UAH" || pay.Currency != "UAH")
            return Conflict("Взаємозалік підтримується лише для документів у гривні (UAH).");
        if (rec.Direction != "receivable" || pay.Direction != "payable")
            return Conflict("Оберіть документ «До отримання» і документ «До сплати».");

        var minDay = rec.Day > pay.Day ? rec.Day : pay.Day;
        if (request.Day < minDay)
            return Conflict($"Дата взаємозаліку не може передувати датам документів ({minDay:dd.MM.yyyy}).");

        var maxAllowed = Math.Min(receivableDue, payableDue);
        if (maxAllowed <= 0)
            return Conflict("Один із обраних документів уже повністю закрито.");
        if (request.Amount > maxAllowed)
            return Conflict($"Сума перевищує доступний залишок для взаємозаліку ({maxAllowed.ToString("N2", CultureInfo.GetCultureInfo("uk-UA"))} грн).");

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.settlement_offsets(
                id, org_id, partner_id, day, amount,
                receivable_document_id, receivable_opening_id,
                payable_document_id, payable_opening_id,
                note, created_by)
            VALUES(
                {request.Id}, {request.OrgId}, {id}, {request.Day}, {request.Amount},
                {recDocId}, {recOpenId},
                {payDocId}, {payOpenId},
                {note}, {http.User.StaffName()})
            """, ct);

        audit.Record("accounting.settlement_offset_created", "SettlementOffset", request.Id.ToString(),
            new { PartnerId = id, request.OrgId, request.Day, request.Amount, recDocId, recOpenId, payDocId, payOpenId, note });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(request.Id);
    }

    private static async Task<IResult> DeleteOffset(Guid id, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.Database.SqlQuery<ExistingOffset>($"""
            SELECT id, org_id, partner_id, day, amount, note, is_automatic,
                receivable_document_id, receivable_opening_id, payable_document_id, payable_opening_id
            FROM accounting.settlement_offsets WHERE id={id} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (existing is null) return Results.NotFound();
        if (existing.IsAutomatic) return Conflict("Цей взаємозалік створено автоматично. Сторнуйте документ повернення постачальнику.");

        Guid[] docIds = new[] { existing.ReceivableDocumentId, existing.PayableDocumentId }
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().Order().ToArray();
        if (docIds.Length > 0)
        {
            await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM accounting.documents WHERE id = ANY({docIds}) ORDER BY id FOR UPDATE
                """).ToListAsync(ct);
        }

        Guid[] openIds = new[] { existing.ReceivableOpeningId, existing.PayableOpeningId }
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().Order().ToArray();
        if (openIds.Length > 0)
        {
            await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM accounting.partner_openings WHERE id = ANY({openIds}) ORDER BY id FOR UPDATE
                """).ToListAsync(ct);
        }

        await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.settlement_offsets WHERE id={id}", ct);
        audit.Record("accounting.settlement_offset_deleted", "SettlementOffset", id.ToString(), existing);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static async Task<OffsetTargetLock?> LoadTargetAsync(PoliValkoDbContext db, string type, Guid id, CancellationToken ct)
    {
        if (type == "document")
        {
            return (await db.Database.SqlQuery<OffsetTargetLock>($"""
                SELECT id, partner_id, org_id, day, currency,
                    CASE WHEN kind IN ('out','supplierReturn') THEN 'receivable' ELSE 'payable' END AS direction,
                    due, status
                FROM accounting.invoice_operations
                WHERE id = {id}
                """).ToListAsync(ct)).SingleOrDefault();
        }

        return (await db.Database.SqlQuery<OffsetTargetLock>($"""
            SELECT id, partner_id, org_id, day, 'UAH' AS currency, direction, due, 'posted' AS status
            FROM accounting.partner_opening_balances
            WHERE id = {id}
            """).ToListAsync(ct)).SingleOrDefault();
    }

    private static IResult Conflict(string detail) => Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);
}
