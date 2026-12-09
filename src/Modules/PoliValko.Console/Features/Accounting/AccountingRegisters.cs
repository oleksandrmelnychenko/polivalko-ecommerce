using System.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Text.Search;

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
public sealed record PartnerCard(PartnerRow Partner, List<AgreementRow> Agreements, List<PartnerRow> Merged, List<PartnerRow> DistinctFrom);
public sealed record ProductMovement(Guid DocumentId, int Position, DateOnly? Day, string? Number, string? EntityType,
    string? Kind,string? Status,string? Title,string? Sku,string? Store,string? Quantity,string? Price,string? Total,string? Currency);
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

public static class AccountingRegisters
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
            SELECT d.*,CASE WHEN i.status='posted' THEN i.paid::text END AS paid,i.due::text AS due,
                CASE WHEN i.due=0 THEN 'settled' WHEN i.paid>0 THEN 'partial' WHEN i.due>0 THEN 'unpaid' END AS payment_status
            FROM accounting.document_register d LEFT JOIN accounting.invoice_operations i ON i.id=d.id
            """);

    private static IQueryable<PartnerRow> AllPartners(PoliValkoDbContext db) =>
        db.Database.SqlQuery<PartnerRow>($"""
            SELECT id,title,kind,source_account,source_id,details->'category'->>'title' AS category,source_title,note,merged_into,phone,discount_percent
            FROM accounting.partners
            """);

    private static async Task<IResult> PartnerDetail(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        var partner = await AllPartners(db).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (partner == null) return Results.NotFound();
        var agreements = await db.Database.SqlQuery<AgreementRow>($"""
            SELECT a->>'external_id' AS id,a->>'title' AS title,a->>'currency_iso' AS currency
            FROM accounting.partners p CROSS JOIN LATERAL jsonb_array_elements(
                CASE WHEN jsonb_typeof(p.details->'agreements')='array' THEN p.details->'agreements' ELSE '[]' END) a
            WHERE p.id={id}
            """).ToListAsync(ct);
        var merged = await AllPartners(db).Where(p => p.MergedInto == id).OrderBy(p => p.Title).ThenBy(p => p.Id).ToListAsync(ct);
        var namesakes = await db.Database.SqlQuery<PartnerRow>($"""
            SELECT id,title,kind,source_account,source_id,details->'category'->>'title' AS category,source_title,note,merged_into,phone,discount_percent
            FROM accounting.partners WHERE id IN (SELECT second_id FROM accounting.partner_distinct WHERE first_id={id}
                UNION SELECT first_id FROM accounting.partner_distinct WHERE second_id={id})
            """).OrderBy(p => p.Title).ThenBy(p => p.Id).ToListAsync(ct);
        return Results.Ok(new PartnerCard(partner, agreements, merged, namesakes));
    }

    private sealed record PartnerScoredRow(Guid Id, string Title, string? Kind, string SourceAccount, string SourceId, string? Category,
        string? SourceTitle, string? Note, Guid? MergedInto, string? Phone, decimal DiscountPercent, int SearchRank, float FuzzyScore)
    {
        public PartnerRow ToDto() => new(Id, Title, Kind, SourceAccount, SourceId, Category, SourceTitle, Note, MergedInto, Phone, DiscountPercent);
    }

    private sealed record DocumentScoredRow(Guid Id, string EntityType, string? Kind, string? Number, DateOnly? Day, string? Status,
        string SourceAccount, string SourceId, string? Organization, string? OrganizationId,
        string? PartnerTitle, string? PartnerRef, Guid? PartnerId, string? Agreement,
        string? Currency, string? Amount, string? ParentRef, string? ParentKind, string? Paid, string? Due, string? PaymentStatus,
        decimal? TotalNumeric, int SearchRank, float FuzzyScore)
    {
        public DocumentRow ToDto() => new(Id, EntityType, Kind, Number, Day, Status, SourceAccount, SourceId, Organization, OrganizationId,
            PartnerTitle, PartnerRef, PartnerId, Agreement, Currency, Amount, ParentRef, ParentKind, Paid, Due, PaymentStatus);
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

    private static async Task<IResult> Products(PoliValkoDbContext db, string? search = null, string? q = null,
        string? ids = null, Guid? orgId = null, Guid? storeId = null, int? limit = null, CancellationToken ct = default)
    {
        var barcodeAttrNames = SearchBarcodeParser.BarcodeAttributeNames;
        var codeAttrNames = SearchBarcodeParser.CodeAttributeNames;
        var barcodeAndCodeAttrNames = AccountingSearch.BarcodeAndCodeAttributeNames;
        var unitAttrNames = AccountingSearch.UnitAttributeNames;

        if (!string.IsNullOrWhiteSpace(ids))
        {
            var tokens = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0) return Results.Ok(new List<AccountingProductLookupDto>());
            if (tokens.Length > 250) return Invalid();
            var parsedIds = new HashSet<Guid>(tokens.Length);
            foreach (var token in tokens)
            {
                if (!Guid.TryParse(token, out var parsed)) return Invalid();
                parsedIds.Add(parsed);
            }

            var idArray = parsedIds.ToArray();
            var byIds = await db.Database.SqlQuery<AccountingProductLookupDto>($"""
                SELECT
                    p.id,
                    coalesce(nullif(p.display_name, ''), p.name) AS name,
                    p.sku,
                    (SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = p.id
                       AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                     ORDER BY a.sort_order, a.id
                     LIMIT 1) AS barcode,
                    coalesce((SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = p.id
                       AND lower(trim(a.name)) = ANY({unitAttrNames})
                     ORDER BY a.sort_order, a.id
                     LIMIT 1), 'шт') AS unit,
                    pp.amount AS retail_price,
                    lc.price AS last_purchase_price,
                    false AS exact_match,
                    CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN coalesce(ws.quantity, 0) END AS warehouse_stock,
                    CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN
                        CASE WHEN ps.warehouse_org_id = {orgId}::uuid AND ps.warehouse_store_id = {storeId}::uuid THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END
                    END AS reserved_stock
                FROM catalog.products p
                LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                LEFT JOIN accounting.product_last_costs lc ON lc.product_id = p.id
                LEFT JOIN accounting.warehouse_stock ws ON ws.org_id = {orgId}::uuid AND ws.store_id = {storeId}::uuid AND ws.product_id = p.id
                LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                WHERE p.id = ANY({idArray})
                ORDER BY coalesce(nullif(p.display_name, ''), p.name), p.id
                """).ToListAsync(ct);
            return Results.Ok(byIds);
        }

        var term = AccountingSearch.NullIfBlank(search) ?? AccountingSearch.NullIfBlank(q);
        if (term is { Length: > 160 }) return Invalid();
        if (term is null) return Results.Ok(new List<AccountingProductLookupDto>());

        var maxRows = AccountingSearch.ClampPageSize(limit, defaultSize: 25, maxSize: 100);
        var query = AccountingSearch.Build(term, enableBarcodeParsing: true);
        if (!query.HasQuery) return Results.Ok(new List<AccountingProductLookupDto>());

        var lower = query.Lower;
        var layoutAlt = query.LayoutAlt;
        var compactCode = query.CompactCode;
        var altCompactCode = query.AltCompactCode;
        var homoglyphCompact = query.HomoglyphCompactCode;
        var normFrom = SqlSearch.NormalizeFrom;
        var normTo = SqlSearch.NormalizeTo;
        var homoglyphFrom = SqlSearch.HomoglyphFrom;
        var homoglyphTo = SqlSearch.HomoglyphTo;
        var barcodeCandidates = query.BarcodeCandidates;
        var searchTokens = query.Tokens;
        var rawTokens = query.RawTokens;
        var altTokens = query.AltTokens;
        var homoglyphTokens = query.HomoglyphTokens;
        var translitTokens = query.TranslitTokens;
        var hasTokens = query.HasTokens;
        var hasRawTokens = query.HasRawTokens;
        var hasAltTokens = query.HasAltTokens;
        var hasHomoglyphTokens = query.HasHomoglyphTokens;
        var hasTranslitTokens = query.HasTranslitTokens;
        var hasFallbackLiteral = query.HasFallbackLiteral;

        var rows = await db.Database.SqlQuery<AccountingProductLookupDto>($"""
            WITH RECURSIVE cat_path AS (
                SELECT c.id, c.name::text AS path_text, 0 AS depth
                FROM catalog.categories c
                WHERE c.parent_id IS NULL
                UNION ALL
                SELECT c.id, cp.path_text || ' ' || c.name, cp.depth + 1
                FROM catalog.categories c
                JOIN cat_path cp ON cp.id = c.parent_id
                WHERE cp.depth < 16
            ),
            prepared AS (
                SELECT
                    p.id,
                    coalesce(nullif(p.display_name, ''), p.name) AS name,
                    translate(lower(coalesce(nullif(p.display_name, ''), p.name)), {normFrom}, {normTo}) AS name_norm,
                    p.sku,
                    lower(trim(p.sku)) AS sku_lower,
                    regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                    EXISTS (
                        SELECT 1 FROM catalog.product_attributes a
                        WHERE a.product_id = p.id
                          AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                          AND (
                              replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                              OR (length(replace(trim(a.value), ' ', '')) = 15
                                  AND left(replace(lower(trim(a.value)), ' ', ''), 13) = ANY({barcodeCandidates}))
                              OR (length(replace(trim(a.value), ' ', '')) = 15
                                  AND length(trim(p.sku)) BETWEEN 3 AND 6
                                  AND left(replace(lower(trim(a.value)), ' ', ''), length(trim(p.sku))) = lower(trim(p.sku))
                                  AND EXISTS (
                                      SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                      WHERE length(bc) >= 12
                                        AND substr(replace(lower(trim(a.value)), ' ', ''), length(trim(p.sku)) + 1) = left(bc, 15 - length(trim(p.sku)))
                                  ))
                          )
                    ) AS exact_barcode,
                    (
                        lower(trim(p.sku)) = {lower}
                        OR lower(trim(p.sku)) = ANY({barcodeCandidates})
                        OR lower(trim(p.navkolo_id)) = {lower}
                        OR lower(trim(p.navkolo_id)) = 'dntrade-code:' || {lower}
                        OR lower(p.slug) = {lower}
                        OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                        OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                        OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                        OR EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = p.id
                              AND lower(trim(a.name)) = ANY({codeAttrNames})
                              AND (
                                  replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                  OR ({compactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                  OR ({altCompactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                  OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                              )
                        )
                        OR EXISTS (
                            SELECT 1 FROM accounting.supplier_offers so
                            WHERE so.product_id = p.id
                              AND nullif(trim(so.supplier_sku), '') IS NOT NULL
                              AND (
                                  replace(lower(trim(so.supplier_sku)), ' ', '') = ANY({barcodeCandidates})
                                  OR ({compactCode} <> '' AND regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                  OR ({altCompactCode} <> '' AND regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                  OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                              )
                        )
                    ) AS exact_sku,
                    translate(lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.brand, ''),
                        coalesce(cp.path_text, cat.name, ''),
                        coalesce(p.variant_group, ''),
                        coalesce(p.variant_label, '')
                    )), {normFrom}, {normTo}) AS primary_text,
                    translate(lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.brand, ''),
                        coalesce(cp.path_text, cat.name, ''),
                        p.navkolo_id,
                        p.slug,
                        coalesce(p.variant_group, ''),
                        coalesce(p.variant_label, ''),
                        coalesce((SELECT string_agg(a.name || ' ' || a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = p.id), ''),
                        coalesce((SELECT string_agg(l.name, ' ') FROM catalog.product_label_links pl JOIN catalog.product_labels l ON l.id = pl.label_id WHERE pl.product_id = p.id), ''),
                        coalesce((SELECT string_agg(coalesce(so.supplier_sku, '') || ' ' || coalesce(so.supplier_name, ''), ' ') FROM accounting.supplier_offers so WHERE so.product_id = p.id), '')
                    )), {normFrom}, {normTo}) AS search_text
                FROM catalog.products p
                LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                LEFT JOIN cat_path cp ON cp.id = p.category_id
                WHERE NOT p.is_archived
            ),
            scored AS (
                SELECT
                    pr.*,
                    (
                        strpos(pr.sku_lower, {lower}) = 1
                        OR strpos(pr.name_norm, {lower}) = 1
                        OR ({layoutAlt} <> '' AND strpos(pr.name_norm, {layoutAlt}) = 1)
                    ) AS prefix_match,
                    (
                        ({hasTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({searchTokens}) AS tok
                            WHERE strpos(pr.primary_text, tok) = 0
                        ))
                        OR ({hasRawTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({rawTokens}) AS tok
                            WHERE strpos(pr.primary_text, tok) = 0
                        ))
                    ) AS primary_tokens_match,
                    (
                        ({hasTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({searchTokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        ))
                        OR ({hasRawTokens} AND NOT EXISTS (
                            SELECT 1 FROM unnest({rawTokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        ))
                        OR ({hasFallbackLiteral} AND strpos(pr.search_text, {lower}) > 0)
                    ) AS all_tokens_match,
                    ({hasAltTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({altTokens}) AS tok
                        WHERE strpos(pr.search_text, tok) = 0
                    )) AS alt_tokens_match,
                    ({hasHomoglyphTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({homoglyphTokens}) AS tok
                        WHERE strpos(translate(pr.search_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0
                    )) AS homoglyph_tokens_match,
                    ({hasTranslitTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({translitTokens}) AS tok
                        WHERE strpos(pr.search_text, tok) = 0
                    )) AS translit_tokens_match,
                    (
                        ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.sku_compact, {compactCode}) > 0)
                        OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.sku_compact, {altCompactCode}) > 0)
                        OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                        OR EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = pr.id
                              AND lower(trim(a.name)) = ANY({barcodeAndCodeAttrNames})
                              AND (
                                  EXISTS (
                                      SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                      WHERE length(bc) >= 3 AND strpos(replace(lower(a.value), ' ', ''), bc) > 0
                                  )
                                  OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                              )
                        )
                        OR EXISTS (
                            SELECT 1 FROM accounting.supplier_offers so
                            WHERE so.product_id = pr.id
                              AND nullif(trim(so.supplier_sku), '') IS NOT NULL
                              AND (
                                  ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {compactCode}) > 0)
                                  OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 3 AND strpos(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {altCompactCode}) > 0)
                                  OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                              )
                        )
                    ) AS code_partial_match
                FROM prepared pr
            ),
            matched AS (
                SELECT s.id, s.name, s.sku, s.exact_barcode, s.exact_sku, s.prefix_match,
                       s.primary_tokens_match, s.all_tokens_match, s.alt_tokens_match,
                       s.homoglyph_tokens_match, s.translit_tokens_match, s.code_partial_match
                FROM scored s
                WHERE s.exact_barcode
                   OR s.exact_sku
                   OR s.all_tokens_match
                   OR s.alt_tokens_match
                   OR s.homoglyph_tokens_match
                   OR s.translit_tokens_match
                   OR s.code_partial_match
                ORDER BY
                    s.exact_barcode DESC,
                    s.exact_sku DESC,
                    s.prefix_match DESC,
                    s.primary_tokens_match DESC,
                    s.all_tokens_match DESC,
                    (s.alt_tokens_match OR s.homoglyph_tokens_match OR s.translit_tokens_match) DESC,
                    s.code_partial_match DESC,
                    s.name,
                    s.id
                LIMIT {maxRows}
            )
            SELECT
                m.id,
                m.name,
                m.sku,
                (SELECT a.value FROM catalog.product_attributes a
                 WHERE a.product_id = m.id
                   AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                 ORDER BY (replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})) DESC, a.sort_order, a.id
                 LIMIT 1) AS barcode,
                coalesce((SELECT a.value FROM catalog.product_attributes a
                 WHERE a.product_id = m.id
                   AND lower(trim(a.name)) = ANY({unitAttrNames})
                 ORDER BY a.sort_order, a.id
                 LIMIT 1), 'шт') AS unit,
                pp.amount AS retail_price,
                lc.price AS last_purchase_price,
                (m.exact_barcode OR m.exact_sku) AS exact_match,
                CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN coalesce(ws.quantity, 0) END AS warehouse_stock,
                CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN
                    CASE WHEN ps.warehouse_org_id = {orgId}::uuid AND ps.warehouse_store_id = {storeId}::uuid THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END
                END AS reserved_stock
            FROM matched m
            LEFT JOIN catalog.product_prices pp ON pp.product_id = m.id
            LEFT JOIN accounting.product_last_costs lc ON lc.product_id = m.id
            LEFT JOIN accounting.warehouse_stock ws ON ws.org_id = {orgId}::uuid AND ws.store_id = {storeId}::uuid AND ws.product_id = m.id
            LEFT JOIN catalog.product_stock ps ON ps.product_id = m.id
            ORDER BY
                m.exact_barcode DESC,
                m.exact_sku DESC,
                m.prefix_match DESC,
                m.primary_tokens_match DESC,
                m.all_tokens_match DESC,
                (m.alt_tokens_match OR m.homoglyph_tokens_match OR m.translit_tokens_match) DESC,
                m.code_partial_match DESC,
                m.name,
                m.id
            """).ToListAsync(ct);

        if (rows.Count > 0 || !query.AllowFuzzy)
        {
            return Results.Ok(rows);
        }

        var fuzzyTerm = query.FuzzyTerm;
        var altFuzzyTerm = query.AltFuzzyTerm;
        var fuzzyThreshold = query.FuzzyThreshold;

        var fuzzyRows = await db.Database.SqlQuery<AccountingProductLookupDto>($"""
            WITH RECURSIVE cat_path AS (
                SELECT c.id, c.name::text AS path_text, 0 AS depth
                FROM catalog.categories c
                WHERE c.parent_id IS NULL
                UNION ALL
                SELECT c.id, cp.path_text || ' ' || c.name, cp.depth + 1
                FROM catalog.categories c
                JOIN cat_path cp ON cp.id = c.parent_id
                WHERE cp.depth < 16
            ),
            candidates AS (
                SELECT
                    p.id,
                    coalesce(nullif(p.display_name, ''), p.name) AS name,
                    p.sku,
                    GREATEST(
                        CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, translate(lower(concat_ws(' ', p.name, coalesce(p.display_name, ''), coalesce(p.brand, ''), coalesce(cp.path_text, cat.name, ''), p.sku)), {normFrom}, {normTo})) ELSE 0::real END,
                        CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, translate(lower(concat_ws(' ', p.name, coalesce(p.display_name, ''), coalesce(p.brand, ''), coalesce(cp.path_text, cat.name, ''), p.sku)), {normFrom}, {normTo})) ELSE 0::real END
                    ) AS sim
                FROM catalog.products p
                LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                LEFT JOIN cat_path cp ON cp.id = p.category_id
                WHERE NOT p.is_archived
            ),
            matched AS (
                SELECT c.id, c.name, c.sku, c.sim
                FROM candidates c
                WHERE c.sim >= {fuzzyThreshold}
                ORDER BY c.sim DESC, c.name, c.id
                LIMIT {maxRows}
            )
            SELECT
                m.id,
                m.name,
                m.sku,
                (SELECT a.value FROM catalog.product_attributes a
                 WHERE a.product_id = m.id
                   AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                 ORDER BY a.sort_order, a.id
                 LIMIT 1) AS barcode,
                coalesce((SELECT a.value FROM catalog.product_attributes a
                 WHERE a.product_id = m.id
                   AND lower(trim(a.name)) = ANY({unitAttrNames})
                 ORDER BY a.sort_order, a.id
                 LIMIT 1), 'шт') AS unit,
                pp.amount AS retail_price,
                lc.price AS last_purchase_price,
                false AS exact_match,
                CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN coalesce(ws.quantity, 0) END AS warehouse_stock,
                CASE WHEN {orgId}::uuid IS NOT NULL AND {storeId}::uuid IS NOT NULL THEN
                    CASE WHEN ps.warehouse_org_id = {orgId}::uuid AND ps.warehouse_store_id = {storeId}::uuid THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END
                END AS reserved_stock
            FROM matched m
            LEFT JOIN catalog.product_prices pp ON pp.product_id = m.id
            LEFT JOIN accounting.product_last_costs lc ON lc.product_id = m.id
            LEFT JOIN accounting.warehouse_stock ws ON ws.org_id = {orgId}::uuid AND ws.store_id = {storeId}::uuid AND ws.product_id = m.id
            LEFT JOIN catalog.product_stock ps ON ps.product_id = m.id
            ORDER BY m.sim DESC, m.name, m.id
            """).ToListAsync(ct);

        return Results.Ok(fuzzyRows);
    }

    private static async Task<IResult> ProductHistory(string? account, string? productRef, PoliValkoDbContext db,
        int page = 1, int? pageSize = null, CancellationToken ct = default)
    {
        account = AccountingSearch.NullIfBlank(account);
        productRef = AccountingSearch.NullIfBlank(productRef);
        if (InvalidPage(page, null) || account is null || account.Length > 64 || productRef is null || productRef.Length > 200)
            return Invalid();
        var size = AccountingSearch.ClampPageSize(pageSize);
        var rows = db.Database.SqlQuery<ProductMovement>($"""
            SELECT d.id AS document_id,l.position,d.day,d.number,d.entity_type,d.kind,d.status,
                item->'product'->>'title' AS title,item->'product'->>'sku' AS sku,item->'store'->>'title' AS store,
                item->>'quantity' AS quantity,item->>'price' AS price,item->>'total' AS total,d.currency
            FROM accounting.product_document_lines l JOIN accounting.documents d ON d.id=l.document_id
            CROSS JOIN LATERAL (SELECT d.details->'products'->(l.position-1) AS item) v
            WHERE l.source_account={account} AND l.product_ref=lower({productRef})
            """);
        return await Page(db, rows.OrderByDescending(r => r.Day.HasValue).ThenByDescending(r => r.Day)
            .ThenByDescending(r => r.DocumentId).ThenBy(r => r.Position), page, size, ct);
    }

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

    private static async Task<IResult> Partners(PoliValkoDbContext db, string? q = null, int page = 1,
        int? pageSize = null, int? limit = null, string? role = null, string? sort = null, CancellationToken ct = default)
    {
        role = AccountingSearch.NullIfBlank(role)?.ToLowerInvariant();
        sort = AccountingSearch.NullIfBlank(sort)?.ToLowerInvariant();
        if (InvalidPage(page, q) || role is not (null or "supplier" or "client") ||
            sort is not (null or "title_asc" or "title_desc" or "relevance"))
            return Invalid();

        var size = AccountingSearch.ClampPageSize(pageSize ?? limit);
        var search = AccountingSearch.Build(q, enableBarcodeParsing: false);

        if (!search.HasQuery)
        {
            // A merged card lives on as an alias of its main card and is no longer offered for a choice.
            var baseRows = db.Database.SqlQuery<PartnerRow>($"""
                SELECT p.id, p.title, p.kind, p.source_account, p.source_id,
                       p.details->'category'->>'title' AS category, p.source_title, p.note, p.merged_into,
                       p.phone, p.discount_percent
                FROM accounting.partners p
                WHERE p.merged_into IS NULL
                  AND ({role}::text IS NULL
                       OR ({role}::text = 'supplier' AND (
                           coalesce(p.details->'category'->>'title', '') ~* 'постачальн|supplier'
                           OR EXISTS (SELECT 1 FROM accounting.supplier_offers so WHERE so.partner_id = p.id)
                       ))
                       OR ({role}::text = 'client' AND coalesce(p.details->'category'->>'title', '') ~* 'клієнт|покупц|client|customer'))
                """);
            var orderedBase = sort == "title_desc"
                ? baseRows.OrderByDescending(p => p.Title).ThenByDescending(p => p.Id)
                : baseRows.OrderBy(p => p.Title).ThenBy(p => p.Id);
            return await Page(db, orderedBase, page, size, ct);
        }

        var lower = search.Lower;
        var layoutAlt = search.LayoutAlt;
        var compactCode = search.CompactCode;
        var altCompactCode = search.AltCompactCode;
        var homoglyphCompact = search.HomoglyphCompactCode;
        var phoneDigits = search.PhoneDigits;
        var normFrom = SqlSearch.NormalizeFrom;
        var normTo = SqlSearch.NormalizeTo;
        var homoglyphFrom = SqlSearch.HomoglyphFrom;
        var homoglyphTo = SqlSearch.HomoglyphTo;
        var tokens = search.Tokens;
        var rawTokens = search.RawTokens;
        var altTokens = search.AltTokens;
        var homoglyphTokens = search.HomoglyphTokens;
        var translitTokens = search.TranslitTokens;
        var hasTokens = search.HasTokens;
        var hasRawTokens = search.HasRawTokens;
        var hasAltTokens = search.HasAltTokens;
        var hasHomoglyphTokens = search.HasHomoglyphTokens;
        var hasTranslitTokens = search.HasTranslitTokens;
        var hasPhoneDigits = search.HasPhoneDigits;
        var hasFallbackLiteral = search.HasFallbackLiteral;
        var allowFuzzy = search.AllowFuzzy;
        var fuzzyTerm = search.FuzzyTerm;
        var altFuzzyTerm = search.AltFuzzyTerm;
        var fuzzyThreshold = search.FuzzyThreshold;

        var scoredRows = db.Database.SqlQuery<PartnerScoredRow>($"""
            WITH prepared AS (
                SELECT
                    p.id, p.title, p.kind, p.source_account, p.source_id,
                    p.details->'category'->>'title' AS category, p.source_title, p.note, p.merged_into,
                    p.phone, p.phone_digits, p.discount_percent,
                    translate(regexp_replace(lower(p.title), '[[:space:]  ]+', ' ', 'g'), {normFrom}, {normTo}) AS title_norm,
                    lower(trim(p.source_id)) AS source_id_norm,
                    regexp_replace(lower(p.source_id), '[^a-zа-яіїєґ0-9]+', '', 'g') AS source_id_compact,
                    translate(regexp_replace(lower(concat_ws(' ',
                        p.title,
                        coalesce(p.source_title, ''),
                        p.source_id,
                        coalesce(p.phone, ''),
                        coalesce(p.note, ''),
                        coalesce(p.details->'category'->>'title', ''),
                        coalesce((SELECT string_agg(concat_ws(' ',
                            alias.title,
                            coalesce(alias.source_title, ''),
                            alias.source_id,
                            coalesce(alias.phone, ''),
                            coalesce(alias.note, ''),
                            coalesce(alias.details->'category'->>'title', '')
                        ), ' ') FROM accounting.partners alias WHERE alias.merged_into = p.id), '')
                    )), '[[:space:]  ]+', ' ', 'g'), {normFrom}, {normTo}) AS primary_text,
                    translate(regexp_replace(lower(concat_ws(' ',
                        p.title,
                        coalesce(p.source_title, ''),
                        p.source_id,
                        coalesce(p.phone, ''),
                        coalesce(p.note, ''),
                        coalesce(p.details->'category'->>'title', ''),
                        coalesce(p.details::text, ''),
                        coalesce((SELECT string_agg(concat_ws(' ',
                            alias.title,
                            coalesce(alias.source_title, ''),
                            alias.source_id,
                            coalesce(alias.phone, ''),
                            coalesce(alias.note, ''),
                            coalesce(alias.details->'category'->>'title', ''),
                            coalesce(alias.details::text, '')
                        ), ' ') FROM accounting.partners alias WHERE alias.merged_into = p.id), '')
                    )), '[[:space:]  ]+', ' ', 'g'), {normFrom}, {normTo}) AS full_text,
                    coalesce(p.details::text, '') AS details_text
                FROM accounting.partners p
                WHERE p.merged_into IS NULL
                  AND ({role}::text IS NULL
                       OR ({role}::text = 'supplier' AND (
                           coalesce(p.details->'category'->>'title', '') ~* 'постачальн|supplier'
                           OR EXISTS (SELECT 1 FROM accounting.supplier_offers so WHERE so.partner_id = p.id)
                       ))
                       OR ({role}::text = 'client' AND coalesce(p.details->'category'->>'title', '') ~* 'клієнт|покупц|client|customer'))
            ),
            scored AS (
                SELECT
                    pr.id, pr.title, pr.kind, pr.source_account, pr.source_id, pr.category, pr.source_title, pr.note, pr.merged_into, pr.phone, pr.discount_percent,
                    (
                        pr.title_norm = {lower}
                        OR pr.source_id_norm = {lower}
                        OR ({hasPhoneDigits} AND pr.phone_digits IS NOT NULL AND (pr.phone_digits = {phoneDigits} OR right(pr.phone_digits, 9) = right({phoneDigits}, 9)))
                        OR ({compactCode} <> '' AND length({compactCode}) >= 2 AND pr.source_id_compact = {compactCode})
                        OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND translate(pr.source_id_compact, {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                    ) AS exact_match,
                    (
                        strpos(pr.title_norm, {lower}) = 1
                        OR strpos(pr.source_id_norm, {lower}) = 1
                        OR ({layoutAlt} <> '' AND strpos(pr.title_norm, {layoutAlt}) = 1)
                    ) AS prefix_match,
                    (
                        ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(pr.primary_text, tok) = 0))
                        OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(pr.primary_text, tok) = 0))
                    ) AS primary_tokens_match,
                    (
                        ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(pr.full_text, tok) = 0))
                        OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0))
                        OR ({hasFallbackLiteral} AND strpos(pr.full_text, {lower}) > 0)
                    ) AS all_tokens_match,
                    ({hasAltTokens} AND NOT EXISTS (SELECT 1 FROM unnest({altTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0)) AS alt_tokens_match,
                    ({hasHomoglyphTokens} AND NOT EXISTS (SELECT 1 FROM unnest({homoglyphTokens}) AS tok WHERE strpos(translate(pr.full_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0)) AS homoglyph_tokens_match,
                    ({hasTranslitTokens} AND NOT EXISTS (SELECT 1 FROM unnest({translitTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0)) AS translit_tokens_match,
                    ({hasPhoneDigits} AND (
                        (pr.phone_digits IS NOT NULL AND strpos(pr.phone_digits, {phoneDigits}) > 0)
                        OR strpos(regexp_replace(pr.details_text, '[^0-9]+', '', 'g'), {phoneDigits}) > 0
                    )) AS phone_match,
                    (
                        ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(pr.source_id_compact, {compactCode}) > 0)
                        OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 3 AND strpos(pr.source_id_compact, {altCompactCode}) > 0)
                        OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(pr.source_id_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                    ) AS code_partial_match,
                    GREATEST(
                        CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.primary_text) ELSE 0::real END,
                        CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.primary_text) ELSE 0::real END
                    ) AS fuzzy_score
                FROM prepared pr
            )
            SELECT
                s.id, s.title, s.kind, s.source_account, s.source_id, s.category, s.source_title, s.note, s.merged_into, s.phone, s.discount_percent,
                CASE
                    WHEN s.exact_match THEN 5
                    WHEN s.prefix_match THEN 4
                    WHEN s.primary_tokens_match THEN 3
                    WHEN s.all_tokens_match THEN 2
                    WHEN s.alt_tokens_match OR s.homoglyph_tokens_match OR s.translit_tokens_match OR s.phone_match OR s.code_partial_match THEN 1
                    ELSE 0
                END::int AS search_rank,
                s.fuzzy_score
            FROM scored s
            WHERE s.exact_match
               OR s.prefix_match
               OR s.primary_tokens_match
               OR s.all_tokens_match
               OR s.alt_tokens_match
               OR s.homoglyph_tokens_match
               OR s.translit_tokens_match
               OR s.phone_match
               OR s.code_partial_match
               OR ({allowFuzzy} AND s.fuzzy_score >= {fuzzyThreshold})
            """);

        IOrderedQueryable<PartnerScoredRow> ordered = sort switch
        {
            "title_asc" => scoredRows.OrderBy(p => p.Title).ThenBy(p => p.Id),
            "title_desc" => scoredRows.OrderByDescending(p => p.Title).ThenByDescending(p => p.Id),
            _ => scoredRows.OrderByDescending(p => p.SearchRank).ThenByDescending(p => p.FuzzyScore).ThenBy(p => p.Title).ThenBy(p => p.Id),
        };

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var total = await scoredRows.CountAsync(ct);
        var items = (await ordered.Skip((page - 1) * size).Take(size).ToListAsync(ct)).Select(r => r.ToDto()).ToList();
        await tx.CommitAsync(ct);
        return Results.Ok(new RegisterPage<PartnerRow>(items, total));
    }

    private static async Task<IResult> Documents(PoliValkoDbContext db, [AsParameters] AccountingDocumentsQuery query, CancellationToken ct = default)
    {
        var register = AccountingSearch.NullIfBlank(query.Register);
        var partnerId = query.PartnerId;
        var q = query.Q;
        var status = AccountingSearch.NullIfBlank(query.Status);
        var from = query.From;
        var to = query.To;
        var queue = AccountingSearch.NullIfBlank(query.Queue);
        var page = query.Page ?? 1;
        var pageSize = query.PageSize;
        var orgId = query.OrgId ?? query.Org;
        var storeId = query.StoreId ?? query.Store;
        var paymentStatus = AccountingSearch.NullIfBlank(query.PaymentStatus);
        var sourceAccount = AccountingSearch.NullIfBlank(query.SourceAccount);
        var minAmount = query.MinAmount;
        var maxAmount = query.MaxAmount;
        var type = AccountingSearch.NullIfBlank(query.Type);
        var sort = AccountingSearch.NullIfBlank(query.Sort)?.ToLowerInvariant();

        if (InvalidPage(page, q) || from > to || minAmount > maxAmount ||
            register is not (null or "in" or "out" or "customerReturn" or "supplierReturn" or "income" or "writeOff" or "recount" or "transfer") ||
            queue is not (null or "drafts" or "postedPurchases" or "receivable" or "payable" or "settled") ||
            status is not (null or "draft" or "posted" or "cancelled" or "active" or "deactivated" or "deleted") ||
            type is not (null or "invoice" or "order" or "debtAdjustment" or "receipt" or "customerReturn" or "supplierReturn" or "bankPayment" or "cashOrder" or "stockOperation") ||
            paymentStatus is not (null or "unpaid" or "partial" or "settled") ||
            sourceAccount is { Length: > 64 } ||
            sort is not (null or "day_desc" or "day_asc" or "number_asc" or "number_desc" or "partner_asc" or "partner_desc" or "total_desc" or "total_asc" or "relevance"))
            return Invalid();

        var size = AccountingSearch.ClampPageSize(pageSize);
        var orgIdText = orgId?.ToString();
        var storeIdText = storeId?.ToString();
        var search = AccountingSearch.Build(q, enableBarcodeParsing: true);

        if (!search.HasQuery)
        {
            var rows = db.Database.SqlQuery<DocumentScoredRow>($"""
                WITH base_docs AS (
                    SELECT d.id, d.entity_type, d.kind, d.number, d.day, d.status, d.source_account, d.source_id,
                           d.organization, d.organization_id, d.partner_title, d.partner_ref, d.partner_id, d.agreement,
                           d.currency, d.amount, d.parent_ref, d.parent_kind,
                           CASE WHEN i.status = 'posted' THEN i.paid::text END AS paid,
                           i.due::text AS due,
                           CASE WHEN i.due = 0 THEN 'settled' WHEN i.paid > 0 THEN 'partial' WHEN i.due > 0 THEN 'unpaid' END AS payment_status,
                           doc.total AS total_numeric
                    FROM accounting.document_register d
                    JOIN accounting.documents doc ON doc.id = d.id
                    LEFT JOIN accounting.invoice_operations i ON i.id = d.id
                    WHERE ({partnerId}::uuid IS NULL OR d.partner_id = {partnerId}::uuid)
                      AND ({status}::text IS NULL OR d.status = {status}::text)
                      AND ({type}::text IS NULL OR d.entity_type = {type}::text)
                      AND ({from}::date IS NULL OR d.day >= {from}::date)
                      AND ({to}::date IS NULL OR d.day <= {to}::date)
                      AND ({sourceAccount}::text IS NULL OR d.source_account = {sourceAccount}::text)
                      AND ({minAmount}::numeric IS NULL OR doc.total >= {minAmount}::numeric)
                      AND ({maxAmount}::numeric IS NULL OR doc.total <= {maxAmount}::numeric)
                      AND ({register}::text IS NULL
                           OR ({register}::text = 'customerReturn' AND d.entity_type = 'customerReturn')
                           OR ({register}::text = 'supplierReturn' AND d.entity_type = 'supplierReturn')
                           OR ({register}::text IN ('in', 'out') AND d.entity_type = 'invoice' AND d.kind = {register}::text)
                           OR ({register}::text IN ('income', 'writeOff', 'recount', 'transfer') AND d.entity_type = 'stockOperation' AND d.kind = {register}::text))
                      AND ({orgId}::uuid IS NULL
                           OR doc.native_org_id = {orgId}::uuid
                           OR lower(coalesce(doc.organization_id, '')) = lower(coalesce({orgIdText}::text, ''))
                           OR EXISTS (
                               SELECT 1 FROM accounting.references org_ref
                               WHERE org_ref.id = {orgId}::uuid AND org_ref.kind = 'organization'
                                 AND org_ref.source_account = doc.source_account
                                 AND lower(org_ref.source_id) = lower(coalesce(doc.organization_id, ''))
                           ))
                      AND ({storeId}::uuid IS NULL
                           OR doc.native_store_id = {storeId}::uuid
                           OR coalesce({storeIdText}::text, '') = ANY(doc.store_ids)
                           OR EXISTS (
                               SELECT 1 FROM accounting.references store_ref
                               WHERE store_ref.id = {storeId}::uuid AND store_ref.kind = 'store'
                                 AND store_ref.source_account = doc.source_account
                                 AND EXISTS (SELECT 1 FROM unnest(doc.store_ids) sid WHERE lower(sid) = lower(store_ref.source_id))
                           ))
                )
                SELECT b.id, b.entity_type, b.kind, b.number, b.day, b.status, b.source_account, b.source_id,
                       b.organization, b.organization_id, b.partner_title, b.partner_ref, b.partner_id, b.agreement,
                       b.currency, b.amount, b.parent_ref, b.parent_kind, b.paid, b.due, b.payment_status,
                       b.total_numeric, 0::int AS search_rank, 0::real AS fuzzy_score
                FROM base_docs b
                WHERE ({paymentStatus}::text IS NULL OR b.payment_status = {paymentStatus}::text)
                  AND ({queue}::text IS NULL OR (
                      b.source_account = 'polivalko-native'
                      AND b.entity_type IN ('invoice', 'customerReturn', 'supplierReturn')
                      AND (
                          ({queue}::text = 'drafts' AND b.status = 'draft')
                          OR ({queue}::text = 'postedPurchases' AND b.entity_type = 'invoice' AND b.kind = 'in' AND b.status = 'posted')
                          OR ({queue}::text = 'receivable' AND b.kind IN ('out', 'supplierReturn') AND b.payment_status IN ('partial', 'unpaid'))
                          OR ({queue}::text = 'payable' AND b.kind IN ('in', 'customerReturn') AND b.payment_status IN ('partial', 'unpaid'))
                          OR ({queue}::text = 'settled' AND b.payment_status = 'settled')
                      )
                  ))
                """);

            var baseSort = sort ?? "day_desc";
            IOrderedQueryable<DocumentScoredRow> ordered = baseSort switch
            {
                "day_asc" => rows.OrderByDescending(d => d.Day.HasValue).ThenBy(d => d.Day).ThenBy(d => d.Id),
                "number_asc" => rows.OrderBy(d => d.Number == null).ThenBy(d => d.Number).ThenByDescending(d => d.Day.HasValue).ThenByDescending(d => d.Day).ThenByDescending(d => d.Id),
                "number_desc" => rows.OrderBy(d => d.Number == null).ThenByDescending(d => d.Number).ThenByDescending(d => d.Day.HasValue).ThenByDescending(d => d.Day).ThenByDescending(d => d.Id),
                "partner_asc" => rows.OrderBy(d => d.PartnerTitle == null).ThenBy(d => d.PartnerTitle).ThenByDescending(d => d.Day.HasValue).ThenByDescending(d => d.Day).ThenByDescending(d => d.Id),
                "partner_desc" => rows.OrderBy(d => d.PartnerTitle == null).ThenByDescending(d => d.PartnerTitle).ThenByDescending(d => d.Day.HasValue).ThenByDescending(d => d.Day).ThenByDescending(d => d.Id),
                "total_desc" => rows.OrderBy(d => d.TotalNumeric == null).ThenByDescending(d => d.TotalNumeric).ThenByDescending(d => d.Day.HasValue).ThenByDescending(d => d.Day).ThenByDescending(d => d.Id),
                "total_asc" => rows.OrderBy(d => d.TotalNumeric == null).ThenBy(d => d.TotalNumeric).ThenByDescending(d => d.Day.HasValue).ThenByDescending(d => d.Day).ThenByDescending(d => d.Id),
                _ => rows.OrderByDescending(d => d.Day.HasValue).ThenByDescending(d => d.Day).ThenByDescending(d => d.Id),
            };

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var baseTotal = await rows.CountAsync(ct);
            var baseItems = (await ordered.Skip((page - 1) * size).Take(size).ToListAsync(ct)).Select(r => r.ToDto()).ToList();
            await tx.CommitAsync(ct);
            return Results.Ok(new RegisterPage<DocumentRow>(baseItems, baseTotal));
        }

        var lower = search.Lower;
        var layoutAlt = search.LayoutAlt;
        var compactCode = search.CompactCode;
        var altCompactCode = search.AltCompactCode;
        var homoglyphCompact = search.HomoglyphCompactCode;
        var phoneDigits = search.PhoneDigits;
        var barcodeCandidates = search.BarcodeCandidates;
        var barcodeAttrNames = SearchBarcodeParser.BarcodeAttributeNames;
        var normFrom = SqlSearch.NormalizeFrom;
        var normTo = SqlSearch.NormalizeTo;
        var homoglyphFrom = SqlSearch.HomoglyphFrom;
        var homoglyphTo = SqlSearch.HomoglyphTo;
        var tokens = search.Tokens;
        var rawTokens = search.RawTokens;
        var altTokens = search.AltTokens;
        var homoglyphTokens = search.HomoglyphTokens;
        var translitTokens = search.TranslitTokens;
        var hasTokens = search.HasTokens;
        var hasRawTokens = search.HasRawTokens;
        var hasAltTokens = search.HasAltTokens;
        var hasHomoglyphTokens = search.HasHomoglyphTokens;
        var hasTranslitTokens = search.HasTranslitTokens;
        var hasBarcodes = search.HasBarcodes;
        var hasPhoneDigits = search.HasPhoneDigits;
        var hasFallbackLiteral = search.HasFallbackLiteral;
        var isBarcodeOnlyIntent = search.IsBarcodeOnlyIntent;
        var allowFuzzy = search.AllowFuzzy;
        var fuzzyTerm = search.FuzzyTerm;
        var altFuzzyTerm = search.AltFuzzyTerm;
        var fuzzyThreshold = search.FuzzyThreshold;

        var (p1, p2, pAlt, pTranslit, barcodeTrgm, phoneLike, trgmFuzzy, trgmAltFuzzy) =
            AccountingSearch.BuildDocumentCandidatePatterns(search);
        var effectiveSort = sort ?? "relevance";
        var offset = (page - 1) * size;

        Task<List<DocumentSearchPagedRow>> QuerySearchPageAsync(int take, int skip) =>
            db.Database.SqlQuery<DocumentSearchPagedRow>($"""
                WITH known_accounts AS (
                    SELECT DISTINCT source_account FROM accounting.partners
                    UNION
                    SELECT DISTINCT source_account FROM accounting.references
                    UNION
                    SELECT 'polivalko-native'::text
                    UNION
                    SELECT 'valko-dntrade'::text
                ),
                matched_partner_seeds AS (
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE p.title ILIKE {p1}
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE p.source_title IS NOT NULL AND p.source_title ILIKE {p1}
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE p.note IS NOT NULL AND p.note ILIKE {p1}
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE lower(p.source_id) = {lower}
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {p2}::text IS NOT NULL AND (
                        p.title ILIKE {p2}::text
                        OR (p.source_title IS NOT NULL AND p.source_title ILIKE {p2}::text)
                        OR (p.note IS NOT NULL AND p.note ILIKE {p2}::text)
                    )
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {pAlt}::text IS NOT NULL AND (
                        p.title ILIKE {pAlt}::text
                        OR (p.source_title IS NOT NULL AND p.source_title ILIKE {pAlt}::text)
                    )
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {pTranslit}::text IS NOT NULL AND (
                        p.title ILIKE {pTranslit}::text
                        OR (p.source_title IS NOT NULL AND p.source_title ILIKE {pTranslit}::text)
                    )
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {hasPhoneDigits} AND (
                        (p.phone_digits IS NOT NULL AND strpos(p.phone_digits, {phoneDigits}) > 0)
                        OR (p.phone IS NOT NULL AND {phoneLike}::text IS NOT NULL AND p.phone ILIKE {phoneLike}::text)
                    )
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {trgmFuzzy}::text IS NOT NULL AND {trgmFuzzy}::text <% p.title
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {trgmFuzzy}::text IS NOT NULL AND p.source_title IS NOT NULL AND {trgmFuzzy}::text <% p.source_title
                    UNION
                    SELECT p.id, coalesce(p.merged_into, p.id) AS canonical_id
                    FROM accounting.partners p
                    WHERE {trgmAltFuzzy}::text IS NOT NULL AND {trgmAltFuzzy}::text <% p.title
                ),
                matched_partners AS (
                    SELECT p.id, p.source_account, p.source_id
                    FROM accounting.partners p
                    WHERE p.id IN (SELECT canonical_id FROM matched_partner_seeds)
                    UNION
                    SELECT p.id, p.source_account, p.source_id
                    FROM accounting.partners p
                    WHERE p.merged_into IN (SELECT canonical_id FROM matched_partner_seeds)
                ),
                barcode_matched_products AS (
                    SELECT DISTINCT a.product_id AS id
                    FROM catalog.product_attributes a
                    WHERE {hasBarcodes}
                      AND {barcodeTrgm}::text IS NOT NULL
                      AND a.value ILIKE {barcodeTrgm}::text
                      AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                      AND replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                ),
                barcode_matched_docs AS (
                    SELECT DISTINCT l.document_id
                    FROM barcode_matched_products bp
                    JOIN catalog.products cp ON cp.id = bp.id
                    JOIN accounting.product_document_lines l
                      ON l.source_account = 'polivalko-native' AND l.product_ref = lower(cp.id::text)
                    UNION
                    SELECT DISTINCT l.document_id
                    FROM barcode_matched_products bp
                    JOIN catalog.products cp ON cp.id = bp.id
                    JOIN accounting.product_document_lines l
                      ON l.source_account = 'valko-dntrade'
                     AND l.product_ref IN (
                         lower(cp.navkolo_id),
                         lower(regexp_replace(cp.navkolo_id, '^dntrade-code:', ''))
                     )
                ),
                matched_products AS (
                    SELECT p.id, p.navkolo_id, p.name, p.display_name, p.sku, p.brand
                    FROM catalog.products p
                    WHERE p.name ILIKE {p1}
                       OR (p.display_name IS NOT NULL AND p.display_name ILIKE {p1})
                       OR p.sku ILIKE {p1}
                       OR (p.brand IS NOT NULL AND p.brand ILIKE {p1})
                    UNION
                    SELECT p.id, p.navkolo_id, p.name, p.display_name, p.sku, p.brand
                    FROM catalog.products p
                    WHERE {p2}::text IS NOT NULL AND (
                        p.name ILIKE {p2}::text
                        OR (p.display_name IS NOT NULL AND p.display_name ILIKE {p2}::text)
                        OR p.sku ILIKE {p2}::text
                    )
                    UNION
                    SELECT p.id, p.navkolo_id, p.name, p.display_name, p.sku, p.brand
                    FROM catalog.products p
                    WHERE {pAlt}::text IS NOT NULL AND (
                        p.name ILIKE {pAlt}::text
                        OR (p.display_name IS NOT NULL AND p.display_name ILIKE {pAlt}::text)
                        OR p.sku ILIKE {pAlt}::text
                    )
                    UNION
                    SELECT p.id, p.navkolo_id, p.name, p.display_name, p.sku, p.brand
                    FROM catalog.products p
                    WHERE {pTranslit}::text IS NOT NULL AND (
                        p.name ILIKE {pTranslit}::text
                        OR (p.display_name IS NOT NULL AND p.display_name ILIKE {pTranslit}::text)
                        OR p.sku ILIKE {pTranslit}::text
                    )
                ),
                product_matched_docs AS (
                    SELECT x.document_id,
                           string_agg(DISTINCT concat_ws(' ', x.name, coalesce(x.display_name, ''), x.sku, coalesce(x.brand, '')), ' ') AS matched_product_text
                    FROM (
                        SELECT l.document_id, mp.name, mp.display_name, mp.sku, mp.brand
                        FROM matched_products mp
                        JOIN accounting.product_document_lines l
                          ON l.source_account = 'polivalko-native' AND l.product_ref = lower(mp.id::text)
                        UNION ALL
                        SELECT l.document_id, mp.name, mp.display_name, mp.sku, mp.brand
                        FROM matched_products mp
                        JOIN accounting.product_document_lines l
                          ON l.source_account = 'valko-dntrade'
                         AND l.product_ref IN (
                             lower(mp.navkolo_id),
                             lower(regexp_replace(mp.navkolo_id, '^dntrade-code:', ''))
                         )
                    ) x
                    GROUP BY x.document_id
                ),
                candidate_doc_ids AS MATERIALIZED (
                    SELECT doc.id FROM accounting.documents doc
                    WHERE doc.number IS NOT NULL AND doc.number ILIKE {p1}
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {p2}::text IS NOT NULL AND doc.number IS NOT NULL AND doc.number ILIKE {p2}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {pAlt}::text IS NOT NULL AND doc.number IS NOT NULL AND doc.number ILIKE {pAlt}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {pTranslit}::text IS NOT NULL AND doc.number IS NOT NULL AND doc.number ILIKE {pTranslit}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE doc.partner_title IS NOT NULL AND doc.partner_title ILIKE {p1}
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {p2}::text IS NOT NULL AND doc.partner_title IS NOT NULL AND doc.partner_title ILIKE {p2}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {pAlt}::text IS NOT NULL AND doc.partner_title IS NOT NULL AND doc.partner_title ILIKE {pAlt}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {pTranslit}::text IS NOT NULL AND doc.partner_title IS NOT NULL AND doc.partner_title ILIKE {pTranslit}::text
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {trgmFuzzy}::text IS NOT NULL AND doc.partner_title IS NOT NULL AND {trgmFuzzy}::text <% doc.partner_title
                    UNION
                    SELECT doc.id FROM accounting.documents doc
                    WHERE {trgmFuzzy}::text IS NOT NULL AND doc.number IS NOT NULL AND {trgmFuzzy}::text <% doc.number
                    UNION
                    SELECT doc.id
                    FROM matched_partners mp
                    JOIN accounting.documents doc
                      ON doc.source_account = mp.source_account
                     AND lower(doc.partner_ref) = lower(mp.source_id)
                    UNION
                    SELECT doc.id
                    FROM matched_partners mp
                    JOIN accounting.documents doc
                      ON doc.native_partner_id IS NOT NULL
                     AND doc.native_partner_id = mp.id
                    UNION
                    SELECT document_id FROM product_matched_docs
                    UNION
                    SELECT document_id FROM barcode_matched_docs
                    UNION
                    SELECT doc.id
                    FROM known_accounts ka
                    JOIN accounting.documents doc
                      ON doc.source_account = ka.source_account
                     AND lower(doc.source_id) = {lower}
                    UNION
                    SELECT doc.id
                    FROM known_accounts ka
                    JOIN accounting.documents doc
                      ON doc.source_account = ka.source_account
                     AND lower(doc.parent_ref) = {lower}
                    UNION
                    SELECT sr.document_id
                    FROM accounting.supplier_returns sr
                    WHERE sr.reason IS NOT NULL AND sr.reason ILIKE {p1}
                    UNION
                    SELECT doc.id
                    FROM accounting.documents doc
                    WHERE doc.source_account = 'polivalko-native'
                      AND (
                          (doc.details->'supplierInvoice'->>'number') ILIKE {p1}
                          OR (doc.details->>'orderNumber') ILIKE {p1}
                          OR (doc.details->'pos'->>'orderNumber') ILIKE {p1}
                          OR (doc.details->>'trackingNumber') ILIKE {p1}
                          OR (doc.details->'dropship'->>'trackingNumber') ILIKE {p1}
                          OR (doc.details->>'comment') ILIKE {p1}
                          OR (doc.details->>'note') ILIKE {p1}
                          OR (doc.details->>'reason') ILIKE {p1}
                          OR (doc.details->'crossdockOrderNumbers')::text ILIKE {p1}
                          OR ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(
                              regexp_replace(lower(concat_ws(' ',
                                  coalesce(doc.number, ''),
                                  doc.source_id,
                                  coalesce(doc.details->'supplierInvoice'->>'number', ''),
                                  coalesce(doc.details->>'orderNumber', ''),
                                  coalesce(doc.details->'pos'->>'orderNumber', ''),
                                  coalesce(doc.details->>'trackingNumber', ''),
                                  coalesce(doc.details->'dropship'->>'trackingNumber', '')
                              )), '[^a-zа-яіїєґ0-9]+', '', 'g'), {compactCode}) > 0)
                      )
                    UNION
                    SELECT doc.id
                    FROM accounting.documents doc
                    WHERE {partnerId}::uuid IS NOT NULL
                      AND (
                          doc.native_partner_id = {partnerId}::uuid
                          OR EXISTS (
                              SELECT 1 FROM accounting.partners p
                              WHERE (p.id = {partnerId}::uuid OR p.merged_into = {partnerId}::uuid)
                                AND p.source_account = doc.source_account
                                AND lower(p.source_id) = lower(doc.partner_ref)
                          )
                      )
                ),
                base_docs AS (
                    SELECT doc.id, doc.entity_type, doc.kind, doc.number, doc.day, doc.status, doc.source_account, doc.source_id,
                           doc.organization, doc.organization_id,
                           coalesce(pt.title, doc.partner_title) AS partner_title,
                           doc.partner_ref,
                           coalesce(doc.native_partner_id, p_link.id) AS partner_id,
                           doc.agreement,
                           doc.currency,
                           doc.total::text AS amount,
                           doc.parent_ref, doc.parent_kind,
                           CASE WHEN i.status = 'posted' THEN i.paid::text END AS paid,
                           i.due::text AS due,
                           CASE WHEN i.due = 0 THEN 'settled' WHEN i.paid > 0 THEN 'partial' WHEN i.due > 0 THEN 'unpaid' END AS payment_status,
                           doc.total AS total_numeric,
                           doc.native_org_id, doc.native_store_id, doc.store_ids, doc.details,
                           pt.title AS pt_title, pt.source_title AS pt_source_title, pt.source_id AS pt_source_id,
                           pt.note AS pt_note, pt.phone_digits AS pt_phone_digits, pt.details AS pt_details
                    FROM candidate_doc_ids c
                    JOIN accounting.documents doc ON doc.id = c.id
                    LEFT JOIN LATERAL (
                        SELECT (array_agg(coalesce(p.merged_into, p.id)))[1] AS id
                        FROM accounting.partners p
                        WHERE p.source_account = doc.source_account
                          AND lower(p.source_id) = lower(doc.partner_ref)
                        HAVING count(*) = 1
                    ) p_link ON doc.native_partner_id IS NULL AND doc.partner_ref IS NOT NULL
                    LEFT JOIN accounting.partners pt ON pt.id = coalesce(doc.native_partner_id, p_link.id)
                    LEFT JOIN accounting.invoice_operations i ON i.id = doc.id
                    WHERE ({partnerId}::uuid IS NULL OR coalesce(doc.native_partner_id, p_link.id) = {partnerId}::uuid)
                      AND ({status}::text IS NULL OR doc.status = {status}::text)
                      AND ({type}::text IS NULL OR doc.entity_type = {type}::text)
                      AND ({from}::date IS NULL OR doc.day >= {from}::date)
                      AND ({to}::date IS NULL OR doc.day <= {to}::date)
                      AND ({sourceAccount}::text IS NULL OR doc.source_account = {sourceAccount}::text)
                      AND ({minAmount}::numeric IS NULL OR doc.total >= {minAmount}::numeric)
                      AND ({maxAmount}::numeric IS NULL OR doc.total <= {maxAmount}::numeric)
                      AND ({register}::text IS NULL
                           OR ({register}::text = 'customerReturn' AND doc.entity_type = 'customerReturn')
                           OR ({register}::text = 'supplierReturn' AND doc.entity_type = 'supplierReturn')
                           OR ({register}::text IN ('in', 'out') AND doc.entity_type = 'invoice' AND doc.kind = {register}::text)
                           OR ({register}::text IN ('income', 'writeOff', 'recount', 'transfer') AND doc.entity_type = 'stockOperation' AND doc.kind = {register}::text))
                      AND ({orgId}::uuid IS NULL
                           OR doc.native_org_id = {orgId}::uuid
                           OR lower(coalesce(doc.organization_id, '')) = lower(coalesce({orgIdText}::text, ''))
                           OR EXISTS (
                               SELECT 1 FROM accounting.references org_ref
                               WHERE org_ref.id = {orgId}::uuid AND org_ref.kind = 'organization'
                                 AND org_ref.source_account = doc.source_account
                                 AND lower(org_ref.source_id) = lower(coalesce(doc.organization_id, ''))
                           ))
                      AND ({storeId}::uuid IS NULL
                           OR doc.native_store_id = {storeId}::uuid
                           OR coalesce({storeIdText}::text, '') = ANY(doc.store_ids)
                           OR EXISTS (
                               SELECT 1 FROM accounting.references store_ref
                               WHERE store_ref.id = {storeId}::uuid AND store_ref.kind = 'store'
                                 AND store_ref.source_account = doc.source_account
                                 AND EXISTS (SELECT 1 FROM unnest(doc.store_ids) sid WHERE lower(sid) = lower(store_ref.source_id))
                           ))
                ),
                filtered_docs AS (
                    SELECT *
                    FROM base_docs b
                    WHERE ({paymentStatus}::text IS NULL OR b.payment_status = {paymentStatus}::text)
                      AND ({queue}::text IS NULL OR (
                          b.source_account = 'polivalko-native'
                          AND b.entity_type IN ('invoice', 'customerReturn', 'supplierReturn')
                          AND (
                              ({queue}::text = 'drafts' AND b.status = 'draft')
                              OR ({queue}::text = 'postedPurchases' AND b.entity_type = 'invoice' AND b.kind = 'in' AND b.status = 'posted')
                              OR ({queue}::text = 'receivable' AND b.kind IN ('out', 'supplierReturn') AND b.payment_status IN ('partial', 'unpaid'))
                              OR ({queue}::text = 'payable' AND b.kind IN ('in', 'customerReturn') AND b.payment_status IN ('partial', 'unpaid'))
                              OR ({queue}::text = 'settled' AND b.payment_status = 'settled')
                          )
                      ))
                ),
                prepared AS (
                    SELECT
                        f.id, f.entity_type, f.kind, f.number, f.day, f.status, f.source_account, f.source_id,
                        f.organization, f.organization_id, f.partner_title, f.partner_ref, f.partner_id, f.agreement,
                        f.currency, f.amount, f.parent_ref, f.parent_kind, f.paid, f.due, f.payment_status, f.total_numeric,
                        lower(trim(coalesce(f.number, ''))) AS number_norm,
                        lower(trim(f.source_id)) AS source_id_norm,
                        lower(trim(coalesce(f.details->'supplierInvoice'->>'number', ''))) AS paper_number_norm,
                        regexp_replace(lower(concat_ws(' ',
                            coalesce(f.number, ''),
                            f.source_id,
                            coalesce(f.details->'supplierInvoice'->>'number', ''),
                            coalesce(f.details->>'orderNumber', ''),
                            coalesce(f.details->'pos'->>'orderNumber', ''),
                            coalesce(f.details->>'trackingNumber', ''),
                            coalesce(f.details->'dropship'->>'trackingNumber', ''),
                            coalesce(f.details->>'ttn', ''),
                            coalesce(f.details->>'delivery_ttn', '')
                        )), '[^a-zа-яіїєґ0-9]+', '', 'g') AS codes_compact,
                        translate(lower(concat_ws(' ',
                            coalesce(f.number, ''),
                            f.source_id,
                            coalesce(f.partner_title, ''),
                            coalesce(f.pt_title, ''),
                            coalesce(f.pt_source_title, ''),
                            coalesce(o.title, f.organization, ''),
                            coalesce(f.details->'supplierInvoice'->>'number', ''),
                            coalesce(f.details->>'orderNumber', ''),
                            coalesce(f.details->'pos'->>'orderNumber', ''),
                            coalesce(f.details->>'trackingNumber', ''),
                            coalesce(f.details->'dropship'->>'trackingNumber', ''),
                            coalesce(f.details->>'ttn', ''),
                            coalesce(f.details->>'delivery_ttn', '')
                        )), {normFrom}, {normTo}) AS primary_text,
                        translate(lower(concat_ws(' ',
                            coalesce(f.number, ''),
                            f.source_id,
                            coalesce(f.partner_title, ''),
                            coalesce(f.partner_ref, ''),
                            coalesce(f.parent_ref, ''),
                            coalesce(f.agreement, ''),
                            coalesce(f.amount, ''),
                            coalesce(f.pt_title, ''),
                            coalesce(f.pt_source_title, ''),
                            coalesce(f.pt_source_id, ''),
                            coalesce(f.pt_note, ''),
                            coalesce(o.title, f.organization, ''),
                            coalesce(st.title, ''),
                            coalesce((SELECT string_agg(sref.title, ' ') FROM accounting.references sref WHERE sref.kind = 'store' AND sref.source_account = f.source_account AND EXISTS (SELECT 1 FROM unnest(f.store_ids) sid WHERE lower(sid) = lower(sref.source_id))), ''),
                            coalesce(f.details->'supplierInvoice'->>'number', ''),
                            coalesce(f.details->>'comment', ''),
                            coalesce(f.details->>'note', ''),
                            coalesce(f.details->>'reason', ''),
                            coalesce(f.details->'dropship'->>'comment', ''),
                            coalesce(sr.reason, ''),
                            coalesce(f.details->>'orderNumber', ''),
                            coalesce(f.details->'pos'->>'orderNumber', ''),
                            coalesce(f.details->>'trackingNumber', ''),
                            coalesce(f.details->'dropship'->>'trackingNumber', ''),
                            coalesce(f.details->>'ttn', ''),
                            coalesce(f.details->>'delivery_ttn', ''),
                            coalesce((f.details->'crossdockOrderNumbers')::text, ''),
                            coalesce((SELECT string_agg(concat_ws(' ', alias.title, coalesce(alias.source_title, ''), alias.source_id, coalesce(alias.note, '')), ' ') FROM accounting.partners alias WHERE alias.merged_into = f.partner_id), ''),
                            coalesce(pmd.matched_product_text, '')
                        )), {normFrom}, {normTo}) AS full_text,
                        (bmd.document_id IS NOT NULL) AS line_barcode_match,
                        f.pt_phone_digits,
                        CASE WHEN {hasPhoneDigits} THEN coalesce(f.pt_details::text, '') || ' ' || coalesce(f.details::text, '') ELSE '' END AS phone_haystack
                    FROM filtered_docs f
                    LEFT JOIN accounting.references o ON o.id = f.native_org_id
                    LEFT JOIN accounting.references st ON st.id = f.native_store_id
                    LEFT JOIN accounting.supplier_returns sr ON sr.document_id = f.id
                    LEFT JOIN product_matched_docs pmd ON pmd.document_id = f.id
                    LEFT JOIN barcode_matched_docs bmd ON bmd.document_id = f.id
                ),
                scored AS (
                    SELECT
                        pr.id, pr.entity_type, pr.kind, pr.number, pr.day, pr.status, pr.source_account, pr.source_id,
                        pr.organization, pr.organization_id, pr.partner_title, pr.partner_ref, pr.partner_id, pr.agreement,
                        pr.currency, pr.amount, pr.parent_ref, pr.parent_kind, pr.paid, pr.due, pr.payment_status, pr.total_numeric,
                        (
                            pr.number_norm = {lower}
                            OR pr.source_id_norm = {lower}
                            OR pr.paper_number_norm = {lower}
                            OR pr.line_barcode_match
                        ) AS exact_match,
                        (
                            strpos(pr.number_norm, {lower}) = 1
                            OR strpos(pr.paper_number_norm, {lower}) = 1
                            OR strpos(pr.primary_text, {lower}) = 1
                            OR ({layoutAlt} <> '' AND strpos(pr.primary_text, {layoutAlt}) = 1)
                        ) AS prefix_match,
                        (
                            ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(pr.primary_text, tok) = 0))
                            OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(pr.primary_text, tok) = 0))
                        ) AS primary_tokens_match,
                        (
                            ({hasTokens} AND NOT EXISTS (SELECT 1 FROM unnest({tokens}) AS tok WHERE strpos(pr.full_text, tok) = 0))
                            OR ({hasRawTokens} AND NOT EXISTS (SELECT 1 FROM unnest({rawTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0))
                            OR (({hasFallbackLiteral} OR {isBarcodeOnlyIntent}) AND strpos(pr.full_text, {lower}) > 0)
                            OR ({isBarcodeOnlyIntent} AND {hasBarcodes} AND EXISTS (SELECT 1 FROM unnest({barcodeCandidates}) AS bc WHERE length(bc) >= 6 AND strpos(pr.full_text, bc) > 0))
                        ) AS all_tokens_match,
                        ({hasAltTokens} AND NOT EXISTS (SELECT 1 FROM unnest({altTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0)) AS alt_tokens_match,
                        ({hasHomoglyphTokens} AND NOT EXISTS (SELECT 1 FROM unnest({homoglyphTokens}) AS tok WHERE strpos(translate(pr.full_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0)) AS homoglyph_tokens_match,
                        ({hasTranslitTokens} AND NOT EXISTS (SELECT 1 FROM unnest({translitTokens}) AS tok WHERE strpos(pr.full_text, tok) = 0)) AS translit_tokens_match,
                        ({hasPhoneDigits} AND (
                            (pr.pt_phone_digits IS NOT NULL AND strpos(pr.pt_phone_digits, {phoneDigits}) > 0)
                            OR strpos(regexp_replace(pr.phone_haystack, '[^0-9]+', '', 'g'), {phoneDigits}) > 0
                        )) AS phone_match,
                        (
                            ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(pr.codes_compact, {compactCode}) > 0)
                            OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 3 AND strpos(pr.codes_compact, {altCompactCode}) > 0)
                            OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(pr.codes_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                        ) AS code_partial_match,
                        GREATEST(
                            CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.primary_text) ELSE 0::real END,
                            CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.primary_text) ELSE 0::real END
                        ) AS fuzzy_score
                    FROM prepared pr
                ),
                matched AS (
                    SELECT
                        s.id, s.entity_type, s.kind, s.number, s.day, s.status, s.source_account, s.source_id,
                        s.organization, s.organization_id, s.partner_title, s.partner_ref, s.partner_id, s.agreement,
                        s.currency, s.amount, s.parent_ref, s.parent_kind, s.paid, s.due, s.payment_status, s.total_numeric,
                        CASE
                            WHEN s.exact_match THEN 5
                            WHEN s.prefix_match THEN 4
                            WHEN s.primary_tokens_match THEN 3
                            WHEN s.all_tokens_match THEN 2
                            WHEN s.alt_tokens_match OR s.homoglyph_tokens_match OR s.translit_tokens_match OR s.phone_match OR s.code_partial_match THEN 1
                            ELSE 0
                        END::int AS search_rank,
                        s.fuzzy_score
                    FROM scored s
                    WHERE s.exact_match
                       OR s.prefix_match
                       OR s.primary_tokens_match
                       OR s.all_tokens_match
                       OR s.alt_tokens_match
                       OR s.homoglyph_tokens_match
                       OR s.translit_tokens_match
                       OR s.phone_match
                       OR s.code_partial_match
                       OR ({allowFuzzy} AND s.fuzzy_score >= {fuzzyThreshold})
                )
                SELECT
                    m.id, m.entity_type, m.kind, m.number, m.day, m.status, m.source_account, m.source_id,
                    m.organization, m.organization_id, m.partner_title, m.partner_ref, m.partner_id, m.agreement,
                    m.currency, m.amount, m.parent_ref, m.parent_kind, m.paid, m.due, m.payment_status,
                    count(*) OVER()::int AS total_count
                FROM matched m
                ORDER BY
                    CASE WHEN {effectiveSort} = 'relevance' THEN m.search_rank END DESC,
                    CASE WHEN {effectiveSort} = 'relevance' THEN m.fuzzy_score END DESC,
                    CASE WHEN {effectiveSort} = 'day_asc' THEN (CASE WHEN m.day IS NULL THEN 1 ELSE 0 END) END ASC,
                    CASE WHEN {effectiveSort} = 'day_asc' THEN m.day END ASC,
                    CASE WHEN {effectiveSort} = 'day_asc' THEN m.id END ASC,
                    CASE WHEN {effectiveSort} IN ('number_asc', 'number_desc') THEN (CASE WHEN m.number IS NULL THEN 1 ELSE 0 END) END ASC,
                    CASE WHEN {effectiveSort} = 'number_asc' THEN m.number END ASC,
                    CASE WHEN {effectiveSort} = 'number_desc' THEN m.number END DESC,
                    CASE WHEN {effectiveSort} IN ('partner_asc', 'partner_desc') THEN (CASE WHEN m.partner_title IS NULL THEN 1 ELSE 0 END) END ASC,
                    CASE WHEN {effectiveSort} = 'partner_asc' THEN m.partner_title END ASC,
                    CASE WHEN {effectiveSort} = 'partner_desc' THEN m.partner_title END DESC,
                    CASE WHEN {effectiveSort} IN ('total_asc', 'total_desc') THEN (CASE WHEN m.total_numeric IS NULL THEN 1 ELSE 0 END) END ASC,
                    CASE WHEN {effectiveSort} = 'total_desc' THEN m.total_numeric END DESC,
                    CASE WHEN {effectiveSort} = 'total_asc' THEN m.total_numeric END ASC,
                    (CASE WHEN m.day IS NULL THEN 1 ELSE 0 END) ASC,
                    m.day DESC,
                    m.id DESC
                LIMIT {take} OFFSET {skip}
                """).ToListAsync(ct);

        var pageRows = await QuerySearchPageAsync(size, offset);
        int searchTotal;
        if (pageRows.Count > 0)
        {
            searchTotal = pageRows[0].TotalCount;
        }
        else if (page > 1)
        {
            var probe = await QuerySearchPageAsync(1, 0);
            searchTotal = probe.Count > 0 ? probe[0].TotalCount : 0;
        }
        else
        {
            searchTotal = 0;
        }

        return Results.Ok(new RegisterPage<DocumentRow>(pageRows.Select(r => r.ToDto()).ToList(), searchTotal));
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
        var documents = AllDocuments(db).Where(x => x.SourceAccount == doc.SourceAccount);
        List<DocumentRow> parents = [];
        if (doc.ParentRef is { } parent && doc.ParentKind != null)
            parents = await documents.Where(x => (x.EntityType == "invoice" || x.EntityType == "receipt" || x.EntityType == "customerReturn") &&
                x.SourceId.ToLower() == parent.ToLower() && x.Kind == doc.ParentKind).OrderBy(x => x.Id).ToListAsync(ct);
        List<DocumentRow> related = [];
        if (doc.EntityType is "invoice" or "receipt" or "customerReturn")
            related = await documents.Where(x => x.ParentRef != null && x.ParentRef.ToLower() == doc.SourceId.ToLower() &&
                x.ParentKind == doc.Kind).OrderBy(x => x.Day).ThenBy(x => x.Id).ToListAsync(ct);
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

internal sealed record AccountingSearchInput(
    bool HasQuery,
    string Lower,
    string LayoutAlt,
    string CompactCode,
    string AltCompactCode,
    string HomoglyphCompactCode,
    string PhoneDigits,
    string[] BarcodeCandidates,
    string[] Tokens,
    string[] RawTokens,
    string[] AltTokens,
    string[] HomoglyphTokens,
    string[] TranslitTokens,
    string FuzzyTerm,
    string AltFuzzyTerm,
    float FuzzyThreshold,
    bool HasTokens,
    bool HasRawTokens,
    bool HasAltTokens,
    bool HasHomoglyphTokens,
    bool HasTranslitTokens,
    bool HasBarcodes,
    bool HasPhoneDigits,
    bool HasFallbackLiteral,
    bool IsBarcodeOnlyIntent,
    bool AllowFuzzy)
{
    public static readonly AccountingSearchInput Empty = new(
        HasQuery: false,
        Lower: string.Empty,
        LayoutAlt: string.Empty,
        CompactCode: string.Empty,
        AltCompactCode: string.Empty,
        HomoglyphCompactCode: string.Empty,
        PhoneDigits: string.Empty,
        BarcodeCandidates: [],
        Tokens: [],
        RawTokens: [],
        AltTokens: [],
        HomoglyphTokens: [],
        TranslitTokens: [],
        FuzzyTerm: string.Empty,
        AltFuzzyTerm: string.Empty,
        FuzzyThreshold: 0.42f,
        HasTokens: false,
        HasRawTokens: false,
        HasAltTokens: false,
        HasHomoglyphTokens: false,
        HasTranslitTokens: false,
        HasBarcodes: false,
        HasPhoneDigits: false,
        HasFallbackLiteral: false,
        IsBarcodeOnlyIntent: false,
        AllowFuzzy: false);
}

internal static class AccountingSearch
{
    internal static readonly string[] UnitAttributeNames =
    [
        "одиниця виміру", "од. виміру", "одиниця", "unit",
    ];

    internal static readonly string[] BarcodeAndCodeAttributeNames =
        [.. SearchBarcodeParser.BarcodeAttributeNames, .. SearchBarcodeParser.CodeAttributeNames];

    internal static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static int ClampPageSize(int? value, int defaultSize = 50, int maxSize = 200) =>
        Math.Clamp(value ?? defaultSize, 1, maxSize);

    internal static AccountingSearchInput Build(string? rawQuery, bool enableBarcodeParsing = true)
    {
        var trimmed = NullIfBlank(rawQuery);
        if (trimmed is null)
        {
            return AccountingSearchInput.Empty;
        }

        var options = new SearchQueryOptions(
            EnableBarcodeParsing: enableBarcodeParsing,
            AllowSingleLetterFallback: true);
        var terms = SqlSearch.Build(trimmed, options);
        var lower = terms.CleanedLower;
        if (lower.Length == 0)
        {
            return AccountingSearchInput.Empty;
        }

        var layoutAlt = terms.LayoutAltLower ?? string.Empty;
        var compactCode = terms.CompactCode;
        var altCompactCode = layoutAlt.Length > 0 ? SearchTextNormalizer.CompactAlphanumeric(layoutAlt) : string.Empty;
        if (string.Equals(altCompactCode, compactCode, StringComparison.Ordinal))
        {
            altCompactCode = string.Empty;
        }

        var homoglyphCompact = terms.HomoglyphCompactCode;
        var phoneDigits = terms.PhoneDigits ?? string.Empty;
        var tokens = terms.RequiredStems;
        string[] rawTokens = [];
        if (!terms.IsBarcodeOnlyIntent)
        {
            var split = SearchQueryAnalyzer.SplitRawTokens(lower);
            var rawList = new List<string>(Math.Min(split.Count, 8));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in split)
            {
                if (part.Length == 0 || !part.Any(char.IsLetterOrDigit)) continue;
                if (part.Length == 1 && !char.IsAsciiDigit(part[0])) continue;
                if (SearchStemmer.StopWords.Contains(part)) continue;
                var stem = part.Any(char.IsAsciiDigit) ? part : SearchStemmer.Stem(part);
                if (seen.Add(stem))
                {
                    rawList.Add(stem);
                    if (rawList.Count >= 8) break;
                }
            }

            if (rawList.Count > 0 && !rawList.SequenceEqual(tokens, StringComparer.Ordinal))
            {
                rawTokens = rawList.ToArray();
            }
        }

        var altTokens = terms.AltStems;
        var homoglyphTokens = terms.HomoglyphStems;
        var translitTokens = terms.TranslitStems;
        var barcodeCandidates = terms.BarcodeCandidates;
        var allowFuzzy = terms.AllowFuzzy && terms.FuzzyTerm.Length > 0;
        var fuzzyTerm = allowFuzzy ? terms.FuzzyTerm : string.Empty;
        var altFuzzyTerm = allowFuzzy ? (terms.AltFuzzyTerm ?? string.Empty) : string.Empty;
        var fuzzyThreshold = lower.Length >= 5 ? 0.40f : 0.48f;
        var hasFallbackLiteral = terms.IsEmpty && lower.Length > 0;

        return new AccountingSearchInput(
            HasQuery: true,
            Lower: lower,
            LayoutAlt: layoutAlt,
            CompactCode: compactCode,
            AltCompactCode: altCompactCode,
            HomoglyphCompactCode: homoglyphCompact,
            PhoneDigits: phoneDigits,
            BarcodeCandidates: barcodeCandidates,
            Tokens: tokens,
            RawTokens: rawTokens,
            AltTokens: altTokens,
            HomoglyphTokens: homoglyphTokens,
            TranslitTokens: translitTokens,
            FuzzyTerm: fuzzyTerm,
            AltFuzzyTerm: altFuzzyTerm,
            FuzzyThreshold: fuzzyThreshold,
            HasTokens: tokens.Length > 0,
            HasRawTokens: rawTokens.Length > 0,
            HasAltTokens: altTokens.Length > 0,
            HasHomoglyphTokens: homoglyphTokens.Length > 0,
            HasTranslitTokens: translitTokens.Length > 0,
            HasBarcodes: barcodeCandidates.Length > 0,
            HasPhoneDigits: phoneDigits.Length > 0,
            HasFallbackLiteral: hasFallbackLiteral,
            IsBarcodeOnlyIntent: terms.IsBarcodeOnlyIntent,
            AllowFuzzy: allowFuzzy);
    }

    internal static (
        string P1,
        string? P2,
        string? PAlt,
        string? PTranslit,
        string? BarcodeTrgm,
        string? PhoneLike,
        string? TrgmFuzzy,
        string? TrgmAltFuzzy) BuildDocumentCandidatePatterns(AccountingSearchInput search)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var orderedTokens = search.Tokens
            .OrderByDescending(t => t.Length)
            .ThenByDescending(t => t.Any(char.IsAsciiDigit))
            .ThenBy(t => t, StringComparer.Ordinal)
            .ToList();

        var primaryRaw = orderedTokens.FirstOrDefault() ?? search.Lower;
        seen.Add(primaryRaw);
        var p1 = SqlLike.Contains(primaryRaw);

        string? p2 = null;
        var secondToken = orderedTokens.Skip(1).FirstOrDefault(t => t.Length >= 4 && seen.Add(t));
        if (secondToken is not null)
        {
            p2 = SqlLike.Contains(secondToken);
        }
        else
        {
            // Support compact alphanumeric codes without hyphens (e.g. "пн12345" -> "%12345%")
            var digitRun = ExtractLongestDigitRun(search.Lower);
            if (digitRun.Length >= 4 && seen.Add(digitRun))
            {
                p2 = SqlLike.Contains(digitRun);
            }
        }

        var altToken = search.AltTokens
            .OrderByDescending(t => t.Length)
            .FirstOrDefault(t => t.Length >= 3 && seen.Add(t));
        var pAlt = altToken is not null ? SqlLike.Contains(altToken) : null;

        var translitToken = search.TranslitTokens
            .OrderByDescending(t => t.Length)
            .FirstOrDefault(t => t.Length >= 3 && seen.Add(t));
        var pTranslit = translitToken is not null ? SqlLike.Contains(translitToken) : null;

        string? barcodeTrgm = null;
        if (search.HasBarcodes)
        {
            var shortestBarcode = search.BarcodeCandidates
                .Where(c => c.Length >= 6)
                .OrderBy(c => c.Length)
                .FirstOrDefault()
                ?? search.BarcodeCandidates[0];
            if (!string.IsNullOrEmpty(shortestBarcode))
            {
                barcodeTrgm = SqlLike.Contains(shortestBarcode);
            }
        }

        var phoneLike = search.HasPhoneDigits ? SqlLike.Contains(search.PhoneDigits) : null;
        var trgmFuzzy = search.AllowFuzzy && search.FuzzyTerm.Length >= 4 ? search.FuzzyTerm : null;
        var trgmAltFuzzy = search.AllowFuzzy && search.AltFuzzyTerm.Length >= 4 ? search.AltFuzzyTerm : null;

        return (p1, p2, pAlt, pTranslit, barcodeTrgm, phoneLike, trgmFuzzy, trgmAltFuzzy);
    }

    private static string ExtractLongestDigitRun(string input)
    {
        var bestStart = 0;
        var bestLen = 0;
        var curStart = -1;
        for (var i = 0; i < input.Length; i++)
        {
            if (char.IsAsciiDigit(input[i]))
            {
                if (curStart < 0) curStart = i;
                var len = i - curStart + 1;
                if (len > bestLen)
                {
                    bestStart = curStart;
                    bestLen = len;
                }
            }
            else
            {
                curStart = -1;
            }
        }

        return bestLen > 0 ? input.Substring(bestStart, bestLen) : string.Empty;
    }
}
