using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record PaymentBillLineInput(
    Guid? ProductId,
    string? Sku,
    string Title,
    string? Unit,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Quantity,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Price);

public sealed record SavePaymentBillRequest(
    Guid? Id,
    string? Number,
    DateOnly Day,
    DateOnly? ValidUntil,
    Guid OrganizationId,
    Guid? StoreId,
    Guid? PartnerId,
    string? BuyerName,
    string? BuyerTaxId,
    string? BuyerPhone,
    string? Note,
    List<PaymentBillLineInput> Lines);

public sealed record SetPaymentBillStatusRequest(string Status);

public sealed record ConvertPaymentBillRequest(
    Guid? PartnerId = null,
    Guid? StoreId = null,
    DateOnly? Day = null);

public sealed record PaymentBillRow(
    Guid Id,
    string Number,
    DateOnly Day,
    DateOnly? ValidUntil,
    string Status,
    Guid OrganizationId,
    string Organization,
    Guid? StoreId,
    string? Store,
    Guid? PartnerId,
    string BuyerName,
    string? BuyerTaxId,
    string? BuyerPhone,
    string? Note,
    decimal Total,
    int LineCount,
    Guid? ConvertedDocumentId,
    string? ConvertedDocumentNumber,
    string? CreatedBy,
    DateTimeOffset CreatedAt);

public sealed record PaymentBillLineDto(
    int Position,
    Guid? ProductId,
    string? Sku,
    string Title,
    string Unit,
    decimal Quantity,
    decimal Price,
    decimal Total);

public sealed record PaymentBillDetail(
    PaymentBillRow Bill,
    List<PaymentBillLineDto> Lines);

public sealed record PaymentBillListResponse(
    List<PaymentBillRow> Items,
    int Total,
    int AllCount,
    int IssuedCount,
    int PaidCount,
    int ShippedCount,
    int CancelledCount);

public sealed record ConvertPaymentBillResult(Guid DocumentId, string DocumentNumber);

public sealed record PaymentBillsQuery(
    [FromQuery(Name = "q")] string? Q = null,
    [FromQuery(Name = "status")] string? Status = null,
    [FromQuery(Name = "from")] DateOnly? From = null,
    [FromQuery(Name = "to")] DateOnly? To = null,
    [FromQuery(Name = "page")] int? Page = null,
    [FromQuery(Name = "pageSize")] int? PageSize = null);

internal static class PaymentBills
{
    private static readonly HashSet<string> AllowedStatuses = ["issued", "paid", "shipped", "cancelled"];
    private static readonly HashSet<string> ManualStatuses = ["issued", "paid", "cancelled"];

    internal static void Map(RouteGroupBuilder group)
    {
        var bills = group.MapGroup("/payment-bills");
        bills.MapGet("", List).WithName("ConsoleListPaymentBills").Produces<PaymentBillListResponse>();
        bills.MapGet("/{id:guid}", Get).WithName("ConsoleGetPaymentBill").Produces<PaymentBillDetail>();
        bills.MapPost("", Create).WithName("ConsoleCreatePaymentBill")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<PaymentBillDetail>(StatusCodes.Status201Created);
        bills.MapPut("/{id:guid}", Update).WithName("ConsoleUpdatePaymentBill")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<PaymentBillDetail>();
        bills.MapPost("/{id:guid}/status", SetStatus).WithName("ConsoleSetPaymentBillStatus")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<PaymentBillDetail>();
        bills.MapDelete("/{id:guid}", Delete).WithName("ConsoleDeletePaymentBill")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        bills.MapPost("/{id:guid}/convert", ConvertToWaybill).WithName("ConsoleConvertPaymentBill")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<ConvertPaymentBillResult>();
    }

    private sealed record BillCounts(int AllCount, int IssuedCount, int PaidCount, int ShippedCount, int CancelledCount);

    private static async Task<IResult> List(
        [AsParameters] PaymentBillsQuery query,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        if (query.Page is < 1 or > 1_000_000)
        {
            return Invalid("Некоректний номер сторінки.");
        }
        if (query.From is { } f && query.To is { } t && f > t)
        {
            return Invalid("Дата початку не може перевищувати дату завершення.");
        }
        var page = query.Page ?? 1;
        var pageSize = Math.Clamp(query.PageSize ?? 50, 1, 200);
        var offset = (long)(page - 1) * pageSize;
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : query.Status.Trim().ToLowerInvariant();
        if (status is not null && !AllowedStatuses.Contains(status))
        {
            return Invalid("Невідомий статус рахунку.");
        }

        var search = string.IsNullOrWhiteSpace(query.Q) ? null : $"%{query.Q.Trim().ToLowerInvariant()}%";
        var from = query.From;
        var to = query.To;

        var counts = await db.Database.SqlQuery<BillCounts>($"""
            SELECT
                count(*)::int AS all_count,
                count(*) FILTER (WHERE b.status = 'issued')::int AS issued_count,
                count(*) FILTER (WHERE b.status = 'paid')::int AS paid_count,
                count(*) FILTER (WHERE b.status = 'shipped')::int AS shipped_count,
                count(*) FILTER (WHERE b.status = 'cancelled')::int AS cancelled_count
            FROM accounting.payment_bills b
            WHERE ({from}::date IS NULL OR b.day >= {from}::date)
              AND ({to}::date IS NULL OR b.day <= {to}::date)
              AND ({search}::text IS NULL OR lower(b.number) LIKE {search}
                   OR lower(b.buyer_name) LIKE {search}
                   OR lower(coalesce(b.buyer_tax_id, '')) LIKE {search}
                   OR lower(coalesce(b.buyer_phone, '')) LIKE {search}
                   OR lower(coalesce(b.note, '')) LIKE {search})
            """).SingleAsync(ct);

        var total = status switch
        {
            "issued" => counts.IssuedCount,
            "paid" => counts.PaidCount,
            "shipped" => counts.ShippedCount,
            "cancelled" => counts.CancelledCount,
            _ => counts.AllCount,
        };

        if (total == 0 || offset >= total)
        {
            return Results.Ok(new PaymentBillListResponse(
                [],
                total,
                counts.AllCount,
                counts.IssuedCount,
                counts.PaidCount,
                counts.ShippedCount,
                counts.CancelledCount));
        }

        var items = await db.Database.SqlQuery<PaymentBillRow>($"""
            WITH paged AS MATERIALIZED (
                SELECT
                    b.id, b.number, b.day, b.valid_until, b.status,
                    b.organization_id, b.store_id, b.partner_id,
                    b.buyer_name, b.buyer_tax_id, b.buyer_phone, b.note,
                    b.total, b.converted_document_id, b.created_by, b.created_at
                FROM accounting.payment_bills b
                WHERE ({status}::text IS NULL OR b.status = {status})
                  AND ({from}::date IS NULL OR b.day >= {from}::date)
                  AND ({to}::date IS NULL OR b.day <= {to}::date)
                  AND ({search}::text IS NULL OR lower(b.number) LIKE {search}
                       OR lower(b.buyer_name) LIKE {search}
                       OR lower(coalesce(b.buyer_tax_id, '')) LIKE {search}
                       OR lower(coalesce(b.buyer_phone, '')) LIKE {search}
                       OR lower(coalesce(b.note, '')) LIKE {search})
                ORDER BY b.day DESC, b.created_at DESC, b.id DESC
                LIMIT {pageSize} OFFSET {offset}
            ),
            numbered AS (
                SELECT pg.*, row_number() OVER () AS rn
                FROM paged pg
            )
            SELECT
                b.id,
                b.number,
                b.day,
                b.valid_until,
                b.status,
                b.organization_id,
                coalesce(org.title, '—') AS organization,
                b.store_id,
                st.title AS store,
                b.partner_id,
                b.buyer_name,
                b.buyer_tax_id,
                b.buyer_phone,
                b.note,
                b.total,
                (SELECT count(*)::int FROM accounting.payment_bill_lines l WHERE l.bill_id = b.id) AS line_count,
                b.converted_document_id,
                doc.number AS converted_document_number,
                b.created_by,
                b.created_at
            FROM numbered b
            LEFT JOIN accounting.references org ON org.id = b.organization_id
            LEFT JOIN accounting.references st ON st.id = b.store_id
            LEFT JOIN accounting.documents doc ON doc.id = b.converted_document_id
            ORDER BY b.rn
            """).ToListAsync(ct);

        return Results.Ok(new PaymentBillListResponse(
            items,
            total,
            counts.AllCount,
            counts.IssuedCount,
            counts.PaidCount,
            counts.ShippedCount,
            counts.CancelledCount));
    }

    private static async Task<IResult> Get(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        var detail = await LoadDetailAsync(db, id, ct);
        return detail is null ? Results.NotFound() : Results.Ok(detail);
    }

    private static async Task<IResult> Create(
        SavePaymentBillRequest input,
        ClaimsPrincipal me,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var billId = input.Id is { } provided && provided != Guid.Empty ? provided : Guid.NewGuid();
        var validated = await ValidateAndPrepareAsync(input, db, ct);
        if (validated.Error is not null) return validated.Error;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var exists = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.payment_bills WHERE id = {billId}
            """).AnyAsync(ct);
        if (exists)
        {
            return Results.Problem(
                detail: "Рахунок із таким ідентифікатором уже існує.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var number = string.IsNullOrWhiteSpace(input.Number)
            ? await NextBillNumberAsync(db, input.Day, ct)
            : input.Number.Trim();
        var validUntil = input.ValidUntil ?? input.Day.AddDays(3);
        var actor = me.StaffName();

        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.payment_bills(
                id, number, day, valid_until, status, organization_id, store_id, partner_id,
                buyer_name, buyer_tax_id, buyer_phone, note, total, created_by)
            VALUES (
                {billId}, {number}, {input.Day}, {validUntil}, 'issued', {input.OrganizationId},
                {validated.StoreId}, {validated.PartnerId}, {validated.BuyerName}, {validated.BuyerTaxId},
                {validated.BuyerPhone}, {validated.Note}, {validated.Total}, {actor})
            ON CONFLICT (id) DO NOTHING
            """, ct);
        if (inserted == 0)
        {
            return Results.Problem(
                detail: "Рахунок із таким ідентифікатором уже існує.",
                statusCode: StatusCodes.Status409Conflict);
        }

        await InsertLinesAsync(db, billId, validated.Lines, ct);

        audit.Record("accounting.payment_bill_created", "PaymentBill", billId.ToString(), new
        {
            number,
            buyer = validated.BuyerName,
            total = validated.Total,
            lineCount = validated.Lines.Count,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var detail = await LoadDetailAsync(db, billId, ct);
        return Results.Created($"/api/v1/console/accounting/payment-bills/{billId}", detail);
    }

    private static async Task<IResult> Update(
        Guid id,
        SavePaymentBillRequest input,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var validated = await ValidateAndPrepareAsync(input, db, ct);
        if (validated.Error is not null) return validated.Error;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var currentStatus = await db.Database.SqlQuery<string>($"""
            SELECT status AS "Value" FROM accounting.payment_bills WHERE id = {id} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (currentStatus is null) return Results.NotFound();
        if (currentStatus is "shipped" or "cancelled")
        {
            return Results.Problem(
                detail: "Відвантажений або скасований рахунок не можна редагувати.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var number = string.IsNullOrWhiteSpace(input.Number)
            ? await db.Database.SqlQuery<string>($"SELECT number AS \"Value\" FROM accounting.payment_bills WHERE id = {id}").SingleAsync(ct)
            : input.Number.Trim();
        var validUntil = input.ValidUntil ?? input.Day.AddDays(3);

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.payment_bills
            SET number = {number},
                day = {input.Day},
                valid_until = {validUntil},
                organization_id = {input.OrganizationId},
                store_id = {validated.StoreId},
                partner_id = {validated.PartnerId},
                buyer_name = {validated.BuyerName},
                buyer_tax_id = {validated.BuyerTaxId},
                buyer_phone = {validated.BuyerPhone},
                note = {validated.Note},
                total = {validated.Total},
                updated_at = now()
            WHERE id = {id}
            """, ct);

        await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.payment_bill_lines WHERE bill_id = {id}", ct);
        await InsertLinesAsync(db, id, validated.Lines, ct);

        audit.Record("accounting.payment_bill_updated", "PaymentBill", id.ToString(), new
        {
            number,
            buyer = validated.BuyerName,
            total = validated.Total,
            lineCount = validated.Lines.Count,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var detail = await LoadDetailAsync(db, id, ct);
        return Results.Ok(detail);
    }

    private static async Task<IResult> SetStatus(
        Guid id,
        SetPaymentBillStatusRequest input,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var nextStatus = (input.Status ?? string.Empty).Trim().ToLowerInvariant();
        if (!ManualStatuses.Contains(nextStatus))
        {
            return Invalid("Дозволені статуси: issued (Виставлено), paid (Оплачено), cancelled (Скасовано).");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var current = await db.Database.SqlQuery<string>($"""
            SELECT status AS "Value" FROM accounting.payment_bills WHERE id = {id} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (current is null) return Results.NotFound();
        if (current == "shipped")
        {
            return Results.Problem(
                detail: "За цим рахунком уже створено видаткову накладну.",
                statusCode: StatusCodes.Status409Conflict);
        }

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.payment_bills
            SET status = {nextStatus}, updated_at = now()
            WHERE id = {id}
            """, ct);

        audit.Record("accounting.payment_bill_status_changed", "PaymentBill", id.ToString(), new { from = current, to = nextStatus });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var detail = await LoadDetailAsync(db, id, ct);
        return Results.Ok(detail);
    }

    private static async Task<IResult> Delete(
        Guid id,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var bill = await db.Database.SqlQuery<BillDeleteInfo>($"""
            SELECT number, status, converted_document_id FROM accounting.payment_bills WHERE id = {id} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (bill is null) return Results.NotFound();
        if (bill.Status == "shipped" || bill.ConvertedDocumentId is not null)
        {
            return Results.Problem(
                detail: "Не можна видалити рахунок, за яким уже створено видаткову накладну.",
                statusCode: StatusCodes.Status409Conflict);
        }

        await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.payment_bills WHERE id = {id}", ct);
        audit.Record("accounting.payment_bill_deleted", "PaymentBill", id.ToString(), new { bill.Number });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private sealed record BillDeleteInfo(string Number, string Status, Guid? ConvertedDocumentId);

    private static async Task<IResult> ConvertToWaybill(
        Guid id,
        ConvertPaymentBillRequest? input,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var detail = await LoadDetailAsync(db, id, ct, forUpdate: true);
        if (detail is null) return Results.NotFound();

        var bill = detail.Bill;
        if (bill.ConvertedDocumentId is { } existingDocId)
        {
            var existingDocNumber = await db.Database.SqlQuery<string>($"""
                SELECT coalesce(number, '') AS "Value" FROM accounting.documents WHERE id = {existingDocId}
                """).SingleOrDefaultAsync(ct);
            if (existingDocNumber is not null)
            {
                return Results.Ok(new ConvertPaymentBillResult(existingDocId, existingDocNumber));
            }
        }

        if (input?.Day is { } requestedDay && requestedDay.Year is < 2000 or > 2100)
        {
            return Invalid("Вкажіть коректну дату накладної (2000–2100).");
        }

        if (bill.Status == "cancelled")
        {
            return Results.Problem(detail: "Не можна створити накладну зі скасованого рахунку.", statusCode: StatusCodes.Status409Conflict);
        }

        var partnerId = input?.PartnerId ?? bill.PartnerId;
        if (partnerId is null || partnerId == Guid.Empty)
        {
            return Invalid("Оберіть контрагента з довідника для оформлення видаткової накладної.");
        }

        var storeId = input?.StoreId ?? bill.StoreId;
        if (storeId is null || storeId == Guid.Empty)
        {
            return Invalid("Оберіть склад відвантаження для оформлення видаткової накладної.");
        }

        var catalogLines = detail.Lines.Where(l => l.ProductId is not null).ToList();
        if (catalogLines.Count == 0)
        {
            return Invalid("У рахунку немає товарних позицій із каталогу для відвантаження.");
        }

        if (catalogLines.Count != detail.Lines.Count)
        {
            return Invalid("У рахунку є довільні рядки послуг без прив’язки до товару каталогу. Приберіть їх або оформіть видаткову накладну окремо.");
        }

        var draftId = Guid.NewGuid();
        var draftDay = input?.Day ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, KyivTimeZone()));
        var newDraft = new NewDraft(
            Id: draftId,
            PartnerId: partnerId.Value,
            Kind: "out",
            Number: string.Empty,
            Day: draftDay,
            OrganizationId: bill.OrganizationId.ToString(),
            StoreId: storeId.Value.ToString(),
            Lines: catalogLines.Select(l => new NewLine(l.ProductId!.Value, l.Quantity, l.Price)).ToList());

        var draftResult = await AccountingEntry.SaveDraftInTransaction(newDraft, null, db, audit, ct);
        if (draftResult is not Microsoft.AspNetCore.Http.HttpResults.Ok<Guid>)
        {
            return draftResult;
        }

        var docNumber = await db.Database.SqlQuery<string>($"""
            SELECT coalesce(number, '') AS "Value" FROM accounting.documents WHERE id = {draftId}
            """).SingleAsync(ct);

        var previousStatus = bill.Status is "issued" or "paid" ? bill.Status : "issued";
        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.documents
            SET details = details || jsonb_build_object(
                'paymentBill', jsonb_build_object('id', {id}, 'previousStatus', {previousStatus}))
            WHERE id = {draftId}
            """, ct);

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.payment_bills
            SET status = 'shipped',
                partner_id = {partnerId.Value},
                store_id = {storeId.Value},
                converted_document_id = {draftId},
                updated_at = now()
            WHERE id = {id}
            """, ct);

        audit.Record("accounting.payment_bill_converted", "PaymentBill", id.ToString(), new
        {
            billNumber = bill.Number,
            documentId = draftId,
            documentNumber = docNumber,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(new ConvertPaymentBillResult(draftId, docNumber));
    }

    private sealed record PreparedBill(
        IResult? Error,
        Guid? StoreId,
        Guid? PartnerId,
        string BuyerName,
        string? BuyerTaxId,
        string? BuyerPhone,
        string? Note,
        decimal Total,
        List<PaymentBillLineDto> Lines);

    private sealed record PartnerBrief(Guid Id, string Title, string? Phone);

    private static async Task<PreparedBill> ValidateAndPrepareAsync(SavePaymentBillRequest input, PoliValkoDbContext db, CancellationToken ct)
    {
        if (input.Day == default || input.Day.Year is < 2000 or > 2100)
            return new(Invalid("Вкажіть коректну дату рахунку (2000–2100)."), null, null, string.Empty, null, null, null, 0m, []);
        if (input.ValidUntil is { } vu && (vu.Year is < 2000 or > 2100 || vu < input.Day))
            return new(Invalid("Термін дії рахунку має бути в межах 2000–2100 років і не раніше дати рахунку."), null, null, string.Empty, null, null, null, 0m, []);
        if (input.Number is { Length: > 80 })
            return new(Invalid("Номер рахунку має містити до 80 символів."), null, null, string.Empty, null, null, null, 0m, []);
        if (input.OrganizationId == Guid.Empty)
            return new(Invalid("Оберіть організацію (ФОП)."), null, null, string.Empty, null, null, null, 0m, []);
        if (input.Lines is not { Count: > 0 and <= 250 })
            return new(Invalid("Додайте від 1 до 250 позицій до рахунку."), null, null, string.Empty, null, null, null, 0m, []);

        var orgExists = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.references WHERE id = {input.OrganizationId} AND kind = 'organization'
            """).AnyAsync(ct);
        if (!orgExists) return new(Invalid("Організацію не знайдено."), null, null, string.Empty, null, null, null, 0m, []);

        Guid? normalizedStoreId = input.StoreId is { } sid && sid != Guid.Empty ? sid : null;
        if (normalizedStoreId is { } storeId)
        {
            var storeExists = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.references WHERE id = {storeId} AND kind = 'store'
                """).AnyAsync(ct);
            if (!storeExists) return new(Invalid("Склад не знайдено."), null, null, string.Empty, null, null, null, 0m, []);
        }

        Guid? normalizedPartnerId = input.PartnerId is { } pid && pid != Guid.Empty ? pid : null;
        PartnerBrief? partner = null;
        if (normalizedPartnerId is { } partnerId)
        {
            partner = await db.Database.SqlQuery<PartnerBrief>($"""
                SELECT id, title, phone FROM accounting.partners WHERE id = {partnerId} AND merged_into IS NULL
                """).SingleOrDefaultAsync(ct);
            if (partner is null) return new(Invalid("Контрагента не знайдено."), null, null, string.Empty, null, null, null, 0m, []);
        }

        var buyerName = string.IsNullOrWhiteSpace(input.BuyerName) ? (partner?.Title ?? string.Empty) : input.BuyerName.Trim();
        if (buyerName.Length is 0 or > 300)
            return new(Invalid("Вкажіть платника (покупця) — від 1 до 300 символів."), null, null, string.Empty, null, null, null, 0m, []);

        var buyerTaxId = string.IsNullOrWhiteSpace(input.BuyerTaxId) ? null : input.BuyerTaxId.Trim();
        if (buyerTaxId is { Length: > 32 })
            return new(Invalid("ЄДРПОУ / ІПН має містити до 32 символів."), null, null, string.Empty, null, null, null, 0m, []);

        var buyerPhone = string.IsNullOrWhiteSpace(input.BuyerPhone) ? partner?.Phone : input.BuyerPhone.Trim();
        if (buyerPhone is { Length: > 40 })
            return new(Invalid("Телефон платника має містити до 40 символів."), null, null, string.Empty, null, null, null, 0m, []);

        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (note is { Length: > 500 })
            return new(Invalid("Примітка має містити до 500 символів."), null, null, string.Empty, null, null, null, 0m, []);

        var productIds = input.Lines.Where(l => l.ProductId is not null).Select(l => l.ProductId!.Value).Distinct().ToArray();
        var products = productIds.Length == 0
            ? new Dictionary<Guid, ProductReference>()
            : await db.Database.SqlQuery<ProductReference>($"""
                SELECT id, coalesce(nullif(display_name, ''), name) AS name, sku
                FROM catalog.products WHERE id = ANY({productIds})
                """).ToDictionaryAsync(p => p.Id, ct);

        var preparedLines = new List<PaymentBillLineDto>(input.Lines.Count);
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var l = input.Lines[i];
            if (l is null || l.Quantity is <= 0m or > 1_000_000m || decimal.Round(l.Quantity, 3) != l.Quantity
                || l.Price is < 0m or > 100_000_000m || decimal.Round(l.Price, 2) != l.Price)
            {
                return new(Invalid("Перевірте кількість (до тисячних) і ціну (до копійки) у рядках рахунку."), null, null, string.Empty, null, null, null, 0m, []);
            }

            ProductReference? prod = null;
            if (l.ProductId is { } lineProductId && !products.TryGetValue(lineProductId, out prod))
            {
                return new(Invalid("Один із товарів не знайдено в каталозі."), null, null, string.Empty, null, null, null, 0m, []);
            }

            var lineTitle = string.IsNullOrWhiteSpace(l.Title) ? (prod?.Name ?? string.Empty) : l.Title.Trim();
            if (lineTitle.Length is 0 or > 300)
            {
                return new(Invalid("Вкажіть найменування для кожної позиції рахунку."), null, null, string.Empty, null, null, null, 0m, []);
            }

            var unit = string.IsNullOrWhiteSpace(l.Unit) ? "шт" : l.Unit.Trim();
            if (unit.Length > 20) unit = unit[..20];
            var sku = string.IsNullOrWhiteSpace(l.Sku) ? prod?.Sku : l.Sku.Trim();
            var lineTotal = decimal.Round(l.Quantity * l.Price, 2, MidpointRounding.AwayFromZero);

            preparedLines.Add(new PaymentBillLineDto(i + 1, l.ProductId, sku, lineTitle, unit, l.Quantity, l.Price, lineTotal));
        }

        var total = preparedLines.Sum(l => l.Total);
        return new(null, normalizedStoreId, normalizedPartnerId, buyerName, buyerTaxId, buyerPhone, note, total, preparedLines);
    }

    private static async Task<string> NextBillNumberAsync(PoliValkoDbContext db, DateOnly day, CancellationToken ct)
    {
        var seq = await db.Database.SqlQuery<long>($"SELECT nextval('accounting.payment_bill_numbers') AS \"Value\"").SingleAsync(ct);
        return $"РХ-{day:yyyy}-{seq:D6}";
    }

    private static async Task InsertLinesAsync(PoliValkoDbContext db, Guid billId, List<PaymentBillLineDto> lines, CancellationToken ct)
    {
        if (lines.Count == 0) return;

        var positions = new int[lines.Count];
        var productIds = new Guid?[lines.Count];
        var skus = new string?[lines.Count];
        var titles = new string[lines.Count];
        var units = new string[lines.Count];
        var quantities = new decimal[lines.Count];
        var prices = new decimal[lines.Count];
        var totals = new decimal[lines.Count];

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            positions[i] = line.Position;
            productIds[i] = line.ProductId;
            skus[i] = line.Sku;
            titles[i] = line.Title;
            units[i] = line.Unit;
            quantities[i] = line.Quantity;
            prices[i] = line.Price;
            totals[i] = line.Total;
        }

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.payment_bill_lines(bill_id, position, product_id, sku, title, unit, quantity, price, total)
            SELECT {billId}, u.position, u.product_id, u.sku, u.title, u.unit, u.quantity, u.price, u.total
            FROM unnest({positions}, {productIds}, {skus}, {titles}, {units}, {quantities}, {prices}, {totals})
                AS u(position, product_id, sku, title, unit, quantity, price, total)
            """, ct);
    }

    private static async Task<PaymentBillDetail?> LoadDetailAsync(PoliValkoDbContext db, Guid id, CancellationToken ct, bool forUpdate = false)
    {
        if (forUpdate)
        {
            var exists = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.payment_bills WHERE id = {id} FOR UPDATE
                """).AnyAsync(ct);
            if (!exists) return null;
        }

        var bill = await db.Database.SqlQuery<PaymentBillRow>($"""
            SELECT
                b.id,
                b.number,
                b.day,
                b.valid_until,
                b.status,
                b.organization_id,
                coalesce(org.title, '—') AS organization,
                b.store_id,
                st.title AS store,
                b.partner_id,
                b.buyer_name,
                b.buyer_tax_id,
                b.buyer_phone,
                b.note,
                b.total,
                (SELECT count(*)::int FROM accounting.payment_bill_lines l WHERE l.bill_id = b.id) AS line_count,
                b.converted_document_id,
                doc.number AS converted_document_number,
                b.created_by,
                b.created_at
            FROM accounting.payment_bills b
            LEFT JOIN accounting.references org ON org.id = b.organization_id
            LEFT JOIN accounting.references st ON st.id = b.store_id
            LEFT JOIN accounting.documents doc ON doc.id = b.converted_document_id
            WHERE b.id = {id}
            """).SingleOrDefaultAsync(ct);

        if (bill is null) return null;

        var lines = await db.Database.SqlQuery<PaymentBillLineDto>($"""
            SELECT position, product_id, sku, title, unit, quantity, price, total
            FROM accounting.payment_bill_lines
            WHERE bill_id = {id}
            ORDER BY position
            """).ToListAsync(ct);

        return new PaymentBillDetail(bill, lines);
    }

    private static TimeZoneInfo KyivTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("FLE Standard Time");
        }
    }

    private static IResult Invalid(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["bill"] = [message] });
}
