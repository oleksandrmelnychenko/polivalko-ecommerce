namespace PoliValko.Fiscal.Contracts;

public sealed record PosRegisterInfo(
    Guid Id,
    Guid? OrgId,
    string? Organization,
    string Label,
    bool IsEcommerce,
    bool ActiveInPos,
    bool Enabled,
    bool HasKeys,
    string? FiscalNumber);

public sealed record PosReceiptGood(
    string Code,
    string Name,
    decimal Quantity,
    decimal UnitPrice);

public sealed record PosReceiptPayment(
    string Type,
    decimal Amount,
    string? Label = null);

public sealed record PosReceiptRequest(
    Guid ReceiptId,
    string Header,
    IReadOnlyList<PosReceiptGood> Goods,
    IReadOnlyList<PosReceiptPayment> Payments);

public sealed record PosReceiptResult(
    string ProviderReceiptId,
    string? FiscalCode,
    string? ReceiptUrl,
    bool IsStub);

public sealed record PosShiftStatus(
    Guid RegisterId,
    string Status,
    Guid? ShiftId,
    DateTimeOffset? OpenedAt,
    bool IsStub,
    decimal? CashBalance = null);

public sealed record PosXReportResult(
    Guid? ReportId,
    long? Serial,
    DateTimeOffset CreatedAt,
    string? Text,
    bool IsStub);

public interface IFiscalPosService
{
    Task<IReadOnlyList<PosRegisterInfo>> ListPosRegistersAsync(CancellationToken ct);

    Task<PosReceiptResult> IssuePosReceiptAsync(Guid registerId, PosReceiptRequest request, CancellationToken ct);

    Task<PosReceiptResult> IssueReturnReceiptAsync(Guid registerId, PosReceiptRequest request, CancellationToken ct);

    Task<PosReceiptResult> IssueServiceReceiptAsync(Guid registerId, Guid receiptId, decimal signedCashAmount, CancellationToken ct);

    Task<PosXReportResult> CreateXReportAsync(Guid registerId, CancellationToken ct);

    Task<PosShiftStatus> GetShiftStatusAsync(Guid registerId, CancellationToken ct);

    Task<PosShiftStatus> OpenShiftAsync(Guid registerId, CancellationToken ct);

    Task<PosShiftStatus> CloseShiftAsync(Guid registerId, CancellationToken ct);
}
