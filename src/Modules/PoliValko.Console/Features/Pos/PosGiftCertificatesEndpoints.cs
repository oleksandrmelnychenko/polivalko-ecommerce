using System.Security.Cryptography;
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

public sealed record PosGiftCertificateDto(
    Guid Id,
    string Code,
    decimal NominalAmount,
    decimal RemainingAmount,
    string Status,
    Guid OrgId,
    string Organization,
    string? OrganizationTaxId,
    Guid StoreId,
    string Store,
    Guid? RegisterId,
    Guid? BuyerPartnerId,
    string? BuyerName,
    string? BuyerPhone,
    string? RecipientName,
    string? RecipientPhone,
    string? Note,
    decimal CashAmount,
    decimal CardAmount,
    DateOnly IssuedDay,
    DateOnly? ExpiresOn,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    bool IssueFiscalReceipt,
    PosFiscalReceiptDto? FiscalReceipt,
    string? FiscalError);

public sealed record PosGiftCertificateLookupDto(
    PosGiftCertificateDto Certificate,
    bool Usable,
    string? BlockReason);

public sealed record PosGiftCertificatesPageDto(
    int ActiveCount,
    decimal ActiveRemainingTotal,
    List<PosGiftCertificateDto> Items);

public sealed record CreatePosGiftCertificateRequest(
    Guid Id,
    string? Code,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal NominalAmount,
    Guid OrgId,
    Guid StoreId,
    Guid? RegisterId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CashAmount,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CardAmount,
    bool IssueFiscalReceipt = true,
    Guid? CashAccountId = null,
    Guid? BankAccountId = null,
    Guid? BuyerPartnerId = null,
    string? BuyerName = null,
    string? BuyerPhone = null,
    string? RecipientName = null,
    string? RecipientPhone = null,
    DateOnly? ExpiresOn = null,
    string? Note = null);

internal static class PosGiftCertificatesEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record CertSummaryRow(int ActiveCount, decimal ActiveRemainingTotal);

    private sealed record CertCancelLockRow(
        Guid Id,
        string Code,
        decimal NominalAmount,
        decimal RemainingAmount,
        string Status,
        Guid? CashTransactionId,
        Guid? BankTransactionId);

    private sealed record CertRawRow(
        Guid Id,
        string Code,
        decimal NominalAmount,
        decimal RemainingAmount,
        string Status,
        Guid OrgId,
        string Organization,
        Guid StoreId,
        string Store,
        Guid? RegisterId,
        Guid? BuyerPartnerId,
        string? BuyerName,
        string? BuyerPhone,
        string? RecipientName,
        string? RecipientPhone,
        string? Note,
        decimal CashAmount,
        decimal CardAmount,
        DateOnly IssuedDay,
        DateOnly? ExpiresOn,
        DateTimeOffset CreatedAt,
        string CreatedBy,
        bool IssueFiscalReceipt,
        string? FiscalReceipt,
        string? FiscalError);

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/certificates", ListAsync)
            .WithName("ConsolePosListGiftCertificates")
            .WithSummary("Реєстр проданих подарункових сертифікатів з активним залишком і пошуком по коду/телефону/клієнту.")
            .Produces<PosGiftCertificatesPageDto>();

        group.MapGet("/certificates/lookup", LookupByCodeAsync)
            .WithName("ConsolePosLookupGiftCertificate")
            .WithSummary("Перевірити подарунковий сертифікат за кодом/штрихкодом для оплати покупки в касі.")
            .Produces<PosGiftCertificateLookupDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/certificates", CreateAsync)
            .WithName("ConsolePosSellGiftCertificate")
            .WithSummary("Продаж подарункового сертифікату в касі (номінал, код, оплата готівкою/карткою, рух у касі/банку та чек Checkbox).")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosGiftCertificateDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/certificates/{id:guid}/fiscalize", RetryFiscalizeAsync)
            .WithName("ConsolePosRetryGiftCertificateFiscalize")
            .WithSummary("Повторити фіскалізацію чека Checkbox для продажу подарункового сертифікату.")
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosGiftCertificateDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/certificates/{id:guid}/cancel", CancelAsync)
            .WithName("ConsolePosCancelGiftCertificate")
            .WithSummary("Анулювати невикористаний подарунковий сертифікат.")
            .RequirePermission(PermissionKeys.AccountingPost)
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosGiftCertificateDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ListAsync(
        PoliValkoDbContext db,
        TimeProvider time,
        string? q = null,
        string? status = "all",
        CancellationToken ct = default)
    {
        if (q is { Length: > 120 })
            return PosEndpoints.ValidationError("q", "Запит задовгий.");

        var today = PosEndpoints.KyivToday(time);
        var normalizedStatus = (status ?? "all").Trim().ToLowerInvariant();
        if (normalizedStatus is not ("all" or "active" or "redeemed" or "cancelled" or "expired"))
            normalizedStatus = "all";

        var term = q?.Trim() ?? "";
        var hasQuery = term.Length > 0;
        var pattern = hasQuery ? SqlLike.Contains(term) : "";

        var summary = await db.Database.SqlQuery<CertSummaryRow>($"""
            SELECT
                count(*) FILTER (WHERE status = 'active' AND remaining_amount > 0 AND (expires_on IS NULL OR expires_on >= {today}))::int AS active_count,
                coalesce(sum(remaining_amount) FILTER (WHERE status = 'active' AND remaining_amount > 0 AND (expires_on IS NULL OR expires_on >= {today})), 0) AS active_remaining_total
            FROM accounting.gift_certificates
            """).SingleAsync(ct);

        var rows = await db.Database.SqlQuery<CertRawRow>($"""
            SELECT
                c.id, c.code, c.nominal_amount, c.remaining_amount,
                CASE WHEN c.status = 'active' AND c.expires_on IS NOT NULL AND c.expires_on < {today} THEN 'expired' ELSE c.status END AS status,
                c.org_id, o.title AS organization,
                c.store_id, s.title AS store,
                c.register_id, c.buyer_partner_id, c.buyer_name, c.buyer_phone,
                c.recipient_name, c.recipient_phone, c.note,
                c.cash_amount, c.card_amount, c.issued_day, c.expires_on,
                c.created_at, c.created_by, c.issue_fiscal_receipt,
                c.fiscal_receipt::text AS fiscal_receipt, c.fiscal_error
            FROM accounting.gift_certificates c
            JOIN accounting.references o ON o.id = c.org_id
            JOIN accounting.references s ON s.id = c.store_id
            WHERE (
                  {normalizedStatus} = 'all'
                  OR ({normalizedStatus} = 'active' AND c.status = 'active' AND c.remaining_amount > 0 AND (c.expires_on IS NULL OR c.expires_on >= {today}))
                  OR ({normalizedStatus} = 'expired' AND ((c.status = 'active' AND c.expires_on IS NOT NULL AND c.expires_on < {today}) OR c.status = 'expired'))
                  OR ({normalizedStatus} = 'redeemed' AND c.status = 'redeemed')
                  OR ({normalizedStatus} = 'cancelled' AND c.status = 'cancelled')
              )
              AND (
                  NOT {hasQuery}
                  OR c.code ILIKE {pattern} ESCAPE '\'
                  OR coalesce(c.buyer_name, '') ILIKE {pattern} ESCAPE '\'
                  OR coalesce(c.buyer_phone, '') ILIKE {pattern} ESCAPE '\'
                  OR coalesce(c.recipient_name, '') ILIKE {pattern} ESCAPE '\'
                  OR coalesce(c.recipient_phone, '') ILIKE {pattern} ESCAPE '\'
                  OR coalesce(c.note, '') ILIKE {pattern} ESCAPE '\'
              )
            ORDER BY c.created_at DESC, c.id DESC
            LIMIT 100
            """).ToListAsync(ct);

        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
        return Results.Ok(new PosGiftCertificatesPageDto(
            summary.ActiveCount,
            summary.ActiveRemainingTotal,
            rows.Select(r => ToDto(r, orgTaxIds.GetValueOrDefault(r.OrgId))).ToList()));
    }

    private static async Task<IResult> LookupByCodeAsync(
        PoliValkoDbContext db,
        TimeProvider time,
        string? code,
        CancellationToken ct = default)
    {
        var normalized = (code ?? "").Trim();
        if (normalized.Length is 0 or > 64)
            return PosEndpoints.ValidationError("code", "Введіть або відскануйте код сертифіката.");

        var today = PosEndpoints.KyivToday(time);
        var row = await db.Database.SqlQuery<CertRawRow>($"""
            SELECT
                c.id, c.code, c.nominal_amount, c.remaining_amount,
                CASE WHEN c.status = 'active' AND c.expires_on IS NOT NULL AND c.expires_on < {today} THEN 'expired' ELSE c.status END AS status,
                c.org_id, o.title AS organization,
                c.store_id, s.title AS store,
                c.register_id, c.buyer_partner_id, c.buyer_name, c.buyer_phone,
                c.recipient_name, c.recipient_phone, c.note,
                c.cash_amount, c.card_amount, c.issued_day, c.expires_on,
                c.created_at, c.created_by, c.issue_fiscal_receipt,
                c.fiscal_receipt::text AS fiscal_receipt, c.fiscal_error
            FROM accounting.gift_certificates c
            JOIN accounting.references o ON o.id = c.org_id
            JOIN accounting.references s ON s.id = c.store_id
            WHERE lower(c.code) = lower({normalized})
            LIMIT 1
            """).SingleOrDefaultAsync(ct);

        if (row is null)
            return Results.NotFound(new { title = $"Подарунковий сертифікат «{normalized}» не знайдено." });

        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
        var dto = ToDto(row, orgTaxIds.GetValueOrDefault(row.OrgId));

        string? blockReason = null;
        if (dto.Status == "cancelled") blockReason = "Сертифікат анульовано.";
        else if (dto.Status == "expired") blockReason = $"Термін дії сертифіката закінчився ({dto.ExpiresOn:dd.MM.yyyy}).";
        else if (dto.Status == "redeemed" || dto.RemainingAmount <= 0m) blockReason = "Сертифікат уже повністю використано.";

        return Results.Ok(new PosGiftCertificateLookupDto(dto, blockReason is null, blockReason));
    }

    private static async Task<IResult> CreateAsync(
        CreatePosGiftCertificateRequest req,
        HttpContext http,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (req.Id == Guid.Empty)
            return PosEndpoints.ValidationError("id", "Некоректний ідентифікатор сертифіката.");
        if (req.OrgId == Guid.Empty)
            return PosEndpoints.ValidationError("orgId", "Оберіть організацію (ФОП).");
        if (req.StoreId == Guid.Empty)
            return PosEndpoints.ValidationError("storeId", "Оберіть склад.");
        if (req.NominalAmount <= 0m || req.NominalAmount > 1_000_000m || decimal.Round(req.NominalAmount, 2) != req.NominalAmount)
            return PosEndpoints.ValidationError("nominalAmount", "Номінал сертифіката має бути більшим за 0, до копійки.");
        if (req.CashAmount < 0m || decimal.Round(req.CashAmount, 2) != req.CashAmount)
            return PosEndpoints.ValidationError("cashAmount", "Сума готівки має бути невід’ємною, до копійки.");
        if (req.CardAmount < 0m || decimal.Round(req.CardAmount, 2) != req.CardAmount)
            return PosEndpoints.ValidationError("cardAmount", "Сума карткою має бути невід’ємною, до копійки.");
        if (req.CashAmount + req.CardAmount != req.NominalAmount)
            return PosEndpoints.ValidationError("payment", "Сума оплати готівкою та карткою має дорівнювати номіналу сертифіката.");

        var today = PosEndpoints.KyivToday(time);
        var now = time.GetUtcNow();
        var rawCode = (req.Code ?? "").Trim().ToUpperInvariant();
        if (rawCode.Length > 64 || rawCode.Any(char.IsControl) || rawCode.Contains(' '))
            return PosEndpoints.ValidationError("code", "Код сертифіката має містити до 64 символів без пробілів.");
        var code = string.IsNullOrEmpty(rawCode) ? GenerateCode(today) : rawCode;

        var buyerName = string.IsNullOrWhiteSpace(req.BuyerName) ? null : req.BuyerName.Trim();
        var buyerPhone = string.IsNullOrWhiteSpace(req.BuyerPhone) ? null : req.BuyerPhone.Trim();
        var recipientName = string.IsNullOrWhiteSpace(req.RecipientName) ? null : req.RecipientName.Trim();
        var recipientPhone = string.IsNullOrWhiteSpace(req.RecipientPhone) ? null : req.RecipientPhone.Trim();
        var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        if (buyerName is { Length: > 120 })
            return PosEndpoints.ValidationError("buyerName", "Ім’я покупця задовге (до 120 символів).");
        if (buyerPhone is { Length: > 32 })
            return PosEndpoints.ValidationError("buyerPhone", "Телефон покупця задовгий (до 32 символів).");
        if (recipientName is { Length: > 120 })
            return PosEndpoints.ValidationError("recipientName", "Ім’я отримувача задовге (до 120 символів).");
        if (recipientPhone is { Length: > 32 })
            return PosEndpoints.ValidationError("recipientPhone", "Телефон отримувача задовгий (до 32 символів).");
        if (note is { Length: > 500 })
            return PosEndpoints.ValidationError("note", "Примітка задовга (до 500 символів).");

        if (req.ExpiresOn is { } exp && exp < today)
            return PosEndpoints.ValidationError("expiresOn", "Дата закінчення дії не може бути в минулому.");

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        PosRegisterInfo? register = null;
        if (req.RegisterId is { } rid && rid != Guid.Empty)
        {
            register = registers.SingleOrDefault(r => r.Id == rid);
            if (register is null)
                return PosEndpoints.ValidationError("registerId", "Обраний ПРРО не знайдено.");
            if (register.OrgId is { } regOrg && regOrg != req.OrgId)
                return PosEndpoints.ValidationError("registerId", "Обраний ПРРО належить іншому ФОПу.");
            if (req.IssueFiscalReceipt && !register.Enabled)
                return PosEndpoints.ValidationError("registerId", $"ПРРО «{register.Label}» вимкнено.");
        }
        else if (req.IssueFiscalReceipt)
        {
            register = PosEndpoints.ResolvePosFallbackRegister(registers, req.OrgId);
            if (register is null)
                return PosEndpoints.ValidationError("registerId", "Не знайдено активний ПРРО для цього ФОПа.");
        }

        var staffName = http.User.StaffName();
        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);

        CertRawRow committed;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var existing = await LoadByIdAsync(db, req.Id, today, ct);
            if (existing is not null)
            {
                if (existing.NominalAmount != req.NominalAmount || existing.CashAmount != req.CashAmount || existing.CardAmount != req.CardAmount)
                    return PosEndpoints.Conflict("Сертифікат із цим ідентифікатором уже продано з іншими реквізитами.");
                await tx.CommitAsync(ct);
                return Results.Ok(ToDto(existing, orgTaxIds.GetValueOrDefault(existing.OrgId)));
            }

            var codeClash = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.gift_certificates WHERE lower(code) = lower({code})
                """).AnyAsync(ct);
            if (codeClash)
                return PosEndpoints.Conflict($"Сертифікат із кодом «{code}» уже існує. Вкажіть інший код.");

            AccountLockInfo? cashAcc = null;
            if (req.CashAmount > 0m)
            {
                cashAcc = await PosEndpoints.ResolveMoneyAccountAsync(db, req.OrgId, "cash", req.CashAccountId, today, ct);
                if (cashAcc is null)
                    return PosEndpoints.Conflict($"Не знайдено активної готівкової каси для обраного ФОПа на дату {today:dd.MM.yyyy}.");
            }

            AccountLockInfo? bankAcc = null;
            if (req.CardAmount > 0m)
            {
                bankAcc = await PosEndpoints.ResolveMoneyAccountAsync(db, req.OrgId, "bank", req.BankAccountId, today, ct);
                if (bankAcc is null)
                    return PosEndpoints.Conflict($"Не знайдено активного банківського рахунку для обраного ФОПа на дату {today:dd.MM.yyyy}.");
            }

            var shiftId = await PosOperationsEndpoints.FindOpenShiftIdAsync(db, req.OrgId, req.StoreId, register?.Id, ct);
            Guid? cashTxId = null;
            Guid? bankTxId = null;

            if (req.CashAmount > 0m && cashAcc is not null)
            {
                cashTxId = Guid.CreateVersion7(now);
                var cashRef = $"Сертифікат {code} (Готівка)";
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, note, created_by)
                    VALUES ({cashTxId.Value}, {cashAcc.Id}, {today}, 'income', {req.CashAmount}, 'Продаж подарункового сертифіката', {cashRef}, {note}, {staffName})
                    """, ct);
            }

            if (req.CardAmount > 0m && bankAcc is not null)
            {
                bankTxId = Guid.CreateVersion7(now);
                var cardRef = $"Сертифікат {code} (Картка)";
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, note, created_by)
                    VALUES ({bankTxId.Value}, {bankAcc.Id}, {today}, 'income', {req.CardAmount}, 'Продаж подарункового сертифіката', {cardRef}, {note}, {staffName})
                    """, ct);
            }

            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.gift_certificates(
                    id, code, nominal_amount, remaining_amount, status,
                    org_id, store_id, register_id, shift_id,
                    buyer_partner_id, buyer_name, buyer_phone, recipient_name, recipient_phone, note,
                    cash_amount, card_amount, issued_day, expires_on, created_at, created_by,
                    cash_transaction_id, bank_transaction_id, issue_fiscal_receipt)
                VALUES (
                    {req.Id}, {code}, {req.NominalAmount}, {req.NominalAmount}, 'active',
                    {req.OrgId}, {req.StoreId}, {register?.Id}, {shiftId},
                    {req.BuyerPartnerId}, {buyerName}, {buyerPhone}, {recipientName}, {recipientPhone}, {note},
                    {req.CashAmount}, {req.CardAmount}, {today}, {req.ExpiresOn}, {now}, {staffName},
                    {cashTxId}, {bankTxId}, {req.IssueFiscalReceipt})
                """, ct);

            audit.Record("pos.gift_certificate_sold", "GiftCertificate", req.Id.ToString(), new
            {
                code,
                req.NominalAmount,
                req.CashAmount,
                req.CardAmount,
                req.OrgId,
                req.StoreId,
                req.ExpiresOn,
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            committed = (await LoadByIdAsync(db, req.Id, today, ct))!;
        }

        if (!req.IssueFiscalReceipt || register is null)
        {
            return Results.Ok(ToDto(committed, orgTaxIds.GetValueOrDefault(committed.OrgId)));
        }

        var updated = await TryFiscalizeCertAsync(db, fiscalPos, audit, committed, register, today, ct);
        return Results.Ok(ToDto(updated, orgTaxIds.GetValueOrDefault(updated.OrgId)));
    }

    private static async Task<IResult> RetryFiscalizeAsync(
        Guid id,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var today = PosEndpoints.KyivToday(time);
        var row = await LoadByIdAsync(db, id, today, ct);
        if (row is null) return Results.NotFound();
        if (row.Status == "cancelled")
            return PosEndpoints.Conflict("Не можна фіскалізувати анульований сертифікат.");

        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
        var dto = ToDto(row, orgTaxIds.GetValueOrDefault(row.OrgId));
        if (!string.IsNullOrWhiteSpace(dto.FiscalReceipt?.FiscalCode))
            return Results.Ok(dto);

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var register = row.RegisterId is { } rid
            ? registers.SingleOrDefault(r => r.Id == rid)
            : PosEndpoints.ResolvePosFallbackRegister(registers, row.OrgId);
        if (register is null)
            return PosEndpoints.Conflict("ПРРО для фіскалізації сертифіката не знайдено.");
        if (register.OrgId is { } regOrg && regOrg != row.OrgId)
            return PosEndpoints.Conflict("Прив’язаний ПРРО належить іншому ФОПу.");
        if (!register.Enabled)
            return PosEndpoints.Conflict($"ПРРО «{register.Label}» вимкнено.");

        var updated = await TryFiscalizeCertAsync(db, fiscalPos, audit, row, register, today, ct);
        return Results.Ok(ToDto(updated, orgTaxIds.GetValueOrDefault(updated.OrgId)));
    }

    private static async Task<IResult> CancelAsync(
        Guid id,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var today = PosEndpoints.KyivToday(time);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = await db.Database.SqlQuery<CertCancelLockRow>($"""
            SELECT id, code, nominal_amount, remaining_amount, status, cash_transaction_id, bank_transaction_id
            FROM accounting.gift_certificates
            WHERE id = {id}
            FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (locked is null) return Results.NotFound();
        if (locked.Status == "cancelled")
        {
            await tx.CommitAsync(ct);
            var existingRow = (await LoadByIdAsync(db, id, today, ct))!;
            var orgTaxIds0 = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
            return Results.Ok(ToDto(existingRow, orgTaxIds0.GetValueOrDefault(existingRow.OrgId)));
        }
        if (locked.RemainingAmount < locked.NominalAmount)
            return PosEndpoints.Conflict("Не можна анулювати сертифікат, який уже частково або повністю використано.");

        var txIds = new List<Guid>(2);
        if (locked.CashTransactionId is { } ctid) txIds.Add(ctid);
        if (locked.BankTransactionId is { } btid) txIds.Add(btid);

        if (txIds.Count > 0)
        {
            var txArray = txIds.ToArray();
            await db.Database.ExecuteSqlAsync($"""
                DELETE FROM accounting.money_transactions
                WHERE id = ANY({txArray})
                """, ct);
        }

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.gift_certificates
            SET status = 'cancelled',
                remaining_amount = 0,
                cash_transaction_id = NULL,
                bank_transaction_id = NULL
            WHERE id = {id}
            """, ct);

        audit.Record("pos.gift_certificate_cancelled", "GiftCertificate", id.ToString(), new
        {
            locked.Code,
            locked.NominalAmount,
            reversedTransactions = txIds.Count,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var updated = (await LoadByIdAsync(db, id, today, ct))!;
        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
        return Results.Ok(ToDto(updated, orgTaxIds.GetValueOrDefault(updated.OrgId)));
    }

    private static async Task<CertRawRow> TryFiscalizeCertAsync(
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        CertRawRow row,
        PosRegisterInfo register,
        DateOnly today,
        CancellationToken ct)
    {
        var payments = new List<PosReceiptPayment>(2);
        if (row.CashAmount > 0m) payments.Add(new PosReceiptPayment("CASH", row.CashAmount, "Готівка"));
        if (row.CardAmount > 0m) payments.Add(new PosReceiptPayment("CASHLESS", row.CardAmount, "Картка"));

        var req = new PosReceiptRequest(
            row.Id,
            $"Сертифікат {row.Code}",
            [new PosReceiptGood($"CERT-{row.Code}", $"Подарунковий сертифікат № {row.Code}", 1m, row.NominalAmount)],
            payments);

        try
        {
            var issued = await fiscalPos.IssuePosReceiptAsync(register.Id, req, ct);
            var dto = new PosFiscalReceiptDto(
                issued.ProviderReceiptId,
                issued.FiscalCode,
                issued.ReceiptUrl,
                register.Label,
                register.FiscalNumber,
                issued.IsStub);
            var json = JsonSerializer.Serialize(dto, Json);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.gift_certificates
                SET fiscal_receipt = {json}::jsonb, fiscal_error = NULL
                WHERE id = {row.Id}
                """, ct);

            audit.Record("pos.gift_certificate_fiscalized", "GiftCertificate", row.Id.ToString(), new
            {
                register.Id,
                issued.ProviderReceiptId,
                issued.FiscalCode,
                issued.IsStub,
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (PosEndpoints.IsProviderFailure(ex, ct))
        {
            var msg = string.IsNullOrWhiteSpace(ex.Message)
                ? "Checkbox не відповів. Сертифікат збережено — повторіть чек."
                : ex.Message;
            try
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.gift_certificates
                    SET fiscal_error = {msg}
                    WHERE id = {row.Id}
                    """, ct);
            }
            catch
            {
                // Ignore diagnostic error.
            }
        }

        return (await LoadByIdAsync(db, row.Id, today, ct))!;
    }

    private static Task<CertRawRow?> LoadByIdAsync(PoliValkoDbContext db, Guid id, DateOnly today, CancellationToken ct) =>
        db.Database.SqlQuery<CertRawRow>($"""
            SELECT
                c.id, c.code, c.nominal_amount, c.remaining_amount,
                CASE WHEN c.status = 'active' AND c.expires_on IS NOT NULL AND c.expires_on < {today} THEN 'expired' ELSE c.status END AS status,
                c.org_id, o.title AS organization,
                c.store_id, s.title AS store,
                c.register_id, c.buyer_partner_id, c.buyer_name, c.buyer_phone,
                c.recipient_name, c.recipient_phone, c.note,
                c.cash_amount, c.card_amount, c.issued_day, c.expires_on,
                c.created_at, c.created_by, c.issue_fiscal_receipt,
                c.fiscal_receipt::text AS fiscal_receipt, c.fiscal_error
            FROM accounting.gift_certificates c
            JOIN accounting.references o ON o.id = c.org_id
            JOIN accounting.references s ON s.id = c.store_id
            WHERE c.id = {id}
            """).SingleOrDefaultAsync(ct);

    private static string GenerateCode(DateOnly today)
    {
        const string alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        Span<char> chars = stackalloc char[6];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        }
        return $"PV-{today:yyMM}-{new string(chars)}";
    }

    private static PosGiftCertificateDto ToDto(CertRawRow row, string? orgTaxId)
    {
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

        return new PosGiftCertificateDto(
            row.Id,
            row.Code,
            row.NominalAmount,
            row.RemainingAmount,
            row.Status,
            row.OrgId,
            row.Organization,
            orgTaxId,
            row.StoreId,
            row.Store,
            row.RegisterId,
            row.BuyerPartnerId,
            row.BuyerName,
            row.BuyerPhone,
            row.RecipientName,
            row.RecipientPhone,
            row.Note,
            row.CashAmount,
            row.CardAmount,
            row.IssuedDay,
            row.ExpiresOn,
            row.CreatedAt,
            row.CreatedBy,
            row.IssueFiscalReceipt,
            fiscal,
            row.FiscalError);
    }
}
