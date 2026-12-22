using Microsoft.AspNetCore.Mvc;

namespace PoliValko.Console.Features.Accounting;

public sealed record RegisterPage<T>(List<T> Items, int Total);
public sealed record PartnerRow(Guid Id, string Title, string? Kind, string SourceAccount, string SourceId, string? Category,
    string? SourceTitle, string? Note, Guid? MergedInto, string? Phone = null, decimal DiscountPercent = 0m);
public sealed record DocumentRow(Guid Id, string EntityType, string? Kind, string? Number, DateOnly? Day, string? Status,
    string SourceAccount, string SourceId, string? Organization, string? OrganizationId,
    string? PartnerTitle, string? PartnerRef, Guid? PartnerId, string? Agreement,
    string? Currency, string? Amount, string? ParentRef, string? ParentKind, string? Paid, string? Due, string? PaymentStatus);
public sealed record LineRow(long Position, string? ProductRef, string? Product, string? Sku, string? StoreRef,
    string? Store, string? Quantity, string? Price, string? Total, Guid? CatalogId,
    string? Barcode = null, string? Unit = null, string? RetailPrice = null);
public sealed record DocumentCard(DocumentRow Document, List<LineRow> Lines, List<DocumentRow> Parents, List<DocumentRow> Related);
public sealed record BalanceReport(Guid Id, string SourceAccount, string SourceId, DateOnly? Day, string? CapturedAt, Guid? OpeningReportId);
public sealed record BalanceRow(long Position, bool Footer, string? PartnerTitle, string? Account, string? Opening,
    string? Incoming, string? Outgoing, string? Closing, string? Difference, string?[] SourceAmounts,
    long? HeadingPosition, Guid? LinkedPartner, Guid? Candidate, int CandidateCount, Guid? OpeningId, bool HeadingConfirmed,
    string? PartnerName, string? PartnerCategory, bool RowLinked);
public sealed record AgreementRow(string? Id, string? Title, string? Currency);
public sealed record PartnerCard(PartnerRow Partner, List<AgreementRow> Agreements, List<PartnerRow> Merged, List<PartnerRow> DistinctFrom, bool Archived = false);
public sealed record ProductMovement(Guid DocumentId, int Position, DateOnly? Day, string? Number, string? EntityType,
    string? Kind,string? Status,string? Title,string? Sku,string? Store,string? Quantity,string? Price,string? Total,string? Currency,
    string? Author = null, string? CreatedBy = null);
public sealed record PartnerReconciliationRow(DateOnly Day, string Title, string Debit, string Credit);
public sealed record PartnerReconciliationSection(Guid? OrgId, string Organization, string Currency,
    string OpeningBalance, string TotalDebit, string TotalCredit, string ClosingBalance, List<PartnerReconciliationRow> Rows);
public sealed record PartnerReconciliationDto(Guid PartnerId, string PartnerTitle, DateOnly? From, DateOnly? To,
    List<PartnerReconciliationSection> Sections);
public sealed record AccountingProductLookupDto(Guid Id, string Name, string Sku, string? Barcode, string Unit,
    decimal? RetailPrice, decimal? LastPurchasePrice, bool ExactMatch,
    decimal? WarehouseStock = null, decimal? ReservedStock = null);
public sealed record AccountingDocumentsQuery(
    [FromQuery(Name = "register")] string? Register = null,
    [FromQuery(Name = "partnerId")] Guid? PartnerId = null,
    [FromQuery(Name = "q")] string? Q = null,
    [FromQuery(Name = "status")] string? Status = null,
    [FromQuery(Name = "from")] DateOnly? From = null,
    [FromQuery(Name = "to")] DateOnly? To = null,
    [FromQuery(Name = "queue")] string? Queue = null,
    [FromQuery(Name = "page")] int? Page = null,
    [FromQuery(Name = "pageSize")] int? PageSize = null,
    [FromQuery(Name = "orgId")] Guid? OrgId = null,
    [FromQuery(Name = "org")] Guid? Org = null,
    [FromQuery(Name = "storeId")] Guid? StoreId = null,
    [FromQuery(Name = "store")] Guid? Store = null,
    [FromQuery(Name = "paymentStatus")] string? PaymentStatus = null,
    [FromQuery(Name = "sourceAccount")] string? SourceAccount = null,
    [FromQuery(Name = "minAmount")] decimal? MinAmount = null,
    [FromQuery(Name = "maxAmount")] decimal? MaxAmount = null,
    [FromQuery(Name = "type")] string? Type = null,
    [FromQuery(Name = "sort")] string? Sort = null);
