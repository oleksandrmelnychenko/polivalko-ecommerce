using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Console.Features.Accounting;

public sealed record NewPartner(
    Guid Id,
    string Title,
    string Kind,
    string? Category = null,
    string? Phone = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal DiscountPercent = 0m,
    string? Note = null);
public sealed record UpdatePartnerProfileRequest(
    string? Phone,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal DiscountPercent,
    string? Note = null);
public sealed record NewLine(Guid ProductId, decimal Quantity, decimal Price);
public sealed record NewDraft(Guid Id, Guid PartnerId, string Kind, string Number, DateOnly Day,
    string OrganizationId, string StoreId, List<NewLine>? Lines,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool AwaitingSupplierInvoice = false);
public sealed record DraftChange(string Revision, NewDraft Draft);
internal sealed record ProductReference(Guid Id, string Name, string Sku);
public sealed record RegisterReference(string Id, string Title);
public sealed record ReferenceRequest(string Title, Guid? Id = null);
public sealed record RenameReferenceRequest(string Title);
public sealed record BalancePartnerLink(long HeadingPosition, Guid PartnerId, Guid? Previous);
public sealed record BalanceRowLink(Guid PartnerId, Guid? Previous);
public sealed record PartnerNameChange(Guid Id, string Title, string? Note, string PreviousTitle, string? PreviousNote);
public sealed record PartnerNameChanges(List<PartnerNameChange> Changes);

internal static class AccountingEntry
{
    internal static async Task<IResult> LinkPartner(Guid id, BalancePartnerLink input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var valid = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.settlements s JOIN accounting.partners p ON p.id={input.PartnerId} AND p.merged_into IS NULL AND p.archived_at IS NULL
                AND (p.source_account=s.source_account OR p.source_account='polivalko-native')
            WHERE s.report_id={id} AND NOT s.footer AND s.heading_position={input.HeadingPosition}
            """).AnyAsync(ct);
        if (!valid) return Invalid("Контрагента або рядок звіту не знайдено.");
        if (input.Previous.HasValue && input.Previous != input.PartnerId)
        {
            await db.Database.SqlQuery<Guid>($"""
                SELECT partner_id AS "Value" FROM accounting.balance_partner_links
                WHERE report_id={id} AND heading_position={input.HeadingPosition} FOR UPDATE
                """).ToListAsync(ct);
            var confirmed = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.partner_openings WHERE report_id={id} AND heading_position={input.HeadingPosition}
                """).AnyAsync(ct);
            if (confirmed) return Results.Problem(detail: "За цією прив’язкою вже підтверджено початковий борг.", statusCode: 409);
        }
        int changed;
        if (input.Previous is Guid previous)
            changed = await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.balance_partner_links SET partner_id={input.PartnerId}
                WHERE report_id={id} AND heading_position={input.HeadingPosition} AND partner_id={previous}
                """, ct);
        else
            changed = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.balance_partner_links VALUES ({id},{input.HeadingPosition},{input.PartnerId})
                ON CONFLICT DO NOTHING
                """, ct);
        if (changed == 0)
        {
            var applied = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.balance_partner_links WHERE report_id={id}
                    AND heading_position={input.HeadingPosition} AND partner_id={input.PartnerId}
                """).AnyAsync(ct);
            return applied ? Results.Ok(input.PartnerId) : Results.Conflict();
        }
        audit.Record("accounting.balance_partner_linked", "BalanceReport", id.ToString(), input);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(input.PartnerId);
    }

    // Links one report row to a partner, overriding its heading's link: DNTrade puts same-named partners under one heading.
    internal static async Task<IResult> LinkRow(Guid id, long position, BalanceRowLink input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var heading = (await db.Database.SqlQuery<long>($"""
            SELECT s.heading_position AS "Value" FROM accounting.settlements s JOIN accounting.partners p ON p.id={input.PartnerId} AND p.merged_into IS NULL AND p.archived_at IS NULL
                AND (p.source_account=s.source_account OR p.source_account='polivalko-native')
            WHERE s.report_id={id} AND NOT s.footer AND s.position={position} AND s.heading_position IS NOT NULL
            """).ToListAsync(ct)).Cast<long?>().SingleOrDefault();
        if (heading == null) return Invalid("Контрагента або рядок звіту не знайдено.");
        // Lock both links so a concurrent opening confirmation sees either the old or the new owner of the row.
        await db.Database.SqlQuery<Guid>($"""
            SELECT partner_id AS "Value" FROM accounting.balance_partner_links
            WHERE report_id={id} AND heading_position={heading} FOR UPDATE
            """).ToListAsync(ct);
        await db.Database.SqlQuery<Guid>($"""
            SELECT partner_id AS "Value" FROM accounting.balance_row_links WHERE report_id={id} AND position={position} FOR UPDATE
            """).ToListAsync(ct);
        var confirmed = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.partner_openings WHERE report_id={id} AND position={position}
            """).AnyAsync(ct);
        if (confirmed) return Results.Problem(detail: "За цим рядком уже підтверджено початковий борг.", statusCode: 409);
        int changed;
        if (input.Previous is Guid previous)
            changed = await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.balance_row_links SET partner_id={input.PartnerId}
                WHERE report_id={id} AND position={position} AND partner_id={previous}
                """, ct);
        else
            changed = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.balance_row_links VALUES ({id},{position},{input.PartnerId}) ON CONFLICT DO NOTHING
                """, ct);
        if (changed == 0)
        {
            var applied = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.balance_row_links WHERE report_id={id} AND position={position}
                    AND partner_id={input.PartnerId}
                """).AnyAsync(ct);
            return applied ? Results.Ok(input.PartnerId) : Results.Problem(detail: "Прив’язку рядка вже змінили. Оновіть сторінку.", statusCode: 409);
        }
        audit.Record("accounting.balance_row_linked", "BalanceReport", id.ToString(), new { Position = position, input.PartnerId, input.Previous });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(input.PartnerId);
    }

    // Links every unlinked heading of the report whose name matches exactly one partner.
    internal static async Task<IResult> LinkAllCandidates(Guid id, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var linked = await db.Database.SqlQuery<long>($"""
            INSERT INTO accounting.balance_partner_links(report_id,heading_position,partner_id)
            SELECT DISTINCT s.report_id,s.heading_position,c.candidate FROM accounting.settlements s
            JOIN accounting.partner_name_candidates c ON c.source_account=s.source_account AND c.candidate_count=1
                AND c.name=trim(regexp_replace(lower(s.partner_title),'[[:space:]  ]+',' ','g'))
            WHERE s.report_id={id} AND NOT s.footer AND s.heading_position IS NOT NULL
            ON CONFLICT DO NOTHING RETURNING heading_position AS "Value"
            """).ToListAsync(ct);
        if (linked.Count > 0)
        {
            audit.Record("accounting.balance_partners_linked", "BalanceReport", id.ToString(), new { Headings = linked });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(linked.Count);
    }

    internal static async Task<IResult> RenamePartners(PartnerNameChanges input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        if (input.Changes is not { Count: > 0 and <= 500 } || input.Changes.Select(c => c.Id).Distinct().Count() != input.Changes.Count)
            return Invalid("Оберіть від 1 до 500 контрагентів.");
        var changes = input.Changes.Select(c => c with { Title = (c.Title ?? "").Trim(), Note = string.IsNullOrWhiteSpace(c.Note) ? null : c.Note.Trim() }).ToList();
        if (changes.Any(c => c.Title.Length is 0 or > 300 || c.Note is { Length: > 500 }))
            return Invalid("Назва має бути від 1 до 300 символів, опис — до 500.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var applied = 0;
        foreach (var c in changes)
        {
            var changed = await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.partners SET title={c.Title},note={c.Note},
                    source_title=CASE WHEN source_account<>'polivalko-native' THEN coalesce(source_title,title) END
                WHERE id={c.Id} AND merged_into IS NULL AND archived_at IS NULL AND title={c.PreviousTitle} AND note IS NOT DISTINCT FROM {c.PreviousNote}
                    AND (title<>{c.Title} OR note IS DISTINCT FROM {c.Note})
                """, ct);
            if (changed > 0)
            {
                applied++;
                audit.Record("accounting.partner_renamed", "Partner", c.Id.ToString(), c);
                continue;
            }
            var current = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.partners WHERE id={c.Id} AND title={c.Title} AND note IS NOT DISTINCT FROM {c.Note}
                """).AnyAsync(ct);
            if (!current) return Results.Problem(detail: "Назву контрагента вже змінили. Оновіть сторінку.", statusCode: 409);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(applied);
    }

    internal static (string? Phone, string? Digits) NormalizePhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, null);
        var trimmed = raw.Trim();
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (digits.Length == 0) return (null, null);
        if (digits.Length == 10 && digits[0] == '0') digits = "38" + digits;
        else if (digits.Length == 9) digits = "380" + digits;
        return (trimmed, digits);
    }

    internal static async Task<IResult> UpdatePartnerProfile(Guid id, UpdatePartnerProfileRequest input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        if (id == Guid.Empty) return Invalid("Некоректний ідентифікатор контрагента.");
        if (input.Phone is { Length: > 32 }) return Invalid("Номер телефону має містити до 32 символів.");
        if (input.DiscountPercent is < 0m or > 50m || decimal.Round(input.DiscountPercent, 2) != input.DiscountPercent)
            return Invalid("Фіксована знижка має бути від 0% до 50% (до 2 знаків після коми).");
        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (note is { Length: > 500 }) return Invalid("Опис має бути до 500 символів.");
        var (phone, phoneDigits) = NormalizePhone(input.Phone);
        if (!string.IsNullOrWhiteSpace(input.Phone) && (phoneDigits is null || phoneDigits.Length < 7 || phoneDigits.Length > 20))
            return Invalid("Вкажіть коректний номер телефону (від 7 до 20 цифр).");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.partners
            SET phone = {phone},
                phone_digits = {phoneDigits},
                discount_percent = {input.DiscountPercent},
                note = coalesce({note}, note)
            WHERE id = {id} AND merged_into IS NULL AND archived_at IS NULL
            """, ct);
        if (updated == 0) return Results.NotFound();

        audit.Record("accounting.partner_profile_updated", "AccountingPartner", id.ToString(), new
        {
            phone,
            discountPercent = input.DiscountPercent,
            note,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    internal static async Task<IResult> CreatePartner(NewPartner input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var category = string.IsNullOrWhiteSpace(input.Category) ? null : input.Category.Trim();
        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (input.Id == Guid.Empty || string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 300 ||
            input.Kind is not ("juridical" or "individual") || category is { Length: > 120 } || note is { Length: > 500 })
            return Invalid("Перевірте назву та вид контрагента.");
        if (input.Phone is { Length: > 32 })
            return Invalid("Номер телефону має містити до 32 символів.");
        if (input.DiscountPercent is < 0m or > 50m || decimal.Round(input.DiscountPercent, 2) != input.DiscountPercent)
            return Invalid("Фіксована знижка має бути від 0% до 50% (до 2 знаків після коми).");
        var (phone, phoneDigits) = NormalizePhone(input.Phone);
        if (!string.IsNullOrWhiteSpace(input.Phone) && (phoneDigits is null || phoneDigits.Length < 7 || phoneDigits.Length > 20))
            return Invalid("Вкажіть коректний номер телефону (від 7 до 20 цифр).");

        var title = input.Title.Trim();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var inserted = category == null
            ? await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.partners(id,source_account,source_id,title,kind,note,phone,phone_digits,discount_percent,details)
                VALUES ({input.Id},'polivalko-native',{input.Id.ToString()},{title},{input.Kind},{note},{phone},{phoneDigits},{input.DiscountPercent},jsonb_build_object('origin','console'))
                ON CONFLICT (id) DO NOTHING
                """, ct)
            : await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.partners(id,source_account,source_id,title,kind,note,phone,phone_digits,discount_percent,details)
                VALUES ({input.Id},'polivalko-native',{input.Id.ToString()},{title},{input.Kind},{note},{phone},{phoneDigits},{input.DiscountPercent},
                    jsonb_build_object('origin','console','category',jsonb_build_object('title',{category})))
                ON CONFLICT (id) DO NOTHING
                """, ct);
        if (inserted == 0)
        {
            var matches = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.partners WHERE id={input.Id} AND source_account='polivalko-native'
                AND title={title} AND kind={input.Kind} AND details->'category'->>'title' IS NOT DISTINCT FROM {category}
                AND phone IS NOT DISTINCT FROM {phone} AND discount_percent = {input.DiscountPercent}
                """).AnyAsync(ct);
            return matches ? Results.Ok(input.Id) : Results.Conflict();
        }
        audit.Record("accounting.partner_created", "AccountingPartner", input.Id.ToString(), new { title, category, phone, input.DiscountPercent });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(input.Id);
    }

    internal static IQueryable<RegisterReference> Organizations(PoliValkoDbContext db) =>
        db.Database.SqlQuery<RegisterReference>($"""
            SELECT id::text,title FROM accounting.references WHERE kind='organization'
            """);

    internal static IQueryable<RegisterReference> Stores(PoliValkoDbContext db) =>
        db.Database.SqlQuery<RegisterReference>($"""
            SELECT id::text,title FROM accounting.references WHERE kind='store'
            """);

    internal static Task<IResult> CreateOrganization(ReferenceRequest input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct) =>
        CreateReference("organization", input, db, audit, ct);

    internal static Task<IResult> UpdateOrganization(Guid id, RenameReferenceRequest input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct) =>
        RenameReference("organization", id, input, db, audit, ct);

    internal static Task<IResult> CreateStore(ReferenceRequest input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct) =>
        CreateReference("store", input, db, audit, ct);

    internal static Task<IResult> UpdateStore(Guid id, RenameReferenceRequest input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct) =>
        RenameReference("store", id, input, db, audit, ct);

    private static async Task<IResult> CreateReference(string kind, ReferenceRequest input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var title = (input.Title ?? "").Trim();
        if (title.Length is 0 or > 200) return Invalid("Назва має бути від 1 до 200 символів.");
        var id = input.Id is { } provided && provided != Guid.Empty ? provided : Guid.NewGuid();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.Database.SqlQuery<RegisterReference>($"""
            SELECT id::text,title FROM accounting.references WHERE id={id} AND kind={kind} AND source_account='polivalko-native'
            """).SingleOrDefaultAsync(ct);
        if (existing != null)
            return string.Equals(existing.Title, title, StringComparison.Ordinal) ? Results.Ok(existing) : Results.Conflict();
        var duplicate = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.references WHERE kind={kind} AND lower(trim(title))=lower({title}) AND id<>{id}
            """).AnyAsync(ct);
        if (duplicate)
            return Results.Problem(
                detail: kind == "organization" ? "Організація з такою назвою вже існує." : "Склад з такою назвою вже існує.",
                statusCode: StatusCodes.Status409Conflict);
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.references(id,source_account,kind,source_id,title)
            VALUES ({id},'polivalko-native',{kind},{id.ToString()},{title})
            ON CONFLICT (id) DO NOTHING
            """, ct);
        if (inserted == 0) return Results.Conflict();
        audit.Record(kind == "organization" ? "accounting.organization_created" : "accounting.store_created",
            "AccountingReference", id.ToString(), new { kind, title });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new RegisterReference(id.ToString(), title));
    }

    private static async Task<IResult> RenameReference(string kind, Guid id, RenameReferenceRequest input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var title = (input.Title ?? "").Trim();
        if (title.Length is 0 or > 200) return Invalid("Назва має бути від 1 до 200 символів.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var duplicate = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.references WHERE kind={kind} AND lower(trim(title))=lower({title}) AND id<>{id}
            """).AnyAsync(ct);
        if (duplicate)
            return Results.Problem(
                detail: kind == "organization" ? "Організація з такою назвою вже існує." : "Склад з такою назвою вже існує.",
                statusCode: StatusCodes.Status409Conflict);
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.references SET title={title} WHERE id={id} AND kind={kind}
            """, ct);
        if (updated == 0) return Results.NotFound();
        if (kind == "organization")
            await db.Database.ExecuteSqlAsync($"UPDATE accounting.documents SET organization={title} WHERE native_org_id={id}", ct);
        audit.Record(kind == "organization" ? "accounting.organization_renamed" : "accounting.store_renamed",
            "AccountingReference", id.ToString(), new { kind, title });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new RegisterReference(id.ToString(), title));
    }

    internal static Task<IResult> CreateDraft(NewDraft input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct) =>
        SaveDraft(input, null, db, audit, ct);

    internal static Task<IResult> UpdateDraft(Guid id, DraftChange change, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct) =>
        change.Draft == null || id != change.Draft.Id || string.IsNullOrWhiteSpace(change.Revision)
            ? Task.FromResult(Invalid("Невідома версія чернетки."))
            : SaveDraft(change.Draft, change.Revision, db, audit, ct);

    private sealed record DraftForDeletion(string Status, string Kind, decimal Total, string? Revision, string? PreviousBillStatus);

    internal static async Task<IResult> DeleteDraft(Guid id, string? expectedRevision, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var invoice = (await db.Database.SqlQuery<DraftForDeletion>($"""
            SELECT status,kind,total,md5((details->'request')::text) AS revision,
                   details->'paymentBill'->>'previousStatus' AS previous_bill_status
            FROM accounting.documents
            WHERE id={id} AND source_account='polivalko-native' AND native_partner_id IS NOT NULL
              AND ((entity_type='invoice' AND kind IN ('in','out')) OR (entity_type='customerReturn' AND kind='customerReturn'))
            FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();
        if (invoice is null) return Results.NotFound();
        if (invoice.Status != "draft")
            return Results.Problem(detail: "Видалити можна лише чернетку.", statusCode: StatusCodes.Status409Conflict);
        if (expectedRevision != null && expectedRevision != invoice.Revision)
            return Results.Problem(detail: "Чернетку змінили. Закрийте підтвердження й перегляньте актуальні позиції перед видаленням.",
                statusCode: StatusCodes.Status409Conflict);
        var hasOffer = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.recommendation_offers WHERE invoice_id={id}
            """).AnyAsync(ct);
        if (hasOffer)
            return Results.Problem(detail: "Чернетку прив’язано до резерву пропозиції. Спочатку зніміть резерв.", statusCode: StatusCodes.Status409Conflict);
        var restoreBillStatus = invoice.PreviousBillStatus is "issued" or "paid" ? invoice.PreviousBillStatus : "issued";
        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.payment_bills
            SET converted_document_id = NULL,
                status = CASE WHEN status = 'shipped' THEN {restoreBillStatus} ELSE status END,
                updated_at = now()
            WHERE converted_document_id = {id}
            """, ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.sales_offer_shipments WHERE document_id={id}", ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.product_document_lines WHERE document_id={id}", ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.documents WHERE id={id}", ct);
        audit.Record("accounting.draft_deleted", "AccountingDocument", id.ToString(), new { invoice.Kind, invoice.Total });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static async Task<IResult> SaveDraft(NewDraft input, string? revision, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var result = await SaveDraftInTransaction(input, revision, db, audit, ct);
        if (result is Microsoft.AspNetCore.Http.HttpResults.Ok<Guid>) await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<IResult> SaveDraftInTransaction(NewDraft input, string? revision, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var autoNumber = revision == null && input.Kind == "out" && string.IsNullOrWhiteSpace(input.Number);
        if (input.Id == Guid.Empty || (input.AwaitingSupplierInvoice && input.Kind != "in") || input.Kind is not ("in" or "out" or "customerReturn") ||
            (!autoNumber && string.IsNullOrWhiteSpace(input.Number)) || (input.Number is { Length: > 80 }) || input.Day == default ||
            input.Lines is not { Count: > 0 and <= 250 } lines ||
            lines.Any(l => l == null || l.Quantity is <= 0 or > 1000000 || decimal.Round(l.Quantity, 3) != l.Quantity ||
                l.Price is < 0 or > 100000000 || decimal.Round(l.Price, 2) != l.Price))
            return Invalid("Вкажіть номер, дату та від 1 до 250 позицій. Кількість — до тисячних, ціна — до копійки.");
        if (autoNumber)
        {
            var existingNumber = await db.Database.SqlQuery<string?>($"""
                SELECT number AS "Value" FROM accounting.documents WHERE id={input.Id}
                """).SingleOrDefaultAsync(ct);
            if (existingNumber is not null)
            {
                var replayPayload = JsonSerializer.Serialize(input with { Number = existingNumber });
                var matches = await db.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value" FROM accounting.documents WHERE id={input.Id} AND details->'request'={replayPayload}::jsonb
                    """).AnyAsync(ct);
                return matches ? Results.Ok(input.Id) : Results.Conflict();
            }
        }
        else
        {
            input = input with { Number = input.Number.Trim() };
        }
        if (revision != null)
        {
            var offer = await RecommendationOfferWorkflow.ForInvoice(input.Id, db, ct);
            if (offer != null && (offer.Status != "reserved" || input.Kind != "out" || input.PartnerId != offer.PartnerId ||
                lines.Count != 1 || lines[0] != new NewLine(offer.ProductId, offer.Quantity, offer.Price)))
                return Results.Problem(detail: "Клієнт, товар, кількість і ціна мають відповідати погодженій пропозиції.", statusCode: 409);
            if (offer != null && await RecommendationOfferWorkflow.StockSource(offer.ProductId, db, ct) is { StoreId: not null } source &&
                (source.OrganizationId.ToString() != input.OrganizationId || source.StoreId.ToString() != input.StoreId))
                return Results.Problem(detail: "Виберіть організацію та склад, до яких прив’язано залишок товару.", statusCode: 409);
        }
        var partner = await db.Database.SqlQuery<PartnerRow>($"""
            SELECT id,title,kind,source_account,source_id,NULL::text AS category,source_title,note,merged_into,phone,discount_percent
            FROM accounting.partners WHERE id={input.PartnerId} AND merged_into IS NULL AND archived_at IS NULL
            """).SingleOrDefaultAsync(ct);
        var org = await Organizations(db).SingleOrDefaultAsync(x => x.Id == input.OrganizationId, ct);
        var store = await Stores(db).SingleOrDefaultAsync(x => x.Id == input.StoreId, ct);
        if (partner == null || org == null || store == null) return Invalid("Контрагента, організацію або склад не знайдено.");
        var ids = lines.Select(l => l.ProductId).Distinct().ToArray();
        var products = await db.Database.SqlQuery<ProductReference>($"""
            SELECT id,coalesce(nullif(display_name,''),name) AS name,sku FROM catalog.products WHERE id=ANY({ids}) AND NOT is_archived
            """).ToDictionaryAsync(p => p.Id, ct);
        if (products.Count != ids.Length)
        {
            var archived = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM catalog.products WHERE id=ANY({ids}) AND is_archived
                """).AnyAsync(ct);
            return Invalid(archived
                ? "Архівні товари не можна додавати до документів. Відновіть товар з архіву."
                : "Один із товарів відсутній у каталозі.");
        }
        var positions = lines.Select(l => new
        {
            product = new { id = l.ProductId, title = products[l.ProductId].Name, sku = products[l.ProductId].Sku },
            store = new { external_id = store.Id, title = store.Title },
            quantity = l.Quantity,
            price = l.Price,
            total = decimal.Round(l.Quantity * l.Price, 2, MidpointRounding.AwayFromZero)
        }).ToList();
        if (autoNumber)
        {
            var seq = await db.Database.SqlQuery<long>($"SELECT nextval('accounting.outgoing_invoice_numbers') AS \"Value\"").SingleAsync(ct);
            input = input with { Number = $"ВН-{input.Day:yyyy}-{seq:D6}" };
        }
        var total = positions.Sum(p => p.total);
        var entityType = input.Kind == "customerReturn" ? "customerReturn" : "invoice";
        var request = JsonSerializer.Serialize(input);
        var details = JsonSerializer.Serialize(new { origin = "console", request = input, products = positions });
        if (revision != null)
        {
            var updated = await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.documents SET number={input.Number.Trim()},day={input.Day},organization_id={org.Id},
                    organization={org.Title},store_ids=ARRAY[{store.Id}],partner_ref={partner.SourceId},partner_title={partner.Title},
                    total={total},
                    details=(CASE WHEN details ? 'crossdockOrderIds'
                        THEN jsonb_build_object(
                            'crossdockOrderIds', details->'crossdockOrderIds',
                            'crossdockOrderNumbers', coalesce(details->'crossdockOrderNumbers', '[]'::jsonb))
                        ELSE jsonb_build_object() END)
                        || (CASE WHEN details ? 'paymentBill'
                            THEN jsonb_build_object('paymentBill', details->'paymentBill')
                            ELSE jsonb_build_object() END)
                        || {details}::jsonb,
                    native_partner_id={partner.Id},native_org_id={Guid.Parse(org.Id)},native_store_id={Guid.Parse(store.Id)}
                WHERE id={input.Id} AND native_partner_id IS NOT NULL AND status='draft' AND kind={input.Kind}
                    AND md5((details->'request')::text)={revision}
                """, ct);
            if (updated == 0) return Results.Problem(detail: "Чернетку вже змінили або провели. Оновіть картку.", statusCode: 409);
            await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.product_document_lines WHERE document_id={input.Id}", ct);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.product_document_lines(document_id,position,source_account,product_ref)
                SELECT {input.Id},n::int,'polivalko-native',lower(p->'product'->>'id')
                FROM jsonb_array_elements({details}::jsonb->'products') WITH ORDINALITY AS t(p,n)
                """, ct);
            audit.Record("accounting.draft_updated", "AccountingDocument", input.Id.ToString(), new { input.Kind, input.PartnerId, total });
            await db.SaveChangesAsync(ct);
            return Results.Ok(input.Id);
        }
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.documents(id,source_account,source_id,entity_type,kind,number,day,status,organization_id,
                organization,store_ids,partner_ref,partner_title,currency,total,details,native_partner_id,native_org_id,native_store_id)
            VALUES({input.Id},'polivalko-native',{input.Id.ToString()},{entityType},{input.Kind},{input.Number.Trim()},{input.Day},
                'draft',{org.Id},{org.Title},ARRAY[{store.Id}],{partner.SourceId},{partner.Title},'UAH',{total},{details}::jsonb,
                {partner.Id},{Guid.Parse(org.Id)},{Guid.Parse(store.Id)})
            ON CONFLICT (id) DO NOTHING
            """, ct);
        if (inserted == 0)
        {
            var expectedRequest = request;
            if (autoNumber)
            {
                var existingNumber = await db.Database.SqlQuery<string?>($"""
                    SELECT number AS "Value" FROM accounting.documents WHERE id={input.Id}
                    """).SingleOrDefaultAsync(ct);
                if (existingNumber is not null)
                    expectedRequest = JsonSerializer.Serialize(input with { Number = existingNumber });
            }
            var matches = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.documents WHERE id={input.Id} AND details->'request'={expectedRequest}::jsonb
                """).AnyAsync(ct);
            return matches ? Results.Ok(input.Id) : Results.Conflict();
        }
        audit.Record("accounting.draft_created", "AccountingDocument", input.Id.ToString(), new { input.Kind, input.PartnerId, total });
        await db.SaveChangesAsync(ct);
        return Results.Ok(input.Id);
    }

    private static IResult Invalid(string message) => Results.ValidationProblem(new Dictionary<string, string[]> { ["register"] = [message] });
}
