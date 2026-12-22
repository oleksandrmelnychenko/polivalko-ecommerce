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

public sealed record PosCashOperationDto(
    Guid Id,
    Guid? ShiftId,
    Guid? RegisterId,
    Guid OrgId,
    string Organization,
    Guid StoreId,
    string Store,
    Guid CashAccountId,
    string CashAccountTitle,
    Guid? CounterpartyAccountId,
    string? CounterpartyAccountTitle,
    string Kind,
    decimal Amount,
    string Reason,
    DateOnly Day,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    string? FiscalReceiptId,
    string? FiscalCode,
    string? FiscalUrl,
    string? FiscalError,
    string SourceAccount = "polivalko-native");

public sealed record PosXReportDto(
    Guid? ShiftId,
    string ScopeLabel,
    DateTimeOffset GeneratedAt,
    DateTimeOffset? PeriodFrom,
    DateTimeOffset? PeriodTo,
    Guid OrgId,
    string Organization,
    string? OrganizationTaxId,
    Guid? StoreId,
    string? Store,
    Guid? RegisterId,
    string? RegisterLabel,
    decimal OpeningCash,
    int SalesCount,
    decimal SalesGross,
    decimal DiscountsTotal,
    decimal SalesTotal,
    decimal SalesCash,
    decimal SalesCard,
    decimal SalesDebt,
    decimal SalesCertificate,
    int ReturnsCount,
    decimal ReturnsTotal,
    decimal ReturnsCash,
    decimal ReturnsCard,
    int DebtRepaymentsCount,
    decimal DebtRepaymentsTotal,
    decimal DebtRepaymentsCash,
    decimal DebtRepaymentsCard,
    int CertificateSalesCount,
    decimal CertificateSalesTotal,
    decimal CertificateSalesCash,
    decimal CertificateSalesCard,
    int CashInCount,
    decimal CashInTotal,
    int CashOutCount,
    decimal CashOutTotal,
    decimal NetCashReceipts,
    decimal NetCardReceipts,
    decimal ExpectedCashInDrawer,
    List<PosCashOperationDto> CashOperations,
    string? CheckboxReportText = null,
    long? CheckboxReportSerial = null,
    string? CheckboxReportError = null,
    bool CashMovementOnly = false,
    bool OpeningCashUnknown = false,
    List<PosCashOperationDto>? ImportedDebtRepayments = null);

public sealed record PosShiftHistoryPageDto(List<PosStoreShiftDto> Items, int Total, int Page, int PageSize);

public sealed record PosStoreShiftDto(
    Guid Id,
    Guid? RegisterId,
    string? RegisterLabel,
    Guid OrgId,
    string Organization,
    Guid StoreId,
    string Store,
    Guid? CashAccountId,
    Guid? BankAccountId,
    string Status,
    DateTimeOffset OpenedAt,
    string OpenedBy,
    decimal? OpeningCash,
    string? OpeningNote,
    DateTimeOffset? ClosedAt,
    string? ClosedBy,
    decimal? ExpectedClosingCash,
    decimal? ClosingCash,
    decimal? CashDifference,
    string? ClosingNote,
    Guid? CheckboxShiftId,
    PosXReportDto? ClosingReport);

public sealed record PosCounterpartyAccountDto(
    Guid Id,
    string Title,
    string Kind);

public sealed record PosStoreShiftStateDto(
    Guid OrgId,
    PosStoreShiftDto? CurrentShift,
    PosXReportDto? LiveReport,
    decimal? SuggestedOpeningCash,
    decimal? CashAccountCurrentBalance,
    List<PosStoreShiftDto> RecentClosedShifts,
    List<PosCounterpartyAccountDto> OrgAccounts);

public sealed record OpenPosStoreShiftRequest(
    Guid Id,
    Guid OrgId,
    Guid StoreId,
    Guid? RegisterId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal OpeningCash,
    string? OpeningNote = null,
    bool OpenCheckboxShift = true,
    bool ServiceDepositInCheckbox = false);

public sealed record ClosePosStoreShiftRequest(
    Guid ShiftId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal ClosingCash,
    string? ClosingNote = null,
    bool CloseCheckboxShift = true);

public sealed record CreatePosCashOperationRequest(
    Guid Id,
    Guid OrgId,
    Guid StoreId,
    Guid? RegisterId,
    string Kind,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount,
    string Reason,
    Guid? CashAccountId = null,
    Guid? CounterpartyAccountId = null,
    bool IssueFiscalReceipt = true);

public sealed record PosSalesSearchPageDto(
    List<PosRecentSaleDto> Items,
    int Total,
    int Page,
    int PageSize);

internal static class PosOperationsEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record ShiftRawRow(
        Guid Id,
        Guid? RegisterId,
        Guid OrgId,
        string Organization,
        Guid StoreId,
        string Store,
        Guid? CashAccountId,
        Guid? BankAccountId,
        string Status,
        DateTimeOffset OpenedAt,
        string OpenedBy,
        decimal OpeningCash,
        string? OpeningNote,
        DateTimeOffset? ClosedAt,
        string? ClosedBy,
        decimal? ExpectedClosingCash,
        decimal? ClosingCash,
        decimal? CashDifference,
        string? ClosingNote,
        Guid? CheckboxShiftId,
        string? ClosingSnapshot);

    private sealed record SalesAndReturnsAggRow(
        int SalesCount,
        decimal SalesGross,
        decimal SalesDiscounts,
        decimal SalesTotal,
        decimal SalesCash,
        decimal SalesCard,
        decimal SalesDebt,
        decimal SalesCertificate,
        int ReturnsCount,
        decimal ReturnsTotal,
        decimal ReturnsCash,
        decimal ReturnsCard,
        bool UncoveredCash);

    private sealed record SimpleMoneyAggRow(int Count, decimal Total, decimal Cash, decimal Card, bool UncoveredCash);

    private sealed record RefTitleRow(Guid Id, string Title);

    private sealed record SearchedPosDocRow(
        Guid DocumentId,
        string SourceAccount,
        string Number,
        DateOnly Day,
        DateTimeOffset OccurredAt,
        decimal Subtotal,
        decimal DiscountPercent,
        decimal DiscountAmount,
        decimal Total,
        decimal CashAmount,
        decimal CardAmount,
        decimal DebtAmount,
        decimal DebtOffsetAmount,
        string? GiftCertificateCode,
        decimal GiftCertificateAmount,
        Guid OrgId,
        string Organization,
        Guid StoreId,
        string StoreTitle,
        Guid PartnerId,
        string PartnerTitle,
        string? PartnerPhone,
        Guid? ShiftId,
        Guid? RegisterId,
        bool IssueFiscalReceipt,
        string? OrderNumber,
        string? Reason,
        Guid? ParentDocumentId,
        string? FiscalReceiptJson,
        string? FiscalError,
        int TotalCount)
    {
        public PosEndpoints.UnifiedPosDocRow ToDocRow() => new(
            DocumentId, SourceAccount, Number, Day, OccurredAt,
            Subtotal, DiscountPercent, DiscountAmount, Total,
            CashAmount, CardAmount, DebtAmount, DebtOffsetAmount,
            GiftCertificateCode, GiftCertificateAmount,
            OrgId, Organization, StoreId, StoreTitle, PartnerId, PartnerTitle, PartnerPhone,
            ShiftId, RegisterId, IssueFiscalReceipt, OrderNumber, Reason, ParentDocumentId,
            FiscalReceiptJson, FiscalError);
    }

    private sealed record CashOpRawRow(
        Guid Id,
        Guid? ShiftId,
        Guid? RegisterId,
        Guid OrgId,
        string Organization,
        Guid StoreId,
        string Store,
        Guid CashAccountId,
        string CashAccountTitle,
        Guid? CounterpartyAccountId,
        string? CounterpartyAccountTitle,
        string Kind,
        decimal Amount,
        string Reason,
        DateOnly Day,
        DateTimeOffset CreatedAt,
        string CreatedBy,
        string? FiscalReceiptId,
        string? FiscalCode,
        string? FiscalUrl,
        string? FiscalError,
        string SourceAccount);

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/store-shift", GetStoreShiftStateAsync)
            .WithName("ConsolePosGetStoreShift")
            .WithSummary("Поточна касова зміна із залишками, live X-звітом, історією останніх закритих змін та рахунками ФОПа.")
            .Produces<PosStoreShiftStateDto>();

        group.MapGet("/store-shift/history", GetShiftHistoryAsync)
            .RequireAuthorization(StaffPolicies.Admin)
            .WithName("ConsolePosShiftHistory")
            .WithSummary("Закриті касові зміни на складі за датою закриття та збережені підсумки.")
            .Produces<PosShiftHistoryPageDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/store-shift/open", OpenStoreShiftAsync)
            .WithName("ConsolePosOpenStoreShift")
            .WithSummary("Відкрити касову зміну із фіксацією початкового залишку готівки та опційним відкриттям зміни Checkbox.")
            .RequirePermission(PermissionKeys.AccountingPay, PermissionKeys.PosSales)
            .Produces<PosStoreShiftStateDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/store-shift/close", CloseStoreShiftAsync)
            .WithName("ConsolePosCloseStoreShift")
            .WithSummary("Закрити касову зміну із фіксацією фактичного залишку готівки, розбіжності та опційним Z-звітом Checkbox.")
            .RequirePermission(PermissionKeys.AccountingPay, PermissionKeys.PosSales)
            .Produces<PosStoreShiftDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/x-report", GetXReportAsync)
            .RequireAuthorization(StaffPolicies.Admin)
            .WithName("ConsolePosGetXReport")
            .WithSummary("Сформувати X-звіт по готівковому та безготівковому розрахунку для зведення каси (плюс опційний X-звіт Checkbox).")
            .Produces<PosXReportDto>();

        group.MapGet("/cash-operations", ListCashOperationsAsync)
            .RequireAuthorization(StaffPolicies.Admin)
            .WithName("ConsolePosListCashOperations")
            .WithSummary("Список службових внесень і вилучень готівки в касі.")
            .Produces<List<PosCashOperationDto>>();

        group.MapPost("/cash-operations", CreateCashOperationAsync)
            .WithName("ConsolePosCreateCashOperation")
            .WithSummary("Внесення готівки в касу або вилучення готівки з каси (з проведенням по обліку та службовим чеком Checkbox).")
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosCashOperationDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/cash-operations/{id:guid}/fiscalize", RetryCashOperationFiscalizeAsync)
            .WithName("ConsolePosRetryCashOperationFiscalize")
            .WithSummary("Повторити проведення службового чека Checkbox для внесення/вилучення готівки.")
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosCashOperationDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/sales", SearchSalesAsync)
            .WithName("ConsolePosSearchSales")
            .WithSummary("Повноцінний пошук по всіх чеках продажів (номер, дата, фіскальний код, клієнт/телефон, товар) для повернення й повторного друку.")
            .Produces<PosSalesSearchPageDto>();
    }

    internal static async Task<Guid?> FindOpenShiftIdAsync(
        PoliValkoDbContext db,
        Guid orgId,
        Guid? storeId,
        Guid? registerId,
        CancellationToken ct)
    {
        return await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value"
            FROM accounting.pos_shifts
            WHERE status = 'open'
              AND org_id = {orgId}
              AND ({storeId}::uuid IS NULL OR store_id = {storeId}::uuid)
              AND (
                  ({registerId}::uuid IS NOT NULL AND register_id = {registerId}::uuid)
                  OR ({registerId}::uuid IS NULL AND register_id IS NULL)
                  OR register_id IS NULL
              )
            ORDER BY (register_id IS NOT DISTINCT FROM {registerId}::uuid) DESC, opened_at DESC
            LIMIT 1
            """).SingleOrDefaultAsync(ct);
    }

    private static async Task<IResult> GetStoreShiftStateAsync(
        HttpContext http,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        TimeProvider time,
        Guid orgId,
        Guid storeId,
        Guid? registerId = null,
        CancellationToken ct = default)
    {
        if (orgId == Guid.Empty || storeId == Guid.Empty)
            return PosEndpoints.ValidationError("scope", "Оберіть організацію (ФОП) та склад.");

        var state = await BuildStoreShiftStateAsync(db, fiscalPos, time, http, orgId, storeId, registerId, ct);
        return Results.Ok(state);
    }

    private static async Task<IResult> OpenStoreShiftAsync(
        OpenPosStoreShiftRequest req,
        HttpContext http,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (req.Id == Guid.Empty)
            return PosEndpoints.ValidationError("id", "Некоректний ідентифікатор зміни.");
        if (req.OrgId == Guid.Empty)
            return PosEndpoints.ValidationError("orgId", "Оберіть організацію (ФОП).");
        if (req.StoreId == Guid.Empty)
            return PosEndpoints.ValidationError("storeId", "Оберіть склад.");
        if (req.ServiceDepositInCheckbox && !await http.HasStaffPermissionAsync(PermissionKeys.AccountingPay, ct))
            return Results.Forbid();
        if (req.OpeningCash < 0m || decimal.Round(req.OpeningCash, 2) != req.OpeningCash)
            return PosEndpoints.ValidationError("openingCash", "Початковий залишок готівки має бути невід’ємним, до копійки.");
        var note = string.IsNullOrWhiteSpace(req.OpeningNote) ? null : req.OpeningNote.Trim();
        if (note is { Length: > 500 })
            return PosEndpoints.ValidationError("openingNote", "Коментар має бути до 500 символів.");

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var register = req.RegisterId is { } rid && rid != Guid.Empty
            ? registers.SingleOrDefault(r => r.Id == rid)
            : null;
        if (req.RegisterId is { } checkRid && checkRid != Guid.Empty && register is null)
            return PosEndpoints.ValidationError("registerId", "Обраний ПРРО не знайдено.");
        if (register is { OrgId: { } shiftRegOrg } && shiftRegOrg != req.OrgId)
            return PosEndpoints.ValidationError("registerId", "Обраний ПРРО належить іншому ФОПу.");

        Guid? checkboxShiftId = null;
        if (req.OpenCheckboxShift && register is { Enabled: true })
        {
            try
            {
                var cbStatus = await fiscalPos.OpenShiftAsync(register.Id, ct);
                checkboxShiftId = cbStatus.ShiftId;
                if (req.ServiceDepositInCheckbox && req.OpeningCash > 0m)
                {
                    await fiscalPos.IssueServiceReceiptAsync(register.Id, Guid.CreateVersion7(), req.OpeningCash, ct);
                }
            }
            catch (Exception ex) when (PosEndpoints.IsProviderFailure(ex, ct))
            {
                return PosEndpoints.ProviderError("Не вдалося відкрити зміну в Checkbox", ex.Message);
            }
        }

        var now = time.GetUtcNow();
        var today = PosEndpoints.KyivToday(time);
        var staffName = http.User.StaffName();

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var existingOpen = await db.Database.SqlQuery<Guid?>($"""
                SELECT id AS "Value"
                FROM accounting.pos_shifts
                WHERE status = 'open'
                  AND org_id = {req.OrgId}
                  AND store_id = {req.StoreId}
                  AND coalesce(register_id, '00000000-0000-0000-0000-000000000000'::uuid) = coalesce({register?.Id}::uuid, '00000000-0000-0000-0000-000000000000'::uuid)
                FOR UPDATE
                """).SingleOrDefaultAsync(ct);

            if (existingOpen is { } openId)
            {
                if (openId == req.Id)
                {
                    await tx.CommitAsync(ct);
                    return Results.Ok(await BuildStoreShiftStateAsync(db, fiscalPos, time, http, req.OrgId, req.StoreId, register?.Id, ct));
                }

                return PosEndpoints.Conflict("Касову зміну для цієї каси вже відкрито. Спочатку закрийте поточну зміну.");
            }

            var cashAcc = await PosEndpoints.ResolveMoneyAccountAsync(db, req.OrgId, "cash", null, today, ct);
            var bankAcc = await PosEndpoints.ResolveMoneyAccountAsync(db, req.OrgId, "bank", null, today, ct);

            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.pos_shifts(
                    id, register_id, org_id, store_id, cash_account_id, bank_account_id,
                    status, opened_at, opened_by, opening_cash, opening_note, checkbox_shift_id)
                VALUES (
                    {req.Id}, {register?.Id}, {req.OrgId}, {req.StoreId}, {cashAcc?.Id}, {bankAcc?.Id},
                    'open', {now}, {staffName}, {req.OpeningCash}, {note}, {checkboxShiftId})
                """, ct);

            audit.Record("pos.store_shift_opened", "PosShift", req.Id.ToString(), new
            {
                req.OrgId,
                req.StoreId,
                registerId = register?.Id,
                req.OpeningCash,
                checkboxShiftId,
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        return Results.Ok(await BuildStoreShiftStateAsync(db, fiscalPos, time, http, req.OrgId, req.StoreId, register?.Id, ct));
    }

    private static async Task<IResult> CloseStoreShiftAsync(
        ClosePosStoreShiftRequest req,
        HttpContext http,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (req.ShiftId == Guid.Empty)
            return PosEndpoints.ValidationError("shiftId", "Некоректний ідентифікатор зміни.");
        if (req.ClosingCash < 0m || decimal.Round(req.ClosingCash, 2) != req.ClosingCash)
            return PosEndpoints.ValidationError("closingCash", "Фактичний залишок готівки має бути невід’ємним, до копійки.");
        var note = string.IsNullOrWhiteSpace(req.ClosingNote) ? null : req.ClosingNote.Trim();
        if (note is { Length: > 500 })
            return PosEndpoints.ValidationError("closingNote", "Коментар має бути до 500 символів.");

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var registersById = registers.ToDictionary(r => r.Id);

        var showReport = await http.IsStaffAdminAsync(ct);
        var raw = await LoadShiftByIdAsync(db, req.ShiftId, forUpdate: false, ct);
        if (raw is null) return Results.NotFound();
        if (raw.Status == "closed")
            return Results.Ok(ToShiftDto(raw, registersById, showReport));

        if (req.CloseCheckboxShift && raw.RegisterId is { } rid && registersById.TryGetValue(rid, out var reg) && reg.Enabled)
        {
            try
            {
                await fiscalPos.CloseShiftAsync(reg.Id, ct);
            }
            catch (Exception ex) when (PosEndpoints.IsProviderFailure(ex, ct))
            {
                return PosEndpoints.ProviderError("Не вдалося закрити зміну Checkbox (Z-звіт)", ex.Message);
            }
        }

        var now = time.GetUtcNow();
        var staffName = http.User.StaffName();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = await LoadShiftByIdAsync(db, req.ShiftId, forUpdate: true, ct);
        if (locked is null) return Results.NotFound();
        if (locked.Status == "closed")
        {
            await tx.CommitAsync(ct);
            return Results.Ok(ToShiftDto(locked, registersById, showReport));
        }

        var report = await BuildXReportAsync(
            db, fiscalPos, time, locked.OrgId, locked.StoreId, locked.RegisterId,
            locked, day: null, includeCheckbox: false, ct, registers);
        var expected = report.ExpectedCashInDrawer;
        var diff = decimal.Round(req.ClosingCash - expected, 2, MidpointRounding.AwayFromZero);
        var closingReport = report with { PeriodTo = now, ScopeLabel = $"Z-звіт закриття зміни ({PosEndpoints.ToKyivTime(locked.OpenedAt):dd.MM.yyyy HH:mm})" };
        var snapshotJson = JsonSerializer.Serialize(closingReport, Json);

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.pos_shifts
            SET status = 'closed',
                closed_at = {now},
                closed_by = {staffName},
                expected_closing_cash = {expected},
                closing_cash = {req.ClosingCash},
                cash_difference = {diff},
                closing_note = {note},
                closing_snapshot = {snapshotJson}::jsonb
            WHERE id = {req.ShiftId}
            """, ct);

        audit.Record("pos.store_shift_closed", "PosShift", req.ShiftId.ToString(), new
        {
            locked.OrgId,
            locked.StoreId,
            locked.RegisterId,
            locked.OpeningCash,
            expectedClosingCash = expected,
            closingCash = req.ClosingCash,
            cashDifference = diff,
            salesTotal = report.SalesTotal,
            returnsTotal = report.ReturnsTotal,
            debtRepaymentsTotal = report.DebtRepaymentsTotal,
            certificateSalesTotal = report.CertificateSalesTotal,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var closed = await LoadShiftByIdAsync(db, req.ShiftId, forUpdate: false, ct);
        return Results.Ok(ToShiftDto(closed!, registersById, showReport));
    }

    private static DateTimeOffset KyivMidnight(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));

    private static async Task<IResult> GetShiftHistoryAsync(
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        Guid storeId,
        Guid? orgId = null,
        DateOnly? from = null,
        DateOnly? to = null,
        string? cashier = null,
        bool differencesOnly = false,
        int page = 1,
        CancellationToken ct = default)
    {
        const int pageSize = 15;
        if (storeId == Guid.Empty)
            return PosEndpoints.ValidationError("storeId", "Оберіть склад.");
        if (from > to || to == DateOnly.MaxValue)
            return PosEndpoints.ValidationError("to", "Перевірте період закриття.");
        if (page < 1 || page > int.MaxValue / pageSize)
            return PosEndpoints.ValidationError("page", "Перевірте номер сторінки.");

        DateTimeOffset? since = from.HasValue ? KyivMidnight(from.Value) : null;
        DateTimeOffset? until = to.HasValue ? KyivMidnight(to.Value.AddDays(1)) : null;
        var term = cashier?.Trim() ?? "";
        // Use the closing snapshot, never today's recomputed balances or a fiscal action.
        var shifts = db.Database.SqlQuery<ShiftRawRow>($"""
            SELECT s.id, s.register_id, s.org_id, o.title AS organization,
                s.store_id, st.title AS store, s.cash_account_id, s.bank_account_id,
                s.status, s.opened_at, s.opened_by, s.opening_cash, s.opening_note,
                s.closed_at, s.closed_by, s.expected_closing_cash, s.closing_cash,
                s.cash_difference, s.closing_note, s.checkbox_shift_id,
                s.closing_snapshot::text AS closing_snapshot
            FROM accounting.pos_shifts s
            JOIN accounting.references o ON o.id = s.org_id
            JOIN accounting.references st ON st.id = s.store_id
            WHERE s.status = 'closed' AND s.store_id = {storeId}
              AND ({orgId}::uuid IS NULL OR s.org_id = {orgId})
              AND ({since}::timestamptz IS NULL OR s.closed_at >= {since})
              AND ({until}::timestamptz IS NULL OR s.closed_at < {until})
              AND (NOT {differencesOnly} OR s.cash_difference <> 0)
              AND ({term} = '' OR strpos(lower(s.opened_by), lower({term})) > 0
                   OR strpos(lower(s.closed_by), lower({term})) > 0)
            """);
        var total = await shifts.CountAsync(ct);
        var rows = await shifts.OrderByDescending(s => s.ClosedAt ?? s.OpenedAt).ThenByDescending(s => s.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var registers = (await fiscalPos.ListPosRegistersAsync(ct)).ToDictionary(r => r.Id);
        return Results.Ok(new PosShiftHistoryPageDto(
            rows.Select(row => ToShiftDto(row, registers, showReport: true)).ToList(), total, page, pageSize));
    }

    private static async Task<IResult> GetXReportAsync(
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        TimeProvider time,
        Guid orgId,
        Guid? storeId = null,
        Guid? registerId = null,
        DateOnly? day = null,
        bool includeCheckbox = false,
        Guid[]? orgIds = null,
        CancellationToken ct = default)
    {
        if (orgId == Guid.Empty)
            return PosEndpoints.ValidationError("orgId", "Оберіть організацію (ФОП).");

        var combined = orgIds is { Length: > 0 };
        if (combined && (includeCheckbox || registerId is not null || orgIds!.Contains(Guid.Empty)))
            return PosEndpoints.ValidationError("orgIds", "Для зведеного звіту оберіть організації без окремої каси та фіскального звіту.");

        ShiftRawRow? openShift = null;
        if (!combined && day is null)
        {
            openShift = await FindOpenShiftRawAsync(db, orgId, storeId, registerId, ct);
        }

        var report = await BuildXReportAsync(db, fiscalPos, time, orgId, storeId, registerId, openShift, day, includeCheckbox, ct,
            combinedOrgIds: combined ? orgIds!.Append(orgId).Distinct().ToArray() : null);
        return Results.Ok(report);
    }

    private static async Task<IResult> ListCashOperationsAsync(
        PoliValkoDbContext db,
        TimeProvider time,
        Guid? shiftId = null,
        Guid? orgId = null,
        int limit = 30,
        CancellationToken ct = default)
    {
        var take = Math.Clamp(limit, 1, 100);
        ShiftRawRow? shift = shiftId is { } sid && sid != Guid.Empty
            ? await LoadShiftByIdAsync(db, sid, forUpdate: false, ct)
            : null;
        var hasShift = shift is not null;
        var shiftOrgId = shift?.OrgId;
        var shiftStoreId = shift?.StoreId;
        var shiftOpenedAt = shift?.OpenedAt;
        var shiftWindowEnd = shift?.ClosedAt ?? time.GetUtcNow();
        var shiftDayFloor = shift is not null
            ? DateOnly.FromDateTime(shift.OpenedAt.UtcDateTime).AddDays(-1)
            : (DateOnly?)null;
        var shiftDayCeiling = shift is not null
            ? DateOnly.FromDateTime(shiftWindowEnd.UtcDateTime).AddDays(1)
            : (DateOnly?)null;

        var rows = await db.Database.SqlQuery<CashOpRawRow>($"""
            SELECT
                id, shift_id, register_id,
                coalesce(org_id, '00000000-0000-0000-0000-000000000000'::uuid) AS org_id,
                organization,
                coalesce(store_id, '00000000-0000-0000-0000-000000000000'::uuid) AS store_id,
                store,
                cash_account_id, cash_account_title,
                counterparty_account_id, counterparty_account_title,
                kind, amount, reason, day, created_at, created_by,
                fiscal_receipt_id, fiscal_code, fiscal_url, fiscal_error,
                source_account
            FROM accounting.pos_cash_ledger
            WHERE (
                  {shiftId}::uuid IS NULL
                  OR shift_id = {shiftId}::uuid
                  OR ({hasShift} AND shift_id IS NULL
                      AND org_id = {shiftOrgId}::uuid
                      AND ({shiftStoreId}::uuid IS NULL OR store_id IS NULL OR store_id = {shiftStoreId}::uuid)
                      AND day >= {shiftDayFloor}::date AND day <= {shiftDayCeiling}::date
                      AND created_at >= {shiftOpenedAt}::timestamptz
                      AND created_at <= {shiftWindowEnd}::timestamptz)
              )
              AND ({orgId}::uuid IS NULL OR org_id = {orgId}::uuid)
            ORDER BY created_at DESC, id DESC
            LIMIT {take}
            """).ToListAsync(ct);

        return Results.Ok(rows.Select(ToCashOpDto).ToList());
    }

    private static async Task<IResult> CreateCashOperationAsync(
        CreatePosCashOperationRequest req,
        HttpContext http,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (req.Id == Guid.Empty)
            return PosEndpoints.ValidationError("id", "Некоректний ідентифікатор операції.");
        if (req.OrgId == Guid.Empty)
            return PosEndpoints.ValidationError("orgId", "Оберіть організацію (ФОП).");
        if (req.StoreId == Guid.Empty)
            return PosEndpoints.ValidationError("storeId", "Оберіть склад.");
        if (req.Kind is not ("cash_in" or "cash_out"))
            return PosEndpoints.ValidationError("kind", "Оберіть тип операції: внесення або вилучення готівки.");
        if (req.Amount <= 0m || decimal.Round(req.Amount, 2) != req.Amount)
            return PosEndpoints.ValidationError("amount", "Сума має бути більшою за 0, до копійки.");
        var reason = req.Reason?.Trim() ?? "";
        if (reason.Length is 0 or > 300)
            return PosEndpoints.ValidationError("reason", "Вкажіть підставу або коментар (до 300 символів).");

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        PosRegisterInfo? register = null;
        if (req.RegisterId is { } rid && rid != Guid.Empty)
        {
            register = registers.SingleOrDefault(r => r.Id == rid);
            if (register is null)
                return PosEndpoints.ValidationError("registerId", "Обраний ПРРО не знайдено.");
            if (register.OrgId is { } cashRegOrg && cashRegOrg != req.OrgId)
                return PosEndpoints.ValidationError("registerId", "Обраний ПРРО належить іншому ФОПу.");
            if (req.IssueFiscalReceipt && !register.Enabled)
                return PosEndpoints.ValidationError("registerId", $"ПРРО «{register.Label}» вимкнено.");
        }
        else if (req.IssueFiscalReceipt)
        {
            register = PosEndpoints.ResolvePosFallbackRegister(registers, req.OrgId);
        }

        var now = time.GetUtcNow();
        var today = PosEndpoints.KyivToday(time);
        var staffName = http.User.StaffName();
        var isCashIn = req.Kind == "cash_in";

        CashOpRawRow committedRow;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var existing = await LoadCashOpAsync(db, req.Id, ct);
            if (existing is not null)
            {
                if (existing.Kind != req.Kind || existing.Amount != req.Amount || existing.OrgId != req.OrgId)
                    return PosEndpoints.Conflict("Операцію з цим ідентифікатором уже проведено з іншими реквізитами.");
                await tx.CommitAsync(ct);
                return Results.Ok(ToCashOpDto(existing));
            }

            var cashAccount = await PosEndpoints.ResolveMoneyAccountAsync(db, req.OrgId, "cash", req.CashAccountId, today, ct);
            if (cashAccount is null)
                return PosEndpoints.Conflict($"В організації не знайдено активної готівкової каси на дату {today:dd.MM.yyyy}.");

            AccountLockInfo? counterparty = null;
            if (req.CounterpartyAccountId is { } cpId && cpId != Guid.Empty)
            {
                if (cpId == cashAccount.Id)
                    return PosEndpoints.ValidationError("counterpartyAccountId", "Оберіть інший рахунок/касу для переміщення.");
                counterparty = await MoneyAccounts.LoadAccountAsync(db, cpId, forUpdate: true, ct);
                if (counterparty is null || counterparty.IsArchived || counterparty.OrgId != req.OrgId || counterparty.OpeningDay > today)
                    return PosEndpoints.Conflict("Обраний кореспондуючий рахунок недоступний для цієї організації.");
            }

            var shiftId = await FindOpenShiftIdAsync(db, req.OrgId, req.StoreId, register?.Id, ct);
            var txId = Guid.CreateVersion7(now);
            var reference = (isCashIn ? $"ВНЕСЕННЯ: {reason}" : $"ВИЛУЧЕННЯ: {reason}");
            if (reference.Length > 150) reference = reference[..150];

            if (counterparty is not null)
            {
                var transferPairId = Guid.CreateVersion7(now);
                await SettlementOperationKeys.ReserveAsync(db, "transfer", transferPairId, ct);
                var otherTxId = Guid.CreateVersion7(now);
                var fromAcc = isCashIn ? counterparty : cashAccount;
                var toAcc = isCashIn ? cashAccount : counterparty;
                var outNote = $"На: {toAcc.Title} · {reason}";
                var inNote = $"З: {fromAcc.Title} · {reason}";
                if (outNote.Length > 300) outNote = outNote[..300];
                if (inNote.Length > 300) inNote = inNote[..300];

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, note, transfer_pair_id, created_by, transfer_memo)
                    VALUES
                        ({(isCashIn ? otherTxId : txId)}, {fromAcc.Id}, {today}, 'transfer_out', {-req.Amount}, 'Переказ / інкасація (каса)', {reference}, {outNote}, {transferPairId}, {staffName}, {reason}),
                        ({(isCashIn ? txId : otherTxId)}, {toAcc.Id}, {today}, 'transfer_in', {req.Amount}, 'Переказ / інкасація (каса)', {reference}, {inNote}, {transferPairId}, {staffName}, {reason})
                    """, ct);
            }
            else
            {
                var txKind = isCashIn ? "income" : "expense";
                var signedAmt = isCashIn ? req.Amount : -req.Amount;
                var category = isCashIn ? "Службове внесення (каса)" : "Вилучення готівки (каса)";
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, note, created_by)
                    VALUES ({txId}, {cashAccount.Id}, {today}, {txKind}, {signedAmt}, {category}, {reference}, {reason}, {staffName})
                    """, ct);
            }

            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.pos_cash_operations(
                    id, shift_id, register_id, org_id, store_id, cash_account_id, counterparty_account_id,
                    kind, amount, reason, day, created_at, created_by, money_transaction_id)
                VALUES (
                    {req.Id}, {shiftId}, {register?.Id}, {req.OrgId}, {req.StoreId}, {cashAccount.Id}, {counterparty?.Id},
                    {req.Kind}, {req.Amount}, {reason}, {today}, {now}, {staffName}, {txId})
                """, ct);

            audit.Record(isCashIn ? "pos.cash_deposited" : "pos.cash_withdrawn", "PosCashOperation", req.Id.ToString(), new
            {
                req.OrgId,
                req.StoreId,
                shiftId,
                req.Amount,
                reason,
                counterpartyAccountId = counterparty?.Id,
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            committedRow = (await LoadCashOpAsync(db, req.Id, ct))!;
        }

        if (!req.IssueFiscalReceipt || register is null)
        {
            return Results.Ok(ToCashOpDto(committedRow));
        }

        var updated = await TryFiscalizeCashOpAsync(db, fiscalPos, audit, committedRow, register, ct);
        return Results.Ok(ToCashOpDto(updated));
    }

    private static async Task<IResult> RetryCashOperationFiscalizeAsync(
        Guid id,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        CancellationToken ct)
    {
        var row = await LoadCashOpAsync(db, id, ct);
        if (row is null) return Results.NotFound();
        if (!string.IsNullOrWhiteSpace(row.FiscalCode))
            return Results.Ok(ToCashOpDto(row));

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var register = row.RegisterId is { } rid
            ? registers.SingleOrDefault(r => r.Id == rid)
            : PosEndpoints.ResolvePosFallbackRegister(registers, row.OrgId);
        if (register is null)
            return PosEndpoints.Conflict("ПРРО для службового чека не знайдено.");
        if (register.OrgId is { } retryRegOrg && retryRegOrg != row.OrgId)
            return PosEndpoints.Conflict("Прив’язаний ПРРО належить іншому ФОПу.");
        if (!register.Enabled)
            return PosEndpoints.Conflict($"ПРРО «{register.Label}» вимкнено.");

        var updated = await TryFiscalizeCashOpAsync(db, fiscalPos, audit, row, register, ct);
        return Results.Ok(ToCashOpDto(updated));
    }

    private static async Task<IResult> SearchSalesAsync(
        PoliValkoDbContext db,
        HttpContext http,
        string? q = null,
        DateOnly? from = null,
        DateOnly? to = null,
        string? filter = "all",
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default)
    {
        if (q is { Length: > 160 })
            return PosEndpoints.ValidationError("q", "Запит задовгий.");

        if (!await http.IsStaffAdminAsync(ct))
        {
            // Staff can retrieve one receipt for a return or reprint, never a sales history.
            var receipt = q?.Trim();
            if (string.IsNullOrEmpty(receipt) || from.HasValue || to.HasValue ||
                filter is not (null or "all") || page != 1)
                return Results.Ok(new PosSalesSearchPageDto([], 0, 1, 1));

            var matches = await db.Database.SqlQuery<Guid>($"""
                SELECT v.document_id AS "Value"
                FROM accounting.pos_sales_view v
                WHERE v.channel = 'pos' AND v.doc_kind = 'sale'
                  AND (lower(v.number) = lower({receipt}) OR v.fiscal_code = {receipt})
                LIMIT 2
                """).ToListAsync(ct);

            if (matches.Count != 1)
                return Results.Ok(new PosSalesSearchPageDto([], 0, 1, 1));

            var receiptItems = await PosEndpoints.LoadSalesByIdsAsync(
                db, matches, await PosEndpoints.LoadOrgTaxIdsAsync(db, ct), ct);
            return Results.Ok(new PosSalesSearchPageDto(receiptItems, receiptItems.Count, 1, 1));
        }

        var normalizedPage = Math.Clamp(page, 1, 10_000);
        var normalizedSize = Math.Clamp(pageSize, 1, 100);
        var offset = (normalizedPage - 1) * normalizedSize;
        var normalizedFilter = (filter ?? "all").Trim().ToLowerInvariant() switch
        {
            "cash" or "card" or "debt" or "certificate" or "returned" or "fiscal" or "non_fiscal" or "no_fiscal" => (filter ?? "all").Trim().ToLowerInvariant(),
            _ => "all",
        };
        var term = q?.Trim() ?? "";
        var rawDigits = new string(term.Where(char.IsDigit).ToArray());
        var hasQuery = term.Length > 0;
        var hasDigits = rawDigits.Length >= 3;
        var textPattern = hasQuery ? $"%{term}%" : "";
        var digitsPattern = hasDigits ? $"%{rawDigits}%" : "";

        Task<List<SearchedPosDocRow>> QuerySalesPageAsync(int take, int skip) =>
            db.Database.SqlQuery<SearchedPosDocRow>($"""
                SELECT
                    v.document_id, v.source_account, v.number, v.day, v.occurred_at,
                    v.subtotal, v.discount_percent, v.discount_amount, v.total,
                    v.cash_amount, v.card_amount, v.debt_amount, v.debt_offset_amount,
                    v.gift_certificate_code, v.gift_certificate_amount,
                    coalesce(v.org_id, '00000000-0000-0000-0000-000000000000'::uuid) AS org_id,
                    v.organization,
                    coalesce(v.store_id, '00000000-0000-0000-0000-000000000000'::uuid) AS store_id,
                    v.store_title,
                    coalesce(v.partner_id, '00000000-0000-0000-0000-000000000000'::uuid) AS partner_id,
                    v.partner_title, v.partner_phone,
                    v.shift_id, v.register_id, v.issue_fiscal_receipt, v.order_number,
                    v.reason, v.parent_document_id, v.fiscal_receipt_json, v.fiscal_error,
                    count(*) OVER()::int AS total_count
                FROM accounting.pos_sales_view v
                WHERE v.channel = 'pos'
                  AND v.doc_kind = 'sale'
                  AND ({from}::date IS NULL OR v.day >= {from}::date)
                  AND (({to}::date IS NOT NULL AND v.day <= {to}::date)
                       OR ({to}::date IS NULL AND v.day <= ((now() AT TIME ZONE 'Europe/Kyiv')::date + 1)))
                  AND (
                      {normalizedFilter} = 'all'
                      OR ({normalizedFilter} = 'cash' AND v.cash_amount > 0)
                      OR ({normalizedFilter} = 'card' AND v.card_amount > 0)
                      OR ({normalizedFilter} = 'debt' AND v.debt_amount > 0)
                      OR ({normalizedFilter} = 'certificate' AND v.gift_certificate_amount > 0)
                      OR ({normalizedFilter} = 'returned' AND EXISTS (
                          SELECT 1 FROM accounting.sales_ledger r
                          WHERE r.parent_document_id = v.document_id
                            AND r.doc_kind = 'return'
                      ))
                      OR ({normalizedFilter} = 'fiscal'
                          AND v.fiscal_code IS NOT NULL)
                      OR ({normalizedFilter} = 'non_fiscal'
                          AND v.source_account = 'polivalko-native'
                          AND v.fiscal_code IS NULL)
                      OR ({normalizedFilter} = 'no_fiscal'
                          AND v.source_account = 'polivalko-native'
                          AND v.fiscal_code IS NULL
                          AND (v.issue_fiscal_receipt OR v.fiscal_error IS NOT NULL))
                  )
                  AND (
                      NOT {hasQuery}
                      OR v.number ILIKE {textPattern}
                      OR v.source_id ILIKE {textPattern}
                      OR v.partner_title ILIKE {textPattern}
                      OR v.organization ILIKE {textPattern}
                      OR coalesce(v.partner_phone, '') ILIKE {textPattern}
                      OR ({hasDigits} AND v.partner_phone_digits IS NOT NULL AND v.partner_phone_digits LIKE {digitsPattern})
                      OR coalesce(v.order_number, '') ILIKE {textPattern}
                      OR coalesce(v.gift_certificate_code, '') ILIKE {textPattern}
                      OR coalesce(v.fiscal_code, '') ILIKE {textPattern}
                      OR v.products_search_text ILIKE {textPattern}
                  )
                ORDER BY v.occurred_at DESC, v.day DESC, v.document_id DESC
                LIMIT {take} OFFSET {skip}
                """).ToListAsync(ct);

        var pageRows = await QuerySalesPageAsync(normalizedSize, offset);
        int total;
        if (pageRows.Count > 0)
        {
            total = pageRows[0].TotalCount;
        }
        else if (normalizedPage > 1)
        {
            var probe = await QuerySalesPageAsync(1, 0);
            total = probe.Count > 0 ? probe[0].TotalCount : 0;
        }
        else
        {
            total = 0;
        }

        if (pageRows.Count == 0)
        {
            return Results.Ok(new PosSalesSearchPageDto([], total, normalizedPage, normalizedSize));
        }

        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
        var items = await PosEndpoints.HydrateRecentSalesAsync(
            db,
            pageRows.Select(r => r.ToDocRow()).ToList(),
            orgTaxIds,
            ct);
        return Results.Ok(new PosSalesSearchPageDto(items, total, normalizedPage, normalizedSize));
    }

    private static async Task<CashOpRawRow> TryFiscalizeCashOpAsync(
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        CashOpRawRow row,
        PosRegisterInfo register,
        CancellationToken ct)
    {
        var signed = row.Kind == "cash_in" ? row.Amount : -row.Amount;
        try
        {
            var issued = await fiscalPos.IssueServiceReceiptAsync(register.Id, row.Id, signed, ct);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.pos_cash_operations
                SET fiscal_receipt_id = {issued.ProviderReceiptId},
                    fiscal_code = {issued.FiscalCode},
                    fiscal_url = {issued.ReceiptUrl},
                    fiscal_error = NULL
                WHERE id = {row.Id}
                """, ct);

            audit.Record("pos.cash_op_fiscalized", "PosCashOperation", row.Id.ToString(), new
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
            var message = string.IsNullOrWhiteSpace(ex.Message)
                ? "Checkbox не відповів. Операцію в обліку збережено — повторіть службовий чек."
                : ex.Message;
            try
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.pos_cash_operations
                    SET fiscal_error = {message}
                    WHERE id = {row.Id}
                    """, ct);
            }
            catch
            {
                // Keep operational error.
            }
        }

        return (await LoadCashOpAsync(db, row.Id, ct))!;
    }

    private static async Task<PosStoreShiftStateDto> BuildStoreShiftStateAsync(
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        TimeProvider time,
        HttpContext http,
        Guid orgId,
        Guid storeId,
        Guid? registerId,
        CancellationToken ct)
    {
        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var registersById = registers.ToDictionary(r => r.Id);

        var openShift = await FindOpenShiftRawAsync(db, orgId, storeId, registerId, ct);
        var showReport = await http.IsStaffAdminAsync(ct);
        var canChooseAccounts = await http.HasStaffPermissionAsync(PermissionKeys.AccountingPay, ct);
        var orgAccounts = canChooseAccounts ? await db.Database.SqlQuery<PosCounterpartyAccountDto>($"""
            SELECT id, title, kind
            FROM accounting.money_accounts
            WHERE org_id = {orgId} AND NOT is_archived
            ORDER BY kind, title, id
            """).ToListAsync(ct) : [];
        var current = openShift is not null ? ToShiftDto(openShift, registersById, showReport) : null;
        if (!showReport)
        {
            return new PosStoreShiftStateDto(orgId, current, null, null, null, [], orgAccounts);
        }

        var liveReport = await BuildXReportAsync(db, fiscalPos, time, orgId, storeId, registerId, openShift, day: null, includeCheckbox: false, ct, registers);
        var recentClosedRaw = await db.Database.SqlQuery<ShiftRawRow>($"""
            SELECT
                s.id, s.register_id, s.org_id, o.title AS organization,
                s.store_id, st.title AS store, s.cash_account_id, s.bank_account_id,
                s.status, s.opened_at, s.opened_by, s.opening_cash, s.opening_note,
                s.closed_at, s.closed_by, s.expected_closing_cash, s.closing_cash,
                s.cash_difference, s.closing_note, s.checkbox_shift_id,
                s.closing_snapshot::text AS closing_snapshot
            FROM accounting.pos_shifts s
            JOIN accounting.references o ON o.id = s.org_id
            JOIN accounting.references st ON st.id = s.store_id
            WHERE s.status = 'closed'
              AND s.org_id = {orgId}
              AND s.store_id = {storeId}
            ORDER BY s.closed_at DESC NULLS LAST, s.opened_at DESC
            LIMIT 10
            """).ToListAsync(ct);

        var cashBalance = await db.Database.SqlQuery<decimal?>($"""
            SELECT round(a.opening_balance + coalesce(sum(t.amount), 0), 2) AS "Value"
            FROM accounting.money_accounts a
            LEFT JOIN accounting.money_transactions t ON t.account_id = a.id
            WHERE a.org_id = {orgId} AND a.kind = 'cash' AND NOT a.is_archived
            GROUP BY a.id, a.opening_balance, a.title
            ORDER BY a.title, a.id
            LIMIT 1
            """).SingleOrDefaultAsync(ct);

        var suggestedOpening = recentClosedRaw.FirstOrDefault()?.ClosingCash
            ?? (cashBalance is { } cb && cb > 0m ? cb : 0m);

        return new PosStoreShiftStateDto(
            orgId,
            current,
            liveReport,
            suggestedOpening,
            cashBalance,
            recentClosedRaw.Select(r => ToShiftDto(r, registersById, showReport)).ToList(),
            orgAccounts);
    }

    // A DNTrade repayment already contributes to drawer cash as an incoming order.
    // Move it between report categories once, including when reading an old saved snapshot.
    private static PosXReportDto ClassifyImportedRepayments(PosXReportDto report)
    {
        if (report.CashOperations is not { Count: > 0 }) return report;
        var repayments = report.CashOperations.Where(op =>
            op.SourceAccount == "valko-dntrade" && op.Kind == "cash_in" &&
            op.Reason.Split('·', StringSplitOptions.TrimEntries).Skip(1).Any(label =>
                label.TrimEnd('.').ToLowerInvariant() is "закриття боргу" or "погашення боргу" or "оплата боргу"))
            .ToList();
        if (repayments.Count == 0) return report;
        var amount = repayments.Sum(x => x.Amount);
        return report with
        {
            DebtRepaymentsCount = report.DebtRepaymentsCount + repayments.Count,
            DebtRepaymentsCash = report.DebtRepaymentsCash + amount,
            DebtRepaymentsTotal = report.DebtRepaymentsTotal + amount,
            NetCashReceipts = report.NetCashReceipts + amount,
            CashInCount = report.CashInCount - repayments.Count,
            CashInTotal = report.CashInTotal - amount,
            CashOperations = report.CashOperations.Except(repayments).ToList(),
            ImportedDebtRepayments = repayments,
        };
    }

    private sealed record CashBasis(decimal OpeningCash, decimal CashBeforeMovements, Guid[] CoveredOrgs, bool HasOpening);

    // Keep turnover for the entire period. Each new shift starts from the cashier's
    // opening count, so cash already included in that count must not be added again.
    private static Task<CashBasis> LoadCashBasisAsync(
        PoliValkoDbContext db, Guid[] orgIds, Guid? storeId,
        DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
        db.Database.SqlQuery<CashBasis>($"""
            WITH anchors AS (
                SELECT DISTINCT ON (org_id, store_id, register_id, at_start)
                    id, org_id, store_id, register_id, opened_at, opening_cash,
                    opened_at <= {from} AS at_start
                FROM accounting.pos_shifts
                WHERE org_id = ANY({orgIds})
                  AND ({storeId}::uuid IS NULL OR store_id = {storeId}::uuid)
                  AND opened_at < {until} AND (closed_at IS NULL OR closed_at > {from})
                ORDER BY org_id, store_id, register_id, at_start, opened_at DESC, id DESC
            ), bounds AS (
                SELECT least(min(opened_at), {from}) AS lo, greatest(max(opened_at), {from}) AS hi
                FROM anchors
                HAVING bool_or(opened_at <> {from})
            ), movements AS (
                SELECT org_id, store_id, register_id, shift_id, occurred_at AS at_time,
                       CASE WHEN doc_kind = 'return' THEN -cash_amount ELSE cash_amount END AS amount
                FROM accounting.pos_sales_view, bounds
                WHERE channel = 'pos' AND is_uah AND org_id = ANY({orgIds})
                  AND day BETWEEN (lo AT TIME ZONE 'Europe/Kyiv')::date AND (hi AT TIME ZONE 'Europe/Kyiv')::date
                  AND occurred_at >= lo AND occurred_at < hi
                UNION ALL
                SELECT org_id, store_id, register_id, shift_id, created_at, cash_amount
                FROM accounting.pos_debt_repayments, bounds
                WHERE org_id = ANY({orgIds}) AND created_at >= lo AND created_at < hi
                UNION ALL
                SELECT org_id, store_id, register_id, shift_id, created_at, cash_amount
                FROM accounting.gift_certificates, bounds
                WHERE status <> 'cancelled' AND org_id = ANY({orgIds}) AND created_at >= lo AND created_at < hi
                UNION ALL
                SELECT org_id, store_id, register_id, shift_id, created_at,
                       CASE WHEN kind = 'cash_in' THEN amount ELSE -amount END
                FROM accounting.pos_cash_ledger, bounds
                WHERE org_id = ANY({orgIds}) AND created_at >= lo AND created_at < hi
                  AND day BETWEEN (lo AT TIME ZONE 'Europe/Kyiv')::date AND (hi AT TIME ZONE 'Europe/Kyiv')::date
            ), adjustments AS (
                -- A synced order without a register or store belongs to the report once,
                -- even if several drawers match it.
                SELECT a.id, sum(CASE WHEN a.at_start THEN m.amount ELSE -m.amount END) AS delta
                FROM movements m
                CROSS JOIN LATERAL (
                    SELECT id, at_start
                    FROM anchors a
                    WHERE a.org_id = m.org_id
                      AND (m.store_id IS NULL OR m.store_id = a.store_id)
                      AND (m.register_id IS NULL OR m.register_id = a.register_id OR m.shift_id = a.id)
                      AND ((a.at_start AND m.at_time >= a.opened_at AND m.at_time < {from}
                              AND (m.shift_id IS NULL OR m.shift_id = a.id))
                        OR (NOT a.at_start AND m.at_time >= {from} AND m.at_time < a.opened_at))
                    ORDER BY a.opened_at DESC, a.id
                    LIMIT 1
                ) a
                GROUP BY a.id
            ), drawers AS (
                SELECT org_id, store_id, register_id,
                       max(opening_cash + coalesce(delta, 0)) FILTER (WHERE at_start) AS carried,
                       max(opening_cash + coalesce(delta, 0)) FILTER (WHERE NOT at_start) AS reset_cash
                FROM anchors LEFT JOIN adjustments USING (id)
                GROUP BY org_id, store_id, register_id
            )
            SELECT coalesce(sum(carried), 0) AS opening_cash,
                   coalesce(sum(coalesce(reset_cash, carried)), 0) AS cash_before_movements,
                   coalesce(array_agg(DISTINCT org_id), ARRAY[]::uuid[]) AS covered_orgs,
                   coalesce(bool_and(carried IS NOT NULL), false) AS has_opening
            FROM drawers
            """).SingleAsync(ct);

    private static async Task<PosXReportDto> BuildXReportAsync(
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        TimeProvider time,
        Guid orgId,
        Guid? storeId,
        Guid? registerId,
        ShiftRawRow? shift,
        DateOnly? day,
        bool includeCheckbox,
        CancellationToken ct,
        IReadOnlyList<PosRegisterInfo>? preloadedRegisters = null,
        Guid[]? combinedOrgIds = null)
    {
        var now = time.GetUtcNow();
        var today = day ?? DateOnly.FromDateTime(PosEndpoints.ToKyivTime(now).DateTime);
        var orgIds = combinedOrgIds ?? [orgId];
        var combined = combinedOrgIds is not null;
        var useShiftScope = shift is not null && day is null;
        var shiftId = useShiftScope ? shift!.Id : (Guid?)null;
        var shiftOpenedAt = useShiftScope ? shift!.OpenedAt : (DateTimeOffset?)null;
        var openingCash = useShiftScope ? shift!.OpeningCash : 0m;
        var cashBeforeMovements = openingCash;
        var coveredOrgs = orgIds;
        var openingUnknown = false;
        DateTimeOffset? periodFrom = shiftOpenedAt;
        DateTimeOffset? periodTo = null;
        var sharedShift = combined && day is null;
        if (sharedShift)
        {
            periodFrom = await db.Database.SqlQuery<DateTimeOffset?>($"""
                SELECT min(opened_at) AS "Value" FROM accounting.pos_shifts
                WHERE status = 'open' AND opened_at < {now} AND org_id = ANY({orgIds})
                  AND ({storeId}::uuid IS NULL OR store_id = {storeId}::uuid)
                """).SingleAsync(ct);
            sharedShift = periodFrom.HasValue;
        }

        if (!useShiftScope)
        {
            periodFrom ??= KyivMidnight(today);
            periodTo = sharedShift ? now : KyivMidnight(today.AddDays(1));
            var basis = await LoadCashBasisAsync(db, orgIds, storeId, periodFrom.Value, periodTo.Value, ct);
            coveredOrgs = basis.CoveredOrgs;
            openingUnknown = !basis.HasOpening;
            openingCash = basis.OpeningCash;
            cashBeforeMovements = basis.CashBeforeMovements;
        }

        var shiftDayFloor = useShiftScope || sharedShift
            ? DateOnly.FromDateTime(periodFrom!.Value.UtcDateTime).AddDays(-1)
            : today;
        var shiftDayCeiling = today;

        string orgTitle;
        string? storeTitle = null;
        if (useShiftScope && shift is not null && shift.OrgId == orgId && (storeId is null || storeId == Guid.Empty || shift.StoreId == storeId))
        {
            orgTitle = shift.Organization;
            if (storeId is { } sid && sid != Guid.Empty)
            {
                storeTitle = shift.Store;
            }
        }
        else
        {
            var refIds = storeId is { } sid && sid != Guid.Empty && sid != orgId
                ? new[] { orgId, sid }
                : new[] { orgId };
            var refs = await db.Database.SqlQuery<RefTitleRow>($"""
                SELECT id, title
                FROM accounting.references
                WHERE id = ANY({refIds})
                """).ToDictionaryAsync(r => r.Id, ct);
            orgTitle = combined ? $"Усі ФОПи ({orgIds.Length})" : refs.TryGetValue(orgId, out var orgRef) ? orgRef.Title : "";
            if (storeId is { } resolvedSid && resolvedSid != Guid.Empty && refs.TryGetValue(resolvedSid, out var storeRef))
            {
                storeTitle = storeRef.Title;
            }
        }

        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
        var registers = preloadedRegisters ?? await fiscalPos.ListPosRegistersAsync(ct);
        var register = (shift?.RegisterId ?? registerId) is { } rid && rid != Guid.Empty
            ? registers.SingleOrDefault(r => r.Id == rid)
            : null;

        // Unified POS sales + returns aggregation (all channels/imports normalized in accounting.pos_sales_view)
        var docsAgg = await db.Database.SqlQuery<SalesAndReturnsAggRow>($"""
            SELECT
                coalesce(bool_or(cash_amount <> 0 AND NOT (org_id = ANY({coveredOrgs}))), false) AS uncovered_cash,
                count(*) FILTER (WHERE doc_kind = 'sale')::int AS sales_count,
                coalesce(sum(subtotal) FILTER (WHERE doc_kind = 'sale'), 0) AS sales_gross,
                coalesce(sum(discount_amount) FILTER (WHERE doc_kind = 'sale'), 0) AS sales_discounts,
                coalesce(sum(total) FILTER (WHERE doc_kind = 'sale'), 0) AS sales_total,
                coalesce(sum(cash_amount) FILTER (WHERE doc_kind = 'sale'), 0) AS sales_cash,
                coalesce(sum(card_amount) FILTER (WHERE doc_kind = 'sale'), 0) AS sales_card,
                coalesce(sum(debt_amount) FILTER (WHERE doc_kind = 'sale'), 0) AS sales_debt,
                coalesce(sum(gift_certificate_amount) FILTER (WHERE doc_kind = 'sale'), 0) AS sales_certificate,
                count(*) FILTER (WHERE doc_kind = 'return')::int AS returns_count,
                coalesce(sum(total) FILTER (WHERE doc_kind = 'return'), 0) AS returns_total,
                coalesce(sum(cash_amount) FILTER (WHERE doc_kind = 'return'), 0) AS returns_cash,
                coalesce(sum(card_amount) FILTER (WHERE doc_kind = 'return'), 0) AS returns_card
            FROM accounting.pos_sales_view
            WHERE channel = 'pos'
              AND is_uah
              AND org_id = ANY({orgIds})
              AND ({storeId}::uuid IS NULL OR store_id IS NULL OR store_id = {storeId}::uuid)
              AND (
                  ({useShiftScope} AND day >= {shiftDayFloor} AND day <= {shiftDayCeiling} AND (
                      shift_id = {shiftId}::uuid
                      OR (shift_id IS NULL AND occurred_at >= {shiftOpenedAt} AND occurred_at <= {now})
                  ))
                  OR (NOT {useShiftScope} AND NOT {sharedShift} AND day = {today})
                  OR ({sharedShift} AND day BETWEEN {shiftDayFloor} AND {shiftDayCeiling}
                      AND occurred_at >= {periodFrom} AND occurred_at < {now})
              )
            """).SingleAsync(ct);

        // Debt repayments aggregation
        var debtRepayAgg = await db.Database.SqlQuery<SimpleMoneyAggRow>($"""
            SELECT
                coalesce(bool_or(cash_amount <> 0 AND NOT (org_id = ANY({coveredOrgs}))), false) AS uncovered_cash,
                count(*)::int AS count,
                coalesce(sum(total_amount), 0) AS total,
                coalesce(sum(cash_amount), 0) AS cash,
                coalesce(sum(card_amount), 0) AS card
            FROM accounting.pos_debt_repayments
            WHERE org_id = ANY({orgIds})
              AND ({storeId}::uuid IS NULL OR store_id IS NULL OR store_id = {storeId}::uuid)
              AND (
                  ({useShiftScope} AND (shift_id = {shiftId}::uuid OR (shift_id IS NULL AND created_at >= {shiftOpenedAt} AND created_at <= {now})))
                  OR (NOT {useShiftScope} AND NOT {sharedShift} AND day = {today})
                  OR ({sharedShift} AND day BETWEEN {shiftDayFloor} AND {shiftDayCeiling}
                      AND created_at >= {periodFrom} AND created_at < {now})
              )
            """).SingleAsync(ct);

        // Gift certificate sales aggregation
        var certSalesAgg = await db.Database.SqlQuery<SimpleMoneyAggRow>($"""
            SELECT
                coalesce(bool_or(cash_amount <> 0 AND NOT (org_id = ANY({coveredOrgs}))), false) AS uncovered_cash,
                count(*)::int AS count,
                coalesce(sum(nominal_amount), 0) AS total,
                coalesce(sum(cash_amount), 0) AS cash,
                coalesce(sum(card_amount), 0) AS card
            FROM accounting.gift_certificates
            WHERE status <> 'cancelled'
              AND org_id = ANY({orgIds})
              AND ({storeId}::uuid IS NULL OR store_id = {storeId}::uuid)
              AND (
                  ({useShiftScope} AND (shift_id = {shiftId}::uuid OR (shift_id IS NULL AND created_at >= {shiftOpenedAt} AND created_at <= {now})))
                  OR (NOT {useShiftScope} AND NOT {sharedShift} AND issued_day = {today})
                  OR ({sharedShift} AND issued_day BETWEEN {shiftDayFloor} AND {shiftDayCeiling}
                      AND created_at >= {periodFrom} AND created_at < {now})
              )
            """).SingleAsync(ct);

        // Unified service cash operations (native POS + synced cash orders)
        var fallbackStoreId = storeId ?? Guid.Empty;
        var fallbackStoreTitle = storeTitle ?? "";
        var cashOpsRaw = await db.Database.SqlQuery<CashOpRawRow>($"""
            SELECT
                id, shift_id, register_id, org_id,
                coalesce(nullif(organization, ''), {orgTitle}) AS organization,
                coalesce(store_id, {fallbackStoreId}) AS store_id,
                coalesce(nullif(store, ''), {fallbackStoreTitle}) AS store,
                cash_account_id, cash_account_title,
                counterparty_account_id, counterparty_account_title,
                kind, amount, reason, day, created_at, created_by,
                fiscal_receipt_id, fiscal_code, fiscal_url, fiscal_error,
                source_account
            FROM accounting.pos_cash_ledger
            WHERE org_id = ANY({orgIds})
              AND ({storeId}::uuid IS NULL OR store_id IS NULL OR store_id = {storeId}::uuid)
              AND (
                  ({useShiftScope} AND day >= {shiftDayFloor} AND day <= {shiftDayCeiling} AND (
                      shift_id = {shiftId}::uuid
                      OR (shift_id IS NULL AND created_at >= {shiftOpenedAt} AND created_at <= {now})
                  ))
                  OR (NOT {useShiftScope} AND NOT {sharedShift} AND day = {today})
                  OR ({sharedShift} AND day BETWEEN {shiftDayFloor} AND {shiftDayCeiling}
                      AND created_at >= {periodFrom} AND created_at < {now})
              )
            ORDER BY created_at DESC, id DESC
            """).ToListAsync(ct);

        var cashOps = cashOpsRaw.Select(ToCashOpDto).ToList();

        var salesCount = docsAgg.SalesCount;
        var salesGross = docsAgg.SalesGross;
        var salesDiscounts = docsAgg.SalesDiscounts;
        var salesTotal = docsAgg.SalesTotal;
        var salesCash = docsAgg.SalesCash;
        var salesCard = docsAgg.SalesCard;
        var salesDebt = docsAgg.SalesDebt;
        var salesCertificate = docsAgg.SalesCertificate;
        var returnsCount = docsAgg.ReturnsCount;
        var returnsTotal = docsAgg.ReturnsTotal;
        var returnsCash = docsAgg.ReturnsCash;
        var returnsCard = docsAgg.ReturnsCard;

        var cashInOps = cashOps.Where(x => x.Kind == "cash_in").ToList();
        var cashOutOps = cashOps.Where(x => x.Kind == "cash_out").ToList();
        var cashInTotal = cashInOps.Sum(x => x.Amount);
        var cashOutTotal = cashOutOps.Sum(x => x.Amount);

        var netCashReceipts = salesCash + debtRepayAgg.Cash + certSalesAgg.Cash - returnsCash;
        var netCardReceipts = salesCard + debtRepayAgg.Card + certSalesAgg.Card - returnsCard;
        // Untracked cash at even one participating organization prevents a reliable combined balance.
        var movementOnly = coveredOrgs.Length == 0 || docsAgg.UncoveredCash || debtRepayAgg.UncoveredCash
            || certSalesAgg.UncoveredCash || cashOps.Any(op => !coveredOrgs.Contains(op.OrgId));
        var expectedCashInDrawer = (movementOnly ? 0m : cashBeforeMovements) + netCashReceipts + cashInTotal - cashOutTotal;

        string? cbText = null;
        long? cbSerial = null;
        string? cbError = null;
        if (includeCheckbox && register is { Enabled: true })
        {
            try
            {
                var cbReport = await fiscalPos.CreateXReportAsync(register.Id, ct);
                cbText = cbReport.Text;
                cbSerial = cbReport.Serial;
            }
            catch (Exception ex) when (PosEndpoints.IsProviderFailure(ex, ct))
            {
                cbError = ex.Message;
            }
        }

        var scopeLabel = useShiftScope
            ? $"Поточна зміна (з {PosEndpoints.ToKyivTime(shift!.OpenedAt):dd.MM.yyyy HH:mm})"
            : sharedShift
                ? $"Спільний період з {PosEndpoints.ToKyivTime(periodFrom!.Value):dd.MM.yyyy HH:mm} до {PosEndpoints.ToKyivTime(now):dd.MM.yyyy HH:mm}"
                : $"Зведення за {today:dd.MM.yyyy}";

        return ClassifyImportedRepayments(new PosXReportDto(
            shiftId,
            scopeLabel,
            now,
            periodFrom,
            periodTo,
            orgId,
            orgTitle,
            combined ? null : orgTaxIds.GetValueOrDefault(orgId),
            storeId,
            storeTitle,
            register?.Id,
            register?.Label,
            openingCash,
            salesCount,
            salesGross,
            salesDiscounts,
            salesTotal,
            salesCash,
            salesCard,
            salesDebt,
            salesCertificate,
            returnsCount,
            returnsTotal,
            returnsCash,
            returnsCard,
            debtRepayAgg.Count,
            debtRepayAgg.Total,
            debtRepayAgg.Cash,
            debtRepayAgg.Card,
            certSalesAgg.Count,
            certSalesAgg.Total,
            certSalesAgg.Cash,
            certSalesAgg.Card,
            cashInOps.Count,
            cashInTotal,
            cashOutOps.Count,
            cashOutTotal,
            netCashReceipts,
            netCardReceipts,
            expectedCashInDrawer,
            cashOps,
            cbText,
            cbSerial,
            cbError,
            CashMovementOnly: movementOnly,
            OpeningCashUnknown: movementOnly || openingUnknown));
    }

    private static Task<ShiftRawRow?> FindOpenShiftRawAsync(
        PoliValkoDbContext db,
        Guid orgId,
        Guid? storeId,
        Guid? registerId,
        CancellationToken ct) =>
        db.Database.SqlQuery<ShiftRawRow>($"""
            SELECT
                s.id, s.register_id, s.org_id, o.title AS organization,
                s.store_id, st.title AS store, s.cash_account_id, s.bank_account_id,
                s.status, s.opened_at, s.opened_by, s.opening_cash, s.opening_note,
                s.closed_at, s.closed_by, s.expected_closing_cash, s.closing_cash,
                s.cash_difference, s.closing_note, s.checkbox_shift_id,
                s.closing_snapshot::text AS closing_snapshot
            FROM accounting.pos_shifts s
            JOIN accounting.references o ON o.id = s.org_id
            JOIN accounting.references st ON st.id = s.store_id
            WHERE s.status = 'open'
              AND s.org_id = {orgId}
              AND ({storeId}::uuid IS NULL OR s.store_id = {storeId}::uuid)
              AND (
                  ({registerId}::uuid IS NOT NULL AND s.register_id = {registerId}::uuid)
                  OR ({registerId}::uuid IS NULL AND s.register_id IS NULL)
                  OR s.register_id IS NULL
              )
            ORDER BY (s.register_id IS NOT DISTINCT FROM {registerId}::uuid) DESC, s.opened_at DESC
            LIMIT 1
            """).SingleOrDefaultAsync(ct);

    private static Task<ShiftRawRow?> LoadShiftByIdAsync(PoliValkoDbContext db, Guid id, bool forUpdate, CancellationToken ct) =>
        forUpdate
            ? db.Database.SqlQuery<ShiftRawRow>($"""
                SELECT
                    s.id, s.register_id, s.org_id, o.title AS organization,
                    s.store_id, st.title AS store, s.cash_account_id, s.bank_account_id,
                    s.status, s.opened_at, s.opened_by, s.opening_cash, s.opening_note,
                    s.closed_at, s.closed_by, s.expected_closing_cash, s.closing_cash,
                    s.cash_difference, s.closing_note, s.checkbox_shift_id,
                    s.closing_snapshot::text AS closing_snapshot
                FROM accounting.pos_shifts s
                JOIN accounting.references o ON o.id = s.org_id
                JOIN accounting.references st ON st.id = s.store_id
                WHERE s.id = {id}
                FOR UPDATE OF s
                """).SingleOrDefaultAsync(ct)
            : db.Database.SqlQuery<ShiftRawRow>($"""
                SELECT
                    s.id, s.register_id, s.org_id, o.title AS organization,
                    s.store_id, st.title AS store, s.cash_account_id, s.bank_account_id,
                    s.status, s.opened_at, s.opened_by, s.opening_cash, s.opening_note,
                    s.closed_at, s.closed_by, s.expected_closing_cash, s.closing_cash,
                    s.cash_difference, s.closing_note, s.checkbox_shift_id,
                    s.closing_snapshot::text AS closing_snapshot
                FROM accounting.pos_shifts s
                JOIN accounting.references o ON o.id = s.org_id
                JOIN accounting.references st ON st.id = s.store_id
                WHERE s.id = {id}
                """).SingleOrDefaultAsync(ct);

    private static Task<CashOpRawRow?> LoadCashOpAsync(PoliValkoDbContext db, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<CashOpRawRow>($"""
            SELECT
                c.id, c.shift_id, c.register_id, c.org_id, o.title AS organization,
                c.store_id, s.title AS store,
                c.cash_account_id, ca.title AS cash_account_title,
                c.counterparty_account_id, cp.title AS counterparty_account_title,
                c.kind, c.amount, c.reason, c.day, c.created_at, c.created_by,
                c.fiscal_receipt_id, c.fiscal_code, c.fiscal_url, c.fiscal_error,
                'polivalko-native'::text AS source_account
            FROM accounting.pos_cash_operations c
            JOIN accounting.references o ON o.id = c.org_id
            JOIN accounting.references s ON s.id = c.store_id
            JOIN accounting.money_accounts ca ON ca.id = c.cash_account_id
            LEFT JOIN accounting.money_accounts cp ON cp.id = c.counterparty_account_id
            WHERE c.id = {id}
            """).SingleOrDefaultAsync(ct);

    private static PosStoreShiftDto ToShiftDto(ShiftRawRow row, Dictionary<Guid, PosRegisterInfo> registersById, bool showReport)
    {
        PosXReportDto? snapshot = null;
        if (showReport && !string.IsNullOrWhiteSpace(row.ClosingSnapshot))
        {
            try
            {
                snapshot = JsonSerializer.Deserialize<PosXReportDto>(row.ClosingSnapshot, Json);
            }
            catch
            {
                snapshot = null;
            }
        }

        string? regLabel = row.RegisterId is { } rid && registersById.TryGetValue(rid, out var r) ? r.Label : null;
        return new PosStoreShiftDto(
            row.Id,
            row.RegisterId,
            regLabel,
            row.OrgId,
            row.Organization,
            row.StoreId,
            row.Store,
            showReport ? row.CashAccountId : null,
            showReport ? row.BankAccountId : null,
            row.Status,
            row.OpenedAt,
            row.OpenedBy,
            showReport ? row.OpeningCash : null,
            showReport ? row.OpeningNote : null,
            row.ClosedAt,
            row.ClosedBy,
            showReport ? row.ExpectedClosingCash : null,
            showReport ? row.ClosingCash : null,
            showReport ? row.CashDifference : null,
            showReport ? row.ClosingNote : null,
            row.CheckboxShiftId,
            snapshot is null ? null : ClassifyImportedRepayments(snapshot));
    }

    private static PosCashOperationDto ToCashOpDto(CashOpRawRow r) =>
        new(
            r.Id, r.ShiftId, r.RegisterId, r.OrgId, r.Organization,
            r.StoreId, r.Store, r.CashAccountId, r.CashAccountTitle,
            r.CounterpartyAccountId, r.CounterpartyAccountTitle,
            r.Kind, r.Amount, r.Reason, r.Day, r.CreatedAt, r.CreatedBy,
            r.FiscalReceiptId, r.FiscalCode, r.FiscalUrl, r.FiscalError,
            r.SourceAccount);
}
