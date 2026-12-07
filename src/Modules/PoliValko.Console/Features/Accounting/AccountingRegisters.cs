using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Pos;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record RegisterPage<T>(List<T> Items, int Total);
public sealed record PartnerRow(Guid Id, string Title, string? Kind, string SourceAccount, string SourceId, string? Category,
    string? SourceTitle, string? Note, Guid? MergedInto);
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
            Organizations = await AccountingEntry.Organizations(db).OrderBy(x => x.Title).ToListAsync(ct),
            Stores = await AccountingEntry.Stores(db).OrderBy(x => x.Title).ToListAsync(ct)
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
    }

    private static IQueryable<DocumentRow> AllDocuments(PoliValkoDbContext db) =>
        db.Database.SqlQuery<DocumentRow>($"""
            SELECT d.*,CASE WHEN i.status='posted' THEN i.paid::text END AS paid,i.due::text AS due,
                CASE WHEN i.due=0 THEN 'settled' WHEN i.paid>0 THEN 'partial' WHEN i.due>0 THEN 'unpaid' END AS payment_status
            FROM accounting.document_register d LEFT JOIN accounting.invoice_operations i ON i.id=d.id
            """);

    private static IQueryable<PartnerRow> AllPartners(PoliValkoDbContext db) =>
        db.Database.SqlQuery<PartnerRow>($"""
            SELECT id,title,kind,source_account,source_id,details->'category'->>'title' AS category,source_title,note,merged_into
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
        var merged = await AllPartners(db).Where(p => p.MergedInto == id).OrderBy(p => p.Title).ToListAsync(ct);
        var namesakes = await db.Database.SqlQuery<PartnerRow>($"""
            SELECT id,title,kind,source_account,source_id,details->'category'->>'title' AS category,source_title,note,merged_into
            FROM accounting.partners WHERE id IN (SELECT second_id FROM accounting.partner_distinct WHERE first_id={id}
                UNION SELECT first_id FROM accounting.partner_distinct WHERE second_id={id})
            """).OrderBy(p => p.Title).ToListAsync(ct);
        return Results.Ok(new PartnerCard(partner, agreements, merged, namesakes));
    }

    private static bool InvalidPage(int page, string? q) => page is < 1 or > 1_000_000 || q is { Length: > 160 };

    private static async Task<IResult> Products(PoliValkoDbContext db, string? search = null, string? q = null,
        string? ids = null, Guid? orgId = null, Guid? storeId = null, CancellationToken ct = default)
    {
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
                       AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'barcode', 'ean', 'gtin')
                     ORDER BY a.sort_order, a.id
                     LIMIT 1) AS barcode,
                    coalesce((SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = p.id
                       AND lower(trim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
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

        var term = (search ?? q)?.Trim() ?? "";
        if (term.Length > 160) return Invalid();
        if (term.Length == 0) return Results.Ok(new List<AccountingProductLookupDto>());

        var query = PosSearchParser.Parse(term);
        if (query.CleanedLower.Length == 0) return Results.Ok(new List<AccountingProductLookupDto>());

        var lower = query.CleanedLower;
        var layoutAlt = query.LayoutAltLower ?? string.Empty;
        var compactCode = query.CompactCode;
        var altCompactCode = query.AltCompactCode ?? string.Empty;
        var homoglyphCompact = query.HomoglyphCompactCode;
        var homoglyphFrom = PosSearchParser.HomoglyphFrom;
        var homoglyphTo = PosSearchParser.HomoglyphTo;
        var barcodeCandidates = query.BarcodeCandidates;
        var searchTokens = query.Tokens;
        var altTokens = query.AltTokens;
        var homoglyphTokens = query.HomoglyphTokens;
        var hasTokens = searchTokens.Length > 0;
        var hasAltTokens = altTokens.Length > 0;
        var hasHomoglyphTokens = homoglyphTokens.Length > 0;

        var rows = await db.Database.SqlQuery<AccountingProductLookupDto>($"""
            WITH prepared AS (
                SELECT
                    p.id,
                    coalesce(nullif(p.display_name, ''), p.name) AS name,
                    p.sku,
                    regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                    EXISTS (
                        SELECT 1 FROM catalog.product_attributes a
                        WHERE a.product_id = p.id
                          AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'upc')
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
                        lower(trim(p.sku)) = ANY({barcodeCandidates})
                        OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                        OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                        OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                        OR EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = p.id
                              AND lower(trim(a.name)) IN ('артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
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
                                  OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                              )
                        )
                    ) AS exact_sku,
                    lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.brand, ''),
                        coalesce((SELECT string_agg(a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = p.id), '')
                    )) AS search_text
                FROM catalog.products p
                WHERE NOT p.is_archived
            ),
            scored AS (
                SELECT
                    pr.*,
                    ({hasTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({searchTokens}) AS tok
                        WHERE strpos(pr.search_text, tok) = 0
                    )) AS all_tokens_match,
                    ({hasAltTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({altTokens}) AS tok
                        WHERE strpos(pr.search_text, tok) = 0
                    )) AS alt_tokens_match,
                    ({hasHomoglyphTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({homoglyphTokens}) AS tok
                        WHERE strpos(translate(pr.search_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0
                    )) AS homoglyph_tokens_match,
                    (
                        ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.sku_compact, {compactCode}) > 0)
                        OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.sku_compact, {altCompactCode}) > 0)
                        OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                        OR EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = pr.id
                              AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'upc', 'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
                              AND (
                                  EXISTS (
                                      SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                      WHERE length(bc) >= 3 AND strpos(replace(lower(a.value), ' ', ''), bc) > 0
                                  )
                                  OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                              )
                        )
                    ) AS code_partial_match
                FROM prepared pr
            ),
            matched AS (
                SELECT s.id, s.name, s.sku, s.exact_barcode, s.exact_sku,
                       s.all_tokens_match, s.alt_tokens_match, s.homoglyph_tokens_match, s.code_partial_match
                FROM scored s
                WHERE s.exact_barcode
                   OR s.exact_sku
                   OR s.all_tokens_match
                   OR s.alt_tokens_match
                   OR s.homoglyph_tokens_match
                   OR s.code_partial_match
                ORDER BY
                    s.exact_barcode DESC,
                    s.exact_sku DESC,
                    (strpos(lower(s.name), {lower}) = 1 OR ({layoutAlt} <> '' AND strpos(lower(s.name), {layoutAlt}) = 1)) DESC,
                    s.all_tokens_match DESC,
                    s.alt_tokens_match DESC,
                    s.homoglyph_tokens_match DESC,
                    s.code_partial_match DESC,
                    s.name,
                    s.id
                LIMIT 25
            )
            SELECT
                m.id,
                m.name,
                m.sku,
                (SELECT a.value FROM catalog.product_attributes a
                 WHERE a.product_id = m.id
                   AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'upc')
                 ORDER BY (replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})) DESC, a.sort_order, a.id
                 LIMIT 1) AS barcode,
                coalesce((SELECT a.value FROM catalog.product_attributes a
                 WHERE a.product_id = m.id
                   AND lower(trim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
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
                (strpos(lower(m.name), {lower}) = 1 OR ({layoutAlt} <> '' AND strpos(lower(m.name), {layoutAlt}) = 1)) DESC,
                m.all_tokens_match DESC,
                m.alt_tokens_match DESC,
                m.homoglyph_tokens_match DESC,
                m.code_partial_match DESC,
                m.name,
                m.id
            """).ToListAsync(ct);

        return Results.Ok(rows);
    }

    private static async Task<IResult> ProductHistory(string account,string productRef,PoliValkoDbContext db,
        int page=1,CancellationToken ct=default)
    {
        if (InvalidPage(page,null) || account.Length > 64 || productRef.Length > 200) return Invalid();
        var rows = db.Database.SqlQuery<ProductMovement>($"""
            SELECT d.id AS document_id,l.position,d.day,d.number,d.entity_type,d.kind,d.status,
                item->'product'->>'title' AS title,item->'product'->>'sku' AS sku,item->'store'->>'title' AS store,
                item->>'quantity' AS quantity,item->>'price' AS price,item->>'total' AS total,d.currency
            FROM accounting.product_document_lines l JOIN accounting.documents d ON d.id=l.document_id
            CROSS JOIN LATERAL (SELECT d.details->'products'->(l.position-1) AS item) v
            WHERE l.source_account={account} AND l.product_ref=lower({productRef})
            """);
        return await Page(rows.OrderByDescending(r=>r.Day.HasValue).ThenByDescending(r=>r.Day)
            .ThenBy(r=>r.DocumentId).ThenBy(r=>r.Position),page,ct);
    }
    private static IResult Invalid() => Results.BadRequest(new { title = "Перевірте параметри фільтра." });
    private static async Task<IResult> Page<T>(IQueryable<T> rows, int page, CancellationToken ct) =>
        Results.Ok(new RegisterPage<T>(await rows.Skip((page - 1) * 50).Take(50).ToListAsync(ct), await rows.CountAsync(ct)));

    private static async Task<IResult> Partners(PoliValkoDbContext db, string? q, int page = 1, CancellationToken ct = default)
    {
        if (InvalidPage(page, q)) return Invalid();
        var rows = AllPartners(db);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = string.Join(" ",q.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            rows = db.Database.SqlQuery<PartnerRow>($"""
                SELECT id,title,kind,source_account,source_id,details->'category'->>'title' AS category,source_title,note,merged_into
                FROM accounting.partners WHERE strpos(lower(coalesce(note,'')),{term})>0 OR strpos(lower(coalesce(source_title,'')),{term})>0 OR strpos(regexp_replace(lower(title),'[[:space:]  ]+',' ','g'),{term})>0
                    OR strpos(lower(source_id),{term})>0
                """);
        }
        // A merged card lives on as an alias of its main card and is no longer offered for a choice.
        return await Page(rows.Where(p => p.MergedInto == null).OrderBy(p => p.Title).ThenBy(p => p.Id), page, ct);
    }

    private static async Task<IResult> Documents(PoliValkoDbContext db, string? register, Guid? partnerId,
        string? q, string? status, DateOnly? from, DateOnly? to, string? queue, int page = 1, CancellationToken ct = default)
    {
        if (InvalidPage(page, q) || from > to || register is not (null or "in" or "out" or "customerReturn" or "supplierReturn" or "income" or "writeOff" or "recount" or "transfer")) return Invalid();
        var rows = AllDocuments(db);
        if (queue != null)
        {
            rows = rows.Where(d => d.SourceAccount=="polivalko-native" && (d.EntityType=="invoice" || d.EntityType=="customerReturn" || d.EntityType=="supplierReturn"));
            rows = queue switch
            {
                "drafts" => rows.Where(d => d.Status=="draft"),
                "postedPurchases" => rows.Where(d => d.EntityType=="invoice" && d.Kind=="in" && d.Status=="posted"),
                "receivable" => rows.Where(d => (d.Kind=="out" || d.Kind=="supplierReturn") && (d.PaymentStatus=="partial" || d.PaymentStatus=="unpaid")),
                "payable" => rows.Where(d => (d.Kind=="in" || d.Kind=="customerReturn") && (d.PaymentStatus=="partial" || d.PaymentStatus=="unpaid")),
                "settled" => rows.Where(d => d.PaymentStatus=="settled"),
                _ => null
            };
            if (rows==null) return Invalid();
        }
        if (register == "customerReturn") rows = rows.Where(d => d.EntityType == "customerReturn");
        else if (register == "supplierReturn") rows = rows.Where(d => d.EntityType == "supplierReturn");
        else if (register is "in" or "out") rows = rows.Where(d => d.EntityType == "invoice" && d.Kind == register);
        else if (register != null) rows = rows.Where(d => d.EntityType == "stockOperation" && d.Kind == register);
        if (partnerId != null) rows = rows.Where(d => d.PartnerId == partnerId);
        if (status != null) rows = rows.Where(d => d.Status == status);
        if (from != null) rows = rows.Where(d => d.Day >= from);
        if (to != null) rows = rows.Where(d => d.Day <= to);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            var paperMatches = db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM accounting.documents WHERE details ? 'supplierInvoice'
                    AND strpos(lower(details->'supplierInvoice'->>'number'),{term})>0
                """);
            rows = rows.Where(d => paperMatches.Contains(d.Id) || d.SourceId.ToLower().Contains(term) ||
                (d.Number != null && d.Number.ToLower().Contains(term)) ||
                (d.PartnerTitle != null && d.PartnerTitle.ToLower().Contains(term)) ||
                (d.Organization != null && d.Organization.ToLower().Contains(term)));
        }
        return await Page(rows.OrderByDescending(d => d.Day.HasValue).ThenByDescending(d => d.Day).ThenBy(d => d.Id), page, ct);
    }

    private static async Task<IResult> Card(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        var doc = await AllDocuments(db).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (doc == null) return Results.NotFound();
        var lines = await db.Database.SqlQuery<LineRow>($"""
            SELECT l.position,l.product_ref,l.product,l.sku,l.store_ref,l.store,l.quantity,l.price,l.total,l.catalog_id,
                   (SELECT a.value FROM catalog.product_attributes a
                    WHERE a.product_id=l.catalog_id AND lower(trim(a.name)) IN ('штрихкод','штрих-код','barcode','ean','gtin')
                    ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                   (SELECT a.value FROM catalog.product_attributes a
                    WHERE a.product_id=l.catalog_id AND lower(trim(a.name)) IN ('одиниця виміру','од. виміру','unit')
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
