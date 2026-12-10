using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Accounting;
using PoliValko.Fiscal.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Pos;

public sealed record PosClientDto(
    Guid Id,
    string Title,
    string? Kind,
    string? Category,
    string? Phone,
    decimal DiscountPercent,
    decimal TotalDebt,
    int OpenDebtCount,
    int DueRemindersCount,
    string? Note);

public sealed record CreatePosClientRequest(
    Guid Id,
    string Title,
    string? Phone,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal DiscountPercent = 0m,
    string Kind = "individual",
    string? Note = null);

public sealed record UpdatePosClientRequest(
    string? Phone,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal DiscountPercent = 0m,
    string? Note = null);

public sealed record PosDebtorOrgBreakdownDto(
    Guid OrgId,
    string Organization,
    decimal Debt);

public sealed record PosDebtorDto(
    Guid PartnerId,
    string PartnerTitle,
    string? Phone,
    decimal DiscountPercent,
    decimal TotalDebt,
    int OpenItemsCount,
    DateOnly? OldestDay,
    List<PosDebtorOrgBreakdownDto> ByOrg);

public sealed record PosOpenDebtItemDto(
    string ItemKind,
    Guid ItemId,
    string Number,
    DateOnly Day,
    Guid OrgId,
    string Organization,
    decimal Total,
    decimal Paid,
    decimal Due);

public sealed record PosDebtRepaymentAllocationDto(
    string ItemKind,
    Guid ItemId,
    string Number,
    decimal Amount);

public sealed record PosDebtRepaymentDto(
    Guid Id,
    string Number,
    Guid PartnerId,
    string PartnerTitle,
    string? PartnerPhone,
    Guid OrgId,
    string Organization,
    string? OrganizationTaxId,
    Guid? StoreId,
    Guid? RegisterId,
    DateOnly Day,
    decimal TotalAmount,
    decimal CashAmount,
    decimal CardAmount,
    string? Note,
    bool IssueFiscalReceipt,
    PosFiscalReceiptDto? FiscalReceipt,
    string? FiscalError,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    List<PosDebtRepaymentAllocationDto> Allocations);

public sealed record PosPartnerDebtDetailDto(
    PosClientDto Client,
    List<PosOpenDebtItemDto> OpenItems,
    List<PosDebtRepaymentDto> RecentRepayments);

public sealed record RepayPosDebtRequest(
    Guid Id,
    Guid OrgId,
    Guid? StoreId,
    Guid? RegisterId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CashAmount,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CardAmount,
    bool IssueFiscalReceipt = true,
    Guid? CashAccountId = null,
    Guid? BankAccountId = null,
    Guid? TargetDocumentId = null,
    Guid? TargetOpeningId = null,
    string? Note = null);

internal static class PosClientsAndDebtEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record DebtorRawRow(
        Guid PartnerId,
        string PartnerTitle,
        string? Phone,
        decimal DiscountPercent,
        Guid OrgId,
        string Organization,
        decimal Debt,
        int OpenItemsCount,
        DateOnly? OldestDay);

    private sealed record RepaymentRawRow(
        Guid Id,
        string Number,
        Guid PartnerId,
        string PartnerTitle,
        string? PartnerPhone,
        Guid OrgId,
        string Organization,
        Guid? StoreId,
        Guid? RegisterId,
        DateOnly Day,
        decimal TotalAmount,
        decimal CashAmount,
        decimal CardAmount,
        string? Note,
        string Allocations,
        bool IssueFiscalReceipt,
        string? FiscalReceipt,
        string? FiscalError,
        string CreatedBy,
        DateTimeOffset CreatedAt);

    private sealed record OpenItemLockRow(
        string ItemKind,
        Guid ItemId,
        string Number,
        DateOnly Day,
        decimal Total,
        decimal Paid,
        decimal Due);

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/clients/lookup", LookupClientsAsync)
            .WithName("ConsolePosLookupClients")
            .WithSummary("Пошук контрагентів (клієнтів) у касі за номером телефону або назвою з фіксованою знижкою та боргом.")
            .Produces<List<PosClientDto>>();

        group.MapPost("/clients", CreateClientAsync)
            .WithName("ConsolePosCreateClient")
            .WithSummary("Швидке додавання клієнта (контрагента) з номером телефону та фіксованою знижкою прямо з каси.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .Produces<PosClientDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/clients/{id:guid}", UpdateClientAsync)
            .WithName("ConsolePosUpdateClient")
            .WithSummary("Оновлення телефону та фіксованої знижки клієнта прямо з каси.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .Produces<PosClientDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/debts", ListDebtorsAsync)
            .WithName("ConsolePosListDebtors")
            .WithSummary("Список контрагентів із відкритим боргом для вікна погашення боргу в касі.")
            .Produces<List<PosDebtorDto>>();

        group.MapGet("/debts/{partnerId:guid}", GetPartnerDebtDetailAsync)
            .WithName("ConsolePosPartnerDebtDetail")
            .WithSummary("Деталі відкритих боргів контрагента (накладні й початковий борг) та історія погашень.")
            .Produces<PosPartnerDebtDetailDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/debts/{partnerId:guid}/repay", RepayDebtAsync)
            .WithName("ConsolePosRepayDebt")
            .WithSummary("Погашення боргу контрагента в касі (готівка/картка/змішано) з рознесенням по накладних та фіскальним чеком Checkbox.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosDebtRepaymentDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/debts/repayments/{id:guid}/fiscalize", RetryRepaymentFiscalizeAsync)
            .WithName("ConsolePosRetryRepaymentFiscalize")
            .WithSummary("Повторити фіскалізацію чека Checkbox для погашення боргу.")
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosDebtRepaymentDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> LookupClientsAsync(
        PoliValkoDbContext db,
        TimeProvider time,
        string? q = null,
        int limit = 15,
        CancellationToken ct = default)
    {
        if (q is { Length: > 160 })
            return PosEndpoints.ValidationError("q", "Запит задовгий (до 160 символів).");

        var take = Math.Clamp(limit, 1, 50);
        var today = PosEndpoints.KyivToday(time);
        var term = q?.Trim() ?? "";
        var rawDigits = new string(term.Where(char.IsDigit).ToArray());
        var (_, normDigits) = AccountingEntry.NormalizePhone(term);
        var digitsPattern = rawDigits.Length >= 3 ? $"%{rawDigits}%" : "";
        var normDigitsValue = normDigits ?? "";
        var suffix9 = rawDigits.Length >= 9 ? rawDigits[^9..] : "";
        var textPattern = term.Length > 0 ? $"%{term}%" : "";
        var hasQuery = term.Length > 0;
        var hasDigits = rawDigits.Length >= 3;

        var rows = await db.Database.SqlQuery<PosClientDto>($"""
            WITH matched_partners AS MATERIALIZED (
                SELECT
                    p.id,
                    p.title,
                    p.kind,
                    p.details->'category'->>'title' AS category,
                    p.phone,
                    p.phone_digits,
                    p.discount_percent,
                    p.note
                FROM accounting.partners p
                WHERE p.merged_into IS NULL
                  AND lower(trim(p.title)) <> lower('Кінцевий споживач')
                  AND (
                      NOT {hasQuery}
                      OR (
                          ({hasDigits} AND (
                              (p.phone_digits IS NOT NULL AND (
                                  p.phone_digits = {normDigitsValue}
                                  OR ({suffix9} <> '' AND right(p.phone_digits, 9) = {suffix9})
                                  OR p.phone_digits LIKE {digitsPattern}
                              ))
                              OR (p.phone_digits IS NULL AND p.phone IS NOT NULL AND regexp_replace(p.phone, '[^0-9]+', '', 'g') LIKE {digitsPattern})
                          ))
                          OR p.title ILIKE {textPattern}
                          OR (p.phone IS NOT NULL AND p.phone ILIKE {textPattern})
                          OR (p.note IS NOT NULL AND p.note ILIKE {textPattern})
                      )
                  )
            ),
            receivable_items AS (
                SELECT io.partner_id, io.org_id, io.currency, io.due
                FROM accounting.invoice_operations io
                WHERE io.status = 'posted'
                  AND io.kind IN ('out', 'supplierReturn')
                  AND io.partner_id IN (SELECT id FROM matched_partners)
                UNION ALL
                SELECT pob.partner_id, pob.org_id, 'UAH'::text AS currency, pob.due
                FROM accounting.partner_opening_balances pob
                WHERE pob.direction = 'receivable'
                  AND pob.partner_id IN (SELECT id FROM matched_partners)
                UNION ALL
                SELECT dpb.partner_id, dpb.org_id, dpb.currency, dpb.net_balance AS due
                FROM accounting.dntrade_partner_balances dpb
                WHERE dpb.currency = 'UAH'
                  AND dpb.net_balance > 0
                  AND dpb.partner_id IN (SELECT id FROM matched_partners)
            ),
            debt_stats AS (
                SELECT
                    per_org.partner_id,
                    coalesce(sum(per_org.org_receivable) FILTER (WHERE per_org.org_receivable > 0), 0) AS total_debt,
                    coalesce(sum(per_org.open_cnt), 0)::int AS open_debt_count
                FROM (
                    SELECT
                        ri.partner_id,
                        coalesce(sum(ri.due), 0) AS org_receivable,
                        count(*) FILTER (WHERE ri.due > 0)::int AS open_cnt
                    FROM receivable_items ri
                    GROUP BY ri.partner_id, ri.org_id, ri.currency
                ) per_org
                GROUP BY per_org.partner_id
            ),
            rem_agg AS (
                SELECT r.partner_id, count(*)::int AS cnt
                FROM accounting.pos_client_reminders r
                WHERE r.status = 'pending'
                  AND r.remind_on <= {today}
                  AND r.partner_id IN (SELECT id FROM matched_partners)
                GROUP BY r.partner_id
            )
            SELECT
                p.id,
                p.title,
                p.kind,
                p.category,
                p.phone,
                p.discount_percent,
                coalesce(ds.total_debt, 0) AS total_debt,
                coalesce(ds.open_debt_count, 0) AS open_debt_count,
                coalesce(ra.cnt, 0) AS due_reminders_count,
                p.note
            FROM matched_partners p
            LEFT JOIN debt_stats ds ON ds.partner_id = p.id
            LEFT JOIN rem_agg ra ON ra.partner_id = p.id
            ORDER BY
                CASE WHEN {hasDigits} AND p.phone_digits IS NOT NULL AND (p.phone_digits = {normDigitsValue} OR ({suffix9} <> '' AND right(p.phone_digits, 9) = {suffix9})) THEN 0 ELSE 1 END ASC,
                CASE WHEN {hasDigits} AND p.phone_digits IS NOT NULL AND p.phone_digits LIKE {digitsPattern} THEN 0 ELSE 1 END ASC,
                CASE WHEN NOT {hasQuery} AND (p.phone IS NOT NULL OR p.discount_percent > 0 OR coalesce(ds.total_debt, 0) > 0) THEN 0 ELSE 1 END ASC,
                (p.discount_percent > 0) DESC,
                (coalesce(ds.total_debt, 0) > 0) DESC,
                lower(p.title) ASC,
                p.id ASC
            LIMIT {take}
            """).ToListAsync(ct);

        return Results.Ok(rows);
    }

    private static async Task<IResult> CreateClientAsync(
        CreatePosClientRequest req,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var title = req.Title?.Trim() ?? "";
        var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        var kind = req.Kind is "juridical" or "individual" ? req.Kind : "individual";
        if (req.Id == Guid.Empty)
            return PosEndpoints.ValidationError("id", "Некоректний ідентифікатор клієнта.");
        if (title.Length is 0 or > 300)
            return PosEndpoints.ValidationError("title", "Вкажіть ім’я або назву клієнта (до 300 символів).");
        if (string.Equals(title, "Кінцевий споживач", StringComparison.OrdinalIgnoreCase))
            return PosEndpoints.ValidationError("title", "Ця назва зарезервована для анонімного покупця.");
        if (req.Phone is { Length: > 32 })
            return PosEndpoints.ValidationError("phone", "Номер телефону має містити до 32 символів.");
        if (req.DiscountPercent is < 0m or > 50m || decimal.Round(req.DiscountPercent, 2) != req.DiscountPercent)
            return PosEndpoints.ValidationError("discountPercent", "Фіксована знижка має бути від 0% до 50%.");
        if (note is { Length: > 500 })
            return PosEndpoints.ValidationError("note", "Примітка має бути до 500 символів.");

        var (phone, phoneDigits) = AccountingEntry.NormalizePhone(req.Phone);
        if (!string.IsNullOrWhiteSpace(req.Phone) && (phoneDigits is null || phoneDigits.Length < 7 || phoneDigits.Length > 20))
            return PosEndpoints.ValidationError("phone", "Вкажіть коректний номер телефону (від 7 до 20 цифр).");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.partners(id, source_account, source_id, title, kind, note, phone, phone_digits, discount_percent, details)
            VALUES (
                {req.Id}, 'polivalko-native', {req.Id.ToString()}, {title}, {kind}, {note}, {phone}, {phoneDigits}, {req.DiscountPercent},
                jsonb_build_object('origin', 'pos', 'category', jsonb_build_object('title', 'Покупці'))
            )
            ON CONFLICT (id) DO NOTHING
            """, ct);

        if (inserted == 0)
        {
            var existing = await LoadSingleClientAsync(db, req.Id, PosEndpoints.KyivToday(time), ct);
            if (existing is not null && string.Equals(existing.Title, title, StringComparison.Ordinal))
            {
                await tx.CommitAsync(ct);
                return Results.Ok(existing);
            }

            return PosEndpoints.Conflict("Клієнта з таким ідентифікатором уже створено з іншими реквізитами.");
        }

        audit.Record("pos.client_created", "AccountingPartner", req.Id.ToString(), new
        {
            title,
            kind,
            phone,
            discountPercent = req.DiscountPercent,
            note,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var created = await LoadSingleClientAsync(db, req.Id, PosEndpoints.KyivToday(time), ct);
        return Results.Ok(created!);
    }

    private static async Task<IResult> UpdateClientAsync(
        Guid id,
        UpdatePosClientRequest req,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (id == Guid.Empty)
            return PosEndpoints.ValidationError("id", "Некоректний ідентифікатор клієнта.");
        if (req.Phone is { Length: > 32 })
            return PosEndpoints.ValidationError("phone", "Номер телефону має містити до 32 символів.");
        if (req.DiscountPercent is < 0m or > 50m || decimal.Round(req.DiscountPercent, 2) != req.DiscountPercent)
            return PosEndpoints.ValidationError("discountPercent", "Фіксована знижка має бути від 0% до 50%.");
        var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        if (note is { Length: > 500 })
            return PosEndpoints.ValidationError("note", "Примітка має бути до 500 символів.");

        var (phone, phoneDigits) = AccountingEntry.NormalizePhone(req.Phone);
        if (!string.IsNullOrWhiteSpace(req.Phone) && (phoneDigits is null || phoneDigits.Length < 7 || phoneDigits.Length > 20))
            return PosEndpoints.ValidationError("phone", "Вкажіть коректний номер телефону (від 7 до 20 цифр).");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.partners
            SET phone = {phone},
                phone_digits = {phoneDigits},
                discount_percent = {req.DiscountPercent},
                note = CASE WHEN {req.Note}::text IS NOT NULL THEN {note} ELSE note END
            WHERE id = {id} AND merged_into IS NULL
            """, ct);
        if (updated == 0) return Results.NotFound();

        audit.Record("pos.client_updated", "AccountingPartner", id.ToString(), new
        {
            phone,
            discountPercent = req.DiscountPercent,
            note,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var client = await LoadSingleClientAsync(db, id, PosEndpoints.KyivToday(time), ct);
        return client is null ? Results.NotFound() : Results.Ok(client);
    }

    private static async Task<IResult> ListDebtorsAsync(
        PoliValkoDbContext db,
        string? q = null,
        Guid? orgId = null,
        CancellationToken ct = default)
    {
        if (q is { Length: > 160 })
            return PosEndpoints.ValidationError("q", "Запит задовгий.");

        var term = q?.Trim() ?? "";
        var rawDigits = new string(term.Where(char.IsDigit).ToArray());
        var hasQuery = term.Length > 0;
        var hasDigits = rawDigits.Length >= 3;
        var textPattern = hasQuery ? $"%{term}%" : "";
        var digitsPattern = hasDigits ? $"%{rawDigits}%" : "";

        var raw = await db.Database.SqlQuery<DebtorRawRow>($"""
            WITH open_items AS (
                SELECT partner_id, org_id, due, day
                FROM accounting.invoice_operations
                WHERE status = 'posted' AND kind IN ('out', 'supplierReturn') AND due > 0
                UNION ALL
                SELECT partner_id, org_id, due, day
                FROM accounting.partner_opening_balances
                WHERE direction = 'receivable' AND due > 0
                UNION ALL
                SELECT partner_id, org_id, net_balance AS due, oldest_day AS day
                FROM accounting.dntrade_partner_balances
                WHERE currency = 'UAH' AND net_balance > 0
            ),
            grouped AS (
                SELECT
                    oi.partner_id,
                    oi.org_id,
                    sum(oi.due) AS debt,
                    count(*)::int AS open_items_count,
                    min(oi.day) AS oldest_day
                FROM open_items oi
                WHERE ({orgId}::uuid IS NULL OR oi.org_id = {orgId}::uuid)
                GROUP BY oi.partner_id, oi.org_id
                HAVING sum(oi.due) > 0
            )
            SELECT
                g.partner_id,
                p.title AS partner_title,
                p.phone,
                p.discount_percent,
                g.org_id,
                o.title AS organization,
                g.debt,
                g.open_items_count,
                g.oldest_day
            FROM grouped g
            JOIN accounting.partners p ON p.id = g.partner_id
            JOIN accounting.references o ON o.id = g.org_id
            WHERE p.merged_into IS NULL
              AND (
                  NOT {hasQuery}
                  OR p.title ILIKE {textPattern}
                  OR (p.phone IS NOT NULL AND p.phone ILIKE {textPattern})
                  OR ({hasDigits} AND p.phone_digits IS NOT NULL AND p.phone_digits LIKE {digitsPattern})
              )
            ORDER BY g.debt DESC, lower(p.title) ASC
            """).ToListAsync(ct);

        var result = raw
            .GroupBy(r => r.PartnerId)
            .Select(g =>
            {
                var first = g.First();
                var byOrg = g
                    .OrderByDescending(x => x.Debt)
                    .ThenBy(x => x.Organization)
                    .Select(x => new PosDebtorOrgBreakdownDto(x.OrgId, x.Organization, x.Debt))
                    .ToList();
                return new PosDebtorDto(
                    first.PartnerId,
                    first.PartnerTitle,
                    first.Phone,
                    first.DiscountPercent,
                    g.Sum(x => x.Debt),
                    g.Sum(x => x.OpenItemsCount),
                    g.Min(x => x.OldestDay),
                    byOrg);
            })
            .OrderByDescending(x => x.TotalDebt)
            .ThenBy(x => x.PartnerTitle, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return Results.Ok(result);
    }

    private static async Task<IResult> GetPartnerDebtDetailAsync(
        Guid partnerId,
        PoliValkoDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var today = PosEndpoints.KyivToday(time);
        var client = await LoadSingleClientAsync(db, partnerId, today, ct);
        if (client is null) return Results.NotFound();

        var openItems = await db.Database.SqlQuery<PosOpenDebtItemDto>($"""
            SELECT
                'invoice'::text AS item_kind,
                d.id AS item_id,
                coalesce(nullif(d.number, ''), d.source_id) AS number,
                d.day,
                io.org_id,
                org.title AS organization,
                io.total,
                io.paid,
                io.due
            FROM accounting.invoice_operations io
            JOIN accounting.documents d ON d.id = io.id
            JOIN accounting.references org ON org.id = io.org_id
            WHERE io.partner_id = {partnerId}
              AND io.status = 'posted'
              AND io.kind IN ('out', 'supplierReturn')
              AND io.due > 0
            UNION ALL
            SELECT
                'opening'::text AS item_kind,
                ob.id AS item_id,
                ('Початковий борг #' || ob.position::text) AS number,
                ob.day,
                ob.org_id,
                org.title AS organization,
                ob.amount AS total,
                (ob.amount - ob.due) AS paid,
                ob.due
            FROM accounting.partner_opening_balances ob
            JOIN accounting.references org ON org.id = ob.org_id
            WHERE ob.partner_id = {partnerId}
              AND ob.direction = 'receivable'
              AND ob.due > 0
            UNION ALL
            SELECT
                'dntrade'::text AS item_kind,
                dpb.org_id AS item_id,
                'Сальдо DNTrade'::text AS number,
                dpb.oldest_day AS day,
                dpb.org_id,
                org.title AS organization,
                dpb.net_balance AS total,
                0::numeric AS paid,
                dpb.net_balance AS due
            FROM accounting.dntrade_partner_balances dpb
            JOIN accounting.references org ON org.id = dpb.org_id
            WHERE dpb.partner_id = {partnerId}
              AND dpb.currency = 'UAH'
              AND dpb.net_balance > 0
            ORDER BY day ASC, number ASC
            """).ToListAsync(ct);

        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
        var repaymentsRaw = await db.Database.SqlQuery<RepaymentRawRow>($"""
            SELECT
                r.id, r.number, r.partner_id, r.partner_title, p.phone AS partner_phone,
                r.org_id, r.organization, r.store_id, r.register_id, r.day,
                r.total_amount, r.cash_amount, r.card_amount, r.note,
                r.allocations::text AS allocations, r.issue_fiscal_receipt,
                r.fiscal_receipt::text AS fiscal_receipt, r.fiscal_error,
                r.created_by, r.created_at
            FROM accounting.pos_debt_repayments r
            LEFT JOIN accounting.partners p ON p.id = r.partner_id
            WHERE r.partner_id = {partnerId}
            ORDER BY r.created_at DESC, r.id DESC
            LIMIT 25
            """).ToListAsync(ct);

        var repayments = repaymentsRaw
            .Select(r => ToRepaymentDto(r, orgTaxIds.GetValueOrDefault(r.OrgId)))
            .ToList();

        return Results.Ok(new PosPartnerDebtDetailDto(client, openItems, repayments));
    }

    private static async Task<IResult> RepayDebtAsync(
        Guid partnerId,
        RepayPosDebtRequest req,
        HttpContext http,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (partnerId == Guid.Empty)
            return PosEndpoints.ValidationError("partnerId", "Оберіть контрагента.");
        if (req.Id == Guid.Empty)
            return PosEndpoints.ValidationError("id", "Некоректний ідентифікатор погашення.");
        if (req.OrgId == Guid.Empty)
            return PosEndpoints.ValidationError("orgId", "Оберіть організацію (ФОП).");
        if (req.CashAmount < 0 || decimal.Round(req.CashAmount, 2) != req.CashAmount)
            return PosEndpoints.ValidationError("cashAmount", "Сума готівки має бути невід’ємною, до копійки.");
        if (req.CardAmount < 0 || decimal.Round(req.CardAmount, 2) != req.CardAmount)
            return PosEndpoints.ValidationError("cardAmount", "Сума карткою має бути невід’ємною, до копійки.");
        if (req.Note is { Length: > 500 })
            return PosEndpoints.ValidationError("note", "Коментар має бути до 500 символів.");
        if (req.TargetDocumentId.HasValue && req.TargetOpeningId.HasValue)
            return PosEndpoints.ValidationError("target", "Оберіть один документ або автоматичний розподіл.");

        var totalAmount = req.CashAmount + req.CardAmount;
        if (totalAmount <= 0m)
            return PosEndpoints.ValidationError("payment", "Вкажіть суму погашення більшу за 0 грн.");

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        PosRegisterInfo? register = null;
        if (req.RegisterId is { } rid && rid != Guid.Empty)
        {
            register = registers.SingleOrDefault(r => r.Id == rid);
            if (register is null)
                return PosEndpoints.ValidationError("registerId", "Обраний ПРРО не знайдено.");
            if (req.IssueFiscalReceipt && !register.Enabled)
                return PosEndpoints.ValidationError("registerId", $"ПРРО «{register.Label}» вимкнено.");
        }
        else if (req.IssueFiscalReceipt)
        {
            register = registers.FirstOrDefault(r => r.OrgId == req.OrgId && r.ActiveInPos && r.Enabled)
                ?? registers.FirstOrDefault(r => r.OrgId == req.OrgId && r.Enabled);
            if (register is null)
                return PosEndpoints.ValidationError("registerId", "Для цього ФОПа не знайдено активного ПРРО. Вимкніть фіскальний чек або активуйте ПРРО.");
        }

        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
        var now = time.GetUtcNow();
        var today = PosEndpoints.KyivToday(time);
        var number = $"PAY-{today:yyyyMMdd}-{req.Id.ToString("N")[..6].ToUpperInvariant()}";
        var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        var staffName = http.User.StaffName();

        PosDebtRepaymentDto committedDto;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // Idempotency check
            var existingRaw = await db.Database.SqlQuery<RepaymentRawRow>($"""
                SELECT
                    r.id, r.number, r.partner_id, r.partner_title, p.phone AS partner_phone,
                    r.org_id, r.organization, r.store_id, r.register_id, r.day,
                    r.total_amount, r.cash_amount, r.card_amount, r.note,
                    r.allocations::text AS allocations, r.issue_fiscal_receipt,
                    r.fiscal_receipt::text AS fiscal_receipt, r.fiscal_error,
                    r.created_by, r.created_at
                FROM accounting.pos_debt_repayments r
                LEFT JOIN accounting.partners p ON p.id = r.partner_id
                WHERE r.id = {req.Id}
                FOR UPDATE OF r
                """).SingleOrDefaultAsync(ct);

            if (existingRaw is not null)
            {
                if (existingRaw.PartnerId != partnerId
                    || existingRaw.OrgId != req.OrgId
                    || existingRaw.CashAmount != req.CashAmount
                    || existingRaw.CardAmount != req.CardAmount)
                {
                    return PosEndpoints.Conflict("Погашення боргу з таким ідентифікатором уже проведено з іншими реквізитами.");
                }

                await tx.CommitAsync(ct);
                return Results.Ok(ToRepaymentDto(existingRaw, orgTaxIds.GetValueOrDefault(existingRaw.OrgId)));
            }

            var partner = await LoadSingleClientAsync(db, partnerId, today, ct);
            if (partner is null)
                return Results.NotFound(new { title = "Контрагента не знайдено." });

            var orgTitle = await db.Database.SqlQuery<string>($"""
                SELECT title AS "Value" FROM accounting.references WHERE id = {req.OrgId} AND kind = 'organization'
                """).SingleOrDefaultAsync(ct);
            if (orgTitle is null)
                return PosEndpoints.ValidationError("orgId", "Організацію (ФОП) не знайдено.");

            AccountLockInfo? cashAccount = null;
            if (req.CashAmount > 0)
            {
                cashAccount = await PosEndpoints.ResolveMoneyAccountAsync(db, req.OrgId, "cash", req.CashAccountId, today, ct);
                if (cashAccount is null)
                    return PosEndpoints.Conflict($"У організації «{orgTitle}» не знайдено активної готівкової каси на дату {today:yyyy-MM-dd}.");
            }

            AccountLockInfo? bankAccount = null;
            if (req.CardAmount > 0)
            {
                bankAccount = await PosEndpoints.ResolveMoneyAccountAsync(db, req.OrgId, "bank", req.BankAccountId, today, ct);
                if (bankAccount is null)
                    return PosEndpoints.Conflict($"У організації «{orgTitle}» не знайдено активного банківського рахунку на дату {today:yyyy-MM-dd}.");
            }

            // Lock partner documents & openings for this org so concurrent repayments cannot over-settle
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"pos.debt:{partnerId}:{req.OrgId}"}, 0))", ct);

            var openItems = await db.Database.SqlQuery<OpenItemLockRow>($"""
                SELECT
                    'invoice'::text AS item_kind,
                    d.id AS item_id,
                    coalesce(nullif(d.number, ''), d.source_id) AS number,
                    d.day,
                    io.total,
                    io.paid,
                    io.due
                FROM accounting.invoice_operations io
                JOIN accounting.documents d ON d.id = io.id
                WHERE io.partner_id = {partnerId}
                  AND io.org_id = {req.OrgId}
                  AND io.status = 'posted'
                  AND io.kind IN ('out', 'supplierReturn')
                  AND io.due > 0
                  AND ({req.TargetOpeningId}::uuid IS NULL)
                  AND ({req.TargetDocumentId}::uuid IS NULL OR d.id = {req.TargetDocumentId}::uuid)
                UNION ALL
                SELECT
                    'opening'::text AS item_kind,
                    ob.id AS item_id,
                    ('Початковий борг #' || ob.position::text) AS number,
                    ob.day,
                    ob.amount AS total,
                    (ob.amount - ob.due) AS paid,
                    ob.due
                FROM accounting.partner_opening_balances ob
                WHERE ob.partner_id = {partnerId}
                  AND ob.org_id = {req.OrgId}
                  AND ob.direction = 'receivable'
                  AND ob.due > 0
                  AND ({req.TargetDocumentId}::uuid IS NULL)
                  AND ({req.TargetOpeningId}::uuid IS NULL OR ob.id = {req.TargetOpeningId}::uuid)
                ORDER BY day ASC, item_id ASC
                """).ToListAsync(ct);

            var totalDue = openItems.Sum(i => i.Due);
            if (totalDue <= 0m)
                return PosEndpoints.Conflict("У цього контрагента немає відкритого боргу по обраному ФОПу.");
            if (totalAmount > totalDue)
                return PosEndpoints.Conflict($"Сума погашення ({totalAmount.ToString("F2", CultureInfo.GetCultureInfo("uk-UA"))} грн) перевищує залишок боргу ({totalDue.ToString("F2", CultureInfo.GetCultureInfo("uk-UA"))} грн).");

            var shiftId = await PosOperationsEndpoints.FindOpenShiftIdAsync(db, req.OrgId, req.StoreId, register?.Id, ct);

            var remainingCash = req.CashAmount;
            var remainingCard = req.CardAmount;
            var allocations = new List<PosDebtRepaymentAllocationDto>();

            foreach (var item in openItems)
            {
                var itemLeft = item.Due;
                if (itemLeft <= 0m || (remainingCash <= 0m && remainingCard <= 0m)) break;

                decimal allocatedForItem = 0m;

                if (remainingCash > 0m && cashAccount is not null)
                {
                    var takeCash = Math.Min(itemLeft, remainingCash);
                    await RecordDebtPaymentSliceAsync(
                        db,
                        item.ItemKind == "opening" ? null : item.ItemId,
                        item.ItemKind == "opening" ? item.ItemId : null,
                        today,
                        takeCash,
                        "cash",
                        cashAccount,
                        item.ItemKind == "opening" ? "Надходження за початковим боргом" : "Оплата від клієнта",
                        $"{number} · {item.Number} (Готівка)",
                        staffName,
                        ct);
                    remainingCash -= takeCash;
                    itemLeft -= takeCash;
                    allocatedForItem += takeCash;
                }

                if (itemLeft > 0m && remainingCard > 0m && bankAccount is not null)
                {
                    var takeCard = Math.Min(itemLeft, remainingCard);
                    await RecordDebtPaymentSliceAsync(
                        db,
                        item.ItemKind == "opening" ? null : item.ItemId,
                        item.ItemKind == "opening" ? item.ItemId : null,
                        today,
                        takeCard,
                        "bank",
                        bankAccount,
                        item.ItemKind == "opening" ? "Надходження за початковим боргом" : "Оплата від клієнта",
                        $"{number} · {item.Number} (Картка)",
                        staffName,
                        ct);
                    remainingCard -= takeCard;
                    itemLeft -= takeCard;
                    allocatedForItem += takeCard;
                }

                if (allocatedForItem > 0m)
                {
                    allocations.Add(new PosDebtRepaymentAllocationDto(item.ItemKind, item.ItemId, item.Number, allocatedForItem));
                }
            }

            if (remainingCash != 0m || remainingCard != 0m)
                return PosEndpoints.Conflict("Не вдалося повністю розподілити суму погашення по боргу.");

            var allocationsJson = JsonSerializer.Serialize(allocations, Json);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.pos_debt_repayments(
                    id, number, shift_id, partner_id, partner_title, org_id, organization, store_id, register_id,
                    day, total_amount, cash_amount, card_amount, note, allocations, issue_fiscal_receipt, created_by, created_at)
                VALUES(
                    {req.Id}, {number}, {shiftId}, {partnerId}, {partner.Title}, {req.OrgId}, {orgTitle}, {req.StoreId}, {register?.Id},
                    {today}, {totalAmount}, {req.CashAmount}, {req.CardAmount}, {note}, {allocationsJson}::jsonb,
                    {req.IssueFiscalReceipt}, {staffName}, {now})
                """, ct);

            audit.Record("pos.debt_repaid", "AccountingPartner", partnerId.ToString(), new
            {
                repaymentId = req.Id,
                number,
                req.OrgId,
                totalAmount,
                req.CashAmount,
                req.CardAmount,
                allocations,
                req.IssueFiscalReceipt,
            });

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            committedDto = new PosDebtRepaymentDto(
                req.Id,
                number,
                partnerId,
                partner.Title,
                partner.Phone,
                req.OrgId,
                orgTitle,
                orgTaxIds.GetValueOrDefault(req.OrgId),
                req.StoreId,
                register?.Id,
                today,
                totalAmount,
                req.CashAmount,
                req.CardAmount,
                note,
                req.IssueFiscalReceipt,
                FiscalReceipt: null,
                FiscalError: null,
                staffName,
                now,
                allocations);
        }

        if (!req.IssueFiscalReceipt || register is null)
        {
            return Results.Ok(committedDto);
        }

        var (fiscalReceipt, fiscalError) = await TryFiscalizeRepaymentAsync(
            db, fiscalPos, audit, req.Id, number, committedDto.PartnerTitle, register, totalAmount, req.CashAmount, req.CardAmount, ct);

        return Results.Ok(committedDto with
        {
            FiscalReceipt = fiscalReceipt,
            FiscalError = fiscalError,
        });
    }

    private static async Task<IResult> RetryRepaymentFiscalizeAsync(
        Guid id,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        CancellationToken ct)
    {
        var raw = await db.Database.SqlQuery<RepaymentRawRow>($"""
            SELECT
                r.id, r.number, r.partner_id, r.partner_title, p.phone AS partner_phone,
                r.org_id, r.organization, r.store_id, r.register_id, r.day,
                r.total_amount, r.cash_amount, r.card_amount, r.note,
                r.allocations::text AS allocations, r.issue_fiscal_receipt,
                r.fiscal_receipt::text AS fiscal_receipt, r.fiscal_error,
                r.created_by, r.created_at
            FROM accounting.pos_debt_repayments r
            LEFT JOIN accounting.partners p ON p.id = r.partner_id
            WHERE r.id = {id}
            """).SingleOrDefaultAsync(ct);
        if (raw is null) return Results.NotFound();

        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
        var current = ToRepaymentDto(raw, orgTaxIds.GetValueOrDefault(raw.OrgId));
        if (current.FiscalReceipt is { FiscalCode: not null })
            return Results.Ok(current);

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var register = raw.RegisterId is { } rid
            ? registers.SingleOrDefault(r => r.Id == rid)
            : registers.FirstOrDefault(r => r.OrgId == raw.OrgId && r.ActiveInPos && r.Enabled)
              ?? registers.FirstOrDefault(r => r.OrgId == raw.OrgId && r.Enabled);
        if (register is null)
            return PosEndpoints.Conflict("ПРРО для фіскалізації цього погашення не знайдено.");

        var (fiscalReceipt, fiscalError) = await TryFiscalizeRepaymentAsync(
            db, fiscalPos, audit, id, raw.Number, raw.PartnerTitle, register, raw.TotalAmount, raw.CashAmount, raw.CardAmount, ct);

        return Results.Ok(current with
        {
            FiscalReceipt = fiscalReceipt,
            FiscalError = fiscalError,
        });
    }

    private static async Task<(PosFiscalReceiptDto? Receipt, string? Error)> TryFiscalizeRepaymentAsync(
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        Guid repaymentId,
        string number,
        string partnerTitle,
        PosRegisterInfo register,
        decimal totalAmount,
        decimal cashAmount,
        decimal cardAmount,
        CancellationToken ct)
    {
        var payments = new List<PosReceiptPayment>(2);
        if (cashAmount > 0m) payments.Add(new PosReceiptPayment("CASH", cashAmount, "Готівка"));
        if (cardAmount > 0m) payments.Add(new PosReceiptPayment("CASHLESS", cardAmount, "Картка"));

        var goodName = $"Погашення боргу ({partnerTitle})";
        if (goodName.Length > 120) goodName = goodName[..120];
        var request = new PosReceiptRequest(
            repaymentId,
            $"Погашення {number}",
            [new PosReceiptGood("DEBT-PAY", goodName, 1m, totalAmount)],
            payments);

        try
        {
            var issued = await fiscalPos.IssuePosReceiptAsync(register.Id, request, ct);
            var dto = new PosFiscalReceiptDto(
                issued.ProviderReceiptId,
                issued.FiscalCode,
                issued.ReceiptUrl,
                register.Label,
                register.FiscalNumber,
                issued.IsStub);

            var receiptJson = JsonSerializer.Serialize(dto, Json);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.pos_debt_repayments
                SET fiscal_receipt = {receiptJson}::jsonb, fiscal_error = NULL
                WHERE id = {repaymentId}
                """, ct);

            audit.Record("pos.debt_repayment_fiscalized", "PosDebtRepayment", repaymentId.ToString(), new
            {
                register.Id,
                issued.ProviderReceiptId,
                issued.FiscalCode,
                issued.IsStub,
            });
            await db.SaveChangesAsync(ct);
            return (dto, null);
        }
        catch (Exception ex) when (PosEndpoints.IsProviderFailure(ex, ct))
        {
            var message = string.IsNullOrWhiteSpace(ex.Message)
                ? "Checkbox не відповів. Погашення боргу збережено — повторіть видачу чека."
                : ex.Message;
            try
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.pos_debt_repayments
                    SET fiscal_error = {message}
                    WHERE id = {repaymentId}
                    """, ct);
            }
            catch
            {
                // Ignore diagnostic write error.
            }

            return (null, message);
        }
    }

    private static async Task RecordDebtPaymentSliceAsync(
        PoliValkoDbContext db,
        Guid? documentId,
        Guid? openingId,
        DateOnly day,
        decimal amount,
        string method,
        AccountLockInfo account,
        string category,
        string reference,
        string staffName,
        CancellationToken ct)
    {
        var paymentId = Guid.CreateVersion7();
        await SettlementOperationKeys.ReserveAsync(db, "payment", paymentId, ct);

        var trimmedRef = reference.Length > 150 ? reference[..150] : reference;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.invoice_payments(id, document_id, opening_id, day, amount, method, account_title, reference, account_id)
            VALUES({paymentId}, {documentId}, {openingId}, {day}, {amount}, {method}, {account.Title}, {trimmedRef}, {account.Id})
            """, ct);

        var txId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_transactions(
                id, account_id, day, kind, amount, category, reference,
                invoice_payment_id, created_by)
            VALUES(
                {txId}, {account.Id}, {day}, 'invoice_payment', {amount}, {category}, {trimmedRef},
                {paymentId}, {staffName})
            """, ct);
    }

    private static Task<PosClientDto?> LoadSingleClientAsync(PoliValkoDbContext db, Guid id, DateOnly today, CancellationToken ct) =>
        db.Database.SqlQuery<PosClientDto>($"""
            WITH receivable_items AS (
                SELECT io.org_id, io.currency, io.due
                FROM accounting.invoice_operations io
                WHERE io.partner_id = {id}
                  AND io.status = 'posted'
                  AND io.kind IN ('out', 'supplierReturn')
                UNION ALL
                SELECT pob.org_id, 'UAH'::text AS currency, pob.due
                FROM accounting.partner_opening_balances pob
                WHERE pob.partner_id = {id}
                  AND pob.direction = 'receivable'
                UNION ALL
                SELECT dpb.org_id, dpb.currency, dpb.net_balance AS due
                FROM accounting.dntrade_partner_balances dpb
                WHERE dpb.partner_id = {id}
                  AND dpb.currency = 'UAH'
                  AND dpb.net_balance > 0
            ),
            debt_stats AS (
                SELECT
                    coalesce(sum(per_org.org_receivable) FILTER (WHERE per_org.org_receivable > 0), 0) AS total_debt,
                    coalesce(sum(per_org.open_cnt), 0)::int AS open_debt_count
                FROM (
                    SELECT
                        coalesce(sum(ri.due), 0) AS org_receivable,
                        count(*) FILTER (WHERE ri.due > 0)::int AS open_cnt
                    FROM receivable_items ri
                    GROUP BY ri.org_id, ri.currency
                ) per_org
            )
            SELECT
                p.id,
                p.title,
                p.kind,
                p.details->'category'->>'title' AS category,
                p.phone,
                p.discount_percent,
                coalesce(ds.total_debt, 0) AS total_debt,
                coalesce(ds.open_debt_count, 0) AS open_debt_count,
                (SELECT count(*)::int FROM accounting.pos_client_reminders r WHERE r.partner_id = p.id AND r.status = 'pending' AND r.remind_on <= {today}) AS due_reminders_count,
                p.note
            FROM accounting.partners p
            CROSS JOIN debt_stats ds
            WHERE p.id = {id} AND p.merged_into IS NULL
            """).SingleOrDefaultAsync(ct);

    private static PosDebtRepaymentDto ToRepaymentDto(RepaymentRawRow row, string? orgTaxId)
    {
        List<PosDebtRepaymentAllocationDto> allocations = [];
        if (!string.IsNullOrWhiteSpace(row.Allocations))
        {
            try
            {
                allocations = JsonSerializer.Deserialize<List<PosDebtRepaymentAllocationDto>>(row.Allocations, Json) ?? [];
            }
            catch
            {
                allocations = [];
            }
        }

        PosFiscalReceiptDto? fiscal = null;
        if (!string.IsNullOrWhiteSpace(row.FiscalReceipt))
        {
            try
            {
                fiscal = JsonSerializer.Deserialize<PosFiscalReceiptDto>(row.FiscalReceipt, Json);
            }
            catch
            {
                fiscal = null;
            }
        }

        return new PosDebtRepaymentDto(
            row.Id,
            row.Number,
            row.PartnerId,
            row.PartnerTitle,
            row.PartnerPhone,
            row.OrgId,
            row.Organization,
            orgTaxId,
            row.StoreId,
            row.RegisterId,
            row.Day,
            row.TotalAmount,
            row.CashAmount,
            row.CardAmount,
            row.Note,
            row.IssueFiscalReceipt,
            fiscal,
            row.FiscalError,
            row.CreatedBy,
            row.CreatedAt,
            allocations);
    }
}
