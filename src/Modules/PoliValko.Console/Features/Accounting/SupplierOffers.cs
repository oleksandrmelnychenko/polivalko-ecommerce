using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Console.Features.Accounting;

public sealed record SupplierOfferRow(
    Guid Id,
    Guid PartnerId,
    string PartnerTitle,
    Guid ProductId,
    string ProductName,
    string Sku,
    string? Barcode,
    string? Unit,
    decimal? RetailPrice,
    decimal OurStock,
    string? SupplierSku,
    string? SupplierName,
    decimal PurchasePrice,
    decimal StockQuantity,
    int? LeadTimeDays,
    string? Note,
    DateTimeOffset UpdatedAt,
    bool IsDisabled = false,
    bool IsStale = false);

public sealed record SupplierOffersListDto(
    Guid PartnerId,
    string PartnerTitle,
    int TotalCount,
    int InStockCount,
    DateTimeOffset? LastUpdatedAt,
    List<SupplierOfferRow> Items);

public sealed record SupplierShopSettingsDto(
    Guid PartnerId,
    string PartnerTitle,
    bool ShopEnabled,
    decimal MinStockQuantity,
    int? FreshnessDays,
    int? DefaultLeadTimeDays,
    int ActiveOffersCount,
    int StaleOffersCount,
    DateTimeOffset? LastOfferUpdatedAt,
    DateTimeOffset? UpdatedAt);

public sealed record SaveSupplierShopSettingsRequest(
    bool ShopEnabled,
    decimal MinStockQuantity = 1m,
    int? FreshnessDays = null,
    int? DefaultLeadTimeDays = null);

public sealed record TouchSupplierOffersResult(
    int TouchedCount,
    DateTimeOffset UpdatedAt);

public sealed record UpsertSupplierOfferRequest(
    Guid ProductId,
    decimal PurchasePrice,
    decimal StockQuantity,
    string? SupplierSku = null,
    string? SupplierName = null,
    int? LeadTimeDays = null,
    string? Note = null,
    bool? IsDisabled = null);

public sealed record SupplierOfferImportMatchedPreview(
    int RowNumber,
    string MatchedBy,
    Guid ProductId,
    string ProductName,
    string Sku,
    string? SupplierSku,
    decimal PurchasePrice,
    decimal StockQuantity,
    bool IsNew);

public sealed record SupplierOfferImportUnmatchedPreview(
    int RowNumber,
    string? Code,
    string? Barcode,
    string? Name,
    string Reason);

public sealed record SupplierOfferImportResult(
    bool DryRun,
    int TotalRows,
    int MatchedCount,
    int UnmatchedCount,
    int CreatedCount,
    int UpdatedCount,
    int ZeroedCount,
    List<SupplierOfferImportMatchedPreview> MatchedPreview,
    List<SupplierOfferImportUnmatchedPreview> UnmatchedPreview);

public sealed record ProductSupplierOfferBrief(
    Guid OfferId,
    Guid PartnerId,
    string PartnerTitle,
    string? SupplierSku,
    decimal PurchasePrice,
    decimal StockQuantity,
    int? LeadTimeDays,
    DateTimeOffset UpdatedAt,
    bool ShopEnabled = false,
    bool IsStale = false,
    bool IsDisabled = false,
    decimal MinStockQuantity = 1m,
    int? DefaultLeadTimeDays = null);

public sealed record ProductSupplierStockDto(
    Guid ProductId,
    decimal TotalSupplierStock,
    List<ProductSupplierOfferBrief> Offers);

internal static class SupplierOffers
{
    private const long MaxImportFileBytes = 10 * 1024 * 1024;
    private const long MaxImportUncompressedBytes = 25 * 1024 * 1024;
    private const int MaxImportRows = 20_000;
    private const int MaxXlsxColumns = 256;
    private const int MaxXlsxSharedStrings = 200_000;
    private static readonly string[] StorefrontInvalidationTags =
    [
        StorefrontTags.Catalog,
        StorefrontTags.Products,
        StorefrontTags.Collections,
        StorefrontTags.Stock,
    ];

    internal static void Map(RouteGroupBuilder group, RouteGroupBuilder trade)
    {
        group.MapGet("/partners/{partnerId:guid}/shop-settings", GetPartnerShopSettings)
            .WithName("ConsoleGetSupplierShopSettings")
            .Produces<SupplierShopSettingsDto>();

        group.MapPut("/partners/{partnerId:guid}/shop-settings", SavePartnerShopSettings)
            .RequirePermission(PermissionKeys.AccountingEdit)
            .WithName("ConsoleSaveSupplierShopSettings")
            .Produces<SupplierShopSettingsDto>();

        group.MapPost("/partners/{partnerId:guid}/offers/touch", TouchPartnerOffers)
            .RequirePermission(PermissionKeys.AccountingEdit)
            .WithName("ConsoleTouchSupplierOffers")
            .Produces<TouchSupplierOffersResult>();

        group.MapGet("/partners/{partnerId:guid}/offers", ListPartnerOffers)
            .WithName("ConsoleListSupplierOffers")
            .Produces<SupplierOffersListDto>();

        group.MapPut("/partners/{partnerId:guid}/offers", UpsertPartnerOffer)
            .RequirePermission(PermissionKeys.AccountingEdit)
            .WithName("ConsoleUpsertSupplierOffer")
            .Produces<SupplierOfferRow>();

        group.MapDelete("/partners/{partnerId:guid}/offers/{offerId:guid}", DeletePartnerOffer)
            .RequirePermission(PermissionKeys.AccountingEdit)
            .WithName("ConsoleDeleteSupplierOffer");

        group.MapPost("/partners/{partnerId:guid}/offers/import-file", ImportPartnerOffersFile)
            .RequirePermission(PermissionKeys.AccountingEdit)
            .DisableAntiforgery()
            .WithName("ConsoleImportSupplierOffersFile")
            .Produces<SupplierOfferImportResult>();

        trade.MapGet("/products/supplier-stock", GetProductsSupplierStock)
            .WithName("ConsoleGetProductsSupplierStock")
            .Produces<List<ProductSupplierStockDto>>();
    }

    private sealed record PartnerInfo(Guid Id, string Title, Guid? MergedInto);
    private sealed record ShopSettingsRow(
        bool ShopEnabled,
        decimal MinStockQuantity,
        int? FreshnessDays,
        int? DefaultLeadTimeDays,
        DateTimeOffset UpdatedAt);
    private sealed record ShopOfferFreshnessStats(
        int ActiveOffersCount,
        int StaleOffersCount,
        DateTimeOffset? LastOfferUpdatedAt);

    private static Task<PartnerInfo?> LoadPartnerAsync(PoliValkoDbContext db, Guid partnerId, CancellationToken ct) =>
        db.Database.SqlQuery<PartnerInfo>($"""
            SELECT id, title, merged_into FROM accounting.partners WHERE id = {partnerId}
            """).SingleOrDefaultAsync(ct);

    private static async Task<SupplierShopSettingsDto> LoadShopSettingsDtoAsync(
        PoliValkoDbContext db,
        Guid partnerId,
        string partnerTitle,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var saved = await db.Database.SqlQuery<ShopSettingsRow>($"""
            SELECT shop_enabled, min_stock_quantity, freshness_days, default_lead_time_days, updated_at
            FROM accounting.supplier_shop_settings
            WHERE partner_id = {partnerId}
            """).SingleOrDefaultAsync(ct);

        var freshnessDays = saved?.FreshnessDays;
        var stats = await db.Database.SqlQuery<ShopOfferFreshnessStats>($"""
            SELECT count(*) FILTER (WHERE NOT o.is_disabled AND o.stock_quantity > 0)::int AS active_offers_count,
                   count(*) FILTER (
                       WHERE NOT o.is_disabled
                         AND o.stock_quantity > 0
                         AND {freshnessDays}::int IS NOT NULL
                         AND o.updated_at < {now} - make_interval(days => {freshnessDays}::int)
                   )::int AS stale_offers_count,
                   max(o.updated_at) AS last_offer_updated_at
            FROM accounting.supplier_offers o
            JOIN catalog.products p ON p.id = o.product_id
            WHERE o.partner_id = {partnerId} AND NOT p.is_archived
            """).SingleAsync(ct);

        return new SupplierShopSettingsDto(
            partnerId,
            partnerTitle,
            saved?.ShopEnabled ?? false,
            saved?.MinStockQuantity ?? 1m,
            saved?.FreshnessDays,
            saved?.DefaultLeadTimeDays,
            stats.ActiveOffersCount,
            stats.StaleOffersCount,
            stats.LastOfferUpdatedAt,
            saved?.UpdatedAt);
    }

    private static async Task<IResult> GetPartnerShopSettings(
        Guid partnerId,
        PoliValkoDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var partner = await LoadPartnerAsync(db, partnerId, ct);
        if (partner is null) return Results.NotFound();
        var effectiveId = partner.MergedInto ?? partner.Id;
        var effectiveTitle = partner.MergedInto is null
            ? partner.Title
            : (await LoadPartnerAsync(db, effectiveId, ct))?.Title ?? partner.Title;
        return Results.Ok(await LoadShopSettingsDtoAsync(db, effectiveId, effectiveTitle, time.GetUtcNow(), ct));
    }

    private static async Task<IResult> SavePartnerShopSettings(
        Guid partnerId,
        SaveSupplierShopSettingsRequest input,
        PoliValkoDbContext db,
        IOutbox outbox,
        IAuditLog audit,
        IStorefrontCache storefront,
        TimeProvider time,
        CancellationToken ct)
    {
        if (input.MinStockQuantity is < 0 or > 1_000_000_000 || decimal.Round(input.MinStockQuantity, 3) != input.MinStockQuantity)
            return Invalid("Мінімальний буфер залишку має бути від 0 до тисячних.");
        if (input.FreshnessDays is < 0 or > 3650)
            return Invalid("Термін свіжості прайсу має бути від 1 до 3650 днів (або порожнім).");
        if (input.DefaultLeadTimeDays is < 0 or > 365)
            return Invalid("Термін поставки має бути від 1 до 365 днів (або порожнім).");

        var freshnessDays = input.FreshnessDays is > 0 ? input.FreshnessDays : null;
        var defaultLeadTimeDays = input.DefaultLeadTimeDays is > 0 ? input.DefaultLeadTimeDays : null;

        var partner = await LoadPartnerAsync(db, partnerId, ct);
        if (partner is null) return Results.NotFound();
        if (partner.MergedInto is not null)
            return Results.Problem(detail: "Контрагента об’єднано з іншою карткою. Відкрийте основну картку.", statusCode: 409);

        var now = time.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.supplier_shop_settings(
                partner_id, shop_enabled, min_stock_quantity, freshness_days, default_lead_time_days, updated_at)
            VALUES (
                {partner.Id}, {input.ShopEnabled}, {input.MinStockQuantity}, {freshnessDays}, {defaultLeadTimeDays}, {now})
            ON CONFLICT (partner_id) DO UPDATE SET
                shop_enabled = EXCLUDED.shop_enabled,
                min_stock_quantity = EXCLUDED.min_stock_quantity,
                freshness_days = EXCLUDED.freshness_days,
                default_lead_time_days = EXCLUDED.default_lead_time_days,
                updated_at = EXCLUDED.updated_at
            """, ct);

        outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });
        audit.Record("accounting.supplier_shop_settings_updated", "Partner", partner.Id.ToString(), new
        {
            input.ShopEnabled,
            input.MinStockQuantity,
            freshnessDays,
            defaultLeadTimeDays,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await storefront.InvalidateAsync(StorefrontInvalidationTags, ct);
        return Results.Ok(await LoadShopSettingsDtoAsync(db, partner.Id, partner.Title, now, ct));
    }

    private static async Task<IResult> TouchPartnerOffers(
        Guid partnerId,
        PoliValkoDbContext db,
        IOutbox outbox,
        IAuditLog audit,
        IStorefrontCache storefront,
        TimeProvider time,
        CancellationToken ct)
    {
        var partner = await LoadPartnerAsync(db, partnerId, ct);
        if (partner is null) return Results.NotFound();
        if (partner.MergedInto is not null)
            return Results.Problem(detail: "Контрагента об’єднано з іншою карткою. Відкрийте основну картку.", statusCode: 409);

        var now = time.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var touched = await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.supplier_offers
            SET updated_at = {now}
            WHERE partner_id = {partner.Id} AND NOT is_disabled
            """, ct);

        if (touched > 0)
        {
            outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });
        }

        audit.Record("accounting.supplier_offers_touched", "Partner", partner.Id.ToString(), new
        {
            touchedCount = touched,
            updatedAt = now,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        if (touched > 0)
        {
            await storefront.InvalidateAsync(StorefrontInvalidationTags, ct);
        }

        return Results.Ok(new TouchSupplierOffersResult(touched, now));
    }

    private sealed record SupplierOfferScoredRow(
        Guid Id,
        Guid PartnerId,
        string PartnerTitle,
        Guid ProductId,
        string ProductName,
        string Sku,
        string? Barcode,
        string? Unit,
        decimal? RetailPrice,
        decimal OurStock,
        string? SupplierSku,
        string? SupplierName,
        decimal PurchasePrice,
        decimal StockQuantity,
        int? LeadTimeDays,
        string? Note,
        DateTimeOffset UpdatedAt,
        bool IsDisabled,
        bool IsStale,
        int SearchRank,
        float FuzzyScore)
    {
        public SupplierOfferRow ToDto() => new(
            Id, PartnerId, PartnerTitle, ProductId, ProductName, Sku, Barcode, Unit, RetailPrice, OurStock,
            SupplierSku, SupplierName, PurchasePrice, StockQuantity, LeadTimeDays, Note, UpdatedAt, IsDisabled, IsStale);
    }

    private static async Task<IResult> ListPartnerOffers(
        Guid partnerId,
        PoliValkoDbContext db,
        TimeProvider time,
        string? q = null,
        bool inStockOnly = false,
        int? page = null,
        int? pageSize = null,
        string? sort = null,
        CancellationToken ct = default)
    {
        sort = AccountingSearch.NullIfBlank(sort)?.ToLowerInvariant();
        if (sort == "default") sort = null;
        if (q is { Length: > 160 }) return Invalid("Занадто довгий пошуковий запит.");
        if (page is < 1 or > 1_000_000) return Invalid("Некоректний номер сторінки.");
        if (sort is not (null or "name_asc" or "name_desc" or "sku_asc" or "sku_desc" or "price_asc" or "price_desc" or "stock_desc" or "stock_asc" or "our_stock_desc" or "updated_desc" or "relevance"))
            return Invalid("Невідоме сортування.");

        var now = time.GetUtcNow();
        var barcodeAttrNames = SearchBarcodeParser.BarcodeAttributeNames;
        var unitAttrNames = AccountingSearch.UnitAttributeNames;
        var search = AccountingSearch.Build(q, enableBarcodeParsing: true);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var partner = await LoadPartnerAsync(db, partnerId, ct);
        if (partner is null) return Results.NotFound();
        var effectivePartnerId = partner.MergedInto ?? partner.Id;
        var effectivePartnerTitle = partner.MergedInto is null
            ? partner.Title
            : (await LoadPartnerAsync(db, effectivePartnerId, ct))?.Title ?? partner.Title;

        IQueryable<SupplierOfferScoredRow> rows;
        if (!search.HasQuery)
        {
            rows = db.Database.SqlQuery<SupplierOfferScoredRow>($"""
                WITH our_wh_stock AS (
                    SELECT w.product_id, sum(w.quantity) AS total_qty
                    FROM accounting.warehouse_stock w
                    WHERE w.product_id IN (
                        SELECT o2.product_id FROM accounting.supplier_offers o2 WHERE o2.partner_id = {effectivePartnerId}
                    )
                    GROUP BY w.product_id
                )
                SELECT o.id,
                       o.partner_id,
                       pt.title AS partner_title,
                       o.product_id,
                       coalesce(nullif(p.display_name, ''), p.name) AS product_name,
                       p.sku,
                       (SELECT nullif(btrim(a.value), '')
                        FROM catalog.product_attributes a
                        WHERE a.product_id = p.id
                          AND lower(btrim(a.name)) = ANY({barcodeAttrNames})
                        ORDER BY a.sort_order, a.id
                        LIMIT 1) AS barcode,
                       (SELECT nullif(btrim(a.value), '')
                        FROM catalog.product_attributes a
                        WHERE a.product_id = p.id
                          AND lower(btrim(a.name)) = ANY({unitAttrNames})
                        ORDER BY a.sort_order, a.id
                        LIMIT 1) AS unit,
                       pp.amount AS retail_price,
                       coalesce(wh.total_qty, coalesce(ps.quantity, 0)) AS our_stock,
                       o.supplier_sku,
                       o.supplier_name,
                       o.purchase_price,
                       o.stock_quantity,
                       o.lead_time_days,
                       o.note,
                       o.updated_at,
                       o.is_disabled,
                       (ss.freshness_days IS NOT NULL AND o.updated_at < {now} - make_interval(days => ss.freshness_days)) AS is_stale,
                       0::int AS search_rank,
                       0::real AS fuzzy_score
                FROM accounting.supplier_offers o
                JOIN accounting.partners pt ON pt.id = o.partner_id
                LEFT JOIN accounting.supplier_shop_settings ss ON ss.partner_id = o.partner_id
                JOIN catalog.products p ON p.id = o.product_id
                LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                LEFT JOIN our_wh_stock wh ON wh.product_id = p.id
                WHERE o.partner_id = {effectivePartnerId}
                  AND NOT p.is_archived
                  AND ({!inStockOnly} OR (o.stock_quantity > 0 AND NOT o.is_disabled))
                """);
        }
        else
        {
            var lower = search.Lower;
            var layoutAlt = search.LayoutAlt;
            var compactCode = search.CompactCode;
            var altCompactCode = search.AltCompactCode;
            var homoglyphCompact = search.HomoglyphCompactCode;
            var barcodeCandidates = search.BarcodeCandidates;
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

            rows = db.Database.SqlQuery<SupplierOfferScoredRow>($"""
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
                    SELECT o.id,
                           o.partner_id,
                           pt.title AS partner_title,
                           o.product_id,
                           coalesce(nullif(p.display_name, ''), p.name) AS product_name,
                           p.sku,
                           pp.amount AS retail_price,
                           coalesce(ps.quantity, 0) AS fallback_stock,
                           o.supplier_sku,
                           o.supplier_name,
                           o.purchase_price,
                           o.stock_quantity,
                           o.lead_time_days,
                           o.note,
                           o.updated_at,
                           o.is_disabled,
                           (ss.freshness_days IS NOT NULL AND o.updated_at < {now} - make_interval(days => ss.freshness_days)) AS is_stale,
                           translate(lower(coalesce(nullif(p.display_name, ''), p.name)), {normFrom}, {normTo}) AS name_norm,
                           lower(btrim(p.sku)) AS sku_lower,
                           lower(coalesce(nullif(p.source_code, ''), CASE WHEN p.navkolo_id LIKE 'dntrade-code:%' THEN substr(p.navkolo_id, 14) END, '')) AS internal_code,
                           regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                           regexp_replace(lower(coalesce(o.supplier_sku, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sup_sku_compact,
                           EXISTS (
                               SELECT 1 FROM catalog.product_attributes a
                               WHERE a.product_id = p.id
                                 AND lower(btrim(a.name)) = ANY({barcodeAttrNames})
                                 AND (
                                     replace(lower(btrim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                     OR (length(replace(btrim(a.value), ' ', '')) = 15
                                         AND left(replace(lower(btrim(a.value)), ' ', ''), 13) = ANY({barcodeCandidates}))
                                     OR (length(replace(btrim(a.value), ' ', '')) = 15
                                         AND length(btrim(p.sku)) BETWEEN 3 AND 6
                                         AND left(replace(lower(btrim(a.value)), ' ', ''), length(btrim(p.sku))) = lower(btrim(p.sku))
                                         AND EXISTS (
                                             SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                             WHERE length(bc) >= 12
                                               AND substr(replace(lower(btrim(a.value)), ' ', ''), length(btrim(p.sku)) + 1) = left(bc, 15 - length(btrim(p.sku)))
                                         ))
                                 )
                           ) AS exact_barcode,
                           (
                               lower(trim(p.sku)) = {lower}
                               OR lower(trim(p.sku)) = ANY({barcodeCandidates})
                               OR lower(trim(coalesce(p.source_code, ''))) = {lower}
                               OR lower(trim(p.navkolo_id)) = {lower}
                               OR lower(trim(p.navkolo_id)) = 'dntrade-code:' || {lower}
                               OR lower(trim(coalesce(o.supplier_sku, ''))) = {lower}
                               OR (nullif(trim(o.supplier_sku), '') IS NOT NULL AND replace(lower(trim(o.supplier_sku)), ' ', '') = ANY({barcodeCandidates}))
                               OR ({compactCode} <> '' AND (regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode}
                                   OR regexp_replace(lower(coalesce(o.supplier_sku, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode}))
                               OR ({altCompactCode} <> '' AND (regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode}
                                   OR regexp_replace(lower(coalesce(o.supplier_sku, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode}))
                               OR ({homoglyphCompact} <> '' AND (translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact}
                                   OR translate(regexp_replace(lower(coalesce(o.supplier_sku, '')), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact}))
                               OR EXISTS (
                                   SELECT 1 FROM catalog.product_attributes a
                                   WHERE a.product_id = p.id
                                     AND lower(trim(a.name)) = ANY({codeAttrNames})
                                     AND (lower(btrim(a.name)) <> 'артикул dntrade' OR p.sku = p.source_code OR p.navkolo_id = 'dntrade-code:' || p.sku)
                                     AND (
                                         replace(lower(trim(a.value)), ' ', '') = ANY({barcodeCandidates})
                                         OR ({compactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                                         OR ({altCompactCode} <> '' AND regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                                         OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(a.value), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                                     )
                               )
                           ) AS exact_code,
                           translate(lower(concat_ws(' ',
                               p.name,
                               coalesce(p.display_name, ''),
                               p.sku,
                               coalesce(p.brand, ''),
                               coalesce(cp.path_text, cat.name, ''),
                               coalesce(o.supplier_sku, ''),
                               coalesce(o.supplier_name, '')
                           )), {normFrom}, {normTo}) AS primary_text,
                           translate(lower(concat_ws(' ',
                               p.name,
                               coalesce(p.display_name, ''),
                               p.sku,
                               coalesce(p.brand, ''),
                               p.source_code,
                               p.navkolo_id,
                               p.slug,
                               coalesce(p.variant_group, ''),
                               coalesce(p.variant_label, ''),
                               coalesce(cp.path_text, cat.name, ''),
                               coalesce(o.supplier_sku, ''),
                               coalesce(o.supplier_name, ''),
                               coalesce(o.note, ''),
                               coalesce((SELECT string_agg(a.name || ' ' || a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = p.id), '')
                           )), {normFrom}, {normTo}) AS full_text
                    FROM accounting.supplier_offers o
                    JOIN accounting.partners pt ON pt.id = o.partner_id
                    LEFT JOIN accounting.supplier_shop_settings ss ON ss.partner_id = o.partner_id
                    JOIN catalog.products p ON p.id = o.product_id
                    LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                    LEFT JOIN cat_path cp ON cp.id = p.category_id
                    LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                    LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                    WHERE o.partner_id = {effectivePartnerId}
                      AND NOT p.is_archived
                      AND ({!inStockOnly} OR (o.stock_quantity > 0 AND NOT o.is_disabled))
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
                               ({compactCode} <> '' AND length({compactCode}) >= 2 AND (strpos(pr.sku_compact, {compactCode}) > 0 OR strpos(pr.sup_sku_compact, {compactCode}) > 0))
                               OR (length({lower}) >= 2 AND strpos(pr.internal_code, {lower}) = 1)
                               OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND (strpos(pr.sku_compact, {altCompactCode}) > 0 OR strpos(pr.sup_sku_compact, {altCompactCode}) > 0))
                               OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND (strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0 OR strpos(translate(pr.sup_sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0))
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
                           ) AS code_partial_match,
                           CASE WHEN pr.exact_barcode OR pr.exact_code THEN 0::real
                           ELSE GREATEST(
                               CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.primary_text) ELSE 0::real END,
                               CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.primary_text) ELSE 0::real END
                           ) END AS fuzzy_score
                    FROM prepared pr
                )
                SELECT s.id, s.partner_id, s.partner_title, s.product_id, s.product_name, s.sku,
                       (SELECT nullif(btrim(a.value), '')
                        FROM catalog.product_attributes a
                        WHERE a.product_id = s.product_id
                          AND lower(btrim(a.name)) = ANY({barcodeAttrNames})
                        ORDER BY a.sort_order, a.id
                        LIMIT 1) AS barcode,
                       (SELECT nullif(btrim(a.value), '')
                        FROM catalog.product_attributes a
                        WHERE a.product_id = s.product_id
                          AND lower(btrim(a.name)) = ANY({unitAttrNames})
                        ORDER BY a.sort_order, a.id
                        LIMIT 1) AS unit,
                       s.retail_price,
                       coalesce((SELECT sum(w.quantity) FROM accounting.warehouse_stock w WHERE w.product_id = s.product_id),
                                s.fallback_stock) AS our_stock,
                       s.supplier_sku, s.supplier_name, s.purchase_price, s.stock_quantity,
                       s.lead_time_days, s.note, s.updated_at, s.is_disabled, s.is_stale,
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

        var effectiveSort = sort ?? (search.HasQuery ? "relevance" : null);
        IOrderedQueryable<SupplierOfferScoredRow> ordered = effectiveSort switch
        {
            "name_asc" => rows.OrderBy(x => x.ProductName).ThenBy(x => x.Id),
            "name_desc" => rows.OrderByDescending(x => x.ProductName).ThenByDescending(x => x.Id),
            "sku_asc" => rows.OrderBy(x => x.Sku).ThenBy(x => x.ProductName).ThenBy(x => x.Id),
            "sku_desc" => rows.OrderByDescending(x => x.Sku).ThenBy(x => x.ProductName).ThenByDescending(x => x.Id),
            "price_asc" => rows.OrderBy(x => x.PurchasePrice).ThenBy(x => x.ProductName).ThenBy(x => x.Id),
            "price_desc" => rows.OrderByDescending(x => x.PurchasePrice).ThenBy(x => x.ProductName).ThenByDescending(x => x.Id),
            "stock_desc" => rows.OrderByDescending(x => x.StockQuantity).ThenBy(x => x.IsDisabled).ThenBy(x => x.ProductName).ThenBy(x => x.Id),
            "stock_asc" => rows.OrderBy(x => x.StockQuantity).ThenBy(x => x.IsDisabled).ThenBy(x => x.ProductName).ThenBy(x => x.Id),
            "our_stock_desc" => rows.OrderByDescending(x => x.OurStock).ThenBy(x => x.ProductName).ThenBy(x => x.Id),
            "updated_desc" => rows.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.ProductName).ThenByDescending(x => x.Id),
            "relevance" => rows.OrderByDescending(x => x.SearchRank).ThenByDescending(x => x.FuzzyScore).ThenBy(x => x.IsDisabled).ThenByDescending(x => x.StockQuantity > 0).ThenBy(x => x.ProductName).ThenBy(x => x.Id),
            _ => rows.OrderBy(x => x.IsDisabled).ThenByDescending(x => x.StockQuantity > 0).ThenBy(x => x.ProductName).ThenBy(x => x.Id),
        };

        List<SupplierOfferRow> items;
        if (page.HasValue || pageSize.HasValue)
        {
            var effectivePage = page ?? 1;
            var effectivePageSize = AccountingSearch.ClampPageSize(pageSize);
            items = (await ordered.Skip((effectivePage - 1) * effectivePageSize).Take(effectivePageSize).ToListAsync(ct))
                .Select(r => r.ToDto())
                .ToList();
        }
        else
        {
            items = (await ordered.ToListAsync(ct)).Select(r => r.ToDto()).ToList();
        }

        var stats = await db.Database.SqlQuery<PartnerOfferStats>($"""
            SELECT count(*)::int AS total_count,
                   count(*) FILTER (WHERE o.stock_quantity > 0 AND NOT o.is_disabled)::int AS in_stock_count,
                   max(o.updated_at) AS last_updated_at
            FROM accounting.supplier_offers o
            JOIN catalog.products p ON p.id = o.product_id
            WHERE o.partner_id = {effectivePartnerId} AND NOT p.is_archived
            """).SingleAsync(ct);

        await tx.CommitAsync(ct);

        return Results.Ok(new SupplierOffersListDto(
            effectivePartnerId,
            effectivePartnerTitle,
            stats.TotalCount,
            stats.InStockCount,
            stats.LastUpdatedAt,
            items));
    }

    private sealed record PartnerOfferStats(int TotalCount, int InStockCount, DateTimeOffset? LastUpdatedAt);

    private static async Task<IResult> UpsertPartnerOffer(
        Guid partnerId,
        UpsertSupplierOfferRequest input,
        PoliValkoDbContext db,
        IOutbox outbox,
        IAuditLog audit,
        IStorefrontCache storefront,
        TimeProvider time,
        CancellationToken ct)
    {
        if (input.ProductId == Guid.Empty) return Invalid("Оберіть товар із каталогу.");
        if (input.PurchasePrice is < 0 or > 100_000_000 || decimal.Round(input.PurchasePrice, 2) != input.PurchasePrice)
            return Invalid("Закупівельна ціна має бути від 0 до копійки.");
        if (input.StockQuantity is < 0 or > 1_000_000_000 || decimal.Round(input.StockQuantity, 3) != input.StockQuantity)
            return Invalid("Залишок постачальника має бути від 0 до тисячних.");
        if (input.LeadTimeDays is < 0 or > 365)
            return Invalid("Термін поставки має бути від 0 до 365 днів.");
        var supplierSku = NormalizeOptional(input.SupplierSku, 120);
        var supplierName = NormalizeOptional(input.SupplierName, 300);
        var note = NormalizeOptional(input.Note, 500);
        var leadTimeDays = input.LeadTimeDays is > 0 ? input.LeadTimeDays : null;

        var partner = await LoadPartnerAsync(db, partnerId, ct);
        if (partner is null) return Results.NotFound();
        if (partner.MergedInto is not null) return Results.Problem(detail: "Контрагента об’єднано з іншою карткою. Відкрийте основну картку.", statusCode: 409);

        var productOk = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM catalog.products WHERE id = {input.ProductId} AND NOT is_archived
            """).AnyAsync(ct);
        if (!productOk) return Invalid("Товар не знайдено або він в архіві.");

        var now = time.GetUtcNow();
        var newId = Guid.CreateVersion7();
        var insertDisabled = input.IsDisabled ?? false;
        var refreshTimestampOnUnchanged = input.IsDisabled is null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.supplier_offers(
                id, partner_id, product_id, supplier_sku, supplier_name,
                purchase_price, stock_quantity, lead_time_days, note, is_disabled, updated_at)
            VALUES (
                {newId}, {partner.Id}, {input.ProductId}, {supplierSku}, {supplierName},
                {input.PurchasePrice}, {input.StockQuantity}, {leadTimeDays}, {note}, {insertDisabled}, {now})
            ON CONFLICT (partner_id, product_id) DO UPDATE SET
                supplier_sku = coalesce(EXCLUDED.supplier_sku, accounting.supplier_offers.supplier_sku),
                supplier_name = coalesce(EXCLUDED.supplier_name, accounting.supplier_offers.supplier_name),
                purchase_price = EXCLUDED.purchase_price,
                stock_quantity = EXCLUDED.stock_quantity,
                lead_time_days = EXCLUDED.lead_time_days,
                note = EXCLUDED.note,
                is_disabled = coalesce({input.IsDisabled}::boolean, accounting.supplier_offers.is_disabled),
                updated_at = CASE
                    WHEN {refreshTimestampOnUnchanged}
                      OR accounting.supplier_offers.purchase_price IS DISTINCT FROM EXCLUDED.purchase_price
                      OR accounting.supplier_offers.stock_quantity IS DISTINCT FROM EXCLUDED.stock_quantity
                      OR accounting.supplier_offers.lead_time_days IS DISTINCT FROM EXCLUDED.lead_time_days
                      OR accounting.supplier_offers.note IS DISTINCT FROM EXCLUDED.note
                      OR (EXCLUDED.supplier_sku IS NOT NULL AND accounting.supplier_offers.supplier_sku IS DISTINCT FROM EXCLUDED.supplier_sku)
                    THEN {now}
                    ELSE accounting.supplier_offers.updated_at
                END
            """, ct);

        var savedId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value"
            FROM accounting.supplier_offers
            WHERE partner_id = {partner.Id} AND product_id = {input.ProductId}
            """).SingleAsync(ct);

        outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });
        audit.Record("accounting.supplier_offer_upserted", "SupplierOffer", savedId.ToString(), new
        {
            partnerId = partner.Id,
            input.ProductId,
            input.PurchasePrice,
            input.StockQuantity,
            supplierSku,
            leadTimeDays,
            input.IsDisabled,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await storefront.InvalidateAsync(StorefrontInvalidationTags, ct);

        var barcodeAttrNames = SearchBarcodeParser.BarcodeAttributeNames;
        var unitAttrNames = AccountingSearch.UnitAttributeNames;
        var row = await db.Database.SqlQuery<SupplierOfferRow>($"""
            SELECT o.id,
                   o.partner_id,
                   pt.title AS partner_title,
                   o.product_id,
                   coalesce(nullif(p.display_name, ''), p.name) AS product_name,
                   p.sku,
                   (SELECT nullif(trim(a.value), '')
                    FROM catalog.product_attributes a
                    WHERE a.product_id = p.id
                      AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                    ORDER BY a.sort_order, a.id
                    LIMIT 1) AS barcode,
                   (SELECT nullif(trim(a.value), '')
                    FROM catalog.product_attributes a
                    WHERE a.product_id = p.id
                      AND lower(trim(a.name)) = ANY({unitAttrNames})
                    ORDER BY a.sort_order, a.id
                    LIMIT 1) AS unit,
                   pp.amount AS retail_price,
                   coalesce((SELECT sum(w.quantity) FROM accounting.warehouse_stock w WHERE w.product_id = p.id),
                            coalesce(ps.quantity, 0)) AS our_stock,
                   o.supplier_sku,
                   o.supplier_name,
                   o.purchase_price,
                   o.stock_quantity,
                   o.lead_time_days,
                   o.note,
                   o.updated_at,
                   o.is_disabled,
                   (ss.freshness_days IS NOT NULL AND o.updated_at < {now} - make_interval(days => ss.freshness_days)) AS is_stale
            FROM accounting.supplier_offers o
            JOIN accounting.partners pt ON pt.id = o.partner_id
            LEFT JOIN accounting.supplier_shop_settings ss ON ss.partner_id = o.partner_id
            JOIN catalog.products p ON p.id = o.product_id
            LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
            LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
            WHERE o.id = {savedId}
            """).SingleAsync(ct);

        return Results.Ok(row);
    }

    private static async Task<IResult> DeletePartnerOffer(
        Guid partnerId,
        Guid offerId,
        PoliValkoDbContext db,
        IOutbox outbox,
        IAuditLog audit,
        IStorefrontCache storefront,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var deleted = await db.Database.ExecuteSqlAsync($"""
            DELETE FROM accounting.supplier_offers WHERE id = {offerId} AND partner_id = {partnerId}
            """, ct);
        if (deleted == 0) return Results.NotFound();
        outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });
        audit.Record("accounting.supplier_offer_deleted", "SupplierOffer", offerId.ToString(), new { partnerId });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await storefront.InvalidateAsync(StorefrontInvalidationTags, ct);
        return Results.Ok(offerId);
    }

    private sealed record CatalogMatchRow(Guid Id, string Name, string Sku, string? Barcode);
    private sealed record ExistingPartnerOffer(Guid ProductId, string? SupplierSku, decimal StockQuantity);
    private sealed record ParsedImportRow(int RowNumber, string? Code, string? Barcode, string? Name, decimal? Price, decimal? Stock);

    private static async Task<IResult> ImportPartnerOffersFile(
        Guid partnerId,
        HttpRequest request,
        PoliValkoDbContext db,
        IOutbox outbox,
        IAuditLog audit,
        IStorefrontCache storefront,
        bool dryRun = true,
        bool zeroMissing = false,
        int? defaultLeadTimeDays = null,
        CancellationToken ct = default)
    {
        if (defaultLeadTimeDays is < 0 or > 365)
            return Invalid("Термін поставки має бути від 0 до 365 днів.");
        var normalizedLeadTime = defaultLeadTimeDays is > 0 ? defaultLeadTimeDays : null;

        var partner = await LoadPartnerAsync(db, partnerId, ct);
        if (partner is null) return Results.NotFound();
        if (partner.MergedInto is not null)
            return Results.Problem(detail: "Контрагента об’єднано з іншою карткою. Відкрийте основну картку.", statusCode: 409);

        if (!request.HasFormContentType)
            return Invalid("Завантажте файл прайсу (.xlsx, .csv, .tsv або .xml/.yml).");

        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
        if (file is null || file.Length == 0)
            return Invalid("Файл порожній або не обраний.");
        if (file.Length > MaxImportFileBytes)
            return Invalid("Файл занадто великий (максимум 10 МБ).");

        var ext = Path.GetExtension(file.FileName ?? "").ToLowerInvariant();
        if (ext is not (".xlsx" or ".csv" or ".tsv" or ".txt" or ".xml" or ".yml"))
            return Invalid("Підтримуються формати .xlsx, .csv, .tsv, .xml та .yml.");

        List<ParsedImportRow> parsedRows;
        try
        {
            await using var ms = new MemoryStream((int)file.Length);
            await file.CopyToAsync(ms, ct);
            ms.Position = 0;

            parsedRows = ext switch
            {
                ".xlsx" => ParseXlsx(ms),
                ".xml" or ".yml" => ParseXmlYml(ms),
                _ => ParseDelimited(ms),
            };
        }
        catch (System.Xml.XmlException)
        {
            return Invalid("Не вдалося прочитати XML/YML-файл прайсу: файл пошкоджений або має некоректну структуру.");
        }
        catch (InvalidDataException ex)
        {
            return Invalid(ex.Message.StartsWith("У файлі ", StringComparison.Ordinal)
                ? ex.Message
                : "Не вдалося прочитати файл прайсу: файл пошкоджений або має непідтримуваний формат.");
        }
        catch (InvalidOperationException)
        {
            return Invalid("Не вдалося прочитати файл прайсу: перевірте формат і структуру файлу.");
        }

        if (parsedRows.Count == 0)
            return Invalid("У файлі не знайдено рядків із товарами. Перевірте заголовки колонок (Артикул/Штрихкод, Ціна, Залишок).");
        if (parsedRows.Count > MaxImportRows)
            return Invalid($"Занадто багато рядків у файлі (максимум {MaxImportRows}).");

        var barcodeAttrNames = SearchBarcodeParser.BarcodeAttributeNames;
        var catalog = await db.Database.SqlQuery<CatalogMatchRow>($"""
            SELECT p.id,
                   coalesce(nullif(p.display_name, ''), p.name) AS name,
                   p.sku,
                   (SELECT nullif(trim(a.value), '')
                    FROM catalog.product_attributes a
                    WHERE a.product_id = p.id
                      AND lower(trim(a.name)) = ANY({barcodeAttrNames})
                    ORDER BY a.sort_order, a.id
                    LIMIT 1) AS barcode
            FROM catalog.products p
            WHERE NOT p.is_archived
            ORDER BY p.id
            """).ToListAsync(ct);

        var existingOffers = await db.Database.SqlQuery<ExistingPartnerOffer>($"""
            SELECT product_id, supplier_sku, stock_quantity FROM accounting.supplier_offers WHERE partner_id = {partner.Id} ORDER BY product_id
            """).ToListAsync(ct);

        var byProductId = catalog.ToDictionary(c => c.Id);
        var bySupplierSku = new Dictionary<string, CatalogMatchRow>(StringComparer.OrdinalIgnoreCase);
        var existingSet = new HashSet<Guid>();
        var existingPositiveStockSet = new HashSet<Guid>();
        foreach (var ex in existingOffers)
        {
            existingSet.Add(ex.ProductId);
            if (ex.StockQuantity > 0) existingPositiveStockSet.Add(ex.ProductId);
            if (!string.IsNullOrWhiteSpace(ex.SupplierSku) && byProductId.TryGetValue(ex.ProductId, out var prod))
                bySupplierSku.TryAdd(ex.SupplierSku.Trim(), prod);
        }

        var byBarcode = new Dictionary<string, CatalogMatchRow>(StringComparer.OrdinalIgnoreCase);
        var bySku = new Dictionary<string, CatalogMatchRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in catalog)
        {
            if (!string.IsNullOrWhiteSpace(item.Barcode))
                byBarcode.TryAdd(item.Barcode.Trim(), item);
            if (!string.IsNullOrWhiteSpace(item.Sku))
                bySku.TryAdd(item.Sku.Trim(), item);
        }

        // Deduplicate by ProductId (last row in file wins if repeated).
        var matchedByProduct = new Dictionary<Guid, (ParsedImportRow Row, CatalogMatchRow Product, string MatchedBy, decimal Price, decimal Stock)>();
        var unmatched = new List<SupplierOfferImportUnmatchedPreview>();

        foreach (var row in parsedRows)
        {
            CatalogMatchRow? match = null;
            string matchedBy = "";

            if (!string.IsNullOrWhiteSpace(row.Code) && bySupplierSku.TryGetValue(row.Code.Trim(), out var m1))
            {
                match = m1;
                matchedBy = "supplier_sku";
            }
            else if (!string.IsNullOrWhiteSpace(row.Barcode) && byBarcode.TryGetValue(row.Barcode.Trim(), out var m2))
            {
                match = m2;
                matchedBy = "barcode";
            }
            else if (!string.IsNullOrWhiteSpace(row.Code) && byBarcode.TryGetValue(row.Code.Trim(), out var m3))
            {
                match = m3;
                matchedBy = "barcode";
            }
            else if (!string.IsNullOrWhiteSpace(row.Code) && bySku.TryGetValue(row.Code.Trim(), out var m4))
            {
                match = m4;
                matchedBy = "sku";
            }

            if (match is null)
            {
                unmatched.Add(new SupplierOfferImportUnmatchedPreview(row.RowNumber, row.Code, row.Barcode, row.Name, "Не знайдено в каталозі за штрихкодом або артикулом"));
                continue;
            }

            if (row.Price is null && row.Stock is null)
            {
                unmatched.Add(new SupplierOfferImportUnmatchedPreview(row.RowNumber, row.Code, row.Barcode, row.Name, "Немає ні ціни, ні залишку"));
                continue;
            }

            if (row.Price is { } rawPrice && (rawPrice < 0m || rawPrice > 100_000_000m))
            {
                unmatched.Add(new SupplierOfferImportUnmatchedPreview(row.RowNumber, row.Code, row.Barcode, row.Name, "Некоректна ціна (має бути від 0 до 100 000 000)"));
                continue;
            }

            if (row.Stock is { } rawStock && (rawStock < 0m || rawStock > 1_000_000_000m))
            {
                unmatched.Add(new SupplierOfferImportUnmatchedPreview(row.RowNumber, row.Code, row.Barcode, row.Name, "Некоректний залишок (має бути від 0 до 1 000 000 000)"));
                continue;
            }

            var price = row.Price is { } p ? decimal.Round(p, 2, MidpointRounding.AwayFromZero) : 0m;
            var stock = row.Stock is { } s ? decimal.Round(s, 3, MidpointRounding.AwayFromZero) : 0m;
            matchedByProduct[match.Id] = (row, match, matchedBy, price, stock);
        }

        var createdCount = matchedByProduct.Keys.Count(id => !existingSet.Contains(id));
        var updatedCount = matchedByProduct.Count - createdCount;
        var zeroedCount = zeroMissing ? existingPositiveStockSet.Count(id => !matchedByProduct.ContainsKey(id)) : 0;

        if (!dryRun && (matchedByProduct.Count > 0 || zeroedCount > 0))
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var bothRows = new List<(Guid ProductId, string? SupplierSku, string? SupplierName, decimal Price, decimal Stock)>(matchedByProduct.Count);
            var priceOnlyRows = new List<(Guid ProductId, string? SupplierSku, string? SupplierName, decimal Price, decimal Stock)>();
            var stockOnlyRows = new List<(Guid ProductId, string? SupplierSku, string? SupplierName, decimal Price, decimal Stock)>();

            foreach (var (productId, entry) in matchedByProduct)
            {
                var supplierSku = NormalizeOptional(entry.Row.Code, 120);
                var supplierName = NormalizeOptional(entry.Row.Name, 300);
                var hasPrice = entry.Row.Price.HasValue;
                var hasStock = entry.Row.Stock.HasValue;
                var item = (productId, supplierSku, supplierName, entry.Price, entry.Stock);
                if (hasPrice && hasStock)
                    bothRows.Add(item);
                else if (hasPrice)
                    priceOnlyRows.Add(item);
                else
                    stockOnlyRows.Add(item);
            }

            const int BatchSize = 500;

            async Task UpsertBatchAsync(
                List<(Guid ProductId, string? SupplierSku, string? SupplierName, decimal Price, decimal Stock)> bucket,
                bool updatePrice,
                bool updateStock)
            {
                for (var offset = 0; offset < bucket.Count; offset += BatchSize)
                {
                    var count = Math.Min(BatchSize, bucket.Count - offset);
                    var ids = new Guid[count];
                    var productIds = new Guid[count];
                    var supplierSkus = new string?[count];
                    var supplierNames = new string?[count];
                    var prices = new decimal[count];
                    var stocks = new decimal[count];
                    for (var i = 0; i < count; i++)
                    {
                        var row = bucket[offset + i];
                        ids[i] = Guid.CreateVersion7();
                        productIds[i] = row.ProductId;
                        supplierSkus[i] = row.SupplierSku;
                        supplierNames[i] = row.SupplierName;
                        prices[i] = row.Price;
                        stocks[i] = row.Stock;
                    }

                    await db.Database.ExecuteSqlAsync($"""
                        INSERT INTO accounting.supplier_offers(id, partner_id, product_id, supplier_sku, supplier_name, purchase_price, stock_quantity, lead_time_days, updated_at)
                        SELECT u.id, {partner.Id}, u.product_id, u.supplier_sku, u.supplier_name, u.purchase_price, u.stock_quantity, {normalizedLeadTime}, now()
                        FROM unnest({ids}, {productIds}, {supplierSkus}, {supplierNames}, {prices}, {stocks})
                            AS u(id, product_id, supplier_sku, supplier_name, purchase_price, stock_quantity)
                        ON CONFLICT (partner_id, product_id) DO UPDATE SET
                            supplier_sku = coalesce(EXCLUDED.supplier_sku, accounting.supplier_offers.supplier_sku),
                            supplier_name = coalesce(EXCLUDED.supplier_name, accounting.supplier_offers.supplier_name),
                            purchase_price = CASE WHEN {updatePrice} THEN EXCLUDED.purchase_price ELSE accounting.supplier_offers.purchase_price END,
                            stock_quantity = CASE WHEN {updateStock} THEN EXCLUDED.stock_quantity ELSE accounting.supplier_offers.stock_quantity END,
                            lead_time_days = coalesce({normalizedLeadTime}, accounting.supplier_offers.lead_time_days),
                            updated_at = now()
                        """, ct);
                }
            }

            if (bothRows.Count > 0) await UpsertBatchAsync(bothRows, updatePrice: true, updateStock: true);
            if (priceOnlyRows.Count > 0) await UpsertBatchAsync(priceOnlyRows, updatePrice: true, updateStock: false);
            if (stockOnlyRows.Count > 0) await UpsertBatchAsync(stockOnlyRows, updatePrice: false, updateStock: true);

            if (zeroMissing)
            {
                var matchedIds = matchedByProduct.Keys.ToArray();
                if (matchedIds.Length == 0)
                {
                    await db.Database.ExecuteSqlAsync($"""
                        UPDATE accounting.supplier_offers SET stock_quantity = 0, updated_at = now()
                        WHERE partner_id = {partner.Id} AND stock_quantity > 0
                        """, ct);
                }
                else
                {
                    await db.Database.ExecuteSqlAsync($"""
                        UPDATE accounting.supplier_offers SET stock_quantity = 0, updated_at = now()
                        WHERE partner_id = {partner.Id} AND stock_quantity > 0 AND NOT (product_id = ANY({matchedIds}))
                        """, ct);
                }
            }

            outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });
            audit.Record("accounting.supplier_offers_imported", "Partner", partner.Id.ToString(), new
            {
                fileName = file.FileName,
                totalRows = parsedRows.Count,
                matchedCount = matchedByProduct.Count,
                unmatchedCount = unmatched.Count,
                createdCount,
                updatedCount,
                zeroedCount,
                zeroMissing,
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            await storefront.InvalidateAsync(StorefrontInvalidationTags, ct);
        }

        var matchedPreview = matchedByProduct.Values
            .OrderBy(v => v.Row.RowNumber)
            .Take(50)
            .Select(v => new SupplierOfferImportMatchedPreview(
                v.Row.RowNumber,
                v.MatchedBy,
                v.Product.Id,
                v.Product.Name,
                v.Product.Sku,
                NormalizeOptional(v.Row.Code, 120),
                v.Price,
                v.Stock,
                !existingSet.Contains(v.Product.Id)))
            .ToList();

        return Results.Ok(new SupplierOfferImportResult(
            dryRun,
            parsedRows.Count,
            matchedByProduct.Count,
            unmatched.Count,
            createdCount,
            updatedCount,
            zeroedCount,
            matchedPreview,
            unmatched.Take(30).ToList()));
    }

    private sealed record BatchOfferRow(
        Guid OfferId,
        Guid PartnerId,
        string PartnerTitle,
        Guid ProductId,
        string? SupplierSku,
        decimal PurchasePrice,
        decimal StockQuantity,
        int? LeadTimeDays,
        DateTimeOffset UpdatedAt,
        bool ShopEnabled,
        bool IsStale,
        bool IsDisabled,
        decimal MinStockQuantity,
        int? DefaultLeadTimeDays);

    private static async Task<IResult> GetProductsSupplierStock(
        PoliValkoDbContext db,
        TimeProvider time,
        string? ids = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ids)) return Results.Ok(new List<ProductSupplierStockDto>());
        var parsed = new List<Guid>();
        foreach (var token in ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Guid.TryParse(token, out var g)) parsed.Add(g);
        }
        var uniqueIds = parsed.Distinct().Take(250).ToArray();
        if (uniqueIds.Length == 0) return Results.Ok(new List<ProductSupplierStockDto>());

        var now = time.GetUtcNow();
        var rows = await db.Database.SqlQuery<BatchOfferRow>($"""
            SELECT o.id AS offer_id,
                   o.partner_id,
                   pt.title AS partner_title,
                   o.product_id,
                   o.supplier_sku,
                   o.purchase_price,
                   o.stock_quantity,
                   o.lead_time_days,
                   o.updated_at,
                   coalesce(ss.shop_enabled, false) AS shop_enabled,
                   (ss.freshness_days IS NOT NULL AND o.updated_at < {now} - make_interval(days => ss.freshness_days)) AS is_stale,
                   o.is_disabled,
                   coalesce(ss.min_stock_quantity, 1) AS min_stock_quantity,
                   ss.default_lead_time_days
            FROM accounting.supplier_offers o
            JOIN accounting.partners pt ON pt.id = o.partner_id AND pt.merged_into IS NULL
            LEFT JOIN accounting.supplier_shop_settings ss ON ss.partner_id = o.partner_id
            WHERE o.product_id = ANY({uniqueIds})
            ORDER BY o.product_id, o.is_disabled ASC, (o.stock_quantity > 0) DESC, o.purchase_price ASC, pt.title, o.partner_id, o.id
            """).ToListAsync(ct);

        var grouped = rows
            .GroupBy(r => r.ProductId)
            .Select(g => new ProductSupplierStockDto(
                g.Key,
                g.Where(x => !x.IsDisabled).Sum(x => x.StockQuantity),
                g.Select(x => new ProductSupplierOfferBrief(
                    x.OfferId,
                    x.PartnerId,
                    x.PartnerTitle,
                    x.SupplierSku,
                    x.PurchasePrice,
                    x.StockQuantity,
                    x.LeadTimeDays,
                    x.UpdatedAt,
                    x.ShopEnabled,
                    x.IsStale,
                    x.IsDisabled,
                    x.MinStockQuantity,
                    x.DefaultLeadTimeDays)).ToList()))
            .ToList();

        return Results.Ok(grouped);
    }

    private static List<ParsedImportRow> ParseDelimited(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var text = reader.ReadToEnd();
        var rawLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var nonEmpty = rawLines.Select((line, idx) => (Line: line, RowNum: idx + 1))
            .Where(x => !string.IsNullOrWhiteSpace(x.Line))
            .ToList();
        if (nonEmpty.Count == 0) return [];

        var headerLine = nonEmpty[0].Line;
        var delimiter = DetectDelimiter(headerLine);
        var firstCells = SplitDelimitedLine(headerLine, delimiter);
        var map = DetectColumns(firstCells);

        var startIdx = map.HasHeader ? 1 : 0;
        var rows = new List<ParsedImportRow>();
        for (var i = startIdx; i < nonEmpty.Count; i++)
        {
            var cells = SplitDelimitedLine(nonEmpty[i].Line, delimiter);
            var parsed = ExtractRow(nonEmpty[i].RowNum, cells, map);
            if (parsed is not null) rows.Add(parsed);
        }
        return rows;
    }

    private static XDocument LoadSafeXml(Stream stream, long maxBytes)
    {
        using var bounded = new MemoryStream();
        var buffer = new byte[16 * 1024];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Розпакований вміст файлу перевищує обмеження ({maxBytes / (1024 * 1024)} МБ).");
            }
            bounded.Write(buffer, 0, read);
        }
        bounded.Position = 0;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = maxBytes,
        };
        using var reader = XmlReader.Create(bounded, settings);
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static List<ParsedImportRow> ParseXlsx(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var sharedStrings = new List<string>();
        var sstEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (sstEntry is not null)
        {
            using var s = sstEntry.Open();
            var doc = LoadSafeXml(s, MaxImportUncompressedBytes);
            foreach (var si in doc.Descendants().Where(e => e.Name.LocalName == "si"))
            {
                if (sharedStrings.Count >= MaxXlsxSharedStrings)
                {
                    throw new InvalidDataException("Файл Excel містить забагато текстових записів.");
                }
                var sb = new StringBuilder();
                foreach (var t in si.Descendants().Where(e => e.Name.LocalName == "t"))
                    sb.Append(t.Value);
                sharedStrings.Add(sb.ToString());
            }
        }

        var sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml")
            ?? zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
        if (sheetEntry is null)
            throw new InvalidDataException("У файлі Excel не знайдено жодного аркуша.");

        var grid = new List<(int RowNum, List<string> Cells)>();
        using (var s = sheetEntry.Open())
        {
            var doc = LoadSafeXml(s, MaxImportUncompressedBytes);
            var rowIdx = 0;
            foreach (var r in doc.Descendants().Where(e => e.Name.LocalName == "row"))
            {
                rowIdx++;
                if (grid.Count > MaxImportRows + 1)
                {
                    throw new InvalidDataException($"Забагато рядків у прайсі (максимум {MaxImportRows}).");
                }
                var rowNumAttr = int.TryParse(r.Attribute("r")?.Value, out var rn) ? rn : rowIdx;
                var cells = new List<string>();
                foreach (var c in r.Elements().Where(e => e.Name.LocalName == "c"))
                {
                    var colRef = c.Attribute("r")?.Value;
                    var colIndex = colRef is not null ? ParseExcelColumnIndex(colRef) : cells.Count;
                    if (colIndex < 0 || colIndex >= MaxXlsxColumns)
                    {
                        continue;
                    }
                    while (cells.Count <= colIndex) cells.Add("");

                    var type = c.Attribute("t")?.Value;
                    string val;
                    if (type == "s")
                    {
                        var vText = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                        val = int.TryParse(vText, out var idx) && idx >= 0 && idx < sharedStrings.Count ? sharedStrings[idx] : "";
                    }
                    else if (type == "inlineStr")
                    {
                        val = string.Concat(c.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
                    }
                    else
                    {
                        val = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value ?? "";
                    }
                    cells[colIndex] = val.Trim();
                }
                if (cells.Any(x => !string.IsNullOrWhiteSpace(x)))
                    grid.Add((rowNumAttr, cells));
            }
        }

        if (grid.Count == 0) return [];
        var map = DetectColumns(grid[0].Cells);
        var startIdx = map.HasHeader ? 1 : 0;
        var rows = new List<ParsedImportRow>();
        for (var i = startIdx; i < grid.Count; i++)
        {
            var parsed = ExtractRow(grid[i].RowNum, grid[i].Cells, map);
            if (parsed is not null) rows.Add(parsed);
        }
        return rows;
    }

    private static List<ParsedImportRow> ParseXmlYml(Stream stream)
    {
        var doc = LoadSafeXml(stream, MaxImportUncompressedBytes);
        var offers = doc.Descendants().Where(e => e.Name.LocalName is "offer" or "item" or "product").Take(MaxImportRows + 1).ToList();
        var rows = new List<ParsedImportRow>();
        var idx = 0;
        foreach (var el in offers)
        {
            idx++;
            string? El(params string[] names) =>
                el.Elements().FirstOrDefault(x => names.Contains(x.Name.LocalName, StringComparer.OrdinalIgnoreCase))?.Value.Trim();

            var code = El("vendorCode", "sku", "article", "code") ?? el.Attribute("id")?.Value?.Trim();
            var barcode = El("barcode", "ean", "gtin");
            var name = El("name", "name_ua", "title");
            var price = ParseDecimal(El("price", "purchase_price", "opt_price"));
            var stockText = El("quantity_in_stock", "stock_quantity", "stock", "quantity", "rest");
            decimal? stock = ParseDecimal(stockText);
            if (stock is null && el.Attribute("available")?.Value is { } avail)
            {
                if (avail.Equals("false", StringComparison.OrdinalIgnoreCase) || avail == "0") stock = 0m;
            }
            if (!string.IsNullOrWhiteSpace(code) || !string.IsNullOrWhiteSpace(barcode))
                rows.Add(new ParsedImportRow(idx, code, barcode, name, price, stock));
        }
        return rows;
    }

    private sealed record ColumnMap(bool HasHeader, int CodeCol, int BarcodeCol, int NameCol, int PriceCol, int StockCol);

    private static ColumnMap DetectColumns(IReadOnlyList<string> header)
    {
        int code = -1, barcode = -1, name = -1, price = -1, stock = -1;
        for (var i = 0; i < header.Count; i++)
        {
            var h = header[i].Trim().ToLowerInvariant();
            if (h.Length == 0) continue;
            if (barcode < 0 && (h.Contains("штрих") || h.Contains("barcode") || h == "ean" || h == "gtin"))
                barcode = i;
            else if (code < 0 && (h.Contains("артикул") || h.Contains("sku") || h == "код" || h.Contains("код товар") || h.Contains("код постач") || h.Contains("vendor")))
                code = i;
            else if (price < 0 && (h.Contains("цін") || h.Contains("цен") || h.Contains("price") || h.Contains("закуп") || h.Contains("опт")))
                price = i;
            else if (stock < 0 && (h.Contains("залиш") || h.Contains("остат") || h.Contains("кільк") || h.Contains("колич") || h.Contains("наяв") || h.Contains("stock") || h.Contains("qty")))
                stock = i;
            else if (name < 0 && (h.Contains("назв") || h.Contains("наимен") || h.Contains("товар") || h.Contains("name") || h.Contains("title")))
                name = i;
        }

        var hasHeader = code >= 0 || barcode >= 0 || price >= 0 || stock >= 0 || name >= 0;
        if (!hasHeader)
        {
            // Fallback positional layout: [code, name, price, stock] or [code, price, stock]
            if (header.Count >= 4) return new ColumnMap(false, 0, -1, 1, 2, 3);
            if (header.Count == 3) return new ColumnMap(false, 0, -1, -1, 1, 2);
            return new ColumnMap(false, 0, -1, -1, 1, -1);
        }
        return new ColumnMap(true, code, barcode, name, price, stock);
    }

    private static ParsedImportRow? ExtractRow(int rowNum, IReadOnlyList<string> cells, ColumnMap map)
    {
        string? Get(int col) => col >= 0 && col < cells.Count ? NullIfBlank(cells[col]) : null;
        var code = Get(map.CodeCol);
        var barcode = Get(map.BarcodeCol);
        var name = Get(map.NameCol);
        var price = ParseDecimal(Get(map.PriceCol));
        var stock = ParseStock(Get(map.StockCol));
        if (code is null && barcode is null && name is null) return null;
        return new ParsedImportRow(rowNum, code, barcode, name, price, stock);
    }

    private static char DetectDelimiter(string line)
    {
        var semi = line.Count(c => c == ';');
        var tab = line.Count(c => c == '\t');
        var comma = line.Count(c => c == ',');
        if (tab >= semi && tab >= comma && tab > 0) return '\t';
        if (semi >= comma && semi > 0) return ';';
        return ',';
    }

    private static List<string> SplitDelimitedLine(string line, char delimiter)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (ch == delimiter && !inQuotes)
            {
                result.Add(sb.ToString().Trim());
                sb.Clear();
            }
            else
            {
                sb.Append(ch);
            }
        }
        result.Add(sb.ToString().Trim());
        return result;
    }

    private static int ParseExcelColumnIndex(string cellRef)
    {
        var col = 0;
        foreach (var ch in cellRef)
        {
            if (ch is >= 'A' and <= 'Z') col = col * 26 + (ch - 'A' + 1);
            else if (ch is >= 'a' and <= 'z') col = col * 26 + (ch - 'a' + 1);
            else break;
            if (col > MaxXlsxColumns)
            {
                return -1;
            }
        }
        return col <= 0 ? 0 : col - 1;
    }

    internal static decimal? ParseDecimal(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var cleaned = raw.Replace("\u00A0", "").Replace(" ", "").Replace("₴", "").Replace("грн", "", StringComparison.OrdinalIgnoreCase).Trim();
        var lastComma = cleaned.LastIndexOf(',');
        var lastDot = cleaned.LastIndexOf('.');
        if (lastComma >= 0 && lastDot >= 0)
        {
            cleaned = lastComma > lastDot
                ? cleaned.Replace(".", "").Replace(',', '.')
                : cleaned.Replace(",", "");
        }
        else if (lastComma >= 0)
        {
            cleaned = cleaned.IndexOf(',') != lastComma
                ? cleaned.Replace(",", "")
                : cleaned.Replace(',', '.');
        }
        else if (lastDot >= 0 && cleaned.IndexOf('.') != lastDot)
        {
            cleaned = cleaned.Replace(".", "");
        }

        return decimal.TryParse(cleaned, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var val) ? val : null;
    }

    private static decimal? ParseStock(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim().TrimStart('>', '<', '+', '~');
        if (trimmed.Equals("немає", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("нет", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)
            || trimmed == "-")
            return 0m;
        return ParseDecimal(trimmed);
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? NormalizeOptional(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
    }

    private static IResult Invalid(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["supplierOffers"] = [message] });
}
