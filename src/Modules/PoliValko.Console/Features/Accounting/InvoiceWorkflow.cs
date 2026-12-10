using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Console.Features.Accounting;

public sealed record StockImpact(Guid ProductId, string Title, decimal Before, decimal Change, decimal After,
    decimal? ReservedQuantity = null, bool FirstMovement = false, bool UnlinkedFromShop = false);
public sealed record InvoicePayment(Guid Id, DateOnly Day,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount,
    string Method, string AccountTitle, string Reference, Guid? AccountId = null);
public sealed record RecordedPayment(Guid Id, DateOnly Day, string Amount, string Method, string AccountTitle, string Reference, Guid? AccountId = null);
public sealed record InvoiceOfferReservation(decimal Quantity, string Unit);
public sealed record InvoiceState(string Status, Guid OrgId, Guid StoreId, string Store, string Revision, string Total, string Paid, string? Due,
    List<StockImpact> Stock, List<RecordedPayment> Payments, InvoiceOfferReservation? OfferReservation, string OffsetTotal = "0.00",
    string AutomaticOffsetTotal = "0.00", bool ProvisionalPurchase = false, string? SupplierInvoiceNumber = null, DateOnly? SupplierInvoiceDay = null,
    int PairedDropshipCount = 0, bool HasFiscalReceipt = false, string? LinkedOrderNumber = null, bool HasPostedCustomerReturns = false,
    string? PairedDropshipOutgoingNumber = null);
public sealed record WorkCounts(int Drafts, int Receivable, int Payable, int Settled);
public sealed record PostInvoice(string Revision, bool LinkUnlinkedToShop = false, string? ReviewedDuplicateToken = null);
public sealed record WarehouseBalance(Guid OrgId, Guid StoreId, string Organization, string Store, Guid ProductId, string Product, string Sku, decimal Quantity, decimal Opening,
    decimal? ShopQuantity, decimal? Reserved, Guid? SourceOrgId, Guid? SourceStoreId, string? SourceOrganization, string? SourceStore, bool Visible,
    string? ImageUrl = null, Guid? SupplierId = null, string? Supplier = null);
public sealed record WarehouseSupplierOption(Guid? Id, string Title, int ProductCount);
public sealed record WarehouseQuery(
    [FromQuery(Name = "q")] string? Q = null,
    [FromQuery(Name = "store")] Guid? Store = null,
    [FromQuery(Name = "supplier")] string? Supplier = null,
    [FromQuery(Name = "stock")] string? Stock = null,
    [FromQuery(Name = "sort")] string? Sort = null,
    [FromQuery(Name = "groupBy")] string? GroupBy = null,
    [FromQuery(Name = "page")] int? Page = null,
    [FromQuery(Name = "pageSize")] int? PageSize = null,
    [FromQuery(Name = "orgId")] Guid? OrgId = null,
    [FromQuery(Name = "categoryId")] Guid? CategoryId = null,
    [FromQuery(Name = "brand")] string? Brand = null,
    [FromQuery(Name = "visible")] bool? Visible = null,
    [FromQuery(Name = "shopLinked")] bool? ShopLinked = null,
    [FromQuery(Name = "includeArchived")] bool? IncludeArchived = null);
public sealed record StockOpening(Guid Id, Guid OrgId, Guid StoreId, Guid ProductId, decimal Quantity, DateOnly Day, string Reference);
public sealed record PartnerPosition(string Organization, string Currency, string Receivable, string Payable);
internal sealed record NativeInvoice(Guid Id, string Status, string Kind, DateOnly Day, decimal Total, Guid OrgId, Guid StoreId);
internal sealed record NativeInvoiceState(Guid Id, string Status, string Kind, DateOnly Day, decimal Total, Guid OrgId, Guid StoreId, decimal Paid, decimal? Due);
internal sealed record OpeningLockInfo(DateOnly Day, Guid OrgId, string Direction);
internal sealed record PaymentTarget(Guid Id, Guid? DocumentId, Guid? OpeningId, DateOnly Day, decimal Amount,
    string Method, string AccountTitle, string Reference, Guid? AccountId);
internal sealed record InvoiceStateDocRow(
    string Store,
    string Revision,
    bool Provisional,
    string? Number,
    DateOnly? Day,
    bool HasFiscalReceipt,
    string? LinkedOrderNumber);
internal sealed record PairedDropshipReceipt(Guid Id, string Number, Guid PartnerId, Guid OrgId, Guid StoreId, decimal Total, string? DropshipJson);

internal static class InvoiceWorkflow
{
    private const string UuidPattern = "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$";

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/work", Counts).WithName("ConsoleAccountingWork");
        group.MapGet("/warehouse", Warehouse).WithName("ConsoleAccountingWarehouse").Produces<RegisterPage<WarehouseBalance>>();
        group.MapGet("/warehouse/suppliers", WarehouseSuppliers).WithName("ConsoleAccountingWarehouseSuppliers").Produces<List<WarehouseSupplierOption>>();
        group.MapPost("/warehouse/openings", OpenStock).WithName("ConsoleAccountingOpenStock")
            .RequirePermission(PermissionKeys.AccountingOpening).Produces<Guid>();
        group.MapPut("/warehouse/shop-source/{id:guid}", ShopStockSource.Connect).WithName("ConsoleConnectShopStock")
            .RequirePermission(PermissionKeys.CatalogImportRun).Produces<Guid>();
        group.MapPost("/warehouse/shop-source/bulk", ShopStockSource.ConnectBulk).WithName("ConsoleConnectShopStockBulk")
            .RequirePermission(PermissionKeys.CatalogImportRun).Produces<BulkWarehouseConnection>();
        group.MapDelete("/warehouse/shop-source/{id:guid}", ShopStockSource.Disconnect).WithName("ConsoleDisconnectShopStock")
            .RequirePermission(PermissionKeys.CatalogImportRun).Produces<Guid>();
        group.MapGet("/warehouse/default-shop-source", ShopStockSource.GetDefaultWarehouse).WithName("ConsoleGetDefaultShopWarehouse")
            .Produces<DefaultWarehouseSetting?>();
        group.MapPut("/warehouse/default-shop-source", ShopStockSource.SetDefaultWarehouse).WithName("ConsoleSetDefaultShopWarehouse")
            .RequirePermission(PermissionKeys.CatalogImportRun).Produces<Guid>();
        group.MapPost("/warehouse/initialize-from-catalog", ShopStockSource.InitializeFromCatalog).WithName("ConsoleInitializeWarehouseFromCatalog")
            .RequirePermission(PermissionKeys.AccountingOpening).Produces<CatalogWarehouseInitResult>();
        group.MapGet("/warehouse/{id:guid}/movements", ShopStockSource.Movements).WithName("ConsoleWarehouseMovements")
            .Produces<RegisterPage<WarehouseMovement>>();
        group.MapGet("/partners/{id:guid}/positions", Positions).WithName("ConsoleAccountingPartnerPositions");
        group.MapGet("/documents/{id:guid}/operations", State).WithName("ConsoleInvoiceState").Produces<InvoiceState>();
        group.MapPost("/documents/{id:guid}/post", Post).WithName("ConsolePostInvoice")
            .RequirePermission(PermissionKeys.AccountingPost).Produces<Guid>();
        group.MapPost("/documents/{id:guid}/unpost", Unpost).WithName("ConsoleUnpostInvoice")
            .RequirePermission(PermissionKeys.AccountingPost).Produces<Guid>();
        group.MapPost("/documents/{id:guid}/payments", Pay).WithName("ConsoleRecordInvoicePayment")
            .RequirePermission(PermissionKeys.AccountingPay).Produces<Guid>();
        group.MapDelete("/payments/{id:guid}", DeletePayment).WithName("ConsoleDeleteInvoicePayment")
            .RequirePermission(PermissionKeys.AccountingPost).Produces<Guid>();
    }

    private static Task<WorkCounts> Counts(PoliValkoDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<WorkCounts>($"""
            WITH inv AS (
                SELECT
                    count(*) FILTER (WHERE status = 'draft')::int AS drafts,
                    count(*) FILTER (WHERE kind IN ('out', 'supplierReturn') AND due > 0)::int AS receivable,
                    count(*) FILTER (WHERE kind IN ('in', 'customerReturn') AND due > 0)::int AS payable,
                    count(*) FILTER (WHERE due = 0)::int AS settled
                FROM accounting.invoice_operations
            ),
            dn AS (
                SELECT
                    count(*) FILTER (WHERE queue_kind = 'receivable')::int AS receivable,
                    count(*) FILTER (WHERE queue_kind = 'payable')::int AS payable
                FROM accounting.dntrade_queue_documents
            )
            SELECT
                inv.drafts,
                (inv.receivable + dn.receivable)::int AS receivable,
                (inv.payable + dn.payable)::int AS payable,
                inv.settled
            FROM inv
            CROSS JOIN dn
            """).SingleAsync(ct);

    private static Task<List<PartnerPosition>> Positions(Guid id, PoliValkoDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<PartnerPosition>($"""
            SELECT org.title AS organization,d.currency,d.receivable::text,d.payable::text
            FROM accounting.current_partner_balances d JOIN accounting.references org ON org.id=d.org_id
            WHERE d.partner_id={id} ORDER BY org.title,d.currency,org.id
            """).ToListAsync(ct);

    private sealed record WarehouseScoredRow(
        Guid OrgId, Guid StoreId, string Organization, string Store, Guid ProductId, string Product, string Sku,
        decimal Quantity, decimal Opening, decimal? ShopQuantity, decimal? Reserved, Guid? SourceOrgId, Guid? SourceStoreId,
        string? SourceOrganization, string? SourceStore, bool Visible, string? ImageUrl, Guid? SupplierId, string? Supplier,
        int SearchRank, float FuzzyScore)
    {
        public WarehouseBalance ToDto() => new(OrgId, StoreId, Organization, Store, ProductId, Product, Sku, Quantity, Opening,
            ShopQuantity, Reserved, SourceOrgId, SourceStoreId, SourceOrganization, SourceStore, Visible, ImageUrl, SupplierId, Supplier);
    }

    private sealed record WarehouseFastPagedRow(
        Guid OrgId, Guid StoreId, string Organization, string Store, Guid ProductId, string Product, string Sku,
        decimal Quantity, decimal Opening, decimal? ShopQuantity, decimal? Reserved, Guid? SourceOrgId, Guid? SourceStoreId,
        string? SourceOrganization, string? SourceStore, bool Visible, string? ImageUrl, Guid? SupplierId, string? Supplier,
        int TotalCount)
    {
        public WarehouseBalance ToDto() => new(OrgId, StoreId, Organization, Store, ProductId, Product, Sku, Quantity, Opening,
            ShopQuantity, Reserved, SourceOrgId, SourceStoreId, SourceOrganization, SourceStore, Visible, ImageUrl, SupplierId, Supplier);
    }

    private static IQueryable<WarehouseScoredRow> BuildWarehouseQuery(
        PoliValkoDbContext db,
        AccountingSearchInput search,
        Guid? store,
        Guid? orgId,
        Guid? categoryId,
        string? brand,
        bool? visible,
        bool? shopLinked,
        string? stock,
        bool includeArchived,
        bool filterNoSupplier,
        Guid? supplierGuid)
    {
        if (!search.HasQuery)
        {
            return db.Database.SqlQuery<WarehouseScoredRow>($"""
                WITH RECURSIVE cat_descendants AS (
                    SELECT c.id, 0 AS depth
                    FROM catalog.categories c
                    WHERE {categoryId}::uuid IS NOT NULL AND c.id = {categoryId}::uuid
                    UNION ALL
                    SELECT child.id, d.depth + 1
                    FROM catalog.categories child
                    JOIN cat_descendants d ON child.parent_id = d.id
                    WHERE d.depth < 16
                ),
                latest_in AS (
                    SELECT DISTINCT ON (src.product_id)
                        src.product_id,
                        coalesce(pt_main.id, pt_native.id, pt_ext.id) AS supplier_id,
                        coalesce(pt_main.title, pt_native.title, pt_ext.title) AS supplier
                    FROM (
                        SELECT
                            CASE
                                WHEN pl.source_account = 'polivalko-native'
                                 AND pl.product_ref ~ {UuidPattern}
                                    THEN pl.product_ref::uuid
                                WHEN pl.source_account = 'valko-dntrade'
                                    THEN ip.id
                            END AS product_id,
                            pl.source_account,
                            pl.native_partner_id,
                            pl.partner_ref,
                            pl.day,
                            pl.document_id
                        FROM accounting.purchase_lines pl
                        LEFT JOIN catalog.products ip
                            ON pl.source_account = 'valko-dntrade'
                           AND nullif(pl.external_code, '') IS NOT NULL
                           AND lower(ip.navkolo_id) = 'dntrade-code:' || pl.external_code
                        WHERE pl.entity_type = 'invoice'
                          AND pl.kind = 'in'
                    ) src
                    LEFT JOIN accounting.partners pt_native ON pt_native.id = src.native_partner_id
                    LEFT JOIN accounting.partners pt_ext
                        ON src.native_partner_id IS NULL
                       AND src.partner_ref IS NOT NULL
                       AND pt_ext.source_account = src.source_account
                       AND lower(pt_ext.source_id) = lower(src.partner_ref)
                    LEFT JOIN accounting.partner_merges pm ON pm.duplicate_id = coalesce(pt_native.id, pt_ext.id)
                    LEFT JOIN accounting.partners pt_main ON pt_main.id = pm.main_id
                    WHERE src.product_id IS NOT NULL
                      AND coalesce(pt_main.id, pt_native.id, pt_ext.id) IS NOT NULL
                      AND coalesce(pt_main.title, pt_native.title, pt_ext.title) IS NOT NULL
                    ORDER BY src.product_id, src.day DESC NULLS LAST, src.document_id DESC
                ),
                offer_sup AS (
                    SELECT DISTINCT ON (o.product_id)
                        o.product_id,
                        coalesce(pt_main.id, pt.id) AS supplier_id,
                        coalesce(pt_main.title, pt.title) AS supplier
                    FROM accounting.supplier_offers o
                    JOIN accounting.partners pt ON pt.id = o.partner_id
                    LEFT JOIN accounting.partner_merges pm ON pm.duplicate_id = pt.id
                    LEFT JOIN accounting.partners pt_main ON pt_main.id = pm.main_id
                    WHERE NOT o.is_disabled
                    ORDER BY o.product_id, (o.stock_quantity > 0) DESC, o.purchase_price ASC, o.id
                )
                SELECT w.org_id, w.store_id, org.title AS organization, s.title AS store,
                    p.id AS product_id, coalesce(nullif(p.display_name, ''), p.name) AS product, p.sku, w.quantity,
                    coalesce(op.quantity, 0) AS opening, c.quantity AS shop_quantity, c.reserved_quantity AS reserved,
                    c.warehouse_org_id AS source_org_id, c.warehouse_store_id AS source_store_id,
                    so.title AS source_organization, ss.title AS source_store, p.is_visible AS visible,
                    (SELECT img.url FROM catalog.product_images img WHERE img.product_id = p.id ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                    coalesce(li.supplier_id, os.supplier_id) AS supplier_id,
                    coalesce(li.supplier, os.supplier) AS supplier,
                    0::int AS search_rank,
                    0::real AS fuzzy_score
                FROM accounting.warehouse_stock w
                JOIN catalog.products p ON p.id = w.product_id
                JOIN accounting.references org ON org.id = w.org_id
                JOIN accounting.references s ON s.id = w.store_id
                LEFT JOIN accounting.stock_openings op ON op.org_id = w.org_id AND op.store_id = w.store_id AND op.product_id = w.product_id
                LEFT JOIN catalog.product_stock c ON c.product_id = w.product_id
                LEFT JOIN accounting.references so ON so.id = c.warehouse_org_id
                LEFT JOIN accounting.references ss ON ss.id = c.warehouse_store_id
                LEFT JOIN latest_in li ON li.product_id = w.product_id
                LEFT JOIN offer_sup os ON os.product_id = w.product_id
                WHERE ({includeArchived} OR NOT p.is_archived)
                  AND ({store}::uuid IS NULL OR w.store_id = {store}::uuid)
                  AND ({orgId}::uuid IS NULL OR w.org_id = {orgId}::uuid)
                  AND ({categoryId}::uuid IS NULL OR p.category_id IN (SELECT id FROM cat_descendants))
                  AND ({brand}::text IS NULL OR lower(trim(coalesce(p.brand, ''))) = lower({brand}::text))
                  AND ({visible}::boolean IS NULL OR p.is_visible = {visible}::boolean)
                  AND ({shopLinked}::boolean IS NULL OR coalesce(c.warehouse_org_id = w.org_id AND c.warehouse_store_id = w.store_id, false) = {shopLinked}::boolean)
                  AND ({stock}::text IS NULL OR ({stock}::text = 'in_stock' AND w.quantity > 0) OR ({stock}::text = 'zero' AND w.quantity <= 0))
                  AND (NOT {filterNoSupplier} OR coalesce(li.supplier_id, os.supplier_id) IS NULL)
                  AND ({supplierGuid}::uuid IS NULL OR coalesce(li.supplier_id, os.supplier_id) = {supplierGuid}::uuid)
                """);
        }

        var lower = search.Lower;
        var layoutAlt = search.LayoutAlt;
        var compactCode = search.CompactCode;
        var altCompactCode = search.AltCompactCode;
        var homoglyphCompact = search.HomoglyphCompactCode;
        var barcodeCandidates = search.BarcodeCandidates;
        var barcodeAttrNames = SearchBarcodeParser.BarcodeAttributeNames;
        var codeAttrNames = SearchBarcodeParser.CodeAttributeNames;
        var barcodeAndCodeAttrNames = AccountingSearch.BarcodeAndCodeAttributeNames;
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
        var hasFallbackLiteral = search.HasFallbackLiteral;
        var allowFuzzy = search.AllowFuzzy;
        var fuzzyTerm = search.FuzzyTerm;
        var altFuzzyTerm = search.AltFuzzyTerm;
        var fuzzyThreshold = search.FuzzyThreshold;

        return db.Database.SqlQuery<WarehouseScoredRow>($"""
            WITH RECURSIVE cat_descendants AS (
                SELECT c.id, 0 AS depth
                FROM catalog.categories c
                WHERE {categoryId}::uuid IS NOT NULL AND c.id = {categoryId}::uuid
                UNION ALL
                SELECT child.id, d.depth + 1
                FROM catalog.categories child
                JOIN cat_descendants d ON child.parent_id = d.id
                WHERE d.depth < 16
            ),
            cat_path AS (
                SELECT c.id, c.name::text AS path_text, 0 AS depth
                FROM catalog.categories c
                WHERE c.parent_id IS NULL
                UNION ALL
                SELECT c.id, cp.path_text || ' ' || c.name, cp.depth + 1
                FROM catalog.categories c
                JOIN cat_path cp ON cp.id = c.parent_id
                WHERE cp.depth < 16
            ),
            latest_in AS (
                SELECT DISTINCT ON (src.product_id)
                    src.product_id,
                    coalesce(pt_main.id, pt_native.id, pt_ext.id) AS supplier_id,
                    coalesce(pt_main.title, pt_native.title, pt_ext.title) AS supplier
                FROM (
                    SELECT
                        CASE
                            WHEN pl.source_account = 'polivalko-native'
                             AND pl.product_ref ~ {UuidPattern}
                                THEN pl.product_ref::uuid
                            WHEN pl.source_account = 'valko-dntrade'
                                THEN ip.id
                        END AS product_id,
                        pl.source_account,
                        pl.native_partner_id,
                        pl.partner_ref,
                        pl.day,
                        pl.document_id
                    FROM accounting.purchase_lines pl
                    LEFT JOIN catalog.products ip
                        ON pl.source_account = 'valko-dntrade'
                       AND nullif(pl.external_code, '') IS NOT NULL
                       AND lower(ip.navkolo_id) = 'dntrade-code:' || pl.external_code
                    WHERE pl.entity_type = 'invoice'
                      AND pl.kind = 'in'
                ) src
                LEFT JOIN accounting.partners pt_native ON pt_native.id = src.native_partner_id
                LEFT JOIN accounting.partners pt_ext
                    ON src.native_partner_id IS NULL
                   AND src.partner_ref IS NOT NULL
                   AND pt_ext.source_account = src.source_account
                   AND lower(pt_ext.source_id) = lower(src.partner_ref)
                LEFT JOIN accounting.partner_merges pm ON pm.duplicate_id = coalesce(pt_native.id, pt_ext.id)
                LEFT JOIN accounting.partners pt_main ON pt_main.id = pm.main_id
                WHERE src.product_id IS NOT NULL
                  AND coalesce(pt_main.id, pt_native.id, pt_ext.id) IS NOT NULL
                  AND coalesce(pt_main.title, pt_native.title, pt_ext.title) IS NOT NULL
                ORDER BY src.product_id, src.day DESC NULLS LAST, src.document_id DESC
            ),
            offer_sup AS (
                SELECT DISTINCT ON (o.product_id)
                    o.product_id,
                    coalesce(pt_main.id, pt.id) AS supplier_id,
                    coalesce(pt_main.title, pt.title) AS supplier
                FROM accounting.supplier_offers o
                JOIN accounting.partners pt ON pt.id = o.partner_id
                LEFT JOIN accounting.partner_merges pm ON pm.duplicate_id = pt.id
                LEFT JOIN accounting.partners pt_main ON pt_main.id = pm.main_id
                WHERE NOT o.is_disabled
                ORDER BY o.product_id, (o.stock_quantity > 0) DESC, o.purchase_price ASC, o.id
            ),
            prepared AS (
                SELECT w.org_id, w.store_id, org.title AS organization, s.title AS store,
                    p.id AS product_id, coalesce(nullif(p.display_name, ''), p.name) AS product, p.sku, w.quantity,
                    coalesce(op.quantity, 0) AS opening, c.quantity AS shop_quantity, c.reserved_quantity AS reserved,
                    c.warehouse_org_id AS source_org_id, c.warehouse_store_id AS source_store_id,
                    so.title AS source_organization, ss.title AS source_store, p.is_visible AS visible,
                    coalesce(li.supplier_id, os.supplier_id) AS supplier_id,
                    coalesce(li.supplier, os.supplier) AS supplier,
                    translate(lower(coalesce(nullif(p.display_name, ''), p.name)), {normFrom}, {normTo}) AS name_norm,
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
                            SELECT 1 FROM accounting.supplier_offers sup_off
                            WHERE sup_off.product_id = p.id
                              AND nullif(trim(sup_off.supplier_sku), '') IS NOT NULL
                              AND (
                                  replace(lower(trim(sup_off.supplier_sku)), ' ', '') = ANY({barcodeCandidates})
                                  OR ({compactCode} <> '' AND regexp_replace(lower(sup_off.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                  OR ({altCompactCode} <> '' AND regexp_replace(lower(sup_off.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                  OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(sup_off.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                              )
                        )
                    ) AS exact_code,
                    translate(lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.brand, ''),
                        coalesce(cp.path_text, cat.name, ''),
                        coalesce(li.supplier, os.supplier, '')
                    )), {normFrom}, {normTo}) AS primary_text,
                    translate(lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.brand, ''),
                        p.navkolo_id,
                        p.slug,
                        coalesce(p.variant_group, ''),
                        coalesce(p.variant_label, ''),
                        coalesce(cp.path_text, cat.name, ''),
                        coalesce(li.supplier, os.supplier, ''),
                        org.title,
                        s.title,
                        coalesce((SELECT string_agg(a.name || ' ' || a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = p.id), ''),
                        coalesce((SELECT string_agg(l.name, ' ') FROM catalog.product_label_links pl JOIN catalog.product_labels l ON l.id = pl.label_id WHERE pl.product_id = p.id), ''),
                        coalesce((SELECT string_agg(coalesce(sup_off.supplier_sku, '') || ' ' || coalesce(sup_off.supplier_name, ''), ' ') FROM accounting.supplier_offers sup_off WHERE sup_off.product_id = p.id), '')
                    )), {normFrom}, {normTo}) AS full_text
                FROM accounting.warehouse_stock w
                JOIN catalog.products p ON p.id = w.product_id
                LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                LEFT JOIN cat_path cp ON cp.id = p.category_id
                JOIN accounting.references org ON org.id = w.org_id
                JOIN accounting.references s ON s.id = w.store_id
                LEFT JOIN accounting.stock_openings op ON op.org_id = w.org_id AND op.store_id = w.store_id AND op.product_id = w.product_id
                LEFT JOIN catalog.product_stock c ON c.product_id = w.product_id
                LEFT JOIN accounting.references so ON so.id = c.warehouse_org_id
                LEFT JOIN accounting.references ss ON ss.id = c.warehouse_store_id
                LEFT JOIN latest_in li ON li.product_id = w.product_id
                LEFT JOIN offer_sup os ON os.product_id = w.product_id
                WHERE ({includeArchived} OR NOT p.is_archived)
                  AND ({store}::uuid IS NULL OR w.store_id = {store}::uuid)
                  AND ({orgId}::uuid IS NULL OR w.org_id = {orgId}::uuid)
                  AND ({categoryId}::uuid IS NULL OR p.category_id IN (SELECT id FROM cat_descendants))
                  AND ({brand}::text IS NULL OR lower(trim(coalesce(p.brand, ''))) = lower({brand}::text))
                  AND ({visible}::boolean IS NULL OR p.is_visible = {visible}::boolean)
                  AND ({shopLinked}::boolean IS NULL OR coalesce(c.warehouse_org_id = w.org_id AND c.warehouse_store_id = w.store_id, false) = {shopLinked}::boolean)
                  AND ({stock}::text IS NULL OR ({stock}::text = 'in_stock' AND w.quantity > 0) OR ({stock}::text = 'zero' AND w.quantity <= 0))
                  AND (NOT {filterNoSupplier} OR coalesce(li.supplier_id, os.supplier_id) IS NULL)
                  AND ({supplierGuid}::uuid IS NULL OR coalesce(li.supplier_id, os.supplier_id) = {supplierGuid}::uuid)
            ),
            scored AS (
                SELECT pr.*,
                    (
                        strpos(pr.sku_lower, {lower}) = 1
                        OR strpos(pr.name_norm, {lower}) = 1
                        OR ({layoutAlt} <> '' AND strpos(pr.name_norm, {layoutAlt}) = 1)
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
                    (
                        ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.sku_compact, {compactCode}) > 0)
                        OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.sku_compact, {altCompactCode}) > 0)
                        OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                        OR EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = pr.product_id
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
                            SELECT 1 FROM accounting.supplier_offers sup_off
                            WHERE sup_off.product_id = pr.product_id
                              AND nullif(trim(sup_off.supplier_sku), '') IS NOT NULL
                              AND (
                                  ({compactCode} <> '' AND length({compactCode}) >= 3 AND strpos(regexp_replace(lower(sup_off.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {compactCode}) > 0)
                                  OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 3 AND strpos(regexp_replace(lower(sup_off.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {altCompactCode}) > 0)
                                  OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(sup_off.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                              )
                        )
                    ) AS code_partial_match,
                    CASE WHEN pr.exact_barcode OR pr.exact_code THEN 0::real
                    ELSE GREATEST(
                        CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.primary_text) ELSE 0::real END,
                        CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.primary_text) ELSE 0::real END
                    ) END AS fuzzy_score
                FROM prepared pr
            )
            SELECT s.org_id, s.store_id, s.organization, s.store, s.product_id, s.product, s.sku, s.quantity, s.opening,
                s.shop_quantity, s.reserved, s.source_org_id, s.source_store_id, s.source_organization, s.source_store,
                s.visible,
                (SELECT img.url FROM catalog.product_images img WHERE img.product_id = s.product_id ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                s.supplier_id, s.supplier,
                CASE
                    WHEN s.exact_barcode THEN 6
                    WHEN s.exact_code THEN 5
                    WHEN s.prefix_match THEN 4
                    WHEN s.primary_tokens_match THEN 3
                    WHEN s.all_tokens_match THEN 2
                    WHEN s.alt_tokens_match OR s.homoglyph_tokens_match OR s.translit_tokens_match OR s.code_partial_match THEN 1
                    ELSE 0
                END::int AS search_rank,
                s.fuzzy_score
            FROM scored s
            WHERE s.exact_barcode
               OR s.exact_code
               OR s.prefix_match
               OR s.primary_tokens_match
               OR s.all_tokens_match
               OR s.alt_tokens_match
               OR s.homoglyph_tokens_match
               OR s.translit_tokens_match
               OR s.code_partial_match
               OR ({allowFuzzy} AND s.fuzzy_score >= {fuzzyThreshold})
            """);
    }

    private static async Task<IResult> Warehouse(
        PoliValkoDbContext db,
        [AsParameters] WarehouseQuery query,
        CancellationToken ct = default)
    {
        var q = query.Q;
        var store = query.Store;
        var supplier = AccountingSearch.NullIfBlank(query.Supplier);
        var stock = AccountingSearch.NullIfBlank(query.Stock)?.ToLowerInvariant();
        var sort = AccountingSearch.NullIfBlank(query.Sort)?.ToLowerInvariant();
        var groupBy = AccountingSearch.NullIfBlank(query.GroupBy)?.ToLowerInvariant();
        var page = query.Page ?? 1;
        var pageSize = query.PageSize;
        var orgId = query.OrgId;
        var categoryId = query.CategoryId;
        var brand = AccountingSearch.NullIfBlank(query.Brand);
        var visible = query.Visible;
        var shopLinked = query.ShopLinked;
        var includeArchived = query.IncludeArchived == true;

        if (page is < 1 or > 1_000_000 || q is { Length: > 160 } || brand is { Length: > 160 }) return Results.BadRequest();
        if (stock is not (null or "in_stock" or "zero")) return Results.BadRequest();
        if (sort is not (null or "product_asc" or "product_desc" or "name_asc" or "name_desc" or "sku_asc" or "sku_desc" or "qty_desc" or "qty_asc" or "supplier_asc" or "supplier_desc" or "relevance"))
            return Results.BadRequest();
        if (groupBy is not (null or "supplier")) return Results.BadRequest();

        Guid? supplierGuid = null;
        var filterNoSupplier = false;
        if (supplier is not null)
        {
            if (string.Equals(supplier, "none", StringComparison.OrdinalIgnoreCase)) filterNoSupplier = true;
            else if (Guid.TryParse(supplier, out var parsed)) supplierGuid = parsed;
            else return Results.BadRequest();
        }

        var size = AccountingSearch.ClampPageSize(pageSize);
        var search = AccountingSearch.Build(q, enableBarcodeParsing: true);
        var grouped = groupBy == "supplier";
        var effectiveSort = sort ?? (search.HasQuery ? "relevance" : "product_asc");

        // Fast single-query path when no search / supplier filter / supplier grouping or sorting is requested:
        // paginates warehouse_stock first, then resolves latest purchase supplier, supplier_offers, and image_url
        // ONLY for the <= pageSize paged products instead of scanning all of purchase_lines & supplier_offers twice.
        if (!search.HasQuery && !filterNoSupplier && supplierGuid is null && !grouped
            && effectiveSort is not ("supplier_asc" or "supplier_desc"))
        {
            var fastSortKey = effectiveSort switch
            {
                "name_desc" or "product_desc" => "product_desc",
                "qty_desc" => "qty_desc",
                "qty_asc" => "qty_asc",
                "sku_asc" => "sku_asc",
                "sku_desc" => "sku_desc",
                _ => "product_asc",
            };
            var offset = (page - 1) * size;

            Task<List<WarehouseFastPagedRow>> QueryFastPageAsync(int take, int skip) =>
                db.Database.SqlQuery<WarehouseFastPagedRow>($"""
                    WITH RECURSIVE cat_descendants AS (
                        SELECT c.id, 0 AS depth
                        FROM catalog.categories c
                        WHERE {categoryId}::uuid IS NOT NULL AND c.id = {categoryId}::uuid
                        UNION ALL
                        SELECT child.id, d.depth + 1
                        FROM catalog.categories child
                        JOIN cat_descendants d ON child.parent_id = d.id
                        WHERE d.depth < 16
                    ),
                    base AS (
                        SELECT w.org_id, w.store_id, org.title AS organization, s.title AS store,
                            p.id AS product_id, coalesce(nullif(p.display_name, ''), p.name) AS product, p.sku, p.navkolo_id,
                            w.quantity, coalesce(op.quantity, 0) AS opening,
                            c.quantity AS shop_quantity, c.reserved_quantity AS reserved,
                            c.warehouse_org_id AS source_org_id, c.warehouse_store_id AS source_store_id,
                            so.title AS source_organization, ss.title AS source_store, p.is_visible AS visible
                        FROM accounting.warehouse_stock w
                        JOIN catalog.products p ON p.id = w.product_id
                        JOIN accounting.references org ON org.id = w.org_id
                        JOIN accounting.references s ON s.id = w.store_id
                        LEFT JOIN accounting.stock_openings op ON op.org_id = w.org_id AND op.store_id = w.store_id AND op.product_id = w.product_id
                        LEFT JOIN catalog.product_stock c ON c.product_id = w.product_id
                        LEFT JOIN accounting.references so ON so.id = c.warehouse_org_id
                        LEFT JOIN accounting.references ss ON ss.id = c.warehouse_store_id
                        WHERE ({includeArchived} OR NOT p.is_archived)
                          AND ({store}::uuid IS NULL OR w.store_id = {store}::uuid)
                          AND ({orgId}::uuid IS NULL OR w.org_id = {orgId}::uuid)
                          AND ({categoryId}::uuid IS NULL OR p.category_id IN (SELECT id FROM cat_descendants))
                          AND ({brand}::text IS NULL OR lower(trim(coalesce(p.brand, ''))) = lower({brand}::text))
                          AND ({visible}::boolean IS NULL OR p.is_visible = {visible}::boolean)
                          AND ({shopLinked}::boolean IS NULL OR coalesce(c.warehouse_org_id = w.org_id AND c.warehouse_store_id = w.store_id, false) = {shopLinked}::boolean)
                          AND ({stock}::text IS NULL OR ({stock}::text = 'in_stock' AND w.quantity > 0) OR ({stock}::text = 'zero' AND w.quantity <= 0))
                    ),
                    paged AS MATERIALIZED (
                        SELECT b.*, count(*) OVER()::int AS total_count
                        FROM base b
                        ORDER BY
                            CASE WHEN {fastSortKey} = 'product_desc' THEN b.product END DESC,
                            CASE WHEN {fastSortKey} = 'qty_desc' THEN b.quantity END DESC,
                            CASE WHEN {fastSortKey} = 'qty_asc' THEN b.quantity END ASC,
                            CASE WHEN {fastSortKey} = 'sku_asc' THEN b.sku END ASC,
                            CASE WHEN {fastSortKey} = 'sku_desc' THEN b.sku END DESC,
                            CASE WHEN {fastSortKey} <> 'product_desc' THEN b.product END ASC,
                            b.product_id ASC,
                            b.org_id ASC,
                            b.store_id ASC
                        LIMIT {take} OFFSET {skip}
                    ),
                    numbered AS (
                        SELECT pg.*, row_number() OVER () AS rn
                        FROM paged pg
                    ),
                    page_products AS (
                        SELECT DISTINCT
                            pg.product_id,
                            lower(pg.product_id::text) AS product_id_text,
                            CASE
                                WHEN left(lower(coalesce(pg.navkolo_id, '')), 13) = 'dntrade-code:'
                                    THEN substring(lower(pg.navkolo_id) FROM 14)
                            END AS dntrade_code
                        FROM paged pg
                    ),
                    page_latest_in AS (
                        SELECT DISTINCT ON (src.product_id)
                            src.product_id,
                            coalesce(pt_main.id, pt_native.id, pt_ext.id) AS supplier_id,
                            coalesce(pt_main.title, pt_native.title, pt_ext.title) AS supplier
                        FROM (
                            SELECT
                                pp.product_id,
                                pl.source_account,
                                pl.native_partner_id,
                                pl.partner_ref,
                                pl.day,
                                pl.document_id
                            FROM page_products pp
                            JOIN accounting.purchase_lines pl
                              ON pl.source_account = 'polivalko-native'
                             AND nullif(pl.product_ref, '') IS NOT NULL
                             AND pl.product_ref = pp.product_id_text
                             AND pl.entity_type = 'invoice'
                             AND pl.kind = 'in'
                            UNION ALL
                            SELECT
                                pp.product_id,
                                pl.source_account,
                                pl.native_partner_id,
                                pl.partner_ref,
                                pl.day,
                                pl.document_id
                            FROM page_products pp
                            JOIN accounting.purchase_lines pl
                              ON pp.dntrade_code IS NOT NULL
                             AND pp.dntrade_code <> ''
                             AND pl.source_account = 'valko-dntrade'
                             AND nullif(pl.external_code, '') IS NOT NULL
                             AND pl.external_code = pp.dntrade_code
                             AND pl.entity_type = 'invoice'
                             AND pl.kind = 'in'
                        ) src
                        LEFT JOIN accounting.partners pt_native ON pt_native.id = src.native_partner_id
                        LEFT JOIN accounting.partners pt_ext
                            ON src.native_partner_id IS NULL
                           AND src.partner_ref IS NOT NULL
                           AND pt_ext.source_account = src.source_account
                           AND lower(pt_ext.source_id) = lower(src.partner_ref)
                        LEFT JOIN accounting.partner_merges pm ON pm.duplicate_id = coalesce(pt_native.id, pt_ext.id)
                        LEFT JOIN accounting.partners pt_main ON pt_main.id = pm.main_id
                        WHERE coalesce(pt_main.id, pt_native.id, pt_ext.id) IS NOT NULL
                          AND coalesce(pt_main.title, pt_native.title, pt_ext.title) IS NOT NULL
                        ORDER BY src.product_id, src.day DESC NULLS LAST, src.document_id DESC
                    ),
                    page_offer_sup AS (
                        SELECT DISTINCT ON (o.product_id)
                            o.product_id,
                            coalesce(pt_main.id, pt.id) AS supplier_id,
                            coalesce(pt_main.title, pt.title) AS supplier
                        FROM accounting.supplier_offers o
                        JOIN accounting.partners pt ON pt.id = o.partner_id
                        LEFT JOIN accounting.partner_merges pm ON pm.duplicate_id = pt.id
                        LEFT JOIN accounting.partners pt_main ON pt_main.id = pm.main_id
                        WHERE o.product_id IN (SELECT product_id FROM page_products)
                          AND NOT o.is_disabled
                        ORDER BY o.product_id, (o.stock_quantity > 0) DESC, o.purchase_price ASC, o.id
                    )
                    SELECT pg.org_id, pg.store_id, pg.organization, pg.store, pg.product_id, pg.product, pg.sku,
                        pg.quantity, pg.opening, pg.shop_quantity, pg.reserved,
                        pg.source_org_id, pg.source_store_id, pg.source_organization, pg.source_store, pg.visible,
                        (SELECT img.url FROM catalog.product_images img WHERE img.product_id = pg.product_id ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                        coalesce(li.supplier_id, os.supplier_id) AS supplier_id,
                        coalesce(li.supplier, os.supplier) AS supplier,
                        pg.total_count
                    FROM numbered pg
                    LEFT JOIN page_latest_in li ON li.product_id = pg.product_id
                    LEFT JOIN page_offer_sup os ON os.product_id = pg.product_id
                    ORDER BY pg.rn
                    """).ToListAsync(ct);

            var fastRows = await QueryFastPageAsync(size, offset);
            int fastTotal;
            if (fastRows.Count > 0)
            {
                fastTotal = fastRows[0].TotalCount;
            }
            else if (page > 1)
            {
                var probe = await QueryFastPageAsync(1, 0);
                fastTotal = probe.Count > 0 ? probe[0].TotalCount : 0;
            }
            else
            {
                fastTotal = 0;
            }

            return Results.Ok(new RegisterPage<WarehouseBalance>(fastRows.Select(r => r.ToDto()).ToList(), fastTotal));
        }

        var rows = BuildWarehouseQuery(db, search, store, orgId, categoryId, brand, visible, shopLinked, stock, includeArchived, filterNoSupplier, supplierGuid);
        IOrderedQueryable<WarehouseScoredRow> ordered = (grouped, effectiveSort) switch
        {
            (true, "qty_desc") => rows.OrderBy(r => r.Supplier == null).ThenBy(r => r.Supplier).ThenBy(r => r.SupplierId).ThenByDescending(r => r.Quantity).ThenBy(r => r.Product),
            (true, "qty_asc") => rows.OrderBy(r => r.Supplier == null).ThenBy(r => r.Supplier).ThenBy(r => r.SupplierId).ThenBy(r => r.Quantity).ThenBy(r => r.Product),
            (true, "name_desc" or "product_desc") => rows.OrderBy(r => r.Supplier == null).ThenBy(r => r.Supplier).ThenBy(r => r.SupplierId).ThenByDescending(r => r.Product),
            (true, "sku_asc") => rows.OrderBy(r => r.Supplier == null).ThenBy(r => r.Supplier).ThenBy(r => r.SupplierId).ThenBy(r => r.Sku).ThenBy(r => r.Product),
            (true, "sku_desc") => rows.OrderBy(r => r.Supplier == null).ThenBy(r => r.Supplier).ThenBy(r => r.SupplierId).ThenByDescending(r => r.Sku).ThenBy(r => r.Product),
            (true, "supplier_desc") => rows.OrderBy(r => r.Supplier == null).ThenByDescending(r => r.Supplier).ThenByDescending(r => r.SupplierId).ThenBy(r => r.Product),
            (true, "relevance") => rows.OrderBy(r => r.Supplier == null).ThenBy(r => r.Supplier).ThenBy(r => r.SupplierId).ThenByDescending(r => r.SearchRank).ThenByDescending(r => r.FuzzyScore).ThenBy(r => r.Product),
            (true, _) => rows.OrderBy(r => r.Supplier == null).ThenBy(r => r.Supplier).ThenBy(r => r.SupplierId).ThenBy(r => r.Product),
            (false, "name_desc" or "product_desc") => rows.OrderByDescending(r => r.Product),
            (false, "qty_desc") => rows.OrderByDescending(r => r.Quantity).ThenBy(r => r.Product),
            (false, "qty_asc") => rows.OrderBy(r => r.Quantity).ThenBy(r => r.Product),
            (false, "sku_asc") => rows.OrderBy(r => r.Sku).ThenBy(r => r.Product),
            (false, "sku_desc") => rows.OrderByDescending(r => r.Sku).ThenBy(r => r.Product),
            (false, "supplier_asc") => rows.OrderBy(r => r.Supplier == null).ThenBy(r => r.Supplier).ThenBy(r => r.SupplierId).ThenBy(r => r.Product),
            (false, "supplier_desc") => rows.OrderBy(r => r.Supplier == null).ThenByDescending(r => r.Supplier).ThenByDescending(r => r.SupplierId).ThenBy(r => r.Product),
            (false, "relevance") => rows.OrderByDescending(r => r.SearchRank).ThenByDescending(r => r.FuzzyScore).ThenBy(r => r.Product),
            _ => rows.OrderBy(r => r.Product),
        };
        ordered = ordered.ThenBy(r => r.ProductId).ThenBy(r => r.OrgId).ThenBy(r => r.StoreId);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var total = await rows.CountAsync(ct);
        var items = (await ordered.Skip((page - 1) * size).Take(size).ToListAsync(ct)).Select(r => r.ToDto()).ToList();
        await tx.CommitAsync(ct);
        return Results.Ok(new RegisterPage<WarehouseBalance>(items, total));
    }

    private static async Task<IResult> WarehouseSuppliers(
        PoliValkoDbContext db,
        Guid? store = null,
        Guid? orgId = null,
        string? stock = null,
        Guid? categoryId = null,
        string? q = null,
        string? brand = null,
        bool? visible = null,
        bool? shopLinked = null,
        bool includeArchived = false,
        CancellationToken ct = default)
    {
        stock = AccountingSearch.NullIfBlank(stock)?.ToLowerInvariant();
        brand = AccountingSearch.NullIfBlank(brand);
        if (q is { Length: > 160 } || brand is { Length: > 160 } || stock is not (null or "in_stock" or "zero"))
            return Results.BadRequest();

        var search = AccountingSearch.Build(q, enableBarcodeParsing: true);
        var rows = BuildWarehouseQuery(db, search, store, orgId, categoryId, brand, visible, shopLinked, stock, includeArchived, filterNoSupplier: false, supplierGuid: null);
        var grouped = await rows
            .GroupBy(r => new { r.SupplierId, r.Supplier })
            .Select(g => new { g.Key.SupplierId, g.Key.Supplier, Count = g.Count() })
            .ToListAsync(ct);

        var items = grouped
            .Select(g => new WarehouseSupplierOption(g.SupplierId, g.Supplier ?? "Без постачальника", g.Count))
            .OrderBy(x => x.Id == null)
            .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Id)
            .ToList();
        return Results.Ok(items);
    }

    private static async Task<IResult> OpenStock(StockOpening input, PoliValkoDbContext db, IOutbox outbox, IAuditLog audit, CancellationToken ct)
    {
        if (input.Id == Guid.Empty || input.Day == default || input.Quantity is < 0 or > 1000000000 ||
            decimal.Round(input.Quantity, 3) != input.Quantity || string.IsNullOrWhiteSpace(input.Reference) || input.Reference.Length > 150)
            return Results.BadRequest(new { title = "Вкажіть звірену кількість, дату і документ-підставу." });
        input = input with { Reference = input.Reference.Trim() };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.warehouse_stock(org_id,store_id,product_id,quantity)
            SELECT o.id,s.id,p.id,{input.Quantity} FROM accounting.references o,accounting.references s,catalog.products p
            WHERE o.id={input.OrgId} AND o.kind='organization' AND s.id={input.StoreId} AND s.kind='store' AND p.id={input.ProductId} AND NOT p.is_archived
            ON CONFLICT DO NOTHING
            """, ct);
        if (inserted == 0)
        {
            var saved = await db.Database.SqlQuery<StockOpening>($"""
                SELECT id,org_id,store_id,product_id,quantity,day,reference FROM accounting.stock_openings WHERE id={input.Id}
                """).SingleOrDefaultAsync(ct);
            if (saved == input) return Results.Ok(input.Id);
            var archived = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM catalog.products WHERE id={input.ProductId} AND is_archived
                """).AnyAsync(ct);
            if (archived) return Conflict("Архівний товар не можна ставити на склад. Спочатку відновіть його з архіву.");
            // Auto-linked new products start with an untouched zero warehouse_stock row; allow opening stock before any movement.
            var updatedZero = await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.warehouse_stock w
                SET quantity={input.Quantity}
                WHERE w.org_id={input.OrgId} AND w.store_id={input.StoreId} AND w.product_id={input.ProductId}
                  AND w.quantity=0
                  AND NOT EXISTS (
                      SELECT 1 FROM accounting.stock_openings o
                      WHERE o.org_id=w.org_id AND o.store_id=w.store_id AND o.product_id=w.product_id
                  )
                  AND NOT EXISTS (
                      SELECT 1 FROM accounting.stock_movements m
                      JOIN accounting.documents d ON d.id=m.document_id
                      WHERE d.native_org_id=w.org_id AND m.store_id=w.store_id AND m.product_id=w.product_id
                  )
                """, ct);
            if (updatedZero == 0)
                return Conflict("Перевірте реквізити. Початковий залишок можна ввести лише до першого руху цього товару в організації та на складі.");
        }
        var recorded = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.stock_openings VALUES({input.Id},{input.OrgId},{input.StoreId},{input.ProductId},{input.Quantity},{input.Day},{input.Reference})
            ON CONFLICT(id) DO NOTHING
            """, ct);
        if (recorded == 0) return Conflict("Цей код документа вже використано.");
        var synced = await db.Database.ExecuteSqlAsync($"""
            UPDATE catalog.product_stock c SET quantity=w.quantity,updated_at=now()
            FROM accounting.warehouse_stock w
            WHERE (c.product_id,c.warehouse_org_id,c.warehouse_store_id)=(w.product_id,w.org_id,w.store_id)
              AND w.org_id={input.OrgId} AND w.store_id={input.StoreId} AND w.product_id={input.ProductId}
              AND w.quantity>=c.reserved_quantity AND w.quantity<=999999999.999
            """, ct);
        if (synced > 0) outbox.Enqueue(new StockAvailabilityChanged());
        audit.Record("accounting.stock_opened", "StockOpening", input.Id.ToString(), input);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(input.Id);
    }

    private static Task<List<StockImpact>> Impact(Guid id, PoliValkoDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<StockImpact>($"""
            WITH items AS (
                SELECT d.id,d.kind,d.status,d.native_org_id,d.native_store_id,d.details->'catalogFallback' AS fallback,
                    (v.val->'product'->>'id')::uuid AS product_id,
                    min(v.ordinality) AS line_pos,
                    max(v.val->'product'->>'title') AS title,sum((v.val->>'quantity')::numeric) AS qty
                FROM accounting.documents d CROSS JOIN LATERAL jsonb_array_elements(d.details->'products') WITH ORDINALITY AS v(val, ordinality)
                WHERE d.id={id} AND d.native_partner_id IS NOT NULL
                GROUP BY d.id,(v.val->'product'->>'id')::uuid
            )
            SELECT i.product_id,i.title,
                coalesce(m.resulting_quantity-m.delta,
                    (i.fallback->>'before')::numeric,
                    CASE WHEN i.status='draft' AND o.id IS NOT NULL AND s_any.warehouse_store_id IS NULL AND coalesce(w.quantity,0)=0
                        THEN coalesce(s_any.quantity,0) ELSE coalesce(w.quantity,0) END) AS before,
                coalesce(m.delta,CASE WHEN i.kind IN ('in','customerReturn') THEN qty ELSE -qty END) AS change,
                coalesce(m.resulting_quantity,
                    (i.fallback->>'after')::numeric,
                    (CASE WHEN i.status='draft' AND o.id IS NOT NULL AND s_any.warehouse_store_id IS NULL AND coalesce(w.quantity,0)=0
                        THEN coalesce(s_any.quantity,0) ELSE coalesce(w.quantity,0) END)
                    + CASE WHEN i.kind IN ('in','customerReturn') THEN qty ELSE -qty END) AS after,
                CASE WHEN i.status='draft' THEN s_linked.reserved_quantity END AS reserved_quantity,
                coalesce(i.status='draft' AND w.product_id IS NULL AND NOT (o.id IS NOT NULL AND s_any.warehouse_store_id IS NULL),false) AS first_movement,
                coalesce(i.status='draft' AND s_any.warehouse_store_id IS NULL,false) AS unlinked_from_shop
            FROM items i
            LEFT JOIN accounting.warehouse_stock w ON w.org_id=i.native_org_id
                AND w.store_id=i.native_store_id AND w.product_id=i.product_id
            LEFT JOIN catalog.product_stock s_linked ON s_linked.product_id=i.product_id
                AND s_linked.warehouse_org_id=i.native_org_id AND s_linked.warehouse_store_id=i.native_store_id
            LEFT JOIN accounting.recommendation_offers o ON o.invoice_id=i.id AND o.product_id=i.product_id
            LEFT JOIN catalog.product_stock s_any ON s_any.product_id=i.product_id
            LEFT JOIN accounting.stock_movements m ON m.document_id=i.id
                AND m.store_id=i.native_store_id AND m.product_id=i.product_id AND NOT m.is_reversal
            ORDER BY i.line_pos, i.product_id
            """).ToListAsync(ct);

    private static async Task<IResult> State(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var invoice = await db.Database.SqlQuery<NativeInvoiceState>($"""
            SELECT id,status,kind,day,total,org_id,store_id,paid,due FROM accounting.invoice_operations WHERE id={id}
            """).SingleOrDefaultAsync(ct);
        if (invoice is null) return Results.NotFound();
        var docMeta = await db.Database.SqlQuery<InvoiceStateDocRow>($"""
            SELECT st.title AS store,
                md5((d.details->'request')::text) AS revision,
                coalesce((d.details->'request'->>'AwaitingSupplierInvoice')::boolean, false) AS provisional,
                d.details->'supplierInvoice'->>'number' AS number,
                (d.details->'supplierInvoice'->>'day')::date AS day,
                (d.details ? 'fiscalReceipt' AND jsonb_typeof(d.details->'fiscalReceipt') = 'object') AS has_fiscal_receipt,
                CASE WHEN d.details->>'origin' = 'pos' AND nullif(d.details->'pos'->>'orderId', '') IS NOT NULL
                    THEN coalesce(nullif(d.details->'pos'->>'orderNumber', ''), d.details->'pos'->>'orderId')
                END AS linked_order_number
            FROM accounting.documents d
            JOIN accounting.references st ON st.id = {invoice.StoreId}
            WHERE d.id = {id}
            """).SingleAsync(ct);
        var payments = await db.Database.SqlQuery<InvoicePayment>($"""
            SELECT p.id,p.day,p.amount,p.method,coalesce(a.title,p.account_title) AS account_title,p.reference,p.account_id
            FROM accounting.invoice_payments p LEFT JOIN accounting.money_accounts a ON a.id=p.account_id
            WHERE p.document_id={id} ORDER BY p.day,p.created_at,p.id
            """).ToListAsync(ct);
        var paidByPayments = payments.Sum(p => p.Amount);
        var offsetTotal = Math.Max(0m, invoice.Paid - paidByPayments);
        var automaticOffset = offsetTotal > 0m ? await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount),0) AS "Value" FROM accounting.settlement_offsets
            WHERE is_automatic AND (receivable_document_id={id} OR payable_document_id={id})
            """).SingleAsync(ct) : 0m;
        static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
        var offer = await RecommendationOfferWorkflow.ForInvoice(id, db, ct);
        var pairedDropshipCount = invoice.Kind == "out" && invoice.Status == "posted"
            ? await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM accounting.documents
                WHERE source_account='polivalko-native' AND entity_type='invoice' AND kind='in' AND status='posted'
                  AND lower(parent_ref)=lower({id.ToString()}) AND parent_kind='out'
                  AND details->'dropship'->>'role'='incoming'
                """).SingleAsync(ct)
            : 0;
        var hasPostedCustomerReturns = invoice.Kind == "out" && invoice.Status == "posted"
            && await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.documents
                WHERE source_account='polivalko-native' AND entity_type='customerReturn' AND status='posted'
                  AND lower(parent_ref)=lower({id.ToString()}) AND parent_kind IN ('invoice','out')
                LIMIT 1
                """).AnyAsync(ct);
        var pairedDropshipOutgoingNumber = invoice.Kind == "in" && invoice.Status == "posted"
            ? await db.Database.SqlQuery<string?>($$"""
                SELECT coalesce(nullif(o.number,''), o.source_id) AS "Value"
                FROM accounting.documents d
                JOIN accounting.documents o ON o.id=(d.details->'dropship'->>'outgoingDocumentId')::uuid
                WHERE d.id={{id}} AND d.details->'dropship'->>'role'='incoming'
                  AND d.details->'dropship'->>'outgoingDocumentId' ~ '^[0-9a-fA-F-]{36}$'
                  AND o.status='posted'
                """).SingleOrDefaultAsync(ct)
            : null;
        return Results.Ok(new InvoiceState(invoice.Status, invoice.OrgId, invoice.StoreId, docMeta.Store, docMeta.Revision, Money(invoice.Total), Money(invoice.Paid),
            invoice.Due is { } dueValue ? Money(dueValue) : null, await Impact(id, db, ct),
            payments.Select(p => new RecordedPayment(p.Id, p.Day, Money(p.Amount), p.Method, p.AccountTitle, p.Reference, p.AccountId)).ToList(),
            offer == null ? null : new InvoiceOfferReservation(offer.Quantity, offer.Unit),
            Money(offsetTotal), Money(automaticOffset), docMeta.Provisional, docMeta.Number, docMeta.Day,
            pairedDropshipCount, docMeta.HasFiscalReceipt, docMeta.LinkedOrderNumber, hasPostedCustomerReturns, pairedDropshipOutgoingNumber));
    }

    private static async Task<NativeInvoice?> Lock(Guid id, PoliValkoDbContext db, CancellationToken ct, bool forPayment = false) =>
        (await db.Database.SqlQuery<NativeInvoice>($"""
            SELECT id,status,kind,day,total,native_org_id AS org_id,native_store_id AS store_id FROM accounting.documents
            WHERE id={id} AND source_account='polivalko-native' AND native_partner_id IS NOT NULL
              AND ((entity_type='invoice' AND kind IN ('in','out')) OR (entity_type='customerReturn' AND kind='customerReturn')
                   OR ({forPayment} AND entity_type='supplierReturn' AND kind='supplierReturn'))
            FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();

    private static async Task<IResult> Post(Guid id, PostInvoice confirmation, HttpContext http, IStaffAccessResolver accessResolver,
        PoliValkoDbContext db, ICatalogReservations reservations, IOutbox outbox, IAuditLog audit, CancellationToken ct)
    {
        if (confirmation.LinkUnlinkedToShop)
        {
            var access = await accessResolver.GetStaffAccessAsync(http.User, http.Items, ct);
            if (access is null || !access.HasAny([PermissionKeys.CatalogImportRun])) return Results.Forbid();
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var invoice = await Lock(id, db, ct);
        if (invoice is null) return Results.NotFound();
        var revision = await db.Database.SqlQuery<string>($"SELECT md5((details->'request')::text) AS \"Value\" FROM accounting.documents WHERE id={id}").SingleAsync(ct);
        if (confirmation.Revision != revision) return Conflict("Чернетку змінили. Перегляньте актуальні позиції перед проведенням.");
        if (invoice.Status == "posted")
        {
            if (invoice.Kind == "in" && !await StockPosting.ReceiptLinkChoiceMatches(db, id, confirmation.LinkUnlinkedToShop, ct))
                return Conflict(StockPosting.ShopLinkChoiceConflict);
            return Results.Ok(id);
        }
        if (invoice.Status != "draft") return Conflict("Провести можна лише чернетку.");
        Guid[] reviewedDuplicateInvoices = [];
        if (invoice.Kind == "in")
        {
            var review = await DuplicatePurchaseReview.Check(db, id, confirmation, ct);
            if (review.Conflict is not null) return review.Conflict;
            reviewedDuplicateInvoices = review.Reviewed;
        }
        var lines = await Impact(id, db, ct);
        if (lines.Count == 0) return Conflict("Додайте товарні позиції.");
        var ids = lines.Select(l => l.ProductId).ToArray();
        var hasArchived = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM catalog.products WHERE id=ANY({ids}) AND is_archived
            """).AnyAsync(ct);
        if (hasArchived) return Conflict("У документі є архівні товари. Відновіть їх із архіву або приберіть із чернетки.");
        var offer = await RecommendationOfferWorkflow.ForInvoice(id, db, ct);
        var unlinkedCatalogFallback = false;
        if (offer != null)
        {
            await reservations.LockAsync(ids, ct);
            var source = await RecommendationOfferWorkflow.StockSource(offer.ProductId, db, ct);
            if (source is { StoreId: null, OrganizationId: null })
            {
                var currentWh = await StockPosting.QuantitiesAsync(db, invoice.OrgId, invoice.StoreId, ids, ct);
                if (currentWh.GetValueOrDefault(offer.ProductId) == 0m)
                    unlinkedCatalogFallback = true;
            }
        }
        if (!unlinkedCatalogFallback)
        {
            var lockConflict = await StockPosting.LockAsync(db, reservations, invoice.OrgId, invoice.StoreId, ids, invoice.Day,
                "Дата накладної передує початковому залишку на цьому складі.", ct);
            if (lockConflict != null) return Conflict(lockConflict);
            lines = await Impact(id, db, ct);
            var shortage = lines.FirstOrDefault(l => l.After < 0);
            if (shortage != null) return Conflict($"Недостатньо товару «{shortage.Title}» на вибраному складі. Доступно {shortage.Before}.");
        }
        else
        {
            lines = await Impact(id, db, ct);
            var shortage = lines.FirstOrDefault(l => l.After < 0);
            if (shortage != null) return Conflict($"Недостатньо товару «{shortage.Title}» у каталозі. Доступно {shortage.Before}.");
        }
        if (offer != null)
        {
            if (offer.Status != "reserved" || invoice.Kind != "out" || lines.Count != 1 ||
                lines[0].ProductId != offer.ProductId || lines[0].Change != -offer.Quantity)
                return Conflict("Накладна не відповідає чинному резерву цієї пропозиції.");
            // Stock is locked. For a linked warehouse, the ledger below will synchronize the shop quantity.
            // An independent shop balance needs the same physical shipment deducted explicitly.
            var consumed = await db.Database.ExecuteSqlAsync($"""
                UPDATE catalog.product_stock s SET reserved_quantity=s.reserved_quantity-o.quantity,
                    quantity=CASE WHEN s.warehouse_store_id IS NULL THEN s.quantity-o.quantity ELSE s.quantity END,updated_at=now()
                FROM accounting.recommendation_offers o JOIN accounting.documents d ON d.id=o.invoice_id
                WHERE o.id={offer.Id} AND d.id={id} AND o.status='reserved' AND d.native_partner_id=o.partner_id
                    AND s.product_id=o.product_id AND s.reserved_quantity>=o.quantity AND s.quantity>=s.reserved_quantity
                    AND jsonb_array_length(d.details->'products')=1
                    AND (d.details->'products'->0->>'price')::numeric=o.price
                    AND ((s.warehouse_store_id IS NULL AND s.warehouse_org_id IS NULL)
                      OR (s.warehouse_org_id,s.warehouse_store_id)=(d.native_org_id,d.native_store_id))
                """, ct);
            if (consumed != 1) return Conflict("Перевірте клієнта, ціну, склад і залишок резерву за цією пропозицією.");
            await db.Database.ExecuteSqlAsync($"UPDATE accounting.recommendation_offers SET status='fulfilled',changed_at=now() WHERE id={offer.Id}", ct);
            audit.Record("recommendation.fulfilled", "RecommendationOffer", offer.Id.ToString(), new { invoiceId = id, offer.ProductId, offer.Quantity });
        }
        var synced = 0;
        var linkedToShop = 0;
        var allocatedShortage = 0;
        if (!unlinkedCatalogFallback)
        {
            var deltas = lines.Select(l => l.Change).ToArray();
            var (applied, appliedSynced) = await StockPosting.ApplyAsync(db, id, invoice.OrgId, invoice.StoreId, ids, deltas, ct);
            if (!applied) return Conflict(StockPosting.ShopConflict);
            synced = appliedSynced;
            if (invoice.Kind == "in")
            {
                var hasCrossdockOrders = await db.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value"
                    FROM accounting.documents
                    WHERE id = {id}
                      AND jsonb_typeof(details->'crossdockOrderIds') = 'array'
                      AND jsonb_array_length(details->'crossdockOrderIds') > 0
                    """).AnyAsync(ct);

                if (confirmation.LinkUnlinkedToShop || hasCrossdockOrders)
                {
                    linkedToShop = await StockPosting.LinkUnlinkedAsync(db, invoice.OrgId, invoice.StoreId, ids, ct);
                    synced += linkedToShop;
                }

                allocatedShortage = await CrossdockWorkflow.AllocateIncomingStockAsync(db, reservations, id, ids, ct);
            }
        }
        if (synced > 0 || offer != null) outbox.Enqueue(new StockAvailabilityChanged());
        if (unlinkedCatalogFallback)
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.documents SET status='posted',
                    details=details||jsonb_build_object('catalogFallback',jsonb_build_object('before',{lines[0].Before},'after',{lines[0].After}))
                WHERE id={id}
                """, ct);
        }
        else
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.documents SET status='posted',details=CASE WHEN kind='in'
                    THEN details||jsonb_build_object('linkUnlinkedToShop',{confirmation.LinkUnlinkedToShop}) ELSE details END
                WHERE id={id}
                """, ct);
        }
        audit.Record("accounting.invoice_posted", "AccountingDocument", id.ToString(), new
        {
            invoice.Kind, invoice.Total, invoice.StoreId, unlinkedCatalogFallback, linkedToShop, allocatedShortage, reviewedDuplicateInvoices
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static async Task<IResult> Unpost(Guid id, PoliValkoDbContext db, ICatalogReservations reservations,
        IOutbox outbox, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var invoice = await Lock(id, db, ct);
        if (invoice is null) return Results.NotFound();
        if (invoice.Status == "cancelled")
        {
            var alreadyUnposted = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.documents WHERE id={id} AND coalesce((details->>'unposted')::boolean,false)
                """).AnyAsync(ct);
            return alreadyUnposted ? Results.Ok(id) : Conflict("Сторнувати можна лише проведений документ.");
        }
        if (invoice.Status != "posted") return Conflict("Сторнувати можна лише проведений документ.");
        if (invoice.Kind == "in")
        {
            if (await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.supplier_returns r JOIN accounting.documents d ON d.id=r.document_id
                WHERE r.receipt_id={id} AND d.status='posted'
                """).AnyAsync(ct))
                return Conflict("Спочатку сторнуйте проведені повернення постачальнику за цією закупівлею.");
            var pairedOutgoing = await db.Database.SqlQuery<string?>($$"""
                SELECT coalesce(nullif(o.number,''), o.source_id) AS "Value"
                FROM accounting.documents d
                JOIN accounting.documents o ON o.id=(d.details->'dropship'->>'outgoingDocumentId')::uuid
                WHERE d.id={{id}} AND d.details->'dropship'->>'role'='incoming'
                  AND d.details->'dropship'->>'outgoingDocumentId' ~ '^[0-9a-fA-F-]{36}$'
                  AND o.status='posted'
                """).SingleOrDefaultAsync(ct);
            if (pairedOutgoing is not null)
                return Conflict($"Цю прибуткову створено в парі з дропшипінговою видатковою № {pairedOutgoing}. Сторнуйте видаткову накладну — парна прибуткова сторнується автоматично.");
        }
        if (invoice.Kind == "out")
        {
            var hasCustomerReturns = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.documents
                WHERE source_account='polivalko-native' AND entity_type='customerReturn' AND status='posted'
                  AND lower(parent_ref)=lower({id.ToString()}) AND parent_kind IN ('invoice','out')
                LIMIT 1
                """).AnyAsync(ct);
            if (hasCustomerReturns)
                return Conflict("Спочатку сторнуйте проведені повернення від покупця за цією накладною.");
            var linkedOrder = await db.Database.SqlQuery<string?>($"""
                SELECT coalesce(nullif(details->'pos'->>'orderNumber',''), details->'pos'->>'orderId') AS "Value"
                FROM accounting.documents
                WHERE id={id} AND details->>'origin'='pos' AND nullif(details->'pos'->>'orderId','') IS NOT NULL
                """).SingleOrDefaultAsync(ct);
            if (linkedOrder is not null)
                return Conflict($"Цей продаж прив’язано до замовлення № {linkedOrder}. Оформіть повернення через «Касу», щоб коректно обробити замовлення.");
        }
        var hasPayments = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.invoice_payments WHERE document_id={id}
            """).AnyAsync(ct);
        if (hasPayments) return Conflict("Спочатку видаліть оплати за цим документом.");
        var hasOffsets = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.settlement_offsets WHERE receivable_document_id={id} OR payable_document_id={id}
            """).AnyAsync(ct);
        if (hasOffsets) return Conflict("Спочатку сторнуйте взаємозаліки за цим документом.");
        var hasCertRedemptions = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.gift_certificate_redemptions WHERE sale_document_id={id}
            """).AnyAsync(ct);
        if (hasCertRedemptions) return Conflict("Цей продаж оплачено подарунковим сертифікатом. Оформіть повернення через «Касу».");

        var pairedDropshipReceipts = invoice.Kind == "out"
            ? await db.Database.SqlQuery<PairedDropshipReceipt>($"""
                SELECT id, coalesce(nullif(number,''), source_id) AS number,
                       native_partner_id AS partner_id, native_org_id AS org_id, native_store_id AS store_id, total,
                       (details->'dropship')::text AS dropship_json
                FROM accounting.documents
                WHERE source_account='polivalko-native' AND entity_type='invoice' AND kind='in' AND status='posted'
                  AND lower(parent_ref)=lower({id.ToString()}) AND parent_kind='out'
                  AND details->'dropship'->>'role'='incoming'
                ORDER BY id
                FOR UPDATE
                """).ToListAsync(ct)
            : [];
        var pairedMovementsByReceipt = new Dictionary<Guid, List<RecordedMovement>>(pairedDropshipReceipts.Count);
        foreach (var receipt in pairedDropshipReceipts)
        {
            if (await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.supplier_returns r JOIN accounting.documents d ON d.id=r.document_id
                WHERE r.receipt_id={receipt.Id} AND d.status='posted'
                """).AnyAsync(ct))
                return Conflict($"Спочатку сторнуйте проведені повернення постачальнику за парною дропшипінговою прибутковою № {receipt.Number}.");
            if (await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.invoice_payments WHERE document_id={receipt.Id}
                """).AnyAsync(ct))
                return Conflict($"Спочатку видаліть оплати за парною дропшипінговою прибутковою № {receipt.Number}.");
            if (await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.settlement_offsets WHERE receivable_document_id={receipt.Id} OR payable_document_id={receipt.Id}
                """).AnyAsync(ct))
                return Conflict($"Спочатку сторнуйте взаємозаліки за парною дропшипінговою прибутковою № {receipt.Number}.");
            pairedMovementsByReceipt[receipt.Id] = await StockPosting.PostedMovementsAsync(db, receipt.Id, ct);
        }

        var offer = await RecommendationOfferWorkflow.ForInvoice(id, db, ct);
        var movements = await StockPosting.PostedMovementsAsync(db, id, ct);
        var posDetailsJson = await db.Database.SqlQuery<string?>(
            $"SELECT (details->'pos')::text AS \"Value\" FROM accounting.documents WHERE id={id}").SingleOrDefaultAsync(ct);
        var (posStockOrgs, posUnlinked) = ParsePosReversalMetadata(posDetailsJson);
        var synced = 0;

        var allReversalProducts = movements.Select(m => m.ProductId)
            .Concat(pairedMovementsByReceipt.Values.SelectMany(list => list.Select(m => m.ProductId)))
            .Concat(posUnlinked.Keys)
            .Distinct()
            .OrderBy(x => x)
            .ToArray();
        if (allReversalProducts.Length > 0)
        {
            await reservations.LockAsync(allReversalProducts, ct);
        }

        // Lock all (org, store, product) warehouse_stock rows across the outgoing invoice and any paired dropship receipts upfront.
        var allLockEntries = movements.Select(m => (OrgId: posStockOrgs.GetValueOrDefault(m.ProductId, invoice.OrgId), m.StoreId, m.ProductId))
            .Concat(pairedDropshipReceipts.SelectMany(r => pairedMovementsByReceipt[r.Id].Select(m => (r.OrgId, m.StoreId, m.ProductId))))
            .GroupBy(x => x.OrgId)
            .OrderBy(g => g.Key)
            .ToList();
        foreach (var orgGroup in allLockEntries)
        {
            var stores = orgGroup.Select(x => x.StoreId).Distinct().ToArray();
            var productIds = orgGroup.Select(x => x.ProductId).Distinct().ToArray();
            var lockConflict = await StockPosting.LockStoresAsync(db, reservations, orgGroup.Key, stores, productIds, null, "", ct);
            if (lockConflict != null) return Conflict(lockConflict);
        }

        if (movements.Count > 0)
        {
            var byStockOrg = movements
                .GroupBy(m => posStockOrgs.GetValueOrDefault(m.ProductId, invoice.OrgId))
                .OrderBy(g => g.Key)
                .ToList();
            foreach (var orgGroup in byStockOrg)
            {
                var (conflict, reversedSynced) = await StockPosting.ReverseAsync(db, id, orgGroup.Key, orgGroup.ToList(), ct);
                if (conflict != null) return Conflict(conflict);
                synced += reversedSynced;
            }
        }
        foreach (var receipt in pairedDropshipReceipts)
        {
            var receiptMovements = pairedMovementsByReceipt[receipt.Id];
            if (receiptMovements.Count > 0)
            {
                var (conflict, reversedSynced) = await StockPosting.ReverseAsync(db, receipt.Id, receipt.OrgId, receiptMovements, ct);
                if (conflict != null) return Conflict(conflict);
                synced += reversedSynced;
                var restoreItems = TryParseDropshipSupplierDecrements(receipt.DropshipJson, out var recordedDecrements)
                    ? recordedDecrements
                        .Where(kv => kv.Value > 0m)
                        .OrderBy(kv => kv.Key)
                        .Select(kv => (ProductId: kv.Key, Qty: kv.Value))
                        .ToList()
                    : receiptMovements
                        .Where(x => x.Delta > 0m)
                        .GroupBy(x => x.ProductId)
                        .OrderBy(g => g.Key)
                        .Select(g => (ProductId: g.Key, Qty: g.Sum(x => x.Delta)))
                        .ToList();
                if (restoreItems.Count > 0)
                {
                    var restoreIds = restoreItems.Select(x => x.ProductId).ToArray();
                    var restoreQtys = restoreItems.Select(x => x.Qty).ToArray();
                    await db.Database.ExecuteSqlAsync($"""
                        UPDATE accounting.supplier_offers so
                        SET stock_quantity = so.stock_quantity + u.qty, updated_at = now()
                        FROM unnest({restoreIds}, {restoreQtys}) AS u(product_id, qty)
                        WHERE so.partner_id = {receipt.PartnerId} AND so.product_id = u.product_id
                        """, ct);
                }
            }
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.documents SET status='cancelled',details=details||jsonb_build_object('unposted',true) WHERE id={receipt.Id}
                """, ct);
            audit.Record("accounting.invoice_unposted", "AccountingDocument", receipt.Id.ToString(),
                new { Kind = "in", receipt.Total, receipt.StoreId, CascadeFromOutgoingId = id });
        }
        if (posUnlinked.Count > 0)
        {
            var orderedUnlinked = posUnlinked.OrderBy(kv => kv.Key).ToList();
            var unlinkedIds = orderedUnlinked.Select(kv => kv.Key).ToArray();
            var unlinkedQtys = orderedUnlinked.Select(kv => kv.Value).ToArray();
            var restored = await db.Database.ExecuteSqlAsync($"""
                UPDATE catalog.product_stock ps
                SET quantity = ps.quantity + u.qty, updated_at = now()
                FROM unnest({unlinkedIds}, {unlinkedQtys}) AS u(product_id, qty)
                WHERE ps.product_id = u.product_id
                  AND ps.warehouse_store_id IS NULL
                  AND ps.quantity + u.qty <= 999999999.999
                """, ct);
            if (restored != orderedUnlinked.Count)
                return Conflict("Товар уже прив’язано до складу після проведення касового продажу. Відв’яжіть склад або відкоригуйте залишок вручну.");
            synced += restored;
        }
        if (offer != null && offer.Status == "fulfilled")
        {
            if (movements.Count == 0) await reservations.LockAsync([offer.ProductId], ct);
            var restored = await db.Database.ExecuteSqlAsync($"""
                UPDATE catalog.product_stock SET quantity=quantity+{offer.Quantity},updated_at=now()
                WHERE product_id={offer.ProductId} AND warehouse_store_id IS NULL
                  AND quantity+{offer.Quantity}<=999999999.999
                """, ct);
            if (movements.Count == 0 && restored == 0)
                return Conflict("Товар уже прив’язано до складу після проведення цієї пропозиції. Відв’яжіть склад або відкоригуйте залишок вручну.");
            synced += restored;
            await db.Database.ExecuteSqlAsync($"UPDATE accounting.recommendation_offers SET status='released',changed_at=now() WHERE id={offer.Id}", ct);
        }
        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.documents SET status='cancelled',details=details||jsonb_build_object('unposted',true) WHERE id={id}
            """, ct);
        if (synced > 0 || offer != null) outbox.Enqueue(new StockAvailabilityChanged());
        audit.Record("accounting.invoice_unposted", "AccountingDocument", id.ToString(), new { invoice.Kind, invoice.Total, invoice.StoreId });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static Task<IResult> Pay(Guid id, InvoicePayment payment, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct) =>
        RecordPayment(id, false, payment, http, db, audit, ct);

    internal static Task<IResult> PayOpening(Guid id, InvoicePayment payment, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct) =>
        RecordPayment(id, true, payment, http, db, audit, ct);

    private static async Task<IResult> RecordPayment(Guid id, bool opening, InvoicePayment payment, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        if (payment.Id == Guid.Empty || payment.Amount <= 0 || decimal.Round(payment.Amount, 2) != payment.Amount ||
            payment.Method is not ("bank" or "cash") ||
            (payment.AccountId is null && string.IsNullOrWhiteSpace(payment.AccountTitle)) ||
            payment.AccountTitle is { Length: > 150 } || string.IsNullOrWhiteSpace(payment.Reference) || payment.Reference.Length > 150)
            return Results.BadRequest(new { title = "Вкажіть рахунок або касу, номер документа і суму в гривнях до копійки." });
        var accountTitle = payment.AccountTitle?.Trim() ?? "";
        var reference = payment.Reference.Trim();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Guid? openingId = opening ? id : null, documentId = opening ? null : id;
        Guid targetOrgId;
        bool isInflow;
        string category;
        if (opening)
        {
            var openInfo = (await db.Database.SqlQuery<OpeningLockInfo>($"""
                SELECT day,org_id,direction FROM accounting.partner_openings WHERE id={id} FOR UPDATE
                """).ToListAsync(ct)).SingleOrDefault();
            if (openInfo is null) return Results.NotFound();
            if (payment.Day < openInfo.Day) return Conflict("Дата оплати передує початковому боргу.");
            targetOrgId = openInfo.OrgId;
            isInflow = openInfo.Direction == "receivable";
            category = isInflow ? "Надходження за початковим боргом" : "Виплата за початковим боргом";
        }
        else
        {
            var invoice = await Lock(id, db, ct, forPayment: true);
            if (invoice is null) return Results.NotFound();
            if (invoice.Kind == "supplierReturn" && invoice.Status == "cancelled")
                return Conflict("Повернення постачальнику вже сторновано. Надходження не зареєстровано.");
            if (invoice.Status != "posted" || payment.Day < invoice.Day) return Conflict("Оплата має стосуватися проведеної накладної та бути датована не раніше за неї.");
            targetOrgId = invoice.OrgId;
            isInflow = invoice.Kind is "out" or "supplierReturn";
            category = invoice.Kind == "out" ? "Оплата від клієнта"
                : invoice.Kind == "supplierReturn" ? "Повернення коштів від постачальника"
                : invoice.Kind == "customerReturn" ? "Повернення коштів клієнту"
                : "Виплата постачальнику";
        }
        if (payment.AccountId is Guid accountId)
        {
            var account = await MoneyAccounts.LoadAccountAsync(db, accountId, forUpdate: true, ct);
            if (account is null) return Conflict("Обрану касу або банківський рахунок не знайдено.");
            if (account.IsArchived) return Conflict("Обрану касу або банківський рахунок перенесено до архіву.");
            if (account.Kind != payment.Method) return Conflict("Тип обраної каси/рахунку не відповідає способу оплати.");
            if (account.OrgId != targetOrgId) return Conflict("Обрана каса або рахунок належить іншій організації.");
            if (payment.Day < account.OpeningDay)
                return Conflict($"Дата оплати передує даті відкриття рахунку ({account.OpeningDay:yyyy-MM-dd}).");
            accountTitle = account.Title;
        }
        payment = payment with { AccountTitle = accountTitle, Reference = reference };
        var existing = await db.Database.SqlQuery<InvoicePayment>($"""
            SELECT id,day,amount,method,account_title,reference,account_id FROM accounting.invoice_payments WHERE id={payment.Id}
                AND (document_id={documentId}::uuid OR opening_id={openingId}::uuid)
            """).SingleOrDefaultAsync(ct);
        if (existing != null) return payment == (payment.AccountId.HasValue ? existing with { AccountTitle = accountTitle } : existing)
            ? Results.Ok(payment.Id) : Conflict("Оплату з цим кодом уже зареєстровано з іншими реквізитами.");
        if (payment.AccountId is not Guid linkedAccountId)
            return Results.BadRequest(new { title = "Оберіть активну касу або банківський рахунок для оплати." });
        if (!await SettlementOperationKeys.ReserveAsync(db, "payment", payment.Id, ct))
            return Conflict("Оплату з цим кодом вже зареєстровано або сторновано. Для нової оплати відкрийте нову форму.");
        var due = await db.Database.SqlQuery<decimal>($"""
            SELECT due AS "Value" FROM accounting.invoice_operations WHERE id={documentId}::uuid
            UNION ALL SELECT due FROM accounting.partner_opening_balances WHERE id={openingId}::uuid
            """).SingleAsync(ct);
        if (payment.Amount > due)
            return Results.Problem(title: "Сума платежу перевищує борг",
                detail: $"Залишок боргу становить {due.ToString("F2", CultureInfo.GetCultureInfo("uk-UA"))} грн.",
                statusCode: StatusCodes.Status409Conflict);
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.invoice_payments(id,document_id,opening_id,day,amount,method,account_title,reference,account_id)
            VALUES({payment.Id},{documentId},{openingId},{payment.Day},{payment.Amount},{payment.Method},{payment.AccountTitle},{payment.Reference},{payment.AccountId})
            ON CONFLICT(id) DO NOTHING
            """, ct);
        if (inserted == 0) return Conflict("Ідентифікатор оплати вже використано.");
        var signedAmount = isInflow ? payment.Amount : -payment.Amount;
        var txId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_transactions(id,account_id,day,kind,amount,category,reference,invoice_payment_id,created_by)
            VALUES({txId},{linkedAccountId},{payment.Day},'invoice_payment',{signedAmount},{category},{payment.Reference},{payment.Id},{http.User.StaffName()})
            """, ct);
        audit.Record("accounting.payment_recorded", opening ? "PartnerOpening" : "AccountingDocument", id.ToString(), payment);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(payment.Id);
    }

    private static async Task<IResult> DeletePayment(Guid id, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var target = await db.Database.SqlQuery<PaymentTarget>($"""
            SELECT id,document_id,opening_id,day,amount,method,account_title,reference,account_id
            FROM accounting.invoice_payments WHERE id={id}
            """).SingleOrDefaultAsync(ct);
        if (target is null) return Results.NotFound();
        if (target.Reference is { Length: >= 12 } posDebtRef && posDebtRef.StartsWith("PAY-", StringComparison.Ordinal))
        {
            var repaymentNumber = posDebtRef.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            var isFiscalizedDebtRepayment = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM accounting.pos_debt_repayments
                WHERE number = {repaymentNumber} AND fiscal_receipt IS NOT NULL
                LIMIT 1
                """).AnyAsync(ct);
            if (isFiscalizedDebtRepayment)
                return Conflict("Цей платіж погашення боргу фіскалізовано через ПРРО Checkbox і не може бути видалений.");
        }
        if (target.DocumentId is Guid docId)
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM accounting.documents WHERE id={docId} FOR UPDATE", ct);
        else if (target.OpeningId is Guid openId)
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM accounting.partner_openings WHERE id={openId} FOR UPDATE", ct);
        var deleted = await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.invoice_payments WHERE id={id}", ct);
        if (deleted == 0) return Results.NotFound();
        audit.Record("accounting.payment_deleted",
            target.OpeningId.HasValue ? "PartnerOpening" : "AccountingDocument",
            (target.OpeningId ?? target.DocumentId)?.ToString() ?? id.ToString(),
            target);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static (Dictionary<Guid, Guid> StockOrgs, Dictionary<Guid, decimal> UnlinkedDeductions) ParsePosReversalMetadata(string? posJson)
    {
        var stockOrgs = new Dictionary<Guid, Guid>();
        var unlinked = new Dictionary<Guid, decimal>();
        if (string.IsNullOrWhiteSpace(posJson)) return (stockOrgs, unlinked);
        using var doc = JsonDocument.Parse(posJson);
        var root = doc.RootElement;
        if (root.TryGetProperty("stockOrgs", out var soEl) && soEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in soEl.EnumerateObject())
            {
                if (Guid.TryParse(prop.Name, out var pid) && prop.Value.ValueKind == JsonValueKind.String && Guid.TryParse(prop.Value.GetString(), out var oid))
                    stockOrgs[pid] = oid;
            }
        }
        if (root.TryGetProperty("unlinkedDeductions", out var unEl) && unEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in unEl.EnumerateObject())
            {
                if (Guid.TryParse(prop.Name, out var pid) && prop.Value.TryGetDecimal(out var qty) && qty > 0)
                    unlinked[pid] = qty;
            }
        }
        return (stockOrgs, unlinked);
    }

    internal static bool TryParseDropshipSupplierDecrements(string? dropshipJson, out Dictionary<Guid, decimal> decrements)
    {
        decrements = new Dictionary<Guid, decimal>();
        if (string.IsNullOrWhiteSpace(dropshipJson)) return false;
        using var doc = JsonDocument.Parse(dropshipJson);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("supplierStockDecrements", out var mapEl) ||
            mapEl.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var prop in mapEl.EnumerateObject())
        {
            if (Guid.TryParse(prop.Name, out var pid) && prop.Value.TryGetDecimal(out var qty) && qty > 0m)
            {
                decrements[pid] = qty;
            }
        }
        return true;
    }

    private static IResult Conflict(string detail) => Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);
}
