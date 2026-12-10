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
        var group = console.MapGroup("/accounting").WithTags("Accounting").RequireStaff(PermissionKeys.AccountingView);
        group.AddEndpointFilter((context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return next(context);
        });
        group.MapGet("/partners", Partners).WithName("ConsoleAccountingPartners").Produces<RegisterPage<PartnerRow>>();
        group.MapGet("/partners/{id:guid}", PartnerDetail).WithName("ConsoleAccountingPartner").Produces<PartnerCard>();
        group.MapGet("/partners/{id:guid}/reconciliation", PartnerReconciliation)
            .WithName("ConsoleAccountingPartnerReconciliation").Produces<PartnerReconciliationDto>();
        group.MapGet("/references", async (PoliValkoDbContext db, CancellationToken ct) => new {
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
        group.MapGet("/documents", Documents).WithName("ConsoleAccountingDocuments").Produces<RegisterPage<DocumentRow>>();
        group.MapGet("/documents/{id:guid}", Card).WithName("ConsoleAccountingDocument").Produces<DocumentCard>();
        group.MapGet("/products", Products).WithName("ConsoleAccountingProducts").Produces<List<AccountingProductLookupDto>>();
        group.MapGet("/product-history", ProductHistory).WithName("ConsoleAccountingProductHistory").Produces<RegisterPage<ProductMovement>>();
        group.MapGet("/balance-reports", Reports).WithName("ConsoleAccountingBalanceReports");
        group.MapGet("/balance-reports/{id:guid}", Balances).WithName("ConsoleAccountingBalances").Produces<List<BalanceRow>>();
        group.MapPut("/balance-reports/{id:guid}/partner", AccountingEntry.LinkPartner)
            .WithName("ConsoleLinkBalancePartner").RequirePermission(PermissionKeys.AccountingEdit);
        group.MapPut("/balance-reports/{id:guid}/rows/{position:long}/partner", AccountingEntry.LinkRow)
            .WithName("ConsoleLinkBalanceRowPartner").RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        group.MapPost("/balance-reports/{id:guid}/partner-links", AccountingEntry.LinkAllCandidates)
            .WithName("ConsoleLinkBalanceCandidates").RequirePermission(PermissionKeys.AccountingEdit).Produces<int>();
        group.MapPost("/partners", AccountingEntry.CreatePartner).WithName("ConsoleCreateAccountingPartner").RequirePermission(PermissionKeys.AccountingEdit);
        group.MapPut("/partners/{id:guid}/profile", AccountingEntry.UpdatePartnerProfile).WithName("ConsoleUpdateAccountingPartnerProfile")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        group.MapPost("/partners/names", AccountingEntry.RenamePartners).WithName("ConsoleRenameAccountingPartners")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<int>();
        group.MapPost("/drafts", AccountingEntry.CreateDraft).WithName("ConsoleCreateInvoiceDraft").RequirePermission(PermissionKeys.AccountingEdit);
        group.MapPut("/drafts/{id:guid}", AccountingEntry.UpdateDraft).WithName("ConsoleUpdateInvoiceDraft").RequirePermission(PermissionKeys.AccountingEdit);
        group.MapDelete("/drafts/{id:guid}", AccountingEntry.DeleteDraft).WithName("ConsoleDeleteInvoiceDraft")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        InvoiceWorkflow.Map(group);
        LateSupplierInvoices.Map(group);
        SupplierReturns.Map(group);
        SalesOffers.Map(group);
        RecommendationOfferWorkflow.Map(group);
        InventoryReview.Map(group);
        PartnerOpenings.Map(group);
        StockOperations.Map(group);
        PartnerMerges.Map(group);
        MoneyAccounts.Map(group);
        ExpenseConstructor.Map(group);
        AcquiringStatements.Map(group);
        OrganizationTaxProfiles.Map(group);
        OrganizationRequisites.Map(group);
        TaxIncomeRegister.Map(group);
        SettlementOffsets.Map(group);
        SupplierOffers.Map(group);
        DropshipWorkflow.Map(group);
        CrossdockWorkflow.Map(group);
        PaymentBills.Map(group);
    }

    private static IQueryable<DocumentRow> AllDocuments(PoliValkoDbContext db) =>
        db.Database.SqlQuery<DocumentRow>($"""
            SELECT d.*,CASE WHEN i.status='posted' THEN i.paid::text END AS paid,coalesce(i.due,dq.due)::text AS due,
                CASE
                    WHEN i.id IS NOT NULL THEN CASE WHEN i.due=0 THEN 'settled' WHEN i.paid>0 THEN 'partial' WHEN i.due>0 THEN 'unpaid' END
                    WHEN dq.id IS NOT NULL THEN 'unpaid'
                END AS payment_status
            FROM accounting.document_register d
            LEFT JOIN accounting.invoice_operations i ON i.id=d.id
            LEFT JOIN LATERAL (
                SELECT s.document_id AS id, s.due::numeric AS due
                FROM accounting.dntrade_settlement_docs s
                JOIN accounting.references org
                  ON org.kind = 'organization'
                 AND org.source_account = 'valko-dntrade'
                 AND org.source_id IS NOT NULL
                 AND lower(org.source_id) = s.org_src
                LEFT JOIN LATERAL (
                    SELECT (array_agg(coalesce(p.merged_into, p.id)))[1] AS partner_id
                    FROM accounting.partners p
                    WHERE p.source_account = 'valko-dntrade'
                      AND nullif(btrim(p.source_id), '') IS NOT NULL
                      AND lower(p.source_id) = s.partner_ref_lower
                    HAVING count(*) = 1
                ) pm ON s.native_partner_id IS NULL AND s.partner_ref_lower IS NOT NULL
                LEFT JOIN LATERAL (
                    SELECT r.day AS report_day
                    FROM accounting.opening_reports o
                    JOIN accounting.balance_reports r ON r.id = o.report_id
                    WHERE o.source_account = 'valko-dntrade'
                    LIMIT 1
                ) oc ON true
                CROSS JOIN LATERAL (
                    SELECT coalesce(s.native_partner_id, pm.partner_id) AS partner_id
                ) rp
                WHERE s.document_id = d.id
                  AND s.queue_kind IN ('receivable', 'payable')
                  AND rp.partner_id IS NOT NULL
                  AND NOT (
                      s.is_uah
                      AND (
                          (oc.report_day IS NOT NULL AND s.day <= oc.report_day)
                          OR EXISTS (
                              SELECT 1
                              FROM accounting.partner_openings po
                              WHERE po.partner_id = rp.partner_id
                                AND po.org_id = org.id
                                AND s.day <= po.day
                          )
                      )
                  )
                  AND (
                      SELECT CASE
                          WHEN s.queue_kind = 'receivable' THEN round(coalesce(sum(ps.debit - ps.credit), 0), 2) > 0
                          WHEN s.queue_kind = 'payable' THEN round(coalesce(sum(ps.debit - ps.credit), 0), 2) < 0
                          ELSE false
                      END
                      FROM (
                          SELECT s2.debit, s2.credit, s2.is_uah, s2.day
                          FROM accounting.dntrade_settlement_docs s2
                          WHERE s2.org_src = s.org_src
                            AND s2.native_partner_id = rp.partner_id
                            AND s2.currency = s.currency
                          UNION ALL
                          SELECT s2.debit, s2.credit, s2.is_uah, s2.day
                          FROM accounting.dntrade_settlement_docs s2
                          WHERE s2.org_src = s.org_src
                            AND s2.native_partner_id IS NULL
                            AND s2.currency = s.currency
                            AND s2.partner_ref_lower IN (
                                SELECT lower(p.source_id)
                                FROM accounting.partners p
                                WHERE p.source_account = 'valko-dntrade'
                                  AND nullif(btrim(p.source_id), '') IS NOT NULL
                                  AND coalesce(p.merged_into, p.id) = rp.partner_id
                                  AND (
                                      SELECT count(*)
                                      FROM accounting.partners p2
                                      WHERE p2.source_account = 'valko-dntrade'
                                        AND lower(p2.source_id) = lower(p.source_id)
                                  ) = 1
                            )
                      ) ps
                      WHERE NOT (
                          ps.is_uah
                          AND (
                              (oc.report_day IS NOT NULL AND ps.day <= oc.report_day)
                              OR EXISTS (
                                  SELECT 1
                                  FROM accounting.partner_openings po
                                  WHERE po.partner_id = rp.partner_id
                                    AND po.org_id = org.id
                                    AND ps.day <= po.day
                              )
                          )
                      )
                  )
            ) dq ON d.source_account = 'valko-dntrade'
            """);

    private static IQueryable<DocumentRow> NativeDocuments(PoliValkoDbContext db) =>
        db.Database.SqlQuery<DocumentRow>($"""
            SELECT d.*,CASE WHEN i.status='posted' THEN i.paid::text END AS paid,i.due::text AS due,
                CASE WHEN i.due=0 THEN 'settled' WHEN i.paid>0 THEN 'partial' WHEN i.due>0 THEN 'unpaid' END AS payment_status
            FROM accounting.document_register d
            LEFT JOIN accounting.invoice_operations i ON i.id=d.id
            WHERE d.source_account='polivalko-native'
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

    private static async Task<IResult> Card(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        var doc = await AllDocuments(db).SingleOrDefaultAsync(x => x.Id == id, ct);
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
        var documents = doc.SourceAccount == "polivalko-native"
            ? NativeDocuments(db)
            : AllDocuments(db).Where(x => x.SourceAccount == doc.SourceAccount);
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
