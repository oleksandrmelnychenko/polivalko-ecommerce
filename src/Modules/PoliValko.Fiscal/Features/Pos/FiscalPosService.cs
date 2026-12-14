using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PoliValko.Fiscal.Configuration;
using PoliValko.Fiscal.Contracts;
using PoliValko.Fiscal.Features.Settings;
using PoliValko.Fiscal.Integrations.Checkbox;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Fiscal.Features.Pos;

internal sealed class FiscalPosService(
    PoliValkoDbContext db,
    FiscalGateway gateway,
    IHttpClientFactory http,
    IOptions<FiscalOptions> options,
    TimeProvider time) : IFiscalPosService
{
    public async Task<IReadOnlyList<PosRegisterInfo>> ListPosRegistersAsync(CancellationToken ct)
    {
        var (_, registers) = await FiscalRegistersEndpoints.LoadOrBootstrapAsync(db, gateway, ct);
        if (registers.Count == 0) return [];

        var orgIds = registers.Where(r => r.OrgId.HasValue).Select(r => r.OrgId!.Value).Distinct().ToList();
        var orgTitles = new Dictionary<Guid, string>();
        if (orgIds.Count > 0)
        {
            var rows = await db.Database.SqlQuery<OrgTitleRow>($"""
                SELECT id, title FROM accounting.references WHERE kind = 'organization' AND id = ANY({orgIds})
                """).ToListAsync(ct);
            foreach (var row in rows)
            {
                orgTitles[row.Id] = row.Title;
            }
        }

        return registers
            .OrderByDescending(r => r.ActiveInPos && r.Enabled)
            .ThenByDescending(r => r.IsEcommerce)
            .ThenBy(r => r.Label, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => new PosRegisterInfo(
                r.Id,
                r.OrgId,
                r.OrgId is { } oid && orgTitles.TryGetValue(oid, out var title) ? title : null,
                r.Label,
                r.IsEcommerce,
                r.ActiveInPos && r.Enabled,
                r.Enabled,
                HasKeys(r),
                r.FiscalNumber))
            .ToList();
    }

    public async Task<PosReceiptResult> IssuePosReceiptAsync(Guid registerId, PosReceiptRequest request, CancellationToken ct)
    {
        var (_, keys, useStub) = await ResolveAsync(registerId, ct);
        if (useStub)
        {
            var suffix = request.ReceiptId.ToString("N")[..10].ToUpperInvariant();
            return new PosReceiptResult($"stub-{request.ReceiptId:N}", $"TEST-{suffix}", null, IsStub: true);
        }

        var issued = await CreateProvider(keys!).IssuePosAsync(request, ct);
        return new PosReceiptResult(issued.ProviderReceiptId, issued.FiscalCode, issued.Url, IsStub: false);
    }

    public async Task<PosReceiptResult> IssueReturnReceiptAsync(Guid registerId, PosReceiptRequest request, CancellationToken ct)
    {
        var (_, keys, useStub) = await ResolveAsync(registerId, ct);
        if (useStub)
        {
            var suffix = request.ReceiptId.ToString("N")[..10].ToUpperInvariant();
            return new PosReceiptResult($"stub-ret-{request.ReceiptId:N}", $"TEST-RET-{suffix}", null, IsStub: true);
        }

        var issued = await CreateProvider(keys!).IssuePosReturnAsync(request, ct);
        return new PosReceiptResult(issued.ProviderReceiptId, issued.FiscalCode, issued.Url, IsStub: false);
    }

    public async Task<PosReceiptResult> IssueServiceReceiptAsync(Guid registerId, Guid receiptId, decimal signedCashAmount, CancellationToken ct)
    {
        var (_, keys, useStub) = await ResolveAsync(registerId, ct);
        if (useStub)
        {
            var suffix = receiptId.ToString("N")[..10].ToUpperInvariant();
            var prefix = signedCashAmount >= 0 ? "TEST-IN-" : "TEST-OUT-";
            return new PosReceiptResult($"stub-srv-{receiptId:N}", $"{prefix}{suffix}", null, IsStub: true);
        }

        var issued = await CreateProvider(keys!).IssueServiceReceiptAsync(receiptId, signedCashAmount, ct);
        return new PosReceiptResult(issued.ProviderReceiptId, issued.FiscalCode, issued.Url, IsStub: false);
    }

    public async Task<PosXReportResult> CreateXReportAsync(Guid registerId, CancellationToken ct)
    {
        var (register, keys, useStub) = await ResolveAsync(registerId, ct);
        if (useStub)
        {
            var now = time.GetUtcNow();
            var stubText = $"X-ЗВІТ (ТЕСТОВИЙ РЕЖИМ ПРРО)\nКаса: {register.Label}\nДата: {now:dd.MM.yyyy HH:mm}\n--- Сформовано в тестовому режимі ---";
            return new PosXReportResult(Guid.CreateVersion7(), 1, now, stubText, IsStub: true);
        }

        var report = await CreateProvider(keys!).CreateXReportAsync(ct);
        return new PosXReportResult(report.ReportId, report.Serial, report.CreatedAt, report.Text, IsStub: false);
    }

    public async Task<PosShiftStatus> GetShiftStatusAsync(Guid registerId, CancellationToken ct)
    {
        var (register, keys, useStub) = await ResolveAsync(registerId, ct);
        if (useStub)
        {
            return new PosShiftStatus(register.Id, "OPENED", null, time.GetUtcNow(), IsStub: true, CashBalance: null);
        }

        var status = await CreateProvider(keys!).GetShiftStatusAsync(ct);
        return new PosShiftStatus(register.Id, status.Status, status.ShiftId, status.OpenedAt, IsStub: false, status.CashBalance);
    }

    public async Task<PosShiftStatus> OpenShiftAsync(Guid registerId, CancellationToken ct)
    {
        var (register, keys, useStub) = await ResolveAsync(registerId, ct);
        if (useStub)
        {
            return new PosShiftStatus(register.Id, "OPENED", Guid.CreateVersion7(), time.GetUtcNow(), IsStub: true, CashBalance: 0m);
        }

        var status = await CreateProvider(keys!).OpenShiftAsync(ct);
        return new PosShiftStatus(register.Id, status.Status, status.ShiftId, status.OpenedAt, IsStub: false, status.CashBalance);
    }

    public async Task<PosShiftStatus> CloseShiftAsync(Guid registerId, CancellationToken ct)
    {
        var (register, keys, useStub) = await ResolveAsync(registerId, ct);
        if (useStub)
        {
            return new PosShiftStatus(register.Id, "CLOSED", null, null, IsStub: true, CashBalance: 0m);
        }

        var status = await CreateProvider(keys!).CloseShiftAsync(ct);
        return new PosShiftStatus(register.Id, status.Status, status.ShiftId, status.OpenedAt, IsStub: false, status.CashBalance);
    }

    internal async Task<CheckboxFiscalProvider.ShiftStatusResult> RunStoreShiftAsync(
        Guid registerId, DateTimeOffset cutoff, bool opening, CancellationToken ct)
    {
        var (_, keys, stub) = await ResolveAsync(registerId, ct);
        if (stub || keys is null) throw new InvalidOperationException("Для автоматичної зміни потрібна каса Checkbox.");
        return await CreateProvider(keys).ScheduleShiftAsync(cutoff, opening, ct);
    }

    private async Task<(StoredFiscalRegister Register, CheckboxKeys? Keys, bool UseStub)> ResolveAsync(Guid registerId, CancellationToken ct)
    {
        var (_, registers) = await FiscalRegistersEndpoints.LoadOrBootstrapAsync(db, gateway, ct);
        var register = registers.SingleOrDefault(r => r.Id == registerId)
            ?? throw new KeyNotFoundException("Обраний ПРРО не знайдено.");

        var stubAvailable = FiscalGateway.Normalize(options.Value.Provider) == FiscalGateway.Stub;
        if (!register.Enabled)
        {
            if (stubAvailable)
            {
                return (register, null, true);
            }

            throw new InvalidOperationException($"ПРРО «{register.Label}» вимкнено в налаштуваннях.");
        }

        if (HasKeys(register))
        {
            var license = gateway.Unprotect(register.ProtectedLicenseKey!);
            var password = gateway.Unprotect(register.ProtectedPassword!);
            return (register, new CheckboxKeys(license, register.CashierLogin!, password), false);
        }

        if (stubAvailable)
        {
            return (register, null, true);
        }

        throw new InvalidOperationException($"Для ПРРО «{register.Label}» не задано ключі Checkbox.");
    }

    private CheckboxFiscalProvider CreateProvider(CheckboxKeys keys) =>
        new(http.CreateClient(FiscalSettingsEndpoints.CheckClient), options, new FixedCheckboxCredentials(keys), time);

    private static bool HasKeys(StoredFiscalRegister r) =>
        !string.IsNullOrWhiteSpace(r.ProtectedLicenseKey)
        && !string.IsNullOrWhiteSpace(r.CashierLogin)
        && !string.IsNullOrWhiteSpace(r.ProtectedPassword);
}
