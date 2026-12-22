using System.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Console.Features.Accounting;

public static partial class AccountingRegisters
{
    public static void MapAccountingRegisters(this RouteGroupBuilder console)
    {
        var operations = console.MapGroup("/accounting").WithTags("Accounting").RequireStaff(PermissionKeys.AccountingView);
        operations.AddEndpointFilter((context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return next(context);
        });
        // Shared till lookups. Additional operations below have their own role checks.
        OrganizationRequisites.Map(operations);
        MoneyAccounts.MapOptions(operations);
        var trade = operations.MapGroup(string.Empty)
            .RequireAuthorization(PermissionRequirement.PolicyName([PermissionKeys.Trade]));
        var group = operations.MapGroup(string.Empty).RequireAuthorization(StaffPolicies.Admin);
        trade.MapGet("/partners", Partners).WithName("ConsoleAccountingPartners").Produces<RegisterPage<PartnerRow>>();
        group.MapGet("/partners/{id:guid}", PartnerDetail).WithName("ConsoleAccountingPartner").Produces<PartnerCard>();
        group.MapGet("/partners/{id:guid}/reconciliation", PartnerReconciliation)
            .WithName("ConsoleAccountingPartnerReconciliation").Produces<PartnerReconciliationDto>();
        trade.MapGet("/references", async (PoliValkoDbContext db, CancellationToken ct) => new {
            Organizations = await AccountingEntry.Organizations(db).OrderBy(x => x.Title).ThenBy(x => x.Id).ToListAsync(ct),
            Stores = await AccountingEntry.Stores(db).OrderBy(x => x.Title).ThenBy(x => x.Id).ToListAsync(ct)
        }).WithName("ConsoleAccountingReferences");
        group.MapPost("/references/organizations", AccountingEntry.CreateOrganization)
            .WithName("ConsoleCreateAccountingOrganization").RequirePermission(PermissionKeys.AccountingEdit).Produces<RegisterReference>();
        group.MapPut("/references/organizations/{id:guid}", AccountingEntry.UpdateOrganization)
            .WithName("ConsoleUpdateAccountingOrganization").RequirePermission(PermissionKeys.AccountingEdit).Produces<RegisterReference>();
        group.MapPost("/references/stores", AccountingEntry.CreateStore)
            .WithName("ConsoleCreateAccountingStore").RequirePermission(PermissionKeys.AccountingEdit).Produces<RegisterReference>();
        group.MapPut("/references/stores/{id:guid}", AccountingEntry.UpdateStore)
            .WithName("ConsoleUpdateAccountingStore").RequirePermission(PermissionKeys.AccountingEdit).Produces<RegisterReference>();
        trade.MapGet("/documents", Documents).WithName("ConsoleAccountingDocuments").Produces<RegisterPage<DocumentRow>>();
        trade.MapGet("/documents/{id:guid}", Card).WithName("ConsoleAccountingDocument").Produces<DocumentCard>();
        trade.MapGet("/products", Products).WithName("ConsoleAccountingProducts").Produces<List<AccountingProductLookupDto>>();
        var history = operations.MapGroup(string.Empty)
            .RequireAuthorization(PermissionRequirement.PolicyName([PermissionKeys.ProductHistoryView]))
            .RequireAuthorization(PermissionRequirement.PolicyName([PermissionKeys.ProductsView]));
        history.MapGet("/product-changes/{id:guid}", ProductChanges).WithName("ConsoleProductChanges").Produces<RegisterPage<ProductChange>>();
        history.MapGet("/product-changes", ProductChangesByReference).WithName("ConsoleProductChangesByReference").Produces<RegisterPage<ProductChange>>();
        history.MapGet("/product-history", ProductHistory).WithName("ConsoleAccountingProductHistory").Produces<RegisterPage<ProductMovement>>();
        group.MapGet("/balance-reports", Reports).WithName("ConsoleAccountingBalanceReports");
        group.MapGet("/balance-reports/{id:guid}", Balances).WithName("ConsoleAccountingBalances").Produces<List<BalanceRow>>();
        group.MapPut("/balance-reports/{id:guid}/partner", AccountingEntry.LinkPartner)
            .WithName("ConsoleLinkBalancePartner").RequirePermission(PermissionKeys.AccountingEdit);
        group.MapPut("/balance-reports/{id:guid}/rows/{position:long}/partner", AccountingEntry.LinkRow)
            .WithName("ConsoleLinkBalanceRowPartner").RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        group.MapPost("/balance-reports/{id:guid}/partner-links", AccountingEntry.LinkAllCandidates)
            .WithName("ConsoleLinkBalanceCandidates").RequirePermission(PermissionKeys.AccountingEdit).Produces<int>();
        trade.MapPost("/partners", AccountingEntry.CreatePartner).WithName("ConsoleCreateAccountingPartner").RequirePermission(PermissionKeys.AccountingEdit);
        group.MapPut("/partners/{id:guid}/profile", AccountingEntry.UpdatePartnerProfile).WithName("ConsoleUpdateAccountingPartnerProfile")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        group.MapPost("/partners/names", AccountingEntry.RenamePartners).WithName("ConsoleRenameAccountingPartners")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<int>();
        trade.MapPost("/drafts", AccountingEntry.CreateDraft).WithName("ConsoleCreateInvoiceDraft").RequirePermission(PermissionKeys.AccountingEdit);
        trade.MapPut("/drafts/{id:guid}", AccountingEntry.UpdateDraft).WithName("ConsoleUpdateInvoiceDraft").RequirePermission(PermissionKeys.AccountingEdit);
        trade.MapDelete("/drafts/{id:guid}", AccountingEntry.DeleteDraft).WithName("ConsoleDeleteInvoiceDraft")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        InvoiceWorkflow.Map(group, trade);
        LateSupplierInvoices.Map(trade);
        trade.MapGet("/documents/{id:guid}/operations", InvoiceWorkflow.State).WithName("ConsoleInvoiceState").Produces<InvoiceState>();
        SupplierReturns.Map(trade, group);
        SalesOffers.Map(group);
        RecommendationOfferWorkflow.Map(group);
        InventoryReview.Map(trade);
        PartnerOpenings.Map(group);
        StockOperations.Map(trade);
        PartnerMerges.Map(group);
        PartnerCleanup.Map(group);
        MoneyAccounts.Map(group);
        ExpenseConstructor.Map(group, operations);
        AcquiringStatements.Map(group);
        OrganizationTaxProfiles.Map(group);
        TaxIncomeRegister.Map(group);
        SettlementOffsets.Map(group);
        SupplierOffers.Map(group, trade);
        SupplierLinks.Map(group);
        DropshipWorkflow.Map(trade);
        CrossdockWorkflow.Map(trade);
        PaymentBills.Map(trade);
    }

    private static IQueryable<DocumentRow> AllDocuments(PoliValkoDbContext db) =>
        db.Database.SqlQuery<DocumentRow>($"""
            SELECT d.*, ps.paid::text AS paid, ps.due::text AS due, ps.payment_status
            FROM accounting.document_register d
            LEFT JOIN accounting.document_payment_status ps ON ps.document_id = d.id
            """);

    private static IQueryable<PartnerRow> AllPartners(PoliValkoDbContext db) =>
        db.Database.SqlQuery<PartnerRow>($"""
            SELECT id,title,kind,source_account,source_id,details->'category'->>'title' AS category,source_title,note,merged_into,phone,discount_percent
            FROM accounting.partners
            """);

    private sealed record PartnerSearchPagedRow(Guid Id, string Title, string? Kind, string SourceAccount, string SourceId, string? Category,
        string? SourceTitle, string? Note, Guid? MergedInto, string? Phone, decimal DiscountPercent, int TotalCount)
    {
        public PartnerRow ToDto() => new(Id, Title, Kind, SourceAccount, SourceId, Category, SourceTitle, Note, MergedInto, Phone, DiscountPercent);
    }

    private sealed record DocumentSearchPagedRow(Guid Id, string EntityType, string? Kind, string? Number, DateOnly? Day, string? Status,
        string SourceAccount, string SourceId, string? Organization, string? OrganizationId,
        string? PartnerTitle, string? PartnerRef, Guid? PartnerId, string? Agreement,
        string? Currency, string? Amount, string? ParentRef, string? ParentKind, string? Paid, string? Due, string? PaymentStatus,
        int TotalCount)
    {
        public DocumentRow ToDto() => new(Id, EntityType, Kind, Number, Day, Status, SourceAccount, SourceId, Organization, OrganizationId,
            PartnerTitle, PartnerRef, PartnerId, Agreement, Currency, Amount, ParentRef, ParentKind, Paid, Due, PaymentStatus);
    }

    private static bool InvalidPage(int page, string? q) => page is < 1 or > 1_000_000 || q is { Length: > 160 };

    private static IResult Invalid() => Results.BadRequest(new { title = "Перевірте параметри фільтра." });

    private static async Task<IResult> Page<T>(PoliValkoDbContext db, IQueryable<T> rows, int page, int pageSize, CancellationToken ct)
    {
        var size = AccountingSearch.ClampPageSize(pageSize);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var total = await rows.CountAsync(ct);
        var items = await rows.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new RegisterPage<T>(items, total));
    }

    private static async Task<IResult> Card(Guid id, PoliValkoDbContext db, HttpContext http, CancellationToken ct)
    {
        var admin = await http.IsStaffAdminAsync(ct);
        var visible = AllDocuments(db);
        if (!admin)
            visible = visible.Where(x => x.EntityType == "invoice" || x.EntityType == "customerReturn" ||
                x.EntityType == "supplierReturn" || x.EntityType == "stockOperation" || x.EntityType == "order" || x.EntityType == "receipt");
        var doc = await visible.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (doc == null) return Results.NotFound();
        var barcodeAttrNames = SearchBarcodeParser.BarcodeAttributeNames;
        var unitAttrNames = AccountingSearch.UnitAttributeNames;
        var lines = await db.Database.SqlQuery<LineRow>($"""
            SELECT l.position,l.product_ref,l.product,l.sku,l.store_ref,l.store,l.quantity,l.price,l.total,l.catalog_id,
                   (SELECT a.value FROM catalog.product_attributes a
                    WHERE a.product_id=l.catalog_id AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                    ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                   (SELECT a.value FROM catalog.product_attributes a
                    WHERE a.product_id=l.catalog_id AND lower(trim(a.name)) = ANY({unitAttrNames})
                    ORDER BY a.sort_order, a.id LIMIT 1) AS unit,
                   pp.amount::text AS retail_price
            FROM accounting.document_lines l
            LEFT JOIN catalog.product_prices pp ON pp.product_id=l.catalog_id
            WHERE l.document_id={id} ORDER BY l.position
            """).ToListAsync(ct);
        var documents = visible.Where(x => x.SourceAccount == doc.SourceAccount);
        List<DocumentRow> parents = [];
        if (doc.ParentRef is { } parent && doc.ParentKind != null)
        {
            var parentIsInvoice = doc.ParentKind == "invoice";
            parents = await documents.Where(x => (x.EntityType == "invoice" || x.EntityType == "receipt" || x.EntityType == "customerReturn") &&
                x.SourceId.ToLower() == parent.ToLower() &&
                (x.Kind == doc.ParentKind || (parentIsInvoice && x.EntityType == "invoice"))).OrderBy(x => x.Id).ToListAsync(ct);
        }
        List<DocumentRow> related = [];
        if (doc.EntityType is "invoice" or "receipt" or "customerReturn")
        {
            var docIsInvoice = doc.EntityType == "invoice";
            related = await documents.Where(x => x.ParentRef != null && x.ParentRef.ToLower() == doc.SourceId.ToLower() &&
                (x.ParentKind == doc.Kind || (docIsInvoice && x.ParentKind == "invoice"))).OrderBy(x => x.Day).ThenBy(x => x.Id).ToListAsync(ct);
        }
        return Results.Ok(new DocumentCard(doc, lines, parents, related));
    }

    private static Task<List<BalanceReport>> Reports(PoliValkoDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<BalanceReport>($"""
            SELECT r.id,r.source_account,r.source_id,r.day,r.captured_at,o.report_id AS opening_report_id
            FROM accounting.balance_reports r LEFT JOIN accounting.opening_reports o USING(source_account)
            ORDER BY day DESC NULLS LAST,captured_at DESC NULLS LAST,id
            """).ToListAsync(ct);

    private static async Task<IResult> Balances(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<BalanceRow>($"""
            SELECT s.position,s.footer,CASE WHEN s.footer THEN NULL ELSE s.partner_title END AS partner_title,s.account,
                opening::text,incoming::text,outgoing::text,closing::text,
                (closing-(opening+outgoing-incoming))::text AS difference,source_amounts,
                CASE WHEN s.footer THEN NULL ELSE s.heading_position END AS heading_position,
                coalesce(rl.partner_id,l.partner_id) AS linked_partner,c.candidate,coalesce(c.candidate_count,0) AS candidate_count,
                o.id AS opening_id,EXISTS(SELECT 1 FROM accounting.partner_openings h
                   WHERE h.report_id=s.report_id AND h.heading_position=s.heading_position) AS heading_confirmed,
                p.title AS partner_name,p.details->'category'->>'title' AS partner_category,rl.partner_id IS NOT NULL AS row_linked
            FROM accounting.settlements s LEFT JOIN accounting.balance_partner_links l ON NOT s.footer
                AND l.report_id=s.report_id AND l.heading_position=s.heading_position
            LEFT JOIN accounting.partner_name_candidates c ON NOT s.footer AND c.source_account=s.source_account
                AND c.name=trim(regexp_replace(lower(s.partner_title),'[[:space:]  ]+',' ','g'))
            LEFT JOIN accounting.balance_row_links rl ON NOT s.footer AND rl.report_id=s.report_id AND rl.position=s.position
            LEFT JOIN accounting.partners p ON p.id=coalesce(rl.partner_id,l.partner_id,c.candidate)
            LEFT JOIN accounting.partner_openings o ON o.report_id=s.report_id AND o.position=s.position
            WHERE s.report_id={id} ORDER BY s.position
            """).ToListAsync(ct);
        return Results.Ok(rows);
    }
}
