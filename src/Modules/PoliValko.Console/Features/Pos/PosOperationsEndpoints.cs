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
using PoliValko.SharedKernel;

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
    string? CheckboxReportError = null);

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
    decimal OpeningCash,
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
    PosStoreShiftDto? CurrentShift,
    PosXReportDto LiveReport,
    decimal SuggestedOpeningCash,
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
        decimal ReturnsCard);

    private sealed record SimpleMoneyAggRow(int Count, decimal Total, decimal Cash, decimal Card);

    private sealed record RefMetaRow(Guid Id, string Title, string SourceAccount, string? SourceId);

    private sealed record DnTradeCashOrderRow(
        Guid Id,
        string Kind,
        decimal Amount,
        string Number,
        DateOnly Day,
        string? RawDate,
        string? CostTitle,
        string? Note,
        string? UserName);

    private sealed record DnTradeCashOrderListRow(
        Guid Id,
        Guid OrgId,
        string Organization,
        string Kind,
        decimal Amount,
        string Number,
        DateOnly Day,
        string? RawDate,
        string? CostTitle,
        string? Note,
        string? UserName);

    private sealed record SearchedPosDocRow(
        Guid Id,
        string SourceAccount,
        string SourceId,
        string Number,
        DateOnly Day,
        decimal Total,
        Guid OrgId,
        string Organization,
        Guid StoreId,
        string StoreTitle,
        Guid PartnerId,
        string PartnerTitle,
        string? PartnerPhone,
        string? ParentRef,
        string Details,
        int TotalCount)
    {
        public PosEndpoints.RecentPosDocRow ToDocRow() => new(
            Id, SourceAccount, SourceId, Number, Day, Total, OrgId, Organization, StoreId, StoreTitle,
            PartnerId, PartnerTitle, PartnerPhone, ParentRef, Details);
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
        string? FiscalError);

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/store-shift", GetStoreShiftStateAsync)
            .WithName("ConsolePosGetStoreShift")
            .WithSummary("Поточна касова зміна із залишками, live X-звітом, історією останніх закритих змін та рахунками ФОПа.")
            .Produces<PosStoreShiftStateDto>();

        group.MapPost("/store-shift/open", OpenStoreShiftAsync)
            .WithName("ConsolePosOpenStoreShift")
            .WithSummary("Відкрити касову зміну із фіксацією початкового залишку готівки та опційним відкриттям зміни Checkbox.")
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosStoreShiftStateDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/store-shift/close", CloseStoreShiftAsync)
            .WithName("ConsolePosCloseStoreShift")
            .WithSummary("Закрити касову зміну із фіксацією фактичного залишку готівки, розбіжності та опційним Z-звітом Checkbox.")
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosStoreShiftDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/x-report", GetXReportAsync)
            .WithName("ConsolePosGetXReport")
            .WithSummary("Сформувати X-звіт по готівковому та безготівковому розрахунку для зведення каси (плюс опційний X-звіт Checkbox).")
            .Produces<PosXReportDto>();

        group.MapGet("/cash-operations", ListCashOperationsAsync)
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

        var state = await BuildStoreShiftStateAsync(db, fiscalPos, time, orgId, storeId, registerId, ct);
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
                    return Results.Ok(await BuildStoreShiftStateAsync(db, fiscalPos, time, req.OrgId, req.StoreId, register?.Id, ct));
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

        return Results.Ok(await BuildStoreShiftStateAsync(db, fiscalPos, time, req.OrgId, req.StoreId, register?.Id, ct));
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

        var raw = await LoadShiftByIdAsync(db, req.ShiftId, forUpdate: false, ct);
        if (raw is null) return Results.NotFound();
        if (raw.Status == "closed")
            return Results.Ok(ToShiftDto(raw, registersById));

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
            return Results.Ok(ToShiftDto(locked, registersById));
        }

        var report = await BuildXReportAsync(
            db, fiscalPos, time, locked.OrgId, locked.StoreId, locked.RegisterId,
            locked, day: null, includeCheckbox: false, ct, registers);
        var expected = report.ExpectedCashInDrawer;
        var diff = decimal.Round(req.ClosingCash - expected, 2, MidpointRounding.AwayFromZero);
        var closingReport = report with { PeriodTo = now, ScopeLabel = $"Z-звіт закриття зміни ({locked.OpenedAt.ToLocalTime():dd.MM.yyyy HH:mm})" };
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
        return Results.Ok(ToShiftDto(closed!, registersById));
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
        CancellationToken ct = default)
    {
        if (orgId == Guid.Empty)
            return PosEndpoints.ValidationError("orgId", "Оберіть організацію (ФОП).");

        ShiftRawRow? openShift = null;
        if (day is null)
        {
            openShift = await FindOpenShiftRawAsync(db, orgId, storeId, registerId, ct);
        }

        var report = await BuildXReportAsync(db, fiscalPos, time, orgId, storeId, registerId, openShift, day, includeCheckbox, ct);
        return Results.Ok(report);
    }

    private static async Task<IResult> ListCashOperationsAsync(
        PoliValkoDbContext db,
        Guid? shiftId = null,
        Guid? orgId = null,
        int limit = 30,
        CancellationToken ct = default)
    {
        var take = Math.Clamp(limit, 1, 100);
        var nativeRows = await db.Database.SqlQuery<CashOpRawRow>($"""
            SELECT
                c.id, c.shift_id, c.register_id, c.org_id, o.title AS organization,
                c.store_id, s.title AS store,
                c.cash_account_id, ca.title AS cash_account_title,
                c.counterparty_account_id, cp.title AS counterparty_account_title,
                c.kind, c.amount, c.reason, c.day, c.created_at, c.created_by,
                c.fiscal_receipt_id, c.fiscal_code, c.fiscal_url, c.fiscal_error
            FROM accounting.pos_cash_operations c
            JOIN accounting.references o ON o.id = c.org_id
            JOIN accounting.references s ON s.id = c.store_id
            JOIN accounting.money_accounts ca ON ca.id = c.cash_account_id
            LEFT JOIN accounting.money_accounts cp ON cp.id = c.counterparty_account_id
            WHERE ({shiftId}::uuid IS NULL OR c.shift_id = {shiftId}::uuid)
              AND ({orgId}::uuid IS NULL OR c.org_id = {orgId}::uuid)
            ORDER BY c.created_at DESC, c.id DESC
            LIMIT {take}
            """).ToListAsync(ct);

        var combined = nativeRows.Select(ToCashOpDto).ToList();

        // Include synced DNTrade cash orders when listing general/org cash operations (not pinned to a native shift).
        if (shiftId is null)
        {
            var dnTradeRows = await db.Database.SqlQuery<DnTradeCashOrderListRow>($"""
                SELECT
                    d.id,
                    coalesce(org_ref.id, '00000000-0000-0000-0000-000000000000'::uuid) AS org_id,
                    coalesce(org_ref.title, nullif(btrim(d.organization), ''), '') AS organization,
                    CASE WHEN lower(coalesce(d.kind, '')) IN ('in', 'in_start') THEN 'cash_in' ELSE 'cash_out' END AS kind,
                    round(abs(d.total), 2) AS amount,
                    coalesce(nullif(btrim(d.number), ''), d.source_id) AS number,
                    d.day,
                    d.details->>'date' AS raw_date,
                    nullif(btrim(d.details->'cost'->>'title'), '') AS cost_title,
                    nullif(btrim(d.details->>'note'), '') AS note,
                    nullif(btrim(d.details->'user'->>'name'), '') AS user_name
                FROM accounting.documents d
                LEFT JOIN accounting.references org_ref
                  ON org_ref.kind = 'organization'
                 AND org_ref.source_account = 'valko-dntrade'
                 AND lower(org_ref.source_id) = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
                WHERE d.source_account = 'valko-dntrade'
                  AND d.entity_type = 'cashOrder'
                  AND lower(btrim(coalesce(d.status, ''))) = 'active'
                  AND d.day IS NOT NULL
                  AND d.total IS NOT NULL
                  AND d.total <> 0
                  AND lower(coalesce(d.kind, '')) IN ('in', 'in_start', 'correct', 'out', 'costs_out', 'advance')
                  AND ({orgId}::uuid IS NULL OR org_ref.id = {orgId}::uuid)
                ORDER BY d.day DESC, d.id DESC
                LIMIT {take}
                """).ToListAsync(ct);

            foreach (var row in dnTradeRows)
            {
                combined.Add(ToDnTradeCashOpDto(
                    new DnTradeCashOrderRow(row.Id, row.Kind, row.Amount, row.Number, row.Day, row.RawDate, row.CostTitle, row.Note, row.UserName),
                    row.OrgId,
                    row.Organization,
                    Guid.Empty,
                    ""));
            }

            combined = combined
                .OrderByDescending(x => x.CreatedAt)
                .ThenByDescending(x => x.Id)
                .Take(take)
                .ToList();
        }

        return Results.Ok(combined);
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
            if (req.IssueFiscalReceipt && !register.Enabled)
                return PosEndpoints.ValidationError("registerId", $"ПРРО «{register.Label}» вимкнено.");
        }
        else if (req.IssueFiscalReceipt)
        {
            register = registers.FirstOrDefault(r => r.OrgId == req.OrgId && r.ActiveInPos && r.Enabled)
                ?? registers.FirstOrDefault(r => r.OrgId == req.OrgId && r.Enabled);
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
                return PosEndpoints.Conflict($"У організації не знайдено активної готівкової каси на дату {today:yyyy-MM-dd}.");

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
                        ({(isCashIn ? otherTxId : txId)}, {fromAcc.Id}, {today}, 'transfer_out', {-req.Amount}, 'Переказ / інкасація (POS)', {reference}, {outNote}, {transferPairId}, {staffName}, {reason}),
                        ({(isCashIn ? txId : otherTxId)}, {toAcc.Id}, {today}, 'transfer_in', {req.Amount}, 'Переказ / інкасація (POS)', {reference}, {inNote}, {transferPairId}, {staffName}, {reason})
                    """, ct);
            }
            else
            {
                var txKind = isCashIn ? "income" : "expense";
                var signedAmt = isCashIn ? req.Amount : -req.Amount;
                var category = isCashIn ? "Службове внесення (POS)" : "Вилучення готівки (POS)";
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
            : registers.FirstOrDefault(r => r.OrgId == row.OrgId && r.ActiveInPos && r.Enabled)
              ?? registers.FirstOrDefault(r => r.OrgId == row.OrgId && r.Enabled);
        if (register is null)
            return PosEndpoints.Conflict("ПРРО для службового чека не знайдено.");

        var updated = await TryFiscalizeCashOpAsync(db, fiscalPos, audit, row, register, ct);
        return Results.Ok(ToCashOpDto(updated));
    }

    private static async Task<IResult> SearchSalesAsync(
        PoliValkoDbContext db,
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

        var normalizedPage = Math.Clamp(page, 1, 10_000);
        var normalizedSize = Math.Clamp(pageSize, 1, 100);
        var offset = (normalizedPage - 1) * normalizedSize;
        var normalizedFilter = (filter ?? "all").Trim().ToLowerInvariant();
        var term = q?.Trim() ?? "";
        var rawDigits = new string(term.Where(char.IsDigit).ToArray());
        var hasQuery = term.Length > 0;
        var hasDigits = rawDigits.Length >= 3;
        var textPattern = hasQuery ? $"%{term}%" : "";
        var digitsPattern = hasDigits ? $"%{rawDigits}%" : "";

        Task<List<SearchedPosDocRow>> QuerySalesPageAsync(int take, int skip) =>
            db.Database.SqlQuery<SearchedPosDocRow>($"""
                WITH filtered AS (
                    SELECT
                        d.id, d.source_account, d.source_id,
                        coalesce(nullif(d.number, ''), d.source_id) AS number,
                        d.day, coalesce(d.total, 0) AS total,
                        d.native_org_id,
                        d.organization,
                        d.native_store_id,
                        d.native_partner_id,
                        d.partner_title,
                        d.partner_ref,
                        d.parent_ref,
                        CASE
                            WHEN (d.details->'pos'->>'createdAt') ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]' THEN (d.details->'pos'->>'createdAt')::timestamptz
                            ELSE (d.day::timestamp AT TIME ZONE 'Europe/Kyiv')
                        END AS sort_at
                    FROM accounting.documents d
                    LEFT JOIN accounting.partners p ON {hasQuery} AND p.id = d.native_partner_id
                    WHERE d.source_account = 'polivalko-native'
                      AND d.entity_type = 'invoice'
                      AND d.kind = 'out'
                      AND d.status = 'posted'
                      AND d.details->>'origin' = 'pos'
                      AND ({from}::date IS NULL OR d.day >= {from}::date)
                      AND ({to}::date IS NULL OR d.day <= {to}::date)
                      AND (
                          {normalizedFilter} = 'all'
                          OR ({normalizedFilter} = 'cash' AND coalesce((d.details->'pos'->>'cashAmount')::numeric, 0) > 0)
                          OR ({normalizedFilter} = 'card' AND coalesce((d.details->'pos'->>'cardAmount')::numeric, 0) > 0)
                          OR ({normalizedFilter} = 'debt' AND coalesce((d.details->'pos'->>'debtAmount')::numeric, 0) > 0)
                          OR ({normalizedFilter} = 'certificate' AND coalesce((d.details->'pos'->>'giftCertificateAmount')::numeric, 0) > 0)
                          OR ({normalizedFilter} = 'returned' AND EXISTS (
                              SELECT 1 FROM accounting.documents r
                              WHERE r.source_account = 'polivalko-native'
                                AND r.parent_kind = 'invoice'
                                AND lower(r.parent_ref) = lower(d.id::text)
                                AND r.entity_type = 'customerReturn'
                                AND r.status = 'posted'
                          ))
                          OR ({normalizedFilter} = 'no_fiscal'
                              AND nullif(coalesce(d.details->'fiscalReceipt'->>'fiscalCode', ''), '') IS NULL
                              AND (coalesce((d.details->'pos'->>'issueFiscalReceipt')::boolean, false) OR nullif(coalesce(d.details->>'fiscalError', ''), '') IS NOT NULL))
                      )
                      AND (
                          NOT {hasQuery}
                          OR d.number ILIKE {textPattern}
                          OR d.partner_title ILIKE {textPattern}
                          OR d.organization ILIKE {textPattern}
                          OR coalesce(p.phone, '') ILIKE {textPattern}
                          OR ({hasDigits} AND p.phone_digits IS NOT NULL AND p.phone_digits LIKE {digitsPattern})
                          OR coalesce(d.details->'pos'->>'orderNumber', '') ILIKE {textPattern}
                          OR coalesce(d.details->'pos'->>'giftCertificateCode', '') ILIKE {textPattern}
                          OR coalesce(d.details->'fiscalReceipt'->>'fiscalCode', '') ILIKE {textPattern}
                          OR coalesce(d.details->>'products', '') ILIKE {textPattern}
                      )

                    UNION ALL

                    SELECT
                        d.id, d.source_account, d.source_id,
                        coalesce(nullif(d.number, ''), d.source_id) AS number,
                        d.day, round(abs(d.total), 2) AS total,
                        NULL::uuid AS native_org_id,
                        d.organization,
                        NULL::uuid AS native_store_id,
                        NULL::uuid AS native_partner_id,
                        d.partner_title,
                        d.partner_ref,
                        d.parent_ref,
                        CASE
                            WHEN (d.details->>'date') ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]T' THEN (d.details->>'date')::timestamptz
                            WHEN (d.details->>'date') ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9] [0-9][0-9]:[0-9][0-9]' THEN (d.details->>'date')::timestamp AT TIME ZONE 'Europe/Kyiv'
                            ELSE (d.day::timestamp AT TIME ZONE 'Europe/Kyiv')
                        END AS sort_at
                    FROM accounting.documents d
                    LEFT JOIN accounting.references org_ref
                      ON {hasQuery}
                     AND org_ref.kind = 'organization'
                     AND org_ref.source_account = d.source_account
                     AND lower(org_ref.source_id) = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
                    LEFT JOIN LATERAL (
                        SELECT coalesce(m.id, ep.id) AS id,
                               coalesce(m.title, ep.title) AS title,
                               coalesce(m.phone, ep.phone) AS phone,
                               coalesce(m.phone_digits, ep.phone_digits) AS phone_digits
                        FROM accounting.partners ep
                        LEFT JOIN accounting.partners m ON m.id = ep.merged_into
                        WHERE ep.source_account = d.source_account
                          AND d.partner_ref IS NOT NULL
                          AND lower(ep.source_id) = lower(d.partner_ref)
                        LIMIT 1
                    ) pt ON {hasQuery}
                    WHERE d.source_account = 'valko-dntrade'
                      AND d.entity_type = 'receipt'
                      AND lower(btrim(coalesce(d.status, ''))) = 'active'
                      AND d.day IS NOT NULL
                      AND d.total IS NOT NULL
                      AND d.total > 0
                      AND ({from}::date IS NULL OR d.day >= {from}::date)
                      AND ({to}::date IS NULL OR d.day <= {to}::date)
                      AND (
                          {normalizedFilter} = 'all'
                          OR ({normalizedFilter} = 'cash' AND (
                              lower(coalesce(d.details->>'payment_type', 'cash')) NOT IN ('cashless', 'mixed')
                              OR (lower(coalesce(d.details->>'payment_type', '')) = 'mixed'
                                  AND abs(d.total) - coalesce(accounting.stock_number(d.details->>'cashless'), 0) > 0)
                          ))
                          OR ({normalizedFilter} = 'card' AND (
                              lower(coalesce(d.details->>'payment_type', '')) = 'cashless'
                              OR (lower(coalesce(d.details->>'payment_type', '')) = 'mixed'
                                  AND coalesce(accounting.stock_number(d.details->>'cashless'), 0) > 0)
                          ))
                          OR ({normalizedFilter} = 'returned' AND EXISTS (
                              SELECT 1 FROM accounting.documents r
                              WHERE r.source_account = 'valko-dntrade'
                                AND r.entity_type = 'customerReturn'
                                AND lower(btrim(coalesce(r.status, ''))) = 'active'
                                AND lower(coalesce(
                                    nullif(btrim(r.parent_ref), ''),
                                    CASE jsonb_typeof(r.details->'parent_document')
                                        WHEN 'string' THEN nullif(btrim(r.details->>'parent_document'), '')
                                        WHEN 'number' THEN r.details->>'parent_document'
                                        WHEN 'object' THEN nullif(coalesce(
                                            nullif(btrim(r.details->'parent_document'->>'external_id'), ''),
                                            btrim(r.details->'parent_document'->>'id')
                                        ), '')
                                    END,
                                    ''
                                )) = lower(d.source_id)
                          ))
                      )
                      AND (
                          NOT {hasQuery}
                          OR coalesce(d.number, '') ILIKE {textPattern}
                          OR d.source_id ILIKE {textPattern}
                          OR coalesce(d.partner_title, '') ILIKE {textPattern}
                          OR coalesce(pt.title, '') ILIKE {textPattern}
                          OR coalesce(org_ref.title, d.organization, '') ILIKE {textPattern}
                          OR coalesce(pt.phone, '') ILIKE {textPattern}
                          OR ({hasDigits} AND pt.phone_digits IS NOT NULL AND pt.phone_digits LIKE {digitsPattern})
                          OR coalesce(d.details->>'products', '') ILIKE {textPattern}
                      )
                ),
                paged AS MATERIALIZED (
                    SELECT
                        f.id, f.source_account, f.source_id, f.number, f.day, f.total,
                        f.native_org_id, f.organization,
                        f.native_store_id, f.native_partner_id, f.partner_title, f.partner_ref,
                        f.parent_ref, f.sort_at,
                        count(*) OVER()::int AS total_count
                    FROM filtered f
                    ORDER BY f.sort_at DESC NULLS LAST, f.day DESC, f.id DESC
                    LIMIT {take} OFFSET {skip}
                )
                SELECT
                    pg.id, pg.source_account, pg.source_id, pg.number, pg.day, pg.total,
                    CASE
                        WHEN pg.source_account = 'polivalko-native' THEN coalesce(pg.native_org_id, '00000000-0000-0000-0000-000000000000'::uuid)
                        ELSE coalesce(org_ref.id, '00000000-0000-0000-0000-000000000000'::uuid)
                    END AS org_id,
                    CASE
                        WHEN pg.source_account = 'polivalko-native' THEN coalesce(pg.organization, '')
                        ELSE coalesce(org_ref.title, nullif(btrim(pg.organization), ''), '')
                    END AS organization,
                    CASE
                        WHEN pg.source_account = 'polivalko-native' THEN coalesce(pg.native_store_id, '00000000-0000-0000-0000-000000000000'::uuid)
                        ELSE coalesce(st_ref.id, '00000000-0000-0000-0000-000000000000'::uuid)
                    END AS store_id,
                    CASE
                        WHEN pg.source_account = 'polivalko-native' THEN coalesce(s_nat.title, '')
                        ELSE coalesce(st_ref.title, '')
                    END AS store_title,
                    CASE
                        WHEN pg.source_account = 'polivalko-native' THEN coalesce(pg.native_partner_id, '00000000-0000-0000-0000-000000000000'::uuid)
                        ELSE coalesce(pt_ext.id, '00000000-0000-0000-0000-000000000000'::uuid)
                    END AS partner_id,
                    CASE
                        WHEN pg.source_account = 'polivalko-native' THEN coalesce(pg.partner_title, 'Кінцевий споживач')
                        ELSE coalesce(pt_ext.title, nullif(btrim(pg.partner_title), ''), 'Кінцевий споживач')
                    END AS partner_title,
                    CASE
                        WHEN pg.source_account = 'polivalko-native' THEN p_nat.phone
                        ELSE pt_ext.phone
                    END AS partner_phone,
                    pg.parent_ref,
                    d_out.details::text AS details,
                    pg.total_count
                FROM paged pg
                JOIN accounting.documents d_out ON d_out.id = pg.id
                LEFT JOIN accounting.references s_nat
                  ON pg.source_account = 'polivalko-native'
                 AND s_nat.id = pg.native_store_id
                LEFT JOIN accounting.partners p_nat
                  ON pg.source_account = 'polivalko-native'
                 AND p_nat.id = pg.native_partner_id
                LEFT JOIN accounting.references org_ref
                  ON pg.source_account <> 'polivalko-native'
                 AND org_ref.kind = 'organization'
                 AND org_ref.source_account = pg.source_account
                 AND lower(org_ref.source_id) = lower(coalesce(nullif(d_out.organization_id, ''), d_out.details->'organization'->>'external_id'))
                LEFT JOIN LATERAL (
                    SELECT sr.id, sr.title
                    FROM accounting.references sr
                    WHERE sr.kind = 'store'
                      AND sr.source_account = pg.source_account
                      AND d_out.store_ids IS NOT NULL
                      AND EXISTS (SELECT 1 FROM unnest(d_out.store_ids) sid WHERE lower(sid) = lower(sr.source_id))
                    ORDER BY sr.title, sr.id
                    LIMIT 1
                ) st_ref ON pg.source_account <> 'polivalko-native'
                LEFT JOIN LATERAL (
                    SELECT coalesce(m.id, ep.id) AS id,
                           coalesce(m.title, ep.title) AS title,
                           coalesce(m.phone, ep.phone) AS phone
                    FROM accounting.partners ep
                    LEFT JOIN accounting.partners m ON m.id = ep.merged_into
                    WHERE ep.source_account = pg.source_account
                      AND pg.partner_ref IS NOT NULL
                      AND lower(ep.source_id) = lower(pg.partner_ref)
                    LIMIT 1
                ) pt_ext ON pg.source_account <> 'polivalko-native'
                ORDER BY pg.sort_at DESC NULLS LAST, pg.day DESC, pg.id DESC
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
        Guid orgId,
        Guid storeId,
        Guid? registerId,
        CancellationToken ct)
    {
        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var registersById = registers.ToDictionary(r => r.Id);

        var openShift = await FindOpenShiftRawAsync(db, orgId, storeId, registerId, ct);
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

        var orgAccounts = await db.Database.SqlQuery<PosCounterpartyAccountDto>($"""
            SELECT id, title, kind
            FROM accounting.money_accounts
            WHERE org_id = {orgId} AND NOT is_archived
            ORDER BY kind, title, id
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
            openShift is not null ? ToShiftDto(openShift, registersById) : null,
            liveReport,
            suggestedOpening,
            cashBalance,
            recentClosedRaw.Select(r => ToShiftDto(r, registersById)).ToList(),
            orgAccounts);
    }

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
        IReadOnlyList<PosRegisterInfo>? preloadedRegisters = null)
    {
        var now = time.GetUtcNow();
        var today = day ?? PosEndpoints.KyivToday(time);

        var useShiftScope = shift is not null && day is null;
        var shiftId = useShiftScope ? shift!.Id : (Guid?)null;
        var shiftIdText = shiftId?.ToString() ?? "";
        var shiftOpenedAt = useShiftScope ? shift!.OpenedAt : (DateTimeOffset?)null;
        var shiftDayFloor = useShiftScope
            ? DateOnly.FromDateTime(shift!.OpenedAt.UtcDateTime).AddDays(-1)
            : today;
        var openingCash = useShiftScope ? shift!.OpeningCash : 0m;

        string orgTitle;
        string? storeTitle = null;
        string? orgDnTradeSourceId = null;
        string? storeDnTradeSourceId = null;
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
            var refs = await db.Database.SqlQuery<RefMetaRow>($"""
                SELECT id, title, source_account, source_id
                FROM accounting.references
                WHERE id = ANY({refIds})
                """).ToDictionaryAsync(r => r.Id, ct);
            if (refs.TryGetValue(orgId, out var orgRef))
            {
                orgTitle = orgRef.Title;
                if (string.Equals(orgRef.SourceAccount, "valko-dntrade", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(orgRef.SourceId))
                {
                    orgDnTradeSourceId = orgRef.SourceId;
                }
            }
            else
            {
                orgTitle = "";
            }

            if (storeId is { } resolvedSid && resolvedSid != Guid.Empty && refs.TryGetValue(resolvedSid, out var storeRef))
            {
                storeTitle = storeRef.Title;
                if (string.Equals(storeRef.SourceAccount, "valko-dntrade", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(storeRef.SourceId))
                {
                    storeDnTradeSourceId = storeRef.SourceId;
                }
            }
        }

        var orgTaxIds = await PosEndpoints.LoadOrgTaxIdsAsync(db, ct);
        var registers = preloadedRegisters ?? await fiscalPos.ListPosRegistersAsync(ct);
        var register = (shift?.RegisterId ?? registerId) is { } rid && rid != Guid.Empty
            ? registers.SingleOrDefault(r => r.Id == rid)
            : null;

        // Combined sales + returns aggregation in a single scan over ix_documents_pos_org_day
        var docsAgg = await db.Database.SqlQuery<SalesAndReturnsAggRow>($"""
            SELECT
                count(*) FILTER (WHERE d.entity_type = 'invoice' AND d.kind = 'out')::int AS sales_count,
                coalesce(sum(coalesce((d.details->'pos'->>'subtotal')::numeric, d.total)) FILTER (WHERE d.entity_type = 'invoice' AND d.kind = 'out'), 0) AS sales_gross,
                coalesce(sum(coalesce((d.details->'pos'->>'discountAmount')::numeric, 0)) FILTER (WHERE d.entity_type = 'invoice' AND d.kind = 'out'), 0) AS sales_discounts,
                coalesce(sum(d.total) FILTER (WHERE d.entity_type = 'invoice' AND d.kind = 'out'), 0) AS sales_total,
                coalesce(sum(coalesce((d.details->'pos'->>'cashAmount')::numeric, 0)) FILTER (WHERE d.entity_type = 'invoice' AND d.kind = 'out'), 0) AS sales_cash,
                coalesce(sum(coalesce((d.details->'pos'->>'cardAmount')::numeric, 0)) FILTER (WHERE d.entity_type = 'invoice' AND d.kind = 'out'), 0) AS sales_card,
                coalesce(sum(coalesce((d.details->'pos'->>'debtAmount')::numeric, 0)) FILTER (WHERE d.entity_type = 'invoice' AND d.kind = 'out'), 0) AS sales_debt,
                coalesce(sum(coalesce((d.details->'pos'->>'giftCertificateAmount')::numeric, 0)) FILTER (WHERE d.entity_type = 'invoice' AND d.kind = 'out'), 0) AS sales_certificate,
                count(*) FILTER (WHERE d.entity_type = 'customerReturn' AND d.kind = 'customerReturn')::int AS returns_count,
                coalesce(sum(d.total) FILTER (WHERE d.entity_type = 'customerReturn' AND d.kind = 'customerReturn'), 0) AS returns_total,
                coalesce(sum(coalesce((d.details->'pos'->>'cashAmount')::numeric, 0)) FILTER (WHERE d.entity_type = 'customerReturn' AND d.kind = 'customerReturn'), 0) AS returns_cash,
                coalesce(sum(coalesce((d.details->'pos'->>'cardAmount')::numeric, 0)) FILTER (WHERE d.entity_type = 'customerReturn' AND d.kind = 'customerReturn'), 0) AS returns_card
            FROM accounting.documents d
            WHERE d.source_account = 'polivalko-native'
              AND d.status = 'posted'
              AND d.details->>'origin' = 'pos'
              AND d.native_org_id = {orgId}
              AND ((d.entity_type = 'invoice' AND d.kind = 'out')
                   OR (d.entity_type = 'customerReturn' AND d.kind = 'customerReturn'))
              AND ({storeId}::uuid IS NULL OR d.native_store_id = {storeId}::uuid)
              AND (
                  ({useShiftScope} AND d.day >= {shiftDayFloor} AND (
                      lower(coalesce(d.details->'pos'->>'shiftId', '')) = lower({shiftIdText})
                      OR (
                          nullif(coalesce(d.details->'pos'->>'shiftId', ''), '') IS NULL
                          AND (d.details->'pos'->>'createdAt') ~ '^[0-9][0-9][0-9][0-9]-'
                          AND (d.details->'pos'->>'createdAt')::timestamptz >= {shiftOpenedAt}
                      )
                  ))
                  OR (NOT {useShiftScope} AND d.day = {today})
              )
            """).SingleAsync(ct);

        // Debt repayments aggregation
        var debtRepayAgg = await db.Database.SqlQuery<SimpleMoneyAggRow>($"""
            SELECT
                count(*)::int AS count,
                coalesce(sum(total_amount), 0) AS total,
                coalesce(sum(cash_amount), 0) AS cash,
                coalesce(sum(card_amount), 0) AS card
            FROM accounting.pos_debt_repayments
            WHERE org_id = {orgId}
              AND ({storeId}::uuid IS NULL OR store_id IS NULL OR store_id = {storeId}::uuid)
              AND (
                  ({useShiftScope} AND (shift_id = {shiftId}::uuid OR (shift_id IS NULL AND created_at >= {shiftOpenedAt})))
                  OR (NOT {useShiftScope} AND day = {today})
              )
            """).SingleAsync(ct);

        // Gift certificate sales aggregation
        var certSalesAgg = await db.Database.SqlQuery<SimpleMoneyAggRow>($"""
            SELECT
                count(*)::int AS count,
                coalesce(sum(nominal_amount), 0) AS total,
                coalesce(sum(cash_amount), 0) AS cash,
                coalesce(sum(card_amount), 0) AS card
            FROM accounting.gift_certificates
            WHERE status <> 'cancelled'
              AND org_id = {orgId}
              AND ({storeId}::uuid IS NULL OR store_id = {storeId}::uuid)
              AND (
                  ({useShiftScope} AND (shift_id = {shiftId}::uuid OR (shift_id IS NULL AND created_at >= {shiftOpenedAt})))
                  OR (NOT {useShiftScope} AND issued_day = {today})
              )
            """).SingleAsync(ct);

        // Service cash operations
        var cashOpsRaw = await db.Database.SqlQuery<CashOpRawRow>($"""
            SELECT
                c.id, c.shift_id, c.register_id, c.org_id, o.title AS organization,
                c.store_id, s.title AS store,
                c.cash_account_id, ca.title AS cash_account_title,
                c.counterparty_account_id, cp.title AS counterparty_account_title,
                c.kind, c.amount, c.reason, c.day, c.created_at, c.created_by,
                c.fiscal_receipt_id, c.fiscal_code, c.fiscal_url, c.fiscal_error
            FROM accounting.pos_cash_operations c
            JOIN accounting.references o ON o.id = c.org_id
            JOIN accounting.references s ON s.id = c.store_id
            JOIN accounting.money_accounts ca ON ca.id = c.cash_account_id
            LEFT JOIN accounting.money_accounts cp ON cp.id = c.counterparty_account_id
            WHERE c.org_id = {orgId}
              AND ({storeId}::uuid IS NULL OR c.store_id = {storeId}::uuid)
              AND (
                  ({useShiftScope} AND (c.shift_id = {shiftId}::uuid OR (c.shift_id IS NULL AND c.created_at >= {shiftOpenedAt})))
                  OR (NOT {useShiftScope} AND c.day = {today})
              )
            ORDER BY c.created_at DESC, c.id DESC
            """).ToListAsync(ct);

        var cashOps = cashOpsRaw.Select(ToCashOpDto).ToList();

        // Include synced DNTrade receipts, returns and cash orders in daily summaries (when no native POS shift is open or a date is selected).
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

        if (!useShiftScope && orgDnTradeSourceId is not null)
        {
            var dnTradeAgg = await db.Database.SqlQuery<SalesAndReturnsAggRow>($"""
                SELECT
                    count(*) FILTER (WHERE d.entity_type = 'receipt')::int AS sales_count,
                    coalesce(sum(abs(d.total) + disc.amount) FILTER (WHERE d.entity_type = 'receipt'), 0) AS sales_gross,
                    coalesce(sum(disc.amount) FILTER (WHERE d.entity_type = 'receipt'), 0) AS sales_discounts,
                    coalesce(sum(abs(d.total)) FILTER (WHERE d.entity_type = 'receipt'), 0) AS sales_total,
                    coalesce(sum(
                        CASE lower(coalesce(d.details->>'payment_type', 'cash'))
                            WHEN 'cashless' THEN 0::numeric
                            WHEN 'mixed' THEN GREATEST(0::numeric, abs(d.total) - LEAST(abs(d.total), GREATEST(0::numeric,
                                CASE WHEN (d.details->>'cashless') ~ '^-?[0-9]+(\.[0-9]+)?$' THEN (d.details->>'cashless')::numeric ELSE 0::numeric END)))
                            ELSE abs(d.total)
                        END
                    ) FILTER (WHERE d.entity_type = 'receipt'), 0) AS sales_cash,
                    coalesce(sum(
                        CASE lower(coalesce(d.details->>'payment_type', 'cash'))
                            WHEN 'cashless' THEN abs(d.total)
                            WHEN 'mixed' THEN LEAST(abs(d.total), GREATEST(0::numeric,
                                CASE WHEN (d.details->>'cashless') ~ '^-?[0-9]+(\.[0-9]+)?$' THEN (d.details->>'cashless')::numeric ELSE 0::numeric END))
                            ELSE 0::numeric
                        END
                    ) FILTER (WHERE d.entity_type = 'receipt'), 0) AS sales_card,
                    0::numeric AS sales_debt,
                    0::numeric AS sales_certificate,
                    count(*) FILTER (WHERE d.entity_type = 'customerReturn')::int AS returns_count,
                    coalesce(sum(abs(d.total)) FILTER (WHERE d.entity_type = 'customerReturn'), 0) AS returns_total,
                    coalesce(sum(
                        CASE WHEN lower(coalesce(d.details->>'payment_type', 'cash')) = 'cashless' THEN 0::numeric ELSE abs(d.total) END
                    ) FILTER (WHERE d.entity_type = 'customerReturn'), 0) AS returns_cash,
                    coalesce(sum(
                        CASE WHEN lower(coalesce(d.details->>'payment_type', 'cash')) = 'cashless' THEN abs(d.total) ELSE 0::numeric END
                    ) FILTER (WHERE d.entity_type = 'customerReturn'), 0) AS returns_card
                FROM accounting.documents d
                LEFT JOIN LATERAL (
                    SELECT coalesce(sum(
                        CASE WHEN (item->>'discount_total') ~ '^[0-9]+(\.[0-9]+)?$' THEN (item->>'discount_total')::numeric ELSE 0::numeric END
                    ), 0) AS amount
                    FROM jsonb_array_elements(
                        CASE WHEN d.entity_type = 'receipt' AND jsonb_typeof(d.details->'products') = 'array'
                             THEN d.details->'products'
                             ELSE '[]'::jsonb
                        END
                    ) AS item
                ) disc ON true
                WHERE d.source_account = 'valko-dntrade'
                  AND d.entity_type IN ('receipt', 'customerReturn')
                  AND d.day = {today}
                  AND d.total IS NOT NULL
                  AND lower(btrim(coalesce(nullif(d.currency, ''), d.details->>'currency_iso', 'uah'))) IN ('', '0', 'uah', '980')
                  AND lower(btrim(coalesce(nullif(d.status, ''), d.details->>'status', ''))) IN ('active', 'активна', 'активний', 'posted')
                  AND lower(btrim(coalesce(d.details->>'status', ''))) NOT IN (
                      'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                      'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                  )
                  AND lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id', '')) = lower({orgDnTradeSourceId})
                  AND (
                      {storeDnTradeSourceId}::text IS NULL
                      OR coalesce(array_length(d.store_ids, 1), 0) = 0
                      OR EXISTS (SELECT 1 FROM unnest(d.store_ids) AS sid WHERE lower(sid) = lower({storeDnTradeSourceId}))
                  )
                """).SingleAsync(ct);

            salesCount += dnTradeAgg.SalesCount;
            salesGross += dnTradeAgg.SalesGross;
            salesDiscounts += dnTradeAgg.SalesDiscounts;
            salesTotal += dnTradeAgg.SalesTotal;
            salesCash += dnTradeAgg.SalesCash;
            salesCard += dnTradeAgg.SalesCard;
            returnsCount += dnTradeAgg.ReturnsCount;
            returnsTotal += dnTradeAgg.ReturnsTotal;
            returnsCash += dnTradeAgg.ReturnsCash;
            returnsCard += dnTradeAgg.ReturnsCard;

            var dnTradeCashOrders = await db.Database.SqlQuery<DnTradeCashOrderRow>($"""
                SELECT
                    d.id,
                    CASE WHEN lower(coalesce(d.kind, '')) IN ('in', 'in_start') THEN 'cash_in' ELSE 'cash_out' END AS kind,
                    round(abs(d.total), 2) AS amount,
                    coalesce(nullif(btrim(d.number), ''), d.source_id) AS number,
                    d.day,
                    nullif(btrim(d.details->>'date'), '') AS raw_date,
                    nullif(btrim(d.details->'cost'->>'title'), '') AS cost_title,
                    nullif(btrim(d.details->>'note'), '') AS note,
                    nullif(btrim(d.details->'user'->>'name'), '') AS user_name
                FROM accounting.documents d
                WHERE d.source_account = 'valko-dntrade'
                  AND d.entity_type = 'cashOrder'
                  AND lower(coalesce(d.kind, '')) IN ('in', 'in_start', 'correct', 'out', 'costs_out', 'advance')
                  AND d.day = {today}
                  AND d.total IS NOT NULL
                  AND abs(d.total) > 0
                  AND lower(btrim(coalesce(nullif(d.currency, ''), d.details->>'currency_iso', 'uah'))) IN ('', '0', 'uah', '980')
                  AND lower(btrim(coalesce(nullif(d.status, ''), d.details->>'status', ''))) IN ('active', 'активна', 'активний', 'posted')
                  AND lower(btrim(coalesce(d.details->>'status', ''))) NOT IN (
                      'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                      'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                  )
                  AND lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id', '')) = lower({orgDnTradeSourceId})
                  AND (
                      {storeDnTradeSourceId}::text IS NULL
                      OR coalesce(array_length(d.store_ids, 1), 0) = 0
                      OR EXISTS (SELECT 1 FROM unnest(d.store_ids) AS sid WHERE lower(sid) = lower({storeDnTradeSourceId}))
                  )
                ORDER BY d.id DESC
                """).ToListAsync(ct);

            if (dnTradeCashOrders.Count > 0)
            {
                var resolvedStoreId = storeId ?? Guid.Empty;
                var resolvedStoreTitle = storeTitle ?? "";
                foreach (var co in dnTradeCashOrders)
                {
                    cashOps.Add(ToDnTradeCashOpDto(co, orgId, orgTitle, resolvedStoreId, resolvedStoreTitle));
                }
                cashOps = cashOps
                    .OrderByDescending(x => x.CreatedAt)
                    .ThenByDescending(x => x.Id)
                    .ToList();
            }
        }

        var cashInOps = cashOps.Where(x => x.Kind == "cash_in").ToList();
        var cashOutOps = cashOps.Where(x => x.Kind == "cash_out").ToList();
        var cashInTotal = cashInOps.Sum(x => x.Amount);
        var cashOutTotal = cashOutOps.Sum(x => x.Amount);

        var netCashReceipts = salesCash + debtRepayAgg.Cash + certSalesAgg.Cash - returnsCash;
        var netCardReceipts = salesCard + debtRepayAgg.Card + certSalesAgg.Card - returnsCard;
        var expectedCashInDrawer = openingCash + netCashReceipts + cashInTotal - cashOutTotal;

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
            : $"Зведення за {today:dd.MM.yyyy}";

        return new PosXReportDto(
            shiftId,
            scopeLabel,
            now,
            shiftOpenedAt,
            null,
            orgId,
            orgTitle,
            orgTaxIds.GetValueOrDefault(orgId),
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
            cbError);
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
                c.fiscal_receipt_id, c.fiscal_code, c.fiscal_url, c.fiscal_error
            FROM accounting.pos_cash_operations c
            JOIN accounting.references o ON o.id = c.org_id
            JOIN accounting.references s ON s.id = c.store_id
            JOIN accounting.money_accounts ca ON ca.id = c.cash_account_id
            LEFT JOIN accounting.money_accounts cp ON cp.id = c.counterparty_account_id
            WHERE c.id = {id}
            """).SingleOrDefaultAsync(ct);

    private static PosStoreShiftDto ToShiftDto(ShiftRawRow row, Dictionary<Guid, PosRegisterInfo> registersById)
    {
        PosXReportDto? snapshot = null;
        if (!string.IsNullOrWhiteSpace(row.ClosingSnapshot))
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
            row.CashAccountId,
            row.BankAccountId,
            row.Status,
            row.OpenedAt,
            row.OpenedBy,
            row.OpeningCash,
            row.OpeningNote,
            row.ClosedAt,
            row.ClosedBy,
            row.ExpectedClosingCash,
            row.ClosingCash,
            row.CashDifference,
            row.ClosingNote,
            row.CheckboxShiftId,
            snapshot);
    }

    private static PosCashOperationDto ToCashOpDto(CashOpRawRow r) =>
        new(
            r.Id, r.ShiftId, r.RegisterId, r.OrgId, r.Organization,
            r.StoreId, r.Store, r.CashAccountId, r.CashAccountTitle,
            r.CounterpartyAccountId, r.CounterpartyAccountTitle,
            r.Kind, r.Amount, r.Reason, r.Day, r.CreatedAt, r.CreatedBy,
            r.FiscalReceiptId, r.FiscalCode, r.FiscalUrl, r.FiscalError);

    private static PosCashOperationDto ToDnTradeCashOpDto(
        DnTradeCashOrderRow row,
        Guid orgId,
        string orgTitle,
        Guid storeId,
        string storeTitle)
    {
        var prefix = row.Kind == "cash_in" ? $"ПКО №{row.Number}" : $"ВКО №{row.Number}";
        var detail = string.Join(" · ", new[] { row.CostTitle, row.Note }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var reason = string.IsNullOrEmpty(detail) ? $"{prefix} (DNTrade)" : $"{prefix} · {detail}";
        if (reason.Length > 300) reason = reason[..300];

        var createdBy = !string.IsNullOrWhiteSpace(row.UserName)
            ? $"{row.UserName} · DNTrade"
            : "DNTrade";

        return new PosCashOperationDto(
            Id: row.Id,
            ShiftId: null,
            RegisterId: null,
            OrgId: orgId,
            Organization: orgTitle,
            StoreId: storeId,
            Store: storeTitle,
            CashAccountId: Guid.Empty,
            CashAccountTitle: "Каса (DNTrade)",
            CounterpartyAccountId: null,
            CounterpartyAccountTitle: null,
            Kind: row.Kind,
            Amount: row.Amount,
            Reason: reason,
            Day: row.Day,
            CreatedAt: ParseDnTradeTimestamp(row.RawDate, row.Day),
            CreatedBy: createdBy,
            FiscalReceiptId: null,
            FiscalCode: null,
            FiscalUrl: null,
            FiscalError: null,
            SourceAccount: "valko-dntrade");
    }

    internal static DateTimeOffset ParseDnTradeTimestamp(string? rawDate, DateOnly fallbackDay)
    {
        if (!string.IsNullOrWhiteSpace(rawDate))
        {
            var trimmed = rawDate.Trim();
            if ((trimmed.Contains('Z') || trimmed.Contains('+'))
                && DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant))
            {
                return instant;
            }

            if (DateTime.TryParseExact(
                    trimmed,
                    ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm"],
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var localWall))
            {
                var unspec = DateTime.SpecifyKind(localWall, DateTimeKind.Unspecified);
                return new DateTimeOffset(unspec, KyivTime.Zone.GetUtcOffset(unspec)).ToUniversalTime();
            }
        }

        return KyivTime.StartOfDay(fallbackDay);
    }
}
