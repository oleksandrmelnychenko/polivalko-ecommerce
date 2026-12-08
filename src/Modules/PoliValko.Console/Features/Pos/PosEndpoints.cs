using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Console.Features.Accounting;
using PoliValko.Fiscal.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Infrastructure.Web;

namespace PoliValko.Console.Features.Pos;

public sealed record PosRegisterContextDto(
    Guid Id,
    Guid? OrgId,
    string? Organization,
    string Label,
    bool IsEcommerce,
    bool ActiveInPos,
    bool Enabled,
    bool HasKeys,
    string? FiscalNumber,
    Guid? CashAccountId,
    string? CashAccountTitle,
    Guid? BankAccountId,
    string? BankAccountTitle,
    string? OrganizationTaxId = null);

public sealed record PosStoreOptionDto(Guid Id, string Title);

public sealed record PosReturnLineDto(
    Guid ProductId,
    string Name,
    string Sku,
    decimal Quantity,
    decimal Price,
    decimal Total);

public sealed record PosRecentSaleLineDto(
    Guid ProductId,
    string Name,
    string Sku,
    decimal Quantity,
    decimal ReturnedQuantity,
    decimal RemainingQuantity,
    decimal Price,
    decimal ListPrice,
    decimal Total);

public sealed record PosRecentReturnDto(
    Guid DocumentId,
    string Number,
    DateOnly Day,
    DateTimeOffset? CreatedAt,
    decimal Total,
    decimal CashAmount,
    decimal CardAmount,
    string? Reason,
    bool IssueFiscalReceipt,
    PosFiscalReceiptDto? FiscalReceipt,
    string? FiscalError,
    List<PosReturnLineDto> Lines,
    decimal DebtOffsetAmount = 0m);

public sealed record PosRecentSaleDto(
    Guid DocumentId,
    string Number,
    DateOnly Day,
    DateTimeOffset? CreatedAt,
    decimal Subtotal,
    decimal DiscountPercent,
    decimal DiscountAmount,
    decimal Total,
    decimal CashAmount,
    decimal CardAmount,
    Guid OrgId,
    string Organization,
    string? OrganizationTaxId,
    Guid StoreId,
    string Store,
    string PartnerTitle,
    Guid? RegisterId,
    bool IssueFiscalReceipt,
    string? OrderNumber,
    PosFiscalReceiptDto? FiscalReceipt,
    string? FiscalError,
    List<PosRecentSaleLineDto> Lines,
    List<PosRecentReturnDto> Returns,
    Guid? PartnerId = null,
    string? PartnerPhone = null,
    decimal DebtAmount = 0m,
    string? GiftCertificateCode = null,
    decimal GiftCertificateAmount = 0m,
    Guid? ShiftId = null,
    decimal CurrentDue = 0m);

public sealed record PosContextDto(
    List<PosRegisterContextDto> Registers,
    List<PosStoreOptionDto> Stores,
    Guid? DefaultStoreId,
    string? DefaultStoreTitle,
    Guid? DefaultStockOrgId,
    Guid? WalkInPartnerId,
    string WalkInPartnerTitle,
    List<PosRecentSaleDto> RecentSales);

public sealed record PosLookupItemDto(
    Guid Id,
    string Name,
    string Sku,
    string? Barcode,
    string Unit,
    decimal Price,
    decimal Stock,
    string? ImageUrl,
    bool ExactMatch);

public sealed record PosCategoryDto(
    Guid Id,
    Guid? ParentId,
    string Name,
    string Slug,
    int SortOrder,
    string? ImageUrl,
    int DirectProductCount,
    int TotalProductCount);

public sealed record PosCatalogPageDto(
    List<PosLookupItemDto> Items,
    int Total,
    int Page,
    int PageSize);

public sealed record BindPosBarcodeRequest(string Barcode);

public sealed record BindPosBarcodeResultDto(Guid ProductId, string Barcode, bool AlreadyPresent);

public sealed record PosSaleLineRequest(
    Guid ProductId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Quantity,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Price);

public sealed record CreatePosSaleRequest(
    Guid Id,
    Guid? RegisterId,
    Guid StoreId,
    List<PosSaleLineRequest> Lines,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CashAmount,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CardAmount,
    bool IssueFiscalReceipt = true,
    Guid? PartnerId = null,
    Guid? OrgId = null,
    Guid? CashAccountId = null,
    Guid? BankAccountId = null,
    string? Comment = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal DiscountPercent = 0m,
    string? OrderNumber = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal DebtAmount = 0m,
    string? GiftCertificateCode = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal GiftCertificateAmount = 0m,
    Guid? ShiftId = null);

public sealed record PosFiscalReceiptDto(
    string ProviderReceiptId,
    string? FiscalCode,
    string? ReceiptUrl,
    string? RegisterLabel,
    string? FiscalNumber,
    bool IsStub);

public sealed record PosSaleResultDto(
    Guid DocumentId,
    string Number,
    DateOnly Day,
    decimal Total,
    decimal CashAmount,
    decimal CardAmount,
    Guid OrgId,
    string Organization,
    Guid StoreId,
    string Store,
    Guid PartnerId,
    string PartnerTitle,
    Guid? RegisterId,
    bool IssueFiscalReceipt,
    PosFiscalReceiptDto? FiscalReceipt,
    string? FiscalError,
    decimal Subtotal = 0m,
    decimal DiscountPercent = 0m,
    decimal DiscountAmount = 0m,
    string? OrganizationTaxId = null,
    string? OrderNumber = null,
    DateTimeOffset? CreatedAt = null,
    List<PosReturnLineDto>? Lines = null,
    string? PartnerPhone = null,
    decimal DebtAmount = 0m,
    string? GiftCertificateCode = null,
    decimal GiftCertificateAmount = 0m,
    Guid? ShiftId = null);

public sealed record PosReturnLineRequest(
    Guid ProductId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Quantity);

public sealed record CreatePosReturnRequest(
    Guid Id,
    List<PosReturnLineRequest> Lines,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CashAmount,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal CardAmount,
    bool IssueFiscalReceipt = true,
    string? Reason = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal DebtOffsetAmount = 0m);

public sealed record PosReturnResultDto(
    Guid DocumentId,
    Guid SaleDocumentId,
    string SaleNumber,
    string Number,
    DateOnly Day,
    decimal Total,
    decimal CashAmount,
    decimal CardAmount,
    Guid OrgId,
    string Organization,
    string? OrganizationTaxId,
    Guid StoreId,
    string Store,
    Guid PartnerId,
    string PartnerTitle,
    Guid? RegisterId,
    bool IssueFiscalReceipt,
    string? Reason,
    DateTimeOffset? CreatedAt,
    List<PosReturnLineDto> Lines,
    PosFiscalReceiptDto? FiscalReceipt,
    string? FiscalError,
    decimal DebtOffsetAmount = 0m);

public static class PosEndpoints
{
    private const string WalkInPartnerName = "Кінцевий споживач";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record OrgAccountRow(Guid Id, Guid OrgId, string Title, string Kind);
    private sealed record StoreRow(Guid Id, string Title);
    private sealed record PartnerInfoRow(Guid Id, string Title, string SourceId, string? Phone = null);
    private sealed record GiftCertificateLockRow(Guid Id, string Code, decimal RemainingAmount, string Status, DateOnly? ExpiresOn);
    private sealed record ProductCatalogRow(Guid Id, string Name, string Sku);
    private sealed record WarehouseStockCandidate(Guid OrgId, Guid ProductId, decimal Quantity);
    private sealed record CatalogStockRow(Guid ProductId, decimal Quantity, decimal ReservedQuantity, Guid? WarehouseOrgId, Guid? WarehouseStoreId);
    private sealed record ExistingPosDocRow(
        Guid Id,
        string Number,
        DateOnly Day,
        string Status,
        decimal Total,
        Guid OrgId,
        string Organization,
        Guid StoreId,
        Guid PartnerId,
        string PartnerTitle,
        string PartnerRef,
        string? ParentRef,
        string Details);

    private sealed record RecentPosDocRow(
        Guid Id,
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
        string Details);

    private sealed record PickupOrderRow(
        Guid Id,
        string Number,
        string Status,
        string PaymentStatus,
        string DeliveryMethod,
        decimal RefundedAmount,
        string CustomerName,
        string CustomerPhone);

    private sealed record LinkedOrderForReturnRow(
        Guid Id,
        string Number,
        string Status,
        string PaymentMethod,
        string PaymentStatus,
        decimal Total,
        decimal RefundedAmount);

    private sealed record LinkedOrderItemRow(
        Guid Id,
        Guid ProductId,
        int Quantity,
        decimal UnitPrice,
        decimal LineTotal);

    private sealed record ExistingOrderRefundRow(
        Guid Id,
        decimal Amount);

    private sealed record ExistingOrderRefundLineRow(
        Guid RefundId,
        Guid OrderItemId,
        Guid ProductId,
        int Quantity,
        decimal Amount);

    private sealed record PriorPosReturnRow(
        Guid Id,
        decimal Total,
        string Details);

    private sealed record SalePaymentAccountRow(string Method, Guid? AccountId);

    private sealed record ComputedSaleLine(
        Guid ProductId,
        decimal Quantity,
        decimal ListPrice,
        decimal NetPrice,
        decimal GrossTotal,
        decimal LineTotal);

    private sealed record ParsedProductLine(
        Guid ProductId,
        string Name,
        string Sku,
        decimal Quantity,
        decimal Price,
        decimal ListPrice,
        decimal Total);

    private sealed record LookupSqlRow(
        Guid Id,
        string Name,
        string Sku,
        string? Barcode,
        string Unit,
        decimal Price,
        decimal Stock,
        string? ImageUrl,
        bool ExactMatch);

    public static RouteGroupBuilder Map(RouteGroupBuilder console)
    {
        var group = console.MapGroup("/pos")
            .WithTags("Console")
            .RequireStaff(PermissionKeys.AccountingView);

        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });

        group.MapGet("/context", GetContextAsync)
            .WithName("ConsolePosContext")
            .WithSummary("Контекст робочого місця касира: ПРРО з касами/рахунками ФОПів, склад за замовчуванням, кінцевий споживач та останні касові продажі.")
            .Produces<PosContextDto>();

        group.MapGet("/lookup", LookupAsync)
            .WithName("ConsolePosLookup")
            .WithSummary("Швидкий пошук товарів для каси за точним штрихкодом, артикулом або назвою (до 15 позицій).")
            .Produces<List<PosLookupItemDto>>();

        group.MapGet("/categories", CategoriesAsync)
            .WithName("ConsolePosCategories")
            .WithSummary("Дерево категорій товарів для вітрини касира з кількістю активних позицій.")
            .Produces<List<PosCategoryDto>>();

        group.MapGet("/catalog", CatalogAsync)
            .WithName("ConsolePosCatalog")
            .WithSummary("Вітрина товарів для робочого місця касира з фільтрацією за категорією, пошуком і наявністю на складі.")
            .Produces<PosCatalogPageDto>();

        group.MapPost("/products/{productId:guid}/barcode", BindBarcodeAsync)
            .WithName("ConsolePosBindBarcode")
            .WithSummary("Прив’язати відсканований штрихкод до товару каталогу прямо з робочого місця касира.")
            .RequirePermission(PermissionKeys.ProductsEdit)
            .Produces<BindPosBarcodeResultDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/sales", CreateSaleAsync)
            .WithName("ConsolePosCreateSale")
            .WithSummary("Провести роздрібний продаж: видаткова накладна, знижка, атомарне списання складу, зарахування коштів у касу/банк ФОПа та чек Checkbox.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingPost)
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosSaleResultDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/sales/{id:guid}/fiscalize", RetryFiscalizeAsync)
            .WithName("ConsolePosRetryFiscalize")
            .WithSummary("Повторити фіскалізацію чека Checkbox для вже проведеного касового продажу.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingPost)
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosSaleResultDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/sales/{id:guid}/return", CreateReturnAsync)
            .WithName("ConsolePosReturnSale")
            .WithSummary("Провести повне або часткове повернення касового продажу: відновлення залишків, повернення коштів із каси/рахунку ФОПа та чек повернення Checkbox.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingPost)
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosReturnResultDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/returns/{id:guid}/fiscalize", RetryReturnFiscalizeAsync)
            .WithName("ConsolePosRetryReturnFiscalize")
            .WithSummary("Повторити фіскалізацію чека повернення Checkbox для вже проведеного касового повернення.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingPost)
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosReturnResultDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/shifts/{registerId:guid}", GetShiftAsync)
            .WithName("ConsolePosGetShift")
            .WithSummary("Отримати поточний стан касової зміни Checkbox для вибраного ПРРО.")
            .Produces<PosShiftStatus>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapPost("/shifts/{registerId:guid}/open", OpenShiftAsync)
            .WithName("ConsolePosOpenShift")
            .WithSummary("Відкрити касову зміну Checkbox для вибраного ПРРО.")
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosShiftStatus>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapPost("/shifts/{registerId:guid}/close", CloseShiftAsync)
            .WithName("ConsolePosCloseShift")
            .WithSummary("Закрити касову зміну Checkbox (Z-звіт) для вибраного ПРРО.")
            .RequirePermission(PermissionKeys.AccountingPay)
            .Produces<PosShiftStatus>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        PosClientsAndDebtEndpoints.Map(group);
        PosRemindersEndpoints.Map(group);
        PosOperationsEndpoints.Map(group);
        PosGiftCertificatesEndpoints.Map(group);

        return console;
    }

    private static async Task<IResult> GetContextAsync(
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        ICatalogWarehouseSource warehouseSource,
        CancellationToken ct)
    {
        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var accounts = await db.Database.SqlQuery<OrgAccountRow>($"""
            SELECT id, org_id, title, kind
            FROM accounting.money_accounts
            WHERE NOT is_archived
            ORDER BY title, id
            """).ToListAsync(ct);

        var accountsByOrg = accounts
            .GroupBy(a => a.OrgId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var orgTaxIds = await LoadOrgTaxIdsAsync(db, ct);

        var registerDtos = registers.Select(r =>
        {
            OrgAccountRow? cash = null;
            OrgAccountRow? bank = null;
            string? taxId = null;
            if (r.OrgId is { } oid)
            {
                orgTaxIds.TryGetValue(oid, out taxId);
                if (accountsByOrg.TryGetValue(oid, out var orgAccounts))
                {
                    cash = orgAccounts.FirstOrDefault(a => a.Kind == "cash");
                    bank = orgAccounts.FirstOrDefault(a => a.Kind == "bank");
                }
            }

            return new PosRegisterContextDto(
                r.Id,
                r.OrgId,
                r.Organization,
                r.Label,
                r.IsEcommerce,
                r.ActiveInPos,
                r.Enabled,
                r.HasKeys,
                r.FiscalNumber,
                cash?.Id,
                cash?.Title,
                bank?.Id,
                bank?.Title,
                taxId);
        }).ToList();

        var stores = await db.Database.SqlQuery<StoreRow>($"""
            SELECT id, title FROM accounting.references WHERE kind = 'store' ORDER BY title, id
            """).ToListAsync(ct);

        var defaultWh = await warehouseSource.GetDefaultWarehouseAsync(ct);
        Guid? defaultStoreId = defaultWh?.StoreId;
        string? defaultStoreTitle = defaultWh?.Store;
        Guid? defaultStockOrgId = defaultWh?.OrgId
            ?? await ResolveFallbackOrgIdAsync(db, registers, accounts, ct);

        if (defaultStoreId is null && stores.Count > 0)
        {
            var preferred = stores.FirstOrDefault(s =>
                s.Title.Contains("Буча", StringComparison.OrdinalIgnoreCase)
                || s.Title.Contains("Головний", StringComparison.OrdinalIgnoreCase)) ?? stores[0];
            defaultStoreId = preferred.Id;
            defaultStoreTitle = preferred.Title;
        }

        var walkIn = await db.Database.SqlQuery<PartnerInfoRow>($"""
            SELECT id, title, source_id, phone
            FROM accounting.partners
            WHERE merged_into IS NULL AND lower(trim(title)) = lower({WalkInPartnerName})
            ORDER BY id
            LIMIT 1
            """).SingleOrDefaultAsync(ct);

        var recentSales = await LoadRecentSalesAsync(db, orgTaxIds, ct);

        return Results.Ok(new PosContextDto(
            registerDtos,
            stores.Select(s => new PosStoreOptionDto(s.Id, s.Title)).ToList(),
            defaultStoreId,
            defaultStoreTitle,
            defaultStockOrgId,
            walkIn?.Id,
            walkIn?.Title ?? WalkInPartnerName,
            recentSales));
    }

    private static async Task<IResult> LookupAsync(
        PoliValkoDbContext db,
        ICatalogWarehouseSource warehouseSource,
        string? q,
        Guid? storeId = null,
        Guid? orgId = null,
        CancellationToken ct = default)
    {
        if (q is { Length: > 160 }) return Results.BadRequest(new { title = "Запит задовгий (до 160 символів)." });
        var term = q?.Trim() ?? "";
        if (term.Length == 0) return Results.Ok(new List<PosLookupItemDto>());

        var defaultWh = await warehouseSource.GetDefaultWarehouseAsync(ct);
        var effectiveStoreId = storeId ?? defaultWh?.StoreId;
        var defaultOrgId = defaultWh?.OrgId;
        var parsed = PosSearchParser.Parse(term);
        if (parsed.CleanedLower.Length == 0) return Results.Ok(new List<PosLookupItemDto>());

        var lower = parsed.CleanedLower;
        var layoutAlt = parsed.LayoutAltLower ?? string.Empty;
        var compactCode = parsed.CompactCode;
        var altCompactCode = parsed.AltCompactCode ?? string.Empty;
        var homoglyphCompact = parsed.HomoglyphCompactCode;
        var homoglyphFrom = PosSearchParser.HomoglyphFrom;
        var homoglyphTo = PosSearchParser.HomoglyphTo;
        var normFrom = PosSearchParser.NormalizeFrom;
        var normTo = PosSearchParser.NormalizeTo;
        var barcodeCandidates = parsed.BarcodeCandidates;
        var tokens = parsed.Tokens;
        var altTokens = parsed.AltTokens;
        var translitTokens = parsed.TranslitTokens ?? [];
        var homoglyphTokens = parsed.HomoglyphTokens;
        var hasTokens = tokens.Length > 0;
        var hasAltTokens = altTokens.Length > 0;
        var hasTranslitTokens = translitTokens.Length > 0;
        var hasHomoglyphTokens = homoglyphTokens.Length > 0;
        var fuzzyTerm = parsed.FuzzyTerm;
        var altFuzzyTerm = parsed.AltFuzzyTerm ?? string.Empty;
        var fuzzyThreshold = lower.Length >= 4 ? 0.42f : 0.55f;

        var rows = await db.Database.SqlQuery<LookupSqlRow>($"""
            WITH RECURSIVE cat_paths AS (
                SELECT c.id, c.name::text AS full_path, ARRAY[c.id] AS visited
                FROM catalog.categories c
                WHERE c.parent_id IS NULL
                UNION ALL
                SELECT c.id, (cp.full_path || ' ' || c.name)::text, cp.visited || c.id
                FROM catalog.categories c
                JOIN cat_paths cp ON c.parent_id = cp.id
                WHERE NOT (c.id = ANY(cp.visited))
            ),
            prepared AS (
                SELECT
                    p.id,
                    coalesce(nullif(btrim(p.display_name), ''), p.name) AS name,
                    p.sku,
                    regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                    (SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = p.id
                       AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                     ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                    coalesce((SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = p.id
                       AND lower(trim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
                     ORDER BY a.sort_order, a.id LIMIT 1), 'шт') AS unit,
                    coalesce(pp.amount, 0) AS price,
                    (SELECT img.url FROM catalog.product_images img
                     WHERE img.product_id = p.id
                     ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                    EXISTS (
                        SELECT 1 FROM catalog.product_attributes a
                        WHERE a.product_id = p.id
                          AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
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
                        OR ({compactCode} <> '' AND regexp_replace(lower(coalesce(p.navkolo_id, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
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
                    translate(lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        p.sku,
                        coalesce(p.navkolo_id, ''),
                        coalesce(p.slug, ''),
                        coalesce(p.brand, ''),
                        coalesce(p.variant_group, ''),
                        coalesce(p.variant_label, ''),
                        coalesce(cp.full_path, cat.name, ''),
                        coalesce(regexp_replace(p.description_html, '<[^>]+>', ' ', 'g'), ''),
                        coalesce((SELECT string_agg(a.name || ' ' || a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = p.id), ''),
                        coalesce((SELECT string_agg(coalesce(so.supplier_sku, '') || ' ' || coalesce(so.supplier_name, ''), ' ') FROM accounting.supplier_offers so WHERE so.product_id = p.id), '')
                    )), {normFrom}, {normTo}) AS search_text,
                    translate(lower(concat_ws(' ',
                        p.name,
                        coalesce(p.display_name, ''),
                        coalesce(p.brand, ''),
                        coalesce(cp.full_path, cat.name, '')
                    )), {normFrom}, {normTo}) AS title_text,
                    ps.quantity AS cat_qty,
                    ps.reserved_quantity AS cat_reserved,
                    ps.warehouse_org_id AS linked_org_id,
                    ps.warehouse_store_id AS linked_store_id
                FROM catalog.products p
                LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                LEFT JOIN cat_paths cp ON cp.id = p.category_id
                LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                WHERE NOT p.is_archived
            ),
            scored AS (
                SELECT
                    pr.*,
                    ({hasTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({tokens}) AS tok
                        WHERE strpos(pr.search_text, tok) = 0
                    )) AS all_tokens_match,
                    ({hasAltTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({altTokens}) AS tok
                        WHERE strpos(pr.search_text, tok) = 0
                    )) AS alt_tokens_match,
                    ({hasTranslitTokens} AND NOT EXISTS (
                        SELECT 1 FROM unnest({translitTokens}) AS tok
                        WHERE strpos(pr.search_text, tok) = 0
                    )) AS translit_tokens_match,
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
                              AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc', 'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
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
                                  EXISTS (
                                      SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                      WHERE length(bc) >= 3 AND strpos(replace(lower(so.supplier_sku), ' ', ''), bc) > 0
                                  )
                                  OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                              )
                        )
                    ) AS code_partial_match,
                    GREATEST(
                        CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.title_text) ELSE 0::real END,
                        CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.title_text) ELSE 0::real END
                    ) AS fuzzy_score
                FROM prepared pr
            ),
            candidates AS (
                SELECT *
                FROM scored s
                WHERE s.exact_barcode
                   OR s.exact_sku
                   OR s.all_tokens_match
                   OR s.alt_tokens_match
                   OR s.translit_tokens_match
                   OR s.homoglyph_tokens_match
                   OR s.code_partial_match
                   OR s.fuzzy_score >= {fuzzyThreshold}
            )
            SELECT
                c.id,
                c.name,
                c.sku,
                c.barcode,
                c.unit,
                c.price,
                GREATEST(0::numeric, COALESCE(
                    CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND {orgId}::uuid IS NOT NULL THEN
                        (SELECT w.quantity - CASE WHEN c.linked_org_id = w.org_id AND c.linked_store_id = w.store_id THEN coalesce(c.cat_reserved, 0) ELSE 0 END
                         FROM accounting.warehouse_stock w
                         WHERE w.org_id = {orgId}::uuid AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = c.id AND w.quantity > 0)
                    END,
                    CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND c.linked_store_id = {effectiveStoreId}::uuid AND c.linked_org_id IS NOT NULL THEN
                        (SELECT w.quantity - coalesce(c.cat_reserved, 0)
                         FROM accounting.warehouse_stock w
                         WHERE w.org_id = c.linked_org_id AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = c.id)
                    END,
                    CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND {defaultOrgId}::uuid IS NOT NULL THEN
                        (SELECT w.quantity - CASE WHEN c.linked_org_id = w.org_id AND c.linked_store_id = w.store_id THEN coalesce(c.cat_reserved, 0) ELSE 0 END
                         FROM accounting.warehouse_stock w
                         WHERE w.org_id = {defaultOrgId}::uuid AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = c.id)
                    END,
                    CASE WHEN {effectiveStoreId}::uuid IS NOT NULL THEN
                        (SELECT max(w.quantity - CASE WHEN c.linked_org_id = w.org_id AND c.linked_store_id = w.store_id THEN coalesce(c.cat_reserved, 0) ELSE 0 END)
                         FROM accounting.warehouse_stock w
                         WHERE w.store_id = {effectiveStoreId}::uuid AND w.product_id = c.id)
                    END,
                    CASE WHEN c.linked_store_id IS NULL THEN coalesce(c.cat_qty, 0) - coalesce(c.cat_reserved, 0) ELSE 0 END,
                    0
                )) AS stock,
                c.image_url,
                (c.exact_barcode OR c.exact_sku) AS exact_match
            FROM candidates c
            ORDER BY
                c.exact_barcode DESC,
                c.exact_sku DESC,
                (strpos(translate(lower(c.name), {normFrom}, {normTo}), {lower}) = 1 OR ({layoutAlt} <> '' AND strpos(translate(lower(c.name), {normFrom}, {normTo}), {layoutAlt}) = 1)) DESC,
                c.all_tokens_match DESC,
                c.alt_tokens_match DESC,
                c.translit_tokens_match DESC,
                c.homoglyph_tokens_match DESC,
                c.code_partial_match DESC,
                c.fuzzy_score DESC,
                lower(c.name) ASC,
                c.id ASC
            LIMIT 15
            """).ToListAsync(ct);

        return Results.Ok(rows.Select(r => new PosLookupItemDto(
            r.Id,
            r.Name,
            r.Sku,
            r.Barcode,
            r.Unit,
            r.Price,
            r.Stock,
            r.ImageUrl,
            r.ExactMatch)).ToList());
    }

    private sealed record CategorySqlRow(
        Guid Id,
        Guid? ParentId,
        string Name,
        string Slug,
        int SortOrder,
        string? ImageUrl,
        int DirectProductCount);

    private sealed record CatalogSqlRow(
        Guid Id,
        string Name,
        string Sku,
        string? Barcode,
        string Unit,
        decimal Price,
        decimal Stock,
        string? ImageUrl,
        bool ExactMatch,
        int TotalCount);

    private static async Task<IResult> CategoriesAsync(
        PoliValkoDbContext db,
        string? q = null,
        CancellationToken ct = default)
    {
        var rows = await db.Database.SqlQuery<CategorySqlRow>($"""
            SELECT c.id,
                   c.parent_id,
                   c.name,
                   c.slug,
                   c.sort_order,
                   c.image_url,
                   count(p.id)::int AS direct_product_count
            FROM catalog.categories c
            LEFT JOIN catalog.products p ON p.category_id = c.id AND NOT p.is_archived
            GROUP BY c.id, c.parent_id, c.name, c.slug, c.sort_order, c.image_url
            ORDER BY c.sort_order, c.name, c.id
            """).ToListAsync(ct);

        var childrenByParent = rows
            .Where(r => r.ParentId.HasValue)
            .GroupBy(r => r.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        var rowById = rows.ToDictionary(r => r.Id);
        var totals = new Dictionary<Guid, int>(rows.Count);

        int ComputeTotal(Guid id, HashSet<Guid> stack)
        {
            if (totals.TryGetValue(id, out var cached)) return cached;
            if (!stack.Add(id)) return 0;
            var total = rowById.TryGetValue(id, out var row) ? row.DirectProductCount : 0;
            if (childrenByParent.TryGetValue(id, out var children))
            {
                foreach (var child in children)
                {
                    total += ComputeTotal(child.Id, stack);
                }
            }
            stack.Remove(id);
            totals[id] = total;
            return total;
        }

        foreach (var r in rows)
            ComputeTotal(r.Id, []);

        var result = rows
            .Select(r => new PosCategoryDto(
                r.Id,
                r.ParentId,
                r.Name,
                r.Slug,
                r.SortOrder,
                r.ImageUrl,
                r.DirectProductCount,
                totals.GetValueOrDefault(r.Id)))
            .Where(c => c.TotalProductCount > 0)
            .ToList();

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            string BuildAncestors(Guid id)
            {
                var names = new List<string>();
                var visited = new HashSet<Guid>();
                var cur = rowById.GetValueOrDefault(id)?.ParentId;
                while (cur is { } pid && visited.Add(pid) && rowById.TryGetValue(pid, out var parent))
                {
                    names.Add(parent.Name);
                    cur = parent.ParentId;
                }

                return string.Join(' ', names);
            }

            var docs = result.Select(c => new SearchDocumentInput<Guid>(
                Key: c.Id,
                SortTitle: c.Name,
                Slug: c.Slug,
                Fields:
                [
                    new SearchFieldInput(SearchFieldKind.DisplayName, c.Name),
                    new SearchFieldInput(SearchFieldKind.Slug, c.Slug),
                    new SearchFieldInput(SearchFieldKind.CategoryAncestors, BuildAncestors(c.Id)),
                ])).ToList();

            var searchRes = AnalyticalSearchScorer.Search(
                docs,
                term,
                new SearchQueryOptions(MaxTokens: 6, EnableBarcodeParsing: false));
            var keepIds = new HashSet<Guid>();
            foreach (var hit in searchRes.Hits)
            {
                var cur = (Guid?)hit.Key;
                while (cur is { } cid && keepIds.Add(cid))
                {
                    cur = rowById.GetValueOrDefault(cid)?.ParentId;
                }
            }

            result = result.Where(c => keepIds.Contains(c.Id)).ToList();
        }

        return Results.Ok(result);
    }

    private static async Task<IResult> CatalogAsync(
        PoliValkoDbContext db,
        ICatalogWarehouseSource warehouseSource,
        Guid? categoryId = null,
        string? q = null,
        Guid? storeId = null,
        Guid? orgId = null,
        bool inStockOnly = false,
        int page = 1,
        int pageSize = 36,
        string? sort = null,
        CancellationToken ct = default)
    {
        if (q is { Length: > 160 }) return Results.BadRequest(new { title = "Запит задовгий (до 160 символів)." });
        if (page is < 1 or > 10_000) return Results.BadRequest(new { title = "Некоректний номер сторінки." });
        if (pageSize is < 1 or > 100) return Results.BadRequest(new { title = "Некоректний розмір сторінки." });

        var hasExplicitSort = !string.IsNullOrWhiteSpace(sort);
        var normalizedSort = hasExplicitSort ? sort!.Trim().ToLowerInvariant() : "default";
        if (normalizedSort is not ("default" or "relevance" or "name_asc" or "name_desc" or "sku_asc" or "sku_desc" or "price_asc" or "price_desc" or "stock_desc" or "stock_asc"))
        {
            return ValidationError("sort", "Допустимі значення: relevance, name_asc, name_desc, sku_asc, sku_desc, price_asc, price_desc, stock_desc, stock_asc.");
        }

        var defaultWh = await warehouseSource.GetDefaultWarehouseAsync(ct);
        var effectiveStoreId = storeId ?? defaultWh?.StoreId;
        var defaultOrgId = defaultWh?.OrgId;
        var parsed = PosSearchParser.Parse(q);
        var lower = parsed.CleanedLower;
        var hasTerm = lower.Length > 0;
        var layoutAlt = parsed.LayoutAltLower ?? string.Empty;
        var compactCode = parsed.CompactCode;
        var altCompactCode = parsed.AltCompactCode ?? string.Empty;
        var homoglyphCompact = parsed.HomoglyphCompactCode;
        var homoglyphFrom = PosSearchParser.HomoglyphFrom;
        var homoglyphTo = PosSearchParser.HomoglyphTo;
        var normFrom = PosSearchParser.NormalizeFrom;
        var normTo = PosSearchParser.NormalizeTo;
        var barcodeCandidates = parsed.BarcodeCandidates;
        var tokens = parsed.Tokens;
        var altTokens = parsed.AltTokens;
        var translitTokens = parsed.TranslitTokens ?? [];
        var homoglyphTokens = parsed.HomoglyphTokens;
        var hasTokens = tokens.Length > 0;
        var hasAltTokens = altTokens.Length > 0;
        var hasTranslitTokens = translitTokens.Length > 0;
        var hasHomoglyphTokens = homoglyphTokens.Length > 0;
        var fuzzyTerm = parsed.FuzzyTerm;
        var altFuzzyTerm = parsed.AltFuzzyTerm ?? string.Empty;
        var fuzzyThreshold = lower.Length >= 4 ? 0.42f : 0.55f;
        var useRelevance = hasTerm && normalizedSort is "default" or "relevance";
        var sortKey = normalizedSort == "relevance" ? "default" : normalizedSort;
        var offset = (page - 1) * pageSize;

        Task<List<CatalogSqlRow>> QueryPageAsync(int take, int skip) =>
            db.Database.SqlQuery<CatalogSqlRow>($"""
                WITH RECURSIVE selected_cats AS (
                    SELECT id, ARRAY[id] AS visited FROM catalog.categories WHERE {categoryId}::uuid IS NOT NULL AND id = {categoryId}::uuid
                    UNION ALL
                    SELECT c.id, sc.visited || c.id FROM catalog.categories c JOIN selected_cats sc ON c.parent_id = sc.id WHERE NOT (c.id = ANY(sc.visited))
                ),
                cat_paths AS (
                    SELECT c.id, c.name::text AS full_path, ARRAY[c.id] AS visited
                    FROM catalog.categories c
                    WHERE c.parent_id IS NULL
                    UNION ALL
                    SELECT c.id, (cp.full_path || ' ' || c.name)::text, cp.visited || c.id
                    FROM catalog.categories c
                    JOIN cat_paths cp ON c.parent_id = cp.id
                    WHERE NOT (c.id = ANY(cp.visited))
                ),
                prepared AS (
                    SELECT
                        p.id,
                        coalesce(nullif(btrim(p.display_name), ''), p.name) AS name,
                        p.sku,
                        regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') AS sku_compact,
                        (SELECT a.value FROM catalog.product_attributes a
                         WHERE a.product_id = p.id
                           AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
                         ORDER BY a.sort_order, a.id LIMIT 1) AS barcode,
                        coalesce((SELECT a.value FROM catalog.product_attributes a
                         WHERE a.product_id = p.id
                           AND lower(trim(a.name)) IN ('одиниця виміру', 'од. виміру', 'unit')
                         ORDER BY a.sort_order, a.id LIMIT 1), 'шт') AS unit,
                        coalesce(pp.amount, 0) AS price,
                        (SELECT img.url FROM catalog.product_images img
                         WHERE img.product_id = p.id
                         ORDER BY img.sort_order, img.id LIMIT 1) AS image_url,
                        CASE WHEN {hasTerm} THEN EXISTS (
                            SELECT 1 FROM catalog.product_attributes a
                            WHERE a.product_id = p.id
                              AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc')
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
                        ) ELSE false END AS exact_barcode,
                        CASE WHEN {hasTerm} THEN (
                            lower(trim(p.sku)) = ANY({barcodeCandidates})
                            OR ({compactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
                            OR ({altCompactCode} <> '' AND regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g') = {altCompactCode})
                            OR ({homoglyphCompact} <> '' AND translate(regexp_replace(lower(p.sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}) = {homoglyphCompact})
                            OR ({compactCode} <> '' AND regexp_replace(lower(coalesce(p.navkolo_id, '')), '[^a-zа-яіїєґ0-9]+', '', 'g') = {compactCode})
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
                        ) ELSE false END AS exact_sku,
                        CASE WHEN {hasTerm} THEN translate(lower(concat_ws(' ',
                            p.name,
                            coalesce(p.display_name, ''),
                            p.sku,
                            coalesce(p.navkolo_id, ''),
                            coalesce(p.slug, ''),
                            coalesce(p.brand, ''),
                            coalesce(p.variant_group, ''),
                            coalesce(p.variant_label, ''),
                            coalesce(cp.full_path, cat.name, ''),
                            coalesce(regexp_replace(p.description_html, '<[^>]+>', ' ', 'g'), ''),
                            coalesce((SELECT string_agg(a.name || ' ' || a.value, ' ') FROM catalog.product_attributes a WHERE a.product_id = p.id), ''),
                            coalesce((SELECT string_agg(coalesce(so.supplier_sku, '') || ' ' || coalesce(so.supplier_name, ''), ' ') FROM accounting.supplier_offers so WHERE so.product_id = p.id), '')
                        )), {normFrom}, {normTo}) ELSE '' END AS search_text,
                        CASE WHEN {hasTerm} THEN translate(lower(concat_ws(' ',
                            p.name,
                            coalesce(p.display_name, ''),
                            coalesce(p.brand, ''),
                            coalesce(cp.full_path, cat.name, '')
                        )), {normFrom}, {normTo}) ELSE '' END AS title_text,
                        GREATEST(0::numeric, COALESCE(
                            CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND {orgId}::uuid IS NOT NULL THEN
                                (SELECT w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END
                                 FROM accounting.warehouse_stock w
                                 WHERE w.org_id = {orgId}::uuid AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = p.id AND w.quantity > 0)
                            END,
                            CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND ps.warehouse_store_id = {effectiveStoreId}::uuid AND ps.warehouse_org_id IS NOT NULL THEN
                                (SELECT w.quantity - coalesce(ps.reserved_quantity, 0)
                                 FROM accounting.warehouse_stock w
                                 WHERE w.org_id = ps.warehouse_org_id AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = p.id)
                            END,
                            CASE WHEN {effectiveStoreId}::uuid IS NOT NULL AND {defaultOrgId}::uuid IS NOT NULL THEN
                                (SELECT w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END
                                 FROM accounting.warehouse_stock w
                                 WHERE w.org_id = {defaultOrgId}::uuid AND w.store_id = {effectiveStoreId}::uuid AND w.product_id = p.id)
                            END,
                            CASE WHEN {effectiveStoreId}::uuid IS NOT NULL THEN
                                (SELECT max(w.quantity - CASE WHEN ps.warehouse_org_id = w.org_id AND ps.warehouse_store_id = w.store_id THEN coalesce(ps.reserved_quantity, 0) ELSE 0 END)
                                 FROM accounting.warehouse_stock w
                                 WHERE w.store_id = {effectiveStoreId}::uuid AND w.product_id = p.id)
                            END,
                            CASE WHEN ps.warehouse_store_id IS NULL THEN coalesce(ps.quantity, 0) - coalesce(ps.reserved_quantity, 0) ELSE 0 END,
                            0
                        )) AS stock
                    FROM catalog.products p
                    LEFT JOIN catalog.categories cat ON cat.id = p.category_id
                    LEFT JOIN cat_paths cp ON cp.id = p.category_id
                    LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                    LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                    WHERE NOT p.is_archived
                      AND ({categoryId}::uuid IS NULL OR p.category_id IN (SELECT id FROM selected_cats))
                ),
                scored AS (
                    SELECT
                        pr.*,
                        CASE WHEN {hasTerm} AND {hasTokens} THEN NOT EXISTS (
                            SELECT 1 FROM unnest({tokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        ) ELSE false END AS all_tokens_match,
                        CASE WHEN {hasTerm} AND {hasAltTokens} THEN NOT EXISTS (
                            SELECT 1 FROM unnest({altTokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        ) ELSE false END AS alt_tokens_match,
                        CASE WHEN {hasTerm} AND {hasTranslitTokens} THEN NOT EXISTS (
                            SELECT 1 FROM unnest({translitTokens}) AS tok
                            WHERE strpos(pr.search_text, tok) = 0
                        ) ELSE false END AS translit_tokens_match,
                        CASE WHEN {hasTerm} AND {hasHomoglyphTokens} THEN NOT EXISTS (
                            SELECT 1 FROM unnest({homoglyphTokens}) AS tok
                            WHERE strpos(translate(pr.search_text, {homoglyphFrom}, {homoglyphTo}), tok) = 0
                        ) ELSE false END AS homoglyph_tokens_match,
                        CASE WHEN {hasTerm} THEN (
                            ({compactCode} <> '' AND length({compactCode}) >= 2 AND strpos(pr.sku_compact, {compactCode}) > 0)
                            OR ({altCompactCode} <> '' AND length({altCompactCode}) >= 2 AND strpos(pr.sku_compact, {altCompactCode}) > 0)
                            OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 2 AND strpos(translate(pr.sku_compact, {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                            OR EXISTS (
                                SELECT 1 FROM catalog.product_attributes a
                                WHERE a.product_id = pr.id
                                  AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc', 'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku')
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
                                      EXISTS (
                                          SELECT 1 FROM unnest({barcodeCandidates}) AS bc
                                          WHERE length(bc) >= 3 AND strpos(replace(lower(so.supplier_sku), ' ', ''), bc) > 0
                                      )
                                      OR ({homoglyphCompact} <> '' AND length({homoglyphCompact}) >= 3 AND strpos(translate(regexp_replace(lower(so.supplier_sku), '[^a-zа-яіїєґ0-9]+', '', 'g'), {homoglyphFrom}, {homoglyphTo}), {homoglyphCompact}) > 0)
                                  )
                            )
                        ) ELSE false END AS code_partial_match,
                        CASE WHEN {hasTerm} THEN GREATEST(
                            CASE WHEN {fuzzyTerm} <> '' THEN word_similarity({fuzzyTerm}, pr.title_text) ELSE 0::real END,
                            CASE WHEN {altFuzzyTerm} <> '' THEN word_similarity({altFuzzyTerm}, pr.title_text) ELSE 0::real END
                        ) ELSE 0::real END AS fuzzy_score
                    FROM prepared pr
                ),
                filtered AS (
                    SELECT * FROM scored s
                    WHERE (NOT {inStockOnly} OR s.stock > 0)
                      AND (NOT {hasTerm}
                           OR s.exact_barcode
                           OR s.exact_sku
                           OR s.all_tokens_match
                           OR s.alt_tokens_match
                           OR s.translit_tokens_match
                           OR s.homoglyph_tokens_match
                           OR s.code_partial_match
                           OR s.fuzzy_score >= {fuzzyThreshold})
                )
                SELECT
                    f.id,
                    f.name,
                    f.sku,
                    f.barcode,
                    f.unit,
                    f.price,
                    f.stock,
                    f.image_url,
                    (f.exact_barcode OR f.exact_sku) AS exact_match,
                    count(*) OVER()::int AS total_count
                FROM filtered f
                ORDER BY
                    CASE WHEN {useRelevance} THEN (CASE WHEN f.exact_barcode THEN 0 ELSE 1 END) END ASC,
                    CASE WHEN {useRelevance} THEN (CASE WHEN f.exact_sku THEN 0 ELSE 1 END) END ASC,
                    CASE WHEN {useRelevance} THEN (CASE WHEN strpos(translate(lower(f.name), {normFrom}, {normTo}), {lower}) = 1 OR ({layoutAlt} <> '' AND strpos(translate(lower(f.name), {normFrom}, {normTo}), {layoutAlt}) = 1) THEN 0 ELSE 1 END) END ASC,
                    CASE WHEN {useRelevance} THEN (CASE WHEN f.all_tokens_match THEN 0 ELSE 1 END) END ASC,
                    CASE WHEN {useRelevance} THEN (CASE WHEN f.alt_tokens_match THEN 0 ELSE 1 END) END ASC,
                    CASE WHEN {useRelevance} THEN (CASE WHEN f.translit_tokens_match THEN 0 ELSE 1 END) END ASC,
                    CASE WHEN {useRelevance} THEN (CASE WHEN f.homoglyph_tokens_match THEN 0 ELSE 1 END) END ASC,
                    CASE WHEN {useRelevance} THEN (CASE WHEN f.code_partial_match THEN 0 ELSE 1 END) END ASC,
                    CASE WHEN {useRelevance} THEN f.fuzzy_score END DESC,
                    CASE WHEN {sortKey} = 'default' THEN (CASE WHEN f.stock > 0 THEN 0 ELSE 1 END) END ASC,
                    CASE WHEN {sortKey} = 'name_asc' THEN lower(f.name) END ASC,
                    CASE WHEN {sortKey} = 'name_desc' THEN lower(f.name) END DESC,
                    CASE WHEN {sortKey} = 'sku_asc' THEN lower(f.sku) END ASC,
                    CASE WHEN {sortKey} = 'sku_desc' THEN lower(f.sku) END DESC,
                    CASE WHEN {sortKey} = 'price_asc' THEN f.price END ASC,
                    CASE WHEN {sortKey} = 'price_desc' THEN f.price END DESC,
                    CASE WHEN {sortKey} = 'stock_desc' THEN f.stock END DESC,
                    CASE WHEN {sortKey} = 'stock_asc' THEN f.stock END ASC,
                    lower(f.name) ASC,
                    f.id ASC
                LIMIT {take} OFFSET {skip}
                """).ToListAsync(ct);

        var rows = await QueryPageAsync(pageSize, offset);
        int total;
        if (rows.Count > 0)
        {
            total = rows[0].TotalCount;
        }
        else if (page > 1)
        {
            var probe = await QueryPageAsync(1, 0);
            total = probe.Count > 0 ? probe[0].TotalCount : 0;
        }
        else
        {
            total = 0;
        }

        var items = rows.Select(r => new PosLookupItemDto(
            r.Id,
            r.Name,
            r.Sku,
            r.Barcode,
            r.Unit,
            r.Price,
            r.Stock,
            r.ImageUrl,
            r.ExactMatch)).ToList();

        return Results.Ok(new PosCatalogPageDto(items, total, page, pageSize));
    }

    private sealed record BarcodeOwnerRow(Guid ProductId, string Name, string Sku);

    private static async Task<IResult> BindBarcodeAsync(
        Guid productId,
        BindPosBarcodeRequest req,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var raw = (req.Barcode ?? string.Empty).Trim();
        if (raw.Length is < 4 or > 64 || raw.Any(char.IsControl) || raw.Contains(' '))
        {
            return ValidationError("barcode", "Штрихкод має містити від 4 до 64 символів без пробілів.");
        }

        var parsed = PosSearchParser.Parse(raw);
        var barcode = parsed.IsBarcodeOnlyIntent && parsed.BarcodeCandidates.Length > 0
            ? parsed.BarcodeCandidates[0]
            : raw;
        var barcodeLower = barcode.ToLowerInvariant();
        var candidates = parsed.BarcodeCandidates.Length > 0 ? parsed.BarcodeCandidates : [barcodeLower];

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var lockKey = $"pos.barcode:{barcodeLower}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);

        var targetExists = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value"
            FROM catalog.products
            WHERE id = {productId} AND NOT is_archived
            """).AnyAsync(ct);
        if (!targetExists)
        {
            return Results.NotFound(new { title = "Товар не знайдено або він в архіві." });
        }

        var owners = await db.Database.SqlQuery<BarcodeOwnerRow>($"""
            SELECT DISTINCT p.id AS product_id, coalesce(nullif(p.display_name, ''), p.name) AS name, p.sku
            FROM catalog.product_attributes a
            JOIN catalog.products p ON p.id = a.product_id
            WHERE NOT p.is_archived
              AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'upc')
              AND replace(lower(trim(a.value)), ' ', '') = ANY({candidates})
            LIMIT 2
            """).ToListAsync(ct);

        var otherOwner = owners.FirstOrDefault(o => o.ProductId != productId);
        if (otherOwner is not null)
        {
            return Conflict($"Штрихкод «{barcode}» уже прив’язано до товару «{otherOwner.Name}» (артикул {otherOwner.Sku}).");
        }

        if (owners.Any(o => o.ProductId == productId))
        {
            await tx.CommitAsync(ct);
            return Results.Ok(new BindPosBarcodeResultDto(productId, barcode, AlreadyPresent: true));
        }

        var minSortOrder = await db.Database.SqlQuery<int>($"""
            SELECT coalesce(min(sort_order), 1)::int AS "Value"
            FROM catalog.product_attributes
            WHERE product_id = {productId}
            """).SingleAsync(ct);

        var attrId = Guid.CreateVersion7();
        var nextSortOrder = minSortOrder <= 0 ? minSortOrder - 1 : 0;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO catalog.product_attributes (id, product_id, name, value, sort_order)
            VALUES ({attrId}, {productId}, 'Штрихкод', {barcode}, {nextSortOrder})
            """, ct);

        audit.Record("pos.barcode_bound", "Product", productId.ToString(), new { barcode });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(new BindPosBarcodeResultDto(productId, barcode, AlreadyPresent: false));
    }

    private static async Task<IResult> CreateSaleAsync(
        CreatePosSaleRequest req,
        HttpContext http,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        ICatalogReservations reservations,
        ICatalogWarehouseSource warehouseSource,
        IOutbox outbox,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (req.Id == Guid.Empty)
            return ValidationError("id", "Некоректний ідентифікатор продажу.");
        if (req.StoreId == Guid.Empty)
            return ValidationError("storeId", "Оберіть склад відвантаження.");
        if (req.Lines is not { Count: > 0 and <= 250 } || req.Lines.Any(l =>
            l is null || l.ProductId == Guid.Empty || l.Quantity is <= 0 or > 1_000_000
            || decimal.Round(l.Quantity, 3) != l.Quantity
            || l.Price is <= 0 or > 100_000_000
            || decimal.Round(l.Price, 2) != l.Price))
            return ValidationError("lines", "Додайте від 1 до 250 товарів із коректною кількістю та ціною (більшою за 0).");
        if (req.DiscountPercent is < 0m or > 50m || decimal.Round(req.DiscountPercent, 2) != req.DiscountPercent)
            return ValidationError("discountPercent", "Знижка має бути в межах від 0% до 50% (до 2 знаків після коми).");
        if (req.CashAmount < 0 || decimal.Round(req.CashAmount, 2) != req.CashAmount)
            return ValidationError("cashAmount", "Сума готівки має бути невід’ємною, до копійки.");
        if (req.CardAmount < 0 || decimal.Round(req.CardAmount, 2) != req.CardAmount)
            return ValidationError("cardAmount", "Сума карткою має бути невід’ємною, до копійки.");
        if (req.DebtAmount < 0 || decimal.Round(req.DebtAmount, 2) != req.DebtAmount)
            return ValidationError("debtAmount", "Сума в борг має бути невід’ємною, до копійки.");
        if (req.GiftCertificateAmount < 0 || decimal.Round(req.GiftCertificateAmount, 2) != req.GiftCertificateAmount)
            return ValidationError("giftCertificateAmount", "Сума сертифікату має бути невід’ємною, до копійки.");
        var certCode = string.IsNullOrWhiteSpace(req.GiftCertificateCode) ? null : req.GiftCertificateCode.Trim().ToUpperInvariant();
        if (req.GiftCertificateAmount > 0m && certCode is null)
            return ValidationError("giftCertificateCode", "Вкажіть код подарункового сертифікату.");
        if (req.GiftCertificateAmount == 0m) certCode = null;
        if (req.DebtAmount > 0m && (req.PartnerId is null || req.PartnerId == Guid.Empty))
            return ValidationError("partnerId", "Продаж у борг можливий лише для контрагента, внесеного в базу. Оберіть клієнта за телефоном або назвою.");
        if (req.Comment is { Length: > 500 })
            return ValidationError("comment", "Коментар має бути до 500 символів.");

        var orderRef = string.IsNullOrWhiteSpace(req.OrderNumber) ? null : req.OrderNumber.Trim();
        if (orderRef is { Length: > 64 })
            return ValidationError("orderNumber", "Некоректний номер замовлення.");

        var computedLines = new List<ComputedSaleLine>(req.Lines.Count);
        foreach (var l in req.Lines)
        {
            var netPrice = req.DiscountPercent > 0m
                ? decimal.Round(l.Price * (100m - req.DiscountPercent) / 100m, 2, MidpointRounding.AwayFromZero)
                : l.Price;
            if (netPrice <= 0m)
                return ValidationError("discountPercent", "Ціна позиції після знижки має бути більшою за 0,01 грн.");

            var grossTotal = decimal.Round(l.Quantity * l.Price, 2, MidpointRounding.AwayFromZero);
            var lineTotal = decimal.Round(l.Quantity * netPrice, 2, MidpointRounding.AwayFromZero);
            computedLines.Add(new ComputedSaleLine(l.ProductId, l.Quantity, l.Price, netPrice, grossTotal, lineTotal));
        }

        var subtotal = computedLines.Sum(l => l.GrossTotal);
        var total = computedLines.Sum(l => l.LineTotal);
        var discountAmount = Math.Max(0m, subtotal - total);
        if (total <= 0m)
            return ValidationError("lines", "Сума продажу має бути більшою за 0.");
        var settledTotal = req.CashAmount + req.CardAmount + req.DebtAmount + req.GiftCertificateAmount;
        if (settledTotal != total)
            return ValidationError("payment", $"Сума оплати ({settledTotal:F2} грн) має дорівнювати сумі чека ({total:F2} грн).");

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        PosRegisterInfo? register = null;
        if (req.RegisterId is { } registerId && registerId != Guid.Empty)
        {
            register = registers.SingleOrDefault(r => r.Id == registerId);
            if (register is null)
                return ValidationError("registerId", "Обраний ПРРО не знайдено.");
            if (req.IssueFiscalReceipt && !register.Enabled)
                return ValidationError("registerId", $"ПРРО «{register.Label}» вимкнено. Увімкніть його або зніміть прапорець фіскального чека.");
        }
        else if (req.IssueFiscalReceipt)
        {
            return ValidationError("registerId", "Оберіть активний ПРРО для видачі фіскального чека.");
        }

        var defaultWh = await warehouseSource.GetDefaultWarehouseAsync(ct);
        var sellingOrgId = register?.OrgId ?? req.OrgId ?? defaultWh?.OrgId;
        if (register is null && (sellingOrgId is null || sellingOrgId == Guid.Empty))
        {
            sellingOrgId = await ResolveFallbackOrgIdAsync(db, registers, activeAccounts: null, ct);
        }

        if (sellingOrgId is not { } orgId || orgId == Guid.Empty)
        {
            return ValidationError(
                "orgId",
                register is not null
                    ? "Для обраного ПРРО не вказано організацію (ФОП). Прив’яжіть ФОП у налаштуваннях ПРРО."
                    : "Не вдалося визначити організацію (ФОП) для продажу. Прив’яжіть ФОП у налаштуваннях ПРРО або оберіть склад за замовчуванням.");
        }

        var orgTaxIds = await LoadOrgTaxIdsAsync(db, ct);
        var now = time.GetUtcNow();
        var today = KyivToday(time);
        var number = $"POS-{today:yyyyMMdd}-{req.Id.ToString("N")[..6].ToUpperInvariant()}";
        var trimmedComment = string.IsNullOrWhiteSpace(req.Comment) ? null : req.Comment.Trim();

        PosSaleResultDto committedResult;
        List<PosReceiptGood> receiptGoods;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var existing = await LoadExistingPosSaleAsync(db, req.Id, forUpdate: true, ct);
            if (existing is not null)
            {
                var storeTitleExisting = await db.Database.SqlQuery<string>(
                    $"SELECT title AS \"Value\" FROM accounting.references WHERE id = {existing.StoreId}").SingleAsync(ct);
                var existingResult = ToSaleResult(existing, storeTitleExisting, orgTaxIds.GetValueOrDefault(existing.OrgId));
                var existingLines = ExtractLineTuplesFromDetails(existing.Details);
                var requestedLines = computedLines.Select(l => (l.ProductId, l.Quantity, l.NetPrice)).ToList();
                var existingOrderId = ExtractPosString(existing.Details, "orderId");
                var orderMatches = orderRef is null
                    ? existingResult.OrderNumber is null
                    : string.Equals(existingResult.OrderNumber, orderRef, StringComparison.OrdinalIgnoreCase)
                      || string.Equals(existingOrderId, orderRef, StringComparison.OrdinalIgnoreCase);

                if (existing.Total != total
                    || existing.OrgId != orgId
                    || existing.StoreId != req.StoreId
                    || existingResult.CashAmount != req.CashAmount
                    || existingResult.CardAmount != req.CardAmount
                    || existingResult.DebtAmount != req.DebtAmount
                    || existingResult.GiftCertificateAmount != req.GiftCertificateAmount
                    || !string.Equals(existingResult.GiftCertificateCode, certCode, StringComparison.OrdinalIgnoreCase)
                    || existingResult.RegisterId != register?.Id
                    || existingResult.IssueFiscalReceipt != req.IssueFiscalReceipt
                    || existingResult.DiscountPercent != req.DiscountPercent
                    || !orderMatches
                    || !existingLines.SequenceEqual(requestedLines))
                {
                    return Conflict("Продаж із таким ідентифікатором уже проведено з іншими реквізитами.");
                }

                await tx.CommitAsync(ct);
                return Results.Ok(existingResult);
            }

            var orgTitle = await db.Database.SqlQuery<string>($"""
                SELECT title AS "Value" FROM accounting.references WHERE id = {orgId} AND kind = 'organization'
                """).SingleOrDefaultAsync(ct);
            if (orgTitle is null)
                return ValidationError("orgId", "Організацію (ФОП) не знайдено.");

            var storeTitle = await db.Database.SqlQuery<string>($"""
                SELECT title AS "Value" FROM accounting.references WHERE id = {req.StoreId} AND kind = 'store'
                """).SingleOrDefaultAsync(ct);
            if (storeTitle is null)
                return ValidationError("storeId", "Склад не знайдено.");

            PickupOrderRow? pickupOrder = null;
            Guid[] reservedOrderProductIds = [];
            if (orderRef is not null)
            {
                Guid? parsedOrderGuid = Guid.TryParse(orderRef, out var g) ? g : null;
                pickupOrder = (await db.Database.SqlQuery<PickupOrderRow>($"""
                    SELECT id, number, status, payment_status, delivery_method, refunded_amount, customer_name, customer_phone
                    FROM ordering.orders
                    WHERE number = {orderRef} OR ({parsedOrderGuid}::uuid IS NOT NULL AND id = {parsedOrderGuid}::uuid)
                    FOR UPDATE
                    """).ToListAsync(ct)).SingleOrDefault();

                if (pickupOrder is null)
                    return ValidationError("orderNumber", $"Замовлення «{orderRef}» не знайдено.");
                if (!string.Equals(pickupOrder.DeliveryMethod, "Pickup", StringComparison.OrdinalIgnoreCase))
                    return Conflict($"Замовлення {pickupOrder.Number} оформлено з доставкою, а не самовивозом.");
                if (pickupOrder.Status == "Cancelled")
                    return Conflict($"Замовлення {pickupOrder.Number} скасовано і не може бути видане через касу.");
                if (pickupOrder.Status == "Completed")
                    return Conflict($"Замовлення {pickupOrder.Number} уже завершено.");
                if (pickupOrder.Status == "Shipped")
                    return Conflict($"Замовлення {pickupOrder.Number} уже відвантажено зі складу — завершіть його у картці замовлення.");
                if (pickupOrder.Status == "Paid")
                    return Conflict($"Замовлення {pickupOrder.Number} уже оплачене — завершіть видачу у картці замовлення, щоб уникнути подвійної оплати.");
                if (pickupOrder.Status is not ("New" or "AwaitingConfirmation" or "Confirmed" or "AwaitingPayment" or "ReadyForPickup"))
                    return Conflict($"Замовлення {pickupOrder.Number} перебуває у статусі «{pickupOrder.Status}» і не може бути видане через касу.");
                if (pickupOrder.PaymentStatus is "Succeeded" or "PartiallyRefunded" or "Refunded"
                    || pickupOrder.PaymentStatus is not ("NotRequired" or "Pending" or "Failed")
                    || pickupOrder.RefundedAmount > 0m)
                    return Conflict($"Замовлення {pickupOrder.Number} уже оплачене або має повернення — завершіть видачу у картці замовлення, щоб уникнути подвійної оплати.");

                var hasExistingPaymentOrRefund = await db.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value"
                    FROM ordering.order_refunds
                    WHERE order_id = {pickupOrder.Id} AND status <> 'Failed'
                    UNION ALL
                    SELECT 1 AS "Value"
                    FROM ordering.order_manual_payments
                    WHERE order_id = {pickupOrder.Id}
                    LIMIT 1
                    """).AnyAsync(ct);
                if (hasExistingPaymentOrRefund)
                    return Conflict($"За замовленням {pickupOrder.Number} уже зафіксовано оплату або повернення.");

                var alreadyConsumed = await db.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value"
                    FROM catalog.stock_reservations
                    WHERE order_id = {pickupOrder.Id} AND consumed AND quantity > 0
                    LIMIT 1
                    """).AnyAsync(ct);
                if (alreadyConsumed)
                    return Conflict($"Залишки за замовленням {pickupOrder.Number} уже списано зі складу — завершіть видачу у картці замовлення.");

                var existingPosForOrder = await db.Database.SqlQuery<string>($"""
                    SELECT number AS "Value"
                    FROM accounting.documents
                    WHERE source_account = 'polivalko-native'
                      AND entity_type = 'invoice'
                      AND kind = 'out'
                      AND status = 'posted'
                      AND details->>'origin' = 'pos'
                      AND details->'pos'->>'orderId' = {pickupOrder.Id.ToString()}
                    LIMIT 1
                    """).SingleOrDefaultAsync(ct);
                if (existingPosForOrder is not null)
                    return Conflict($"Замовлення {pickupOrder.Number} уже видано чеком {existingPosForOrder}.");

                reservedOrderProductIds = await db.Database.SqlQuery<Guid>($"""
                    SELECT DISTINCT product_id AS "Value"
                    FROM catalog.stock_reservations
                    WHERE order_id = {pickupOrder.Id} AND NOT released AND NOT consumed
                    """).ToArrayAsync(ct);
            }

            AccountLockInfo? cashAccount = null;
            if (req.CashAmount > 0)
            {
                cashAccount = await ResolveMoneyAccountAsync(db, orgId, "cash", req.CashAccountId, today, ct);
                if (cashAccount is null)
                    return Conflict($"У організації «{orgTitle}» не знайдено активної готівкової каси на дату {today:yyyy-MM-dd}. Додайте касу в розділі «Каси й рахунки».");
            }

            AccountLockInfo? bankAccount = null;
            if (req.CardAmount > 0)
            {
                bankAccount = await ResolveMoneyAccountAsync(db, orgId, "bank", req.BankAccountId, today, ct);
                if (bankAccount is null)
                    return Conflict($"У організації «{orgTitle}» не знайдено активного банківського рахунку на дату {today:yyyy-MM-dd}. Додайте рахунок в розділі «Каси й рахунки».");
            }

            var partner = await ResolveOrCreatePartnerAsync(db, req.PartnerId, audit, ct);
            if (partner is null)
                return ValidationError("partnerId", "Обраного контрагента не знайдено.");
            if (req.DebtAmount > 0m && string.Equals(partner.Title.Trim(), WalkInPartnerName, StringComparison.OrdinalIgnoreCase))
                return ValidationError("partnerId", "Продаж у борг заборонено для «Кінцевого споживача». Оберіть клієнта з бази.");

            GiftCertificateLockRow? redeemedCert = null;
            if (req.GiftCertificateAmount > 0m && certCode is not null)
            {
                redeemedCert = (await db.Database.SqlQuery<GiftCertificateLockRow>($"""
                    SELECT id, code, remaining_amount, status, expires_on
                    FROM accounting.gift_certificates
                    WHERE lower(code) = lower({certCode})
                    FOR UPDATE
                    """).ToListAsync(ct)).SingleOrDefault();
                if (redeemedCert is null)
                    return ValidationError("giftCertificateCode", $"Подарунковий сертифікат «{certCode}» не знайдено.");
                if (redeemedCert.Status == "cancelled")
                    return Conflict($"Сертифікат «{redeemedCert.Code}» анульовано.");
                if (redeemedCert.Status == "redeemed" || redeemedCert.RemainingAmount <= 0m)
                    return Conflict($"Сертифікат «{redeemedCert.Code}» уже повністю використано.");
                if (redeemedCert.ExpiresOn is { } certExp && certExp < today)
                    return Conflict($"Термін дії сертифікату «{redeemedCert.Code}» закінчився ({certExp:dd.MM.yyyy}).");
                if (req.GiftCertificateAmount > redeemedCert.RemainingAmount)
                    return Conflict($"Сума списання ({req.GiftCertificateAmount:F2} грн) перевищує залишок сертифікату «{redeemedCert.Code}» ({redeemedCert.RemainingAmount:F2} грн).");
                certCode = redeemedCert.Code;
            }

            var resolvedShiftId = req.ShiftId is { } explicitShift && explicitShift != Guid.Empty
                ? explicitShift
                : await PosOperationsEndpoints.FindOpenShiftIdAsync(db, orgId, req.StoreId, register?.Id, ct);

            var distinctProductIds = computedLines.Select(l => l.ProductId).Distinct().ToArray();
            var products = await db.Database.SqlQuery<ProductCatalogRow>($"""
                SELECT id, coalesce(nullif(display_name, ''), name) AS name, sku
                FROM catalog.products
                WHERE id = ANY({distinctProductIds}) AND NOT is_archived
                """).ToDictionaryAsync(p => p.Id, ct);

            if (products.Count != distinctProductIds.Length)
            {
                var hasArchived = await db.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value" FROM catalog.products WHERE id = ANY({distinctProductIds}) AND is_archived
                    """).AnyAsync(ct);
                return ValidationError("lines", hasArchived
                    ? "Архівні товари не можна продавати через касу."
                    : "Один із товарів не знайдено в каталозі.");
            }

            // Acquire all product_stock locks upfront in deterministic global order to prevent AB-BA deadlocks across orgs and pickup orders.
            var allLockProductIds = distinctProductIds
                .Concat(reservedOrderProductIds)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();
            await reservations.LockAsync(allLockProductIds, ct);

            // If fulfilling an online pickup order, release its active stock reservations BEFORE checking/deducting stock
            // so stock is deducted ONCE by this POS sale and can never be double-deducted later.
            if (pickupOrder is not null)
            {
                await reservations.ReleaseAsync(pickupOrder.Id, ct);
                await db.SaveChangesAsync(ct);
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE catalog.stock_reservations
                    SET consumed = true, released = true
                    WHERE order_id = {pickupOrder.Id}
                    """, ct);
            }

            // Aggregate needed quantity per product and determine stock owner org on the selected store.
            var neededByProduct = computedLines
                .GroupBy(l => l.ProductId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

            var whCandidates = await db.Database.SqlQuery<WarehouseStockCandidate>($"""
                SELECT org_id, product_id, quantity
                FROM accounting.warehouse_stock
                WHERE store_id = {req.StoreId} AND product_id = ANY({distinctProductIds})
                """).ToListAsync(ct);

            var catStocks = await db.Database.SqlQuery<CatalogStockRow>($"""
                SELECT product_id, quantity, reserved_quantity, warehouse_org_id, warehouse_store_id
                FROM catalog.product_stock
                WHERE product_id = ANY({distinctProductIds})
                """).ToDictionaryAsync(s => s.ProductId, ct);

            var whByProduct = whCandidates
                .GroupBy(w => w.ProductId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var warehouseAssignments = new Dictionary<Guid, List<(Guid ProductId, decimal Qty)>>();
            var unlinkedDeductions = new List<(Guid ProductId, decimal Qty)>();

            foreach (var (productId, needed) in neededByProduct.OrderBy(kv => kv.Key))
            {
                var productTitle = products[productId].Name;
                var candidates = whByProduct.GetValueOrDefault(productId, []);
                catStocks.TryGetValue(productId, out var catStock);

                Guid? chosenStockOrg = null;
                decimal? availableFor(WarehouseStockCandidate c) =>
                    c.Quantity - (catStock is not null && catStock.WarehouseOrgId == c.OrgId && catStock.WarehouseStoreId == req.StoreId
                        ? catStock.ReservedQuantity : 0m);

                // Priority: 1) Selling FOP's own stock on store, 2) Product's linked shop warehouse org on store,
                // 3) Default shared warehouse org on store, 4) Any org with sufficient stock on store.
                var own = candidates.SingleOrDefault(c => c.OrgId == orgId);
                if (own is not null && availableFor(own) >= needed)
                {
                    chosenStockOrg = own.OrgId;
                }
                else if (catStock?.WarehouseStoreId == req.StoreId && catStock.WarehouseOrgId is { } linkedOrgId
                    && candidates.SingleOrDefault(c => c.OrgId == linkedOrgId) is { } linkedRow
                    && availableFor(linkedRow) >= needed)
                {
                    chosenStockOrg = linkedRow.OrgId;
                }
                else if (defaultWh?.StoreId == req.StoreId
                    && candidates.SingleOrDefault(c => c.OrgId == defaultWh.OrgId) is { } defaultRow
                    && availableFor(defaultRow) >= needed)
                {
                    chosenStockOrg = defaultRow.OrgId;
                }
                else
                {
                    var anyEnough = candidates
                        .OrderByDescending(c => availableFor(c))
                        .ThenBy(c => c.OrgId)
                        .FirstOrDefault(c => availableFor(c) >= needed);
                    if (anyEnough is not null)
                    {
                        chosenStockOrg = anyEnough.OrgId;
                    }
                }

                if (chosenStockOrg is { } stockOrg)
                {
                    if (!warehouseAssignments.TryGetValue(stockOrg, out var list))
                    {
                        list = [];
                        warehouseAssignments[stockOrg] = list;
                    }
                    list.Add((productId, needed));
                }
                else if (catStock is not null && catStock.WarehouseStoreId is null && candidates.All(c => c.Quantity <= 0)
                    && catStock.Quantity - catStock.ReservedQuantity >= needed)
                {
                    unlinkedDeductions.Add((productId, needed));
                }
                else
                {
                    var bestAvail = candidates.Count > 0
                        ? candidates.Max(c => Math.Max(0m, availableFor(c) ?? 0m))
                        : catStock is not null && catStock.WarehouseStoreId is null
                            ? Math.Max(0m, catStock.Quantity - catStock.ReservedQuantity)
                            : 0m;
                    return Conflict($"Недостатньо товару «{productTitle}» на складі «{storeTitle}». Доступно {bestAvail.ToString("0.###", CultureInfo.InvariantCulture)}.");
                }
            }

            // Build document payload compatible with AccountingEntry / InvoiceWorkflow / printDocuments.
            var positions = computedLines.Select(l => new
            {
                product = new { id = l.ProductId, title = products[l.ProductId].Name, sku = products[l.ProductId].Sku },
                store = new { external_id = req.StoreId.ToString(), title = storeTitle },
                quantity = l.Quantity,
                price = l.NetPrice,
                listPrice = l.ListPrice,
                total = l.LineTotal,
            }).ToList();

            var draftRequest = new NewDraft(
                req.Id,
                partner.Id,
                "out",
                number,
                today,
                orgId.ToString(),
                req.StoreId.ToString(),
                computedLines.Select(l => new NewLine(l.ProductId, l.Quantity, l.NetPrice)).ToList());

            var stockOrgsMap = warehouseAssignments
                .SelectMany(kv => kv.Value.Select(item => new KeyValuePair<string, Guid>(item.ProductId.ToString(), kv.Key)))
                .ToDictionary(kv => kv.Key, kv => kv.Value);
            var unlinkedDeductionsMap = unlinkedDeductions
                .ToDictionary(item => item.ProductId.ToString(), item => item.Qty);

            var detailsJson = JsonSerializer.Serialize(new
            {
                origin = "pos",
                request = draftRequest,
                products = positions,
                pos = new
                {
                    registerId = register?.Id,
                    registerLabel = register?.Label,
                    fiscalNumber = register?.FiscalNumber,
                    shiftId = resolvedShiftId,
                    cashAmount = req.CashAmount,
                    cardAmount = req.CardAmount,
                    debtAmount = req.DebtAmount,
                    giftCertificateCode = certCode,
                    giftCertificateAmount = req.GiftCertificateAmount,
                    cashAccountId = cashAccount?.Id,
                    bankAccountId = bankAccount?.Id,
                    subtotal,
                    discountPercent = req.DiscountPercent,
                    discountAmount,
                    issueFiscalReceipt = req.IssueFiscalReceipt,
                    comment = trimmedComment,
                    orderId = pickupOrder?.Id,
                    orderNumber = pickupOrder?.Number,
                    createdAt = now,
                    stockOrgs = stockOrgsMap.Count > 0 ? stockOrgsMap : null,
                    unlinkedDeductions = unlinkedDeductionsMap.Count > 0 ? unlinkedDeductionsMap : null,
                },
            });

            var insertedDoc = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    organization_id, organization, store_ids, partner_ref, partner_title,
                    currency, total, details, native_partner_id, native_org_id, native_store_id)
                VALUES(
                    {req.Id}, 'polivalko-native', {req.Id.ToString()}, 'invoice', 'out', {number}, {today}, 'posted',
                    {orgId.ToString()}, {orgTitle}, ARRAY[{req.StoreId.ToString()}], {partner.SourceId}, {partner.Title},
                    'UAH', {total}, {detailsJson}::jsonb, {partner.Id}, {orgId}, {req.StoreId})
                ON CONFLICT (id) DO NOTHING
                """, ct);

            if (insertedDoc == 0)
                return Conflict("Продаж із таким ідентифікатором уже існує.");

            // Deduct warehouse stock atomically in deterministic order.
            var totalSynced = 0;
            foreach (var stockOrg in warehouseAssignments.Keys.OrderBy(k => k))
            {
                var items = warehouseAssignments[stockOrg].OrderBy(x => x.ProductId).ToList();
                var ids = items.Select(x => x.ProductId).ToArray();
                var lockConflict = await StockPosting.LockAsync(db, reservations, stockOrg, req.StoreId, ids, today,
                    "Дата продажу передує початковому залишку на цьому складі.", ct);
                if (lockConflict is not null) return Conflict(lockConflict);

                var currentQty = await StockPosting.QuantitiesAsync(db, stockOrg, req.StoreId, ids, ct);
                var currentReserved = await StockPosting.ReservedAsync(db, stockOrg, req.StoreId, ids, ct);
                foreach (var (productId, qty) in items)
                {
                    var avail = currentQty.GetValueOrDefault(productId) - currentReserved.GetValueOrDefault(productId);
                    if (avail < qty)
                        return Conflict($"Недостатньо товару «{products[productId].Name}» на складі «{storeTitle}». Доступно {Math.Max(0m, avail).ToString("0.###", CultureInfo.InvariantCulture)}.");
                }

                var deltas = items.Select(x => -x.Qty).ToArray();
                var (applied, synced) = await StockPosting.ApplyAsync(db, req.Id, stockOrg, req.StoreId, ids, deltas, ct);
                if (!applied) return Conflict(StockPosting.ShopConflict);
                totalSynced += synced;
            }

            if (unlinkedDeductions.Count > 0)
            {
                foreach (var (productId, qty) in unlinkedDeductions.OrderBy(x => x.ProductId))
                {
                    var updated = await db.Database.ExecuteSqlAsync($"""
                        UPDATE catalog.product_stock
                        SET quantity = quantity - {qty}, updated_at = now()
                        WHERE product_id = {productId}
                          AND warehouse_store_id IS NULL
                          AND quantity - {qty} >= reserved_quantity
                        """, ct);
                    if (updated != 1)
                        return Conflict($"Недостатньо товару «{products[productId].Name}» в каталозі.");
                    totalSynced++;
                }
            }

            if (totalSynced > 0)
            {
                outbox.Enqueue(new StockAvailabilityChanged());
            }

            // Record payments in invoice_payments + money_transactions on the FOP's accounts.
            var staffName = http.User.StaffName();
            if (req.CashAmount > 0 && cashAccount is not null)
            {
                await RecordPosMoneyMovementAsync(
                    db, req.Id, today, req.CashAmount, isInflow: true, "cash", cashAccount,
                    "Оплата від клієнта", $"{number} (Готівка)", staffName, ct);
            }

            if (req.CardAmount > 0 && bankAccount is not null)
            {
                await RecordPosMoneyMovementAsync(
                    db, req.Id, today, req.CardAmount, isInflow: true, "bank", bankAccount,
                    "Оплата від клієнта", $"{number} (Картка)", staffName, ct);
            }

            if (redeemedCert is not null && req.GiftCertificateAmount > 0m)
            {
                var nextRemaining = redeemedCert.RemainingAmount - req.GiftCertificateAmount;
                var nextStatus = nextRemaining == 0m ? "redeemed" : "active";
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.gift_certificates
                    SET remaining_amount = {nextRemaining}, status = {nextStatus}
                    WHERE id = {redeemedCert.Id}
                    """, ct);

                var redemptionId = Guid.CreateVersion7(now);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.gift_certificate_redemptions(id, certificate_id, sale_document_id, amount, redeemed_at, redeemed_by)
                    VALUES ({redemptionId}, {redeemedCert.Id}, {req.Id}, {req.GiftCertificateAmount}, {now}, {staffName})
                    """, ct);
            }

            // Mark linked online pickup order as Completed + Paid without re-triggering stock consumption or duplicate fiscal receipt.
            if (pickupOrder is not null)
            {
                var pickupReason = $"Видано через касу (POS · {number})";
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE ordering.orders
                    SET status = 'Completed', payment_status = 'Succeeded'
                    WHERE id = {pickupOrder.Id}
                    """, ct);

                var changeId = Guid.CreateVersion7(now);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO ordering.order_status_changes(id, order_id, "from", "to", at, by, reason)
                    VALUES ({changeId}, {pickupOrder.Id}, {pickupOrder.Status}, 'Completed', {now}, {staffName}, {pickupReason})
                    """, ct);

                audit.Record("order.status_changed", "Order", pickupOrder.Number, new
                {
                    from = pickupOrder.Status,
                    to = "Completed",
                    reason = pickupReason,
                    posDocumentId = req.Id,
                    posNumber = number,
                });
            }

            audit.Record("pos.sale_completed", "AccountingDocument", req.Id.ToString(), new
            {
                number,
                subtotal,
                discountPercent = req.DiscountPercent,
                discountAmount,
                total,
                req.CashAmount,
                req.CardAmount,
                req.DebtAmount,
                giftCertificateCode = certCode,
                req.GiftCertificateAmount,
                shiftId = resolvedShiftId,
                orgId,
                req.StoreId,
                registerId = register?.Id,
                req.IssueFiscalReceipt,
                orderNumber = pickupOrder?.Number,
            });

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            receiptGoods = computedLines.Select(l => new PosReceiptGood(
                string.IsNullOrWhiteSpace(products[l.ProductId].Sku) ? l.ProductId.ToString("N")[..8] : products[l.ProductId].Sku,
                products[l.ProductId].Name,
                l.Quantity,
                l.NetPrice)).ToList();

            var resultLines = computedLines.Select(l => new PosReturnLineDto(
                l.ProductId,
                products[l.ProductId].Name,
                products[l.ProductId].Sku,
                l.Quantity,
                l.NetPrice,
                l.LineTotal)).ToList();

            committedResult = new PosSaleResultDto(
                req.Id,
                number,
                today,
                total,
                req.CashAmount,
                req.CardAmount,
                orgId,
                orgTitle,
                req.StoreId,
                storeTitle,
                partner.Id,
                partner.Title,
                register?.Id,
                req.IssueFiscalReceipt,
                FiscalReceipt: null,
                FiscalError: null,
                Subtotal: subtotal,
                DiscountPercent: req.DiscountPercent,
                DiscountAmount: discountAmount,
                OrganizationTaxId: orgTaxIds.GetValueOrDefault(orgId),
                OrderNumber: pickupOrder?.Number,
                CreatedAt: now,
                Lines: resultLines,
                PartnerPhone: partner.Phone,
                DebtAmount: req.DebtAmount,
                GiftCertificateCode: certCode,
                GiftCertificateAmount: req.GiftCertificateAmount,
                ShiftId: resolvedShiftId);
        }

        if (!req.IssueFiscalReceipt || register is null)
        {
            return Results.Ok(committedResult);
        }

        var (fiscalReceipt, fiscalError) = await TryIssueAndPersistFiscalReceiptAsync(
            db, fiscalPos, audit, req.Id, number, register, receiptGoods,
            req.CashAmount, req.CardAmount, req.GiftCertificateAmount, req.DebtAmount, isReturn: false, ct);

        return Results.Ok(committedResult with
        {
            FiscalReceipt = fiscalReceipt,
            FiscalError = fiscalError,
        });
    }

    private static async Task<IResult> RetryFiscalizeAsync(
        Guid id,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        CancellationToken ct)
    {
        var existing = await LoadExistingPosSaleAsync(db, id, forUpdate: false, ct);
        if (existing is null) return Results.NotFound();

        var storeTitle = await db.Database.SqlQuery<string>(
            $"SELECT title AS \"Value\" FROM accounting.references WHERE id = {existing.StoreId}").SingleAsync(ct);
        var orgTaxIds = await LoadOrgTaxIdsAsync(db, ct);

        var current = ToSaleResult(existing, storeTitle, orgTaxIds.GetValueOrDefault(existing.OrgId));
        if (current.FiscalReceipt is { FiscalCode: not null })
        {
            return Results.Ok(current);
        }

        if (current.RegisterId is not { } registerId || registerId == Guid.Empty)
        {
            return Conflict("Для цього продажу не прив’язано ПРРО.");
        }

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var register = registers.SingleOrDefault(r => r.Id == registerId);
        if (register is null)
            return Conflict("ПРРО, з якого оформлювався продаж, більше не знайдено.");

        var goods = ExtractGoodsFromDetails(existing.Details);
        if (goods.Count == 0)
            return Conflict("У документі відсутні товарні позиції для фіскалізації.");

        var (fiscalReceipt, fiscalError) = await TryIssueAndPersistFiscalReceiptAsync(
            db, fiscalPos, audit, id, existing.Number, register, goods,
            current.CashAmount, current.CardAmount, current.GiftCertificateAmount, current.DebtAmount, isReturn: false, ct);

        return Results.Ok(current with
        {
            FiscalReceipt = fiscalReceipt,
            FiscalError = fiscalError,
        });
    }

    private static async Task<IResult> CreateReturnAsync(
        Guid id,
        CreatePosReturnRequest req,
        HttpContext http,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        ICatalogReservations reservations,
        IOutbox outbox,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (id == Guid.Empty)
            return ValidationError("saleId", "Некоректний ідентифікатор продажу.");
        if (req.Id == Guid.Empty)
            return ValidationError("id", "Некоректний ідентифікатор повернення.");
        if (req.Lines is not { Count: > 0 and <= 250 } || req.Lines.Any(l =>
            l is null || l.ProductId == Guid.Empty || l.Quantity is <= 0 or > 1_000_000
            || decimal.Round(l.Quantity, 3) != l.Quantity))
            return ValidationError("lines", "Вкажіть від 1 до 250 позицій повернення з коректною кількістю.");
        if (req.Lines.Select(l => l.ProductId).Distinct().Count() != req.Lines.Count)
            return ValidationError("lines", "Кожен товар може бути вказаний у поверненні лише один раз.");
        if (req.CashAmount < 0 || decimal.Round(req.CashAmount, 2) != req.CashAmount)
            return ValidationError("cashAmount", "Сума готівки має бути невід’ємною, до копійки.");
        if (req.CardAmount < 0 || decimal.Round(req.CardAmount, 2) != req.CardAmount)
            return ValidationError("cardAmount", "Сума карткою має бути невід’ємною, до копійки.");
        if (req.DebtOffsetAmount < 0 || decimal.Round(req.DebtOffsetAmount, 2) != req.DebtOffsetAmount)
            return ValidationError("debtOffsetAmount", "Сума списання боргу має бути невід’ємною, до копійки.");
        if (req.Reason is { Length: > 500 })
            return ValidationError("reason", "Причина повернення має бути до 500 символів.");

        var trimmedReason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var orgTaxIds = await LoadOrgTaxIdsAsync(db, ct);
        var now = time.GetUtcNow();
        var today = KyivToday(time);
        var returnNumber = $"RET-{today:yyyyMMdd}-{req.Id.ToString("N")[..6].ToUpperInvariant()}";

        PosReturnResultDto committedResult;
        PosRegisterInfo? chosenRegister;
        List<PosReceiptGood> receiptGoods;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // Lock original POS sale document FIRST to serialize all concurrent partial returns against the same sale.
            var sale = await LoadExistingPosSaleAsync(db, id, forUpdate: true, ct);
            if (sale is null) return Results.NotFound();

            var storeTitle = await db.Database.SqlQuery<string>(
                $"SELECT title AS \"Value\" FROM accounting.references WHERE id = {sale.StoreId}").SingleAsync(ct);
            var orgTaxId = orgTaxIds.GetValueOrDefault(sale.OrgId);

            // Check idempotent retry for req.Id before checking remaining qty.
            var existingReturn = await LoadExistingPosReturnAsync(db, req.Id, forUpdate: true, ct);
            if (existingReturn is not null)
            {
                var existingResult = ToReturnResult(existingReturn, sale.Number, storeTitle, orgTaxId);
                var existingPairs = existingResult.Lines
                    .OrderBy(l => l.ProductId)
                    .Select(l => (l.ProductId, l.Quantity))
                    .ToList();
                var requestedPairs = req.Lines
                    .OrderBy(l => l.ProductId)
                    .Select(l => (l.ProductId, l.Quantity))
                    .ToList();

                if (existingResult.SaleDocumentId != id
                    || existingResult.CashAmount != req.CashAmount
                    || existingResult.CardAmount != req.CardAmount
                    || existingResult.DebtOffsetAmount != req.DebtOffsetAmount
                    || existingResult.IssueFiscalReceipt != req.IssueFiscalReceipt
                    || !existingPairs.SequenceEqual(requestedPairs))
                {
                    return Conflict("Повернення з таким ідентифікатором уже проведено з іншими реквізитами.");
                }

                await tx.CommitAsync(ct);
                return Results.Ok(existingResult);
            }

            if (sale.Status != "posted")
                return Conflict("Повернення можливе лише для проведеного касового продажу.");

            var saleOrderId = ExtractPosGuid(sale.Details, "orderId");
            LinkedOrderForReturnRow? linkedOrder = null;
            List<LinkedOrderItemRow> linkedOrderItems = [];
            List<ExistingOrderRefundRow> existingOrderRefunds = [];
            List<ExistingOrderRefundLineRow> existingOrderRefundLines = [];
            if (saleOrderId is { } linkedOrderId)
            {
                linkedOrder = (await db.Database.SqlQuery<LinkedOrderForReturnRow>($"""
                    SELECT id, number, status, payment_method, payment_status, total, refunded_amount
                    FROM ordering.orders
                    WHERE id = {linkedOrderId}
                    FOR UPDATE
                    """).ToListAsync(ct)).SingleOrDefault();

                if (linkedOrder is not null)
                {
                    linkedOrderItems = await db.Database.SqlQuery<LinkedOrderItemRow>($"""
                        SELECT id, product_id, quantity, unit_price, line_total
                        FROM ordering.order_items
                        WHERE order_id = {linkedOrder.Id}
                        ORDER BY id
                        """).ToListAsync(ct);

                    existingOrderRefunds = await db.Database.SqlQuery<ExistingOrderRefundRow>($"""
                        SELECT id, amount
                        FROM ordering.order_refunds
                        WHERE order_id = {linkedOrder.Id} AND status <> 'Failed'
                        """).ToListAsync(ct);

                    existingOrderRefundLines = await db.Database.SqlQuery<ExistingOrderRefundLineRow>($"""
                        SELECT l.refund_id, l.order_item_id, i.product_id, l.quantity, l.amount
                        FROM ordering.order_refund_lines l
                        JOIN ordering.order_refunds r ON r.id = l.refund_id
                        JOIN ordering.order_items i ON i.id = l.order_item_id
                        WHERE r.order_id = {linkedOrder.Id} AND r.status <> 'Failed'
                        """).ToListAsync(ct);
                }
            }

            var saleLines = ParseProductLines(sale.Details)
                .GroupBy(l => l.ProductId)
                .ToDictionary(
                    g => g.Key,
                    g =>
                    {
                        var first = g.First();
                        var totalQty = g.Sum(x => x.Quantity);
                        var totalSum = g.Sum(x => x.Total);
                        var avgPrice = g.Select(x => x.Price).Distinct().Count() == 1
                            ? first.Price
                            : decimal.Round(totalSum / totalQty, 2, MidpointRounding.AwayFromZero);
                        return new ParsedProductLine(first.ProductId, first.Name, first.Sku, totalQty, avgPrice, first.ListPrice, totalSum);
                    });

            var priorReturnRows = await db.Database.SqlQuery<PriorPosReturnRow>($"""
                SELECT id, coalesce(total, 0) AS total, details::text AS details
                FROM accounting.documents
                WHERE source_account = 'polivalko-native'
                  AND lower(parent_ref) = lower({id.ToString()})
                  AND parent_kind = 'invoice'
                  AND entity_type = 'customerReturn'
                  AND kind = 'customerReturn'
                  AND status = 'posted'
                """).ToListAsync(ct);

            var returnedSoFar = new Dictionary<Guid, decimal>();
            var posSyncedOrderRefundIds = new HashSet<Guid>();
            var priorPosReturnedTotal = 0m;
            foreach (var pr in priorReturnRows)
            {
                priorPosReturnedTotal += pr.Total;
                posSyncedOrderRefundIds.Add(pr.Id);
                if (ExtractPosGuid(pr.Details, "orderRefundId") is { } syncedRefundId)
                {
                    posSyncedOrderRefundIds.Add(syncedRefundId);
                }

                foreach (var pl in ParseProductLines(pr.Details))
                {
                    returnedSoFar[pl.ProductId] = returnedSoFar.GetValueOrDefault(pl.ProductId) + pl.Quantity;
                }
            }

            var externalRefundedAmount = existingOrderRefunds
                .Where(r => !posSyncedOrderRefundIds.Contains(r.Id))
                .Sum(r => r.Amount);
            var externalReturnedByProduct = existingOrderRefundLines
                .Where(l => !posSyncedOrderRefundIds.Contains(l.RefundId))
                .GroupBy(l => l.ProductId)
                .ToDictionary(g => g.Key, g => (decimal)g.Sum(x => x.Quantity));
            var allOrderRefundedByItemId = existingOrderRefundLines
                .GroupBy(l => l.OrderItemId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
            var linkedOrderItemsByProduct = linkedOrderItems
                .GroupBy(i => i.ProductId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var returnLines = new List<PosReturnLineDto>(req.Lines.Count);
            foreach (var reqLine in req.Lines)
            {
                if (!saleLines.TryGetValue(reqLine.ProductId, out var sold))
                    return ValidationError("lines", "Один із товарів не входить до складу вихідного продажу.");

                if (linkedOrder is not null
                    && linkedOrderItemsByProduct.ContainsKey(reqLine.ProductId)
                    && decimal.Truncate(reqLine.Quantity) != reqLine.Quantity)
                {
                    return ValidationError("lines", $"Кількість повернення для товару замовлення «{sold.Name}» має бути цілим числом.");
                }

                var alreadyReturned = returnedSoFar.GetValueOrDefault(reqLine.ProductId)
                    + externalReturnedByProduct.GetValueOrDefault(reqLine.ProductId);
                var remaining = sold.Quantity - alreadyReturned;
                if (reqLine.Quantity > remaining)
                {
                    return Conflict(
                        $"Кількість повернення для «{sold.Name}» ({reqLine.Quantity.ToString("0.###", CultureInfo.InvariantCulture)}) перевищує залишок до повернення ({Math.Max(0m, remaining).ToString("0.###", CultureInfo.InvariantCulture)}).");
                }

                var lineTotal = decimal.Round(reqLine.Quantity * sold.Price, 2, MidpointRounding.AwayFromZero);
                returnLines.Add(new PosReturnLineDto(sold.ProductId, sold.Name, sold.Sku, reqLine.Quantity, sold.Price, lineTotal));
            }

            var returnTotal = returnLines.Sum(l => l.Total);
            if (returnTotal <= 0m)
                return ValidationError("lines", "Сума повернення має бути більшою за 0.");
            var returnSettled = req.CashAmount + req.CardAmount + req.DebtOffsetAmount;
            if (returnSettled != returnTotal)
                return ValidationError("payment", $"Сума повернення ({returnSettled:F2} грн) має дорівнювати сумі позицій ({returnTotal:F2} грн).");
            if (priorPosReturnedTotal + externalRefundedAmount + returnTotal > sale.Total)
            {
                var remainingPaid = Math.Max(0m, sale.Total - priorPosReturnedTotal - externalRefundedAmount);
                return Conflict($"Сума повернення ({returnTotal:F2} грн) перевищує залишок за чеком ({remainingPaid:F2} грн).");
            }

            var currentSaleDue = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(due, 0) AS "Value"
                FROM accounting.invoice_operations
                WHERE id = {id}
                """).SingleOrDefaultAsync(ct);

            if (req.DebtOffsetAmount > currentSaleDue)
            {
                return Conflict($"Сума списання боргу ({req.DebtOffsetAmount:F2} грн) перевищує поточний залишок боргу за чеком ({currentSaleDue:F2} грн).");
            }

            var moneyRefund = req.CashAmount + req.CardAmount;
            if (moneyRefund > 0m)
            {
                var actualPaidOnSale = await db.Database.SqlQuery<decimal>($"""
                    SELECT (
                        coalesce((SELECT sum(amount) FROM accounting.invoice_payments WHERE document_id = {id}), 0)
                        + coalesce((SELECT sum(amount) FROM accounting.gift_certificate_redemptions WHERE sale_document_id = {id}), 0)
                    ) AS "Value"
                    """).SingleAsync(ct);

                var priorMoneyRefunded = priorReturnRows.Sum(pr =>
                {
                    var pm = ParsePosMetadata(pr.Details);
                    return pm.CashAmount + pm.CardAmount;
                });

                var maxMoneyRefundable = Math.Max(0m, actualPaidOnSale - priorMoneyRefunded - externalRefundedAmount);
                if (moneyRefund > maxMoneyRefundable)
                {
                    return Conflict(
                        $"Неможливо повернути {moneyRefund:F2} грн коштами: за цим чеком фактично сплачено (за вирахуванням попередніх повернень) лише {maxMoneyRefundable:F2} грн. Неоплачену частину ({currentSaleDue:F2} грн) спишіть із боргу.");
                }
            }

            var saleRegisterId = ExtractPosGuid(sale.Details, "registerId");
            chosenRegister = saleRegisterId is { } srid
                ? registers.SingleOrDefault(r => r.Id == srid)
                : registers.FirstOrDefault(r => r.OrgId == sale.OrgId && r.ActiveInPos && r.Enabled)
                  ?? registers.FirstOrDefault(r => r.OrgId == sale.OrgId && r.Enabled);

            if (req.IssueFiscalReceipt)
            {
                if (chosenRegister is null)
                    return ValidationError("registerId", "Не знайдено ПРРО для видачі фіскального чека повернення.");
                if (!chosenRegister.Enabled)
                    return ValidationError("registerId", $"ПРРО «{chosenRegister.Label}» вимкнено. Увімкніть його або зніміть прапорець фіскального чека.");
            }

            // Prefer the exact cashbox/bank accounts used in the original POS sale on the SAME FOP.
            var origCashAccId = ExtractPosGuid(sale.Details, "cashAccountId");
            var origBankAccId = ExtractPosGuid(sale.Details, "bankAccountId");
            if (origCashAccId is null || origBankAccId is null)
            {
                var origPayments = await db.Database.SqlQuery<SalePaymentAccountRow>($"""
                    SELECT method, account_id
                    FROM accounting.invoice_payments
                    WHERE document_id = {id} AND account_id IS NOT NULL
                    """).ToListAsync(ct);
                origCashAccId ??= origPayments.FirstOrDefault(p => p.Method == "cash")?.AccountId;
                origBankAccId ??= origPayments.FirstOrDefault(p => p.Method == "bank")?.AccountId;
            }

            AccountLockInfo? cashAccount = null;
            if (req.CashAmount > 0)
            {
                cashAccount = origCashAccId.HasValue
                    ? await ResolveMoneyAccountAsync(db, sale.OrgId, "cash", origCashAccId, today, ct)
                      ?? await ResolveMoneyAccountAsync(db, sale.OrgId, "cash", null, today, ct)
                    : await ResolveMoneyAccountAsync(db, sale.OrgId, "cash", null, today, ct);
                if (cashAccount is null)
                    return Conflict($"У організації «{sale.Organization}» не знайдено активної готівкової каси на дату {today:yyyy-MM-dd}.");
            }

            AccountLockInfo? bankAccount = null;
            if (req.CardAmount > 0)
            {
                bankAccount = origBankAccId.HasValue
                    ? await ResolveMoneyAccountAsync(db, sale.OrgId, "bank", origBankAccId, today, ct)
                      ?? await ResolveMoneyAccountAsync(db, sale.OrgId, "bank", null, today, ct)
                    : await ResolveMoneyAccountAsync(db, sale.OrgId, "bank", null, today, ct);
                if (bankAccount is null)
                    return Conflict($"У організації «{sale.Organization}» не знайдено активного банківського рахунку на дату {today:yyyy-MM-dd}.");
            }

            // Determine exact stock restoration targets from original sale's details->'pos'.
            var (saleStockOrgs, saleUnlinked) = ParsePosStockMetadata(sale.Details);
            var warehouseRestores = new Dictionary<Guid, List<(Guid ProductId, decimal Qty)>>();
            var unlinkedRestores = new List<(Guid ProductId, decimal Qty)>();

            var allReturnProductIds = returnLines.Select(l => l.ProductId).Distinct().OrderBy(x => x).ToArray();
            await reservations.LockAsync(allReturnProductIds, ct);

            var currentCatStocks = await db.Database.SqlQuery<CatalogStockRow>($"""
                SELECT product_id, quantity, reserved_quantity, warehouse_org_id, warehouse_store_id
                FROM catalog.product_stock
                WHERE product_id = ANY({allReturnProductIds})
                """).ToDictionaryAsync(s => s.ProductId, ct);

            var returnStockOrgsMap = new Dictionary<string, Guid>();

            foreach (var line in returnLines)
            {
                if (saleUnlinked.ContainsKey(line.ProductId) && !saleStockOrgs.ContainsKey(line.ProductId))
                {
                    if (currentCatStocks.TryGetValue(line.ProductId, out var cs) && cs.WarehouseOrgId is { } linkedOrg && cs.WarehouseStoreId is { } linkedStore && linkedStore == sale.StoreId)
                    {
                        if (!warehouseRestores.TryGetValue(linkedOrg, out var list))
                        {
                            list = [];
                            warehouseRestores[linkedOrg] = list;
                        }
                        list.Add((line.ProductId, line.Quantity));
                        returnStockOrgsMap[line.ProductId.ToString()] = linkedOrg;
                    }
                    else
                    {
                        unlinkedRestores.Add((line.ProductId, line.Quantity));
                    }
                }
                else
                {
                    var targetOrg = saleStockOrgs.GetValueOrDefault(line.ProductId, sale.OrgId);
                    if (!warehouseRestores.TryGetValue(targetOrg, out var list))
                    {
                        list = [];
                        warehouseRestores[targetOrg] = list;
                    }
                    list.Add((line.ProductId, line.Quantity));
                    returnStockOrgsMap[line.ProductId.ToString()] = targetOrg;
                }
            }

            var positions = returnLines.Select(l => new
            {
                product = new { id = l.ProductId, title = l.Name, sku = l.Sku },
                store = new { external_id = sale.StoreId.ToString(), title = storeTitle },
                quantity = l.Quantity,
                price = l.Price,
                total = l.Total,
            }).ToList();

            var draftRequest = new NewDraft(
                req.Id,
                sale.PartnerId,
                "customerReturn",
                returnNumber,
                today,
                sale.OrgId.ToString(),
                sale.StoreId.ToString(),
                returnLines.Select(l => new NewLine(l.ProductId, l.Quantity, l.Price)).ToList());

            var syncedOrderRefundLines = new List<(Guid OrderItemId, Guid ProductId, int Quantity, decimal Amount)>();
            if (linkedOrder is not null)
            {
                foreach (var retLine in returnLines)
                {
                    if (!linkedOrderItemsByProduct.TryGetValue(retLine.ProductId, out var orderItemsForProduct))
                        continue;

                    var remainingToSync = (int)decimal.Truncate(retLine.Quantity);
                    foreach (var oi in orderItemsForProduct)
                    {
                        if (remainingToSync <= 0) break;
                        var itemRemaining = oi.Quantity - allOrderRefundedByItemId.GetValueOrDefault(oi.Id);
                        if (itemRemaining <= 0) continue;

                        var take = Math.Min(remainingToSync, itemRemaining);
                        var lineRefundAmount = take == retLine.Quantity
                            ? retLine.Total
                            : decimal.Round(retLine.Total * take / retLine.Quantity, 2, MidpointRounding.AwayFromZero);
                        syncedOrderRefundLines.Add((oi.Id, oi.ProductId, take, lineRefundAmount));
                        remainingToSync -= take;
                    }
                }
            }

            Guid? syncedOrderRefundId = syncedOrderRefundLines.Count > 0 ? req.Id : null;
            var returnShiftId = await PosOperationsEndpoints.FindOpenShiftIdAsync(db, sale.OrgId, sale.StoreId, chosenRegister?.Id, ct);

            var detailsJson = JsonSerializer.Serialize(new
            {
                origin = "pos",
                request = draftRequest,
                products = positions,
                pos = new
                {
                    saleDocumentId = id,
                    saleNumber = sale.Number,
                    shiftId = returnShiftId,
                    orderId = linkedOrder?.Id ?? saleOrderId,
                    orderNumber = linkedOrder?.Number ?? ExtractPosString(sale.Details, "orderNumber"),
                    orderRefundId = syncedOrderRefundId,
                    registerId = chosenRegister?.Id,
                    registerLabel = chosenRegister?.Label,
                    fiscalNumber = chosenRegister?.FiscalNumber,
                    cashAmount = req.CashAmount,
                    cardAmount = req.CardAmount,
                    debtOffsetAmount = req.DebtOffsetAmount,
                    cashAccountId = cashAccount?.Id,
                    bankAccountId = bankAccount?.Id,
                    issueFiscalReceipt = req.IssueFiscalReceipt,
                    reason = trimmedReason,
                    createdAt = now,
                    stockOrgs = returnStockOrgsMap.Count > 0 ? returnStockOrgsMap : null,
                },
            });

            var insertedDoc = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    organization_id, organization, store_ids, partner_ref, partner_title,
                    parent_ref, parent_kind, currency, total, details,
                    native_partner_id, native_org_id, native_store_id)
                VALUES(
                    {req.Id}, 'polivalko-native', {req.Id.ToString()}, 'customerReturn', 'customerReturn', {returnNumber}, {today}, 'posted',
                    {sale.OrgId.ToString()}, {sale.Organization}, ARRAY[{sale.StoreId.ToString()}], {sale.PartnerRef}, {sale.PartnerTitle},
                    {id.ToString()}, 'invoice', 'UAH', {returnTotal}, {detailsJson}::jsonb,
                    {sale.PartnerId}, {sale.OrgId}, {sale.StoreId})
                ON CONFLICT (id) DO NOTHING
                """, ct);

            if (insertedDoc == 0)
                return Conflict("Повернення з таким ідентифікатором уже існує.");

            // Restore warehouse stock atomically in deterministic order.
            var totalSynced = 0;
            foreach (var stockOrg in warehouseRestores.Keys.OrderBy(k => k))
            {
                var items = warehouseRestores[stockOrg].OrderBy(x => x.ProductId).ToList();
                var ids = items.Select(x => x.ProductId).ToArray();
                var lockConflict = await StockPosting.LockAsync(db, reservations, stockOrg, sale.StoreId, ids, today,
                    "Дата повернення передує початковому залишку на цьому складі.", ct);
                if (lockConflict is not null) return Conflict(lockConflict);

                var deltas = items.Select(x => x.Qty).ToArray();
                var (applied, synced) = await StockPosting.ApplyAsync(db, req.Id, stockOrg, sale.StoreId, ids, deltas, ct);
                if (!applied) return Conflict(StockPosting.ShopConflict);
                totalSynced += synced;
            }

            if (unlinkedRestores.Count > 0)
            {
                foreach (var (productId, qty) in unlinkedRestores.OrderBy(x => x.ProductId))
                {
                    var updated = await db.Database.ExecuteSqlAsync($"""
                        UPDATE catalog.product_stock
                        SET quantity = quantity + {qty}, updated_at = now()
                        WHERE product_id = {productId}
                          AND warehouse_store_id IS NULL
                          AND quantity + {qty} <= 999999999.999
                        """, ct);
                    if (updated != 1)
                        return Conflict("Не вдалося відновити залишок товару в каталозі (перевищено ліміт або змінено прив’язку складу).");
                    totalSynced++;
                }
            }

            if (totalSynced > 0)
            {
                outbox.Enqueue(new StockAvailabilityChanged());
            }

            var staffName = http.User.StaffName();

            if (linkedOrder is not null && syncedOrderRefundId is { } refundId)
            {
                var orderRefundAmount = syncedOrderRefundLines.Sum(l => l.Amount);
                var orderRefundReason = trimmedReason ?? $"Повернення через касу (POS · {returnNumber})";
                if (orderRefundReason.Length > 500) orderRefundReason = orderRefundReason[..500];

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO ordering.order_refunds(
                        id, order_id, method, status, amount, reason, requested_by,
                        provider_ref, error, return_to_stock, created_at, completed_at)
                    VALUES (
                        {refundId}, {linkedOrder.Id}, 'Manual', 'Succeeded', {orderRefundAmount}, {orderRefundReason}, {staffName},
                        NULL, NULL, false, {now}, {now})
                    """, ct);

                var newlyReturnedByItemId = new Dictionary<Guid, int>();
                foreach (var line in syncedOrderRefundLines)
                {
                    var lineId = Guid.CreateVersion7(now);
                    await db.Database.ExecuteSqlAsync($"""
                        INSERT INTO ordering.order_refund_lines(id, refund_id, order_item_id, quantity, amount)
                        VALUES ({lineId}, {refundId}, {line.OrderItemId}, {line.Quantity}, {line.Amount})
                        """, ct);
                    newlyReturnedByItemId[line.OrderItemId] = newlyReturnedByItemId.GetValueOrDefault(line.OrderItemId) + line.Quantity;
                }

                foreach (var grp in syncedOrderRefundLines.GroupBy(l => l.ProductId))
                {
                    var decQty = grp.Sum(x => x.Quantity);
                    await db.Database.ExecuteSqlAsync($"""
                        UPDATE catalog.stock_reservations
                        SET quantity = GREATEST(0, quantity - {decQty}), released = true
                        WHERE order_id = {linkedOrder.Id} AND product_id = {grp.Key}
                        """, ct);
                }

                var nextRefundedAmount = linkedOrder.RefundedAmount + orderRefundAmount;
                var allOrderItemsReturned = linkedOrderItems.Count > 0 && linkedOrderItems.All(oi =>
                    allOrderRefundedByItemId.GetValueOrDefault(oi.Id) + newlyReturnedByItemId.GetValueOrDefault(oi.Id) >= oi.Quantity);
                var isFullyRefunded = nextRefundedAmount >= linkedOrder.Total
                    || allOrderItemsReturned
                    || priorPosReturnedTotal + externalRefundedAmount + returnTotal >= sale.Total;
                var nextPaymentStatus = isFullyRefunded ? "Refunded" : "PartiallyRefunded";

                await db.Database.ExecuteSqlAsync($"""
                    UPDATE ordering.orders
                    SET refunded_amount = {nextRefundedAmount},
                        payment_status = {nextPaymentStatus}
                    WHERE id = {linkedOrder.Id}
                    """, ct);

                audit.Record("order.refund_created", "Order", linkedOrder.Number, new
                {
                    id = refundId,
                    method = "Manual",
                    amount = orderRefundAmount,
                    reason = orderRefundReason,
                    lines = syncedOrderRefundLines.Count,
                    returnToStock = false,
                    posReturnDocumentId = req.Id,
                    posReturnNumber = returnNumber,
                });
            }

            // Record outgoing refund payments in invoice_payments + money_transactions on the SAME FOP accounts.
            var pendingRefundLink = syncedOrderRefundId;
            if (req.CashAmount > 0 && cashAccount is not null)
            {
                await RecordPosMoneyMovementAsync(
                    db, req.Id, today, req.CashAmount, isInflow: false, "cash", cashAccount,
                    "Повернення коштів клієнту", $"{returnNumber} (Готівка · {sale.Number})", staffName, ct,
                    linkedOrder?.Id, pendingRefundLink);
                pendingRefundLink = null;
            }

            if (req.CardAmount > 0 && bankAccount is not null)
            {
                await RecordPosMoneyMovementAsync(
                    db, req.Id, today, req.CardAmount, isInflow: false, "bank", bankAccount,
                    "Повернення коштів клієнту", $"{returnNumber} (Картка · {sale.Number})", staffName, ct,
                    linkedOrder?.Id, pendingRefundLink);
                pendingRefundLink = null;
            }

            if (req.DebtOffsetAmount > 0m)
            {
                var offsetId = Guid.CreateVersion7(now);
                await SettlementOperationKeys.ReserveAsync(db, "offset", offsetId, ct);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.settlement_offsets(
                        id, org_id, partner_id, day, amount,
                        receivable_document_id, payable_document_id,
                        is_automatic, note, created_by)
                    VALUES(
                        {offsetId}, {sale.OrgId}, {sale.PartnerId}, {today}, {req.DebtOffsetAmount},
                        {id}, {req.Id}, false,
                        {$"Залік повернення {returnNumber} у рахунок боргу за {sale.Number}"}, {staffName})
                    """, ct);
            }

            audit.Record("pos.return_completed", "AccountingDocument", req.Id.ToString(), new
            {
                saleDocumentId = id,
                saleNumber = sale.Number,
                number = returnNumber,
                total = returnTotal,
                req.CashAmount,
                req.CardAmount,
                req.DebtOffsetAmount,
                orgId = sale.OrgId,
                storeId = sale.StoreId,
                registerId = chosenRegister?.Id,
                req.IssueFiscalReceipt,
                reason = trimmedReason,
            });

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            receiptGoods = returnLines.Select(l => new PosReceiptGood(
                string.IsNullOrWhiteSpace(l.Sku) ? l.ProductId.ToString("N")[..8] : l.Sku,
                l.Name,
                l.Quantity,
                l.Price)).ToList();

            committedResult = new PosReturnResultDto(
                req.Id,
                id,
                sale.Number,
                returnNumber,
                today,
                returnTotal,
                req.CashAmount,
                req.CardAmount,
                sale.OrgId,
                sale.Organization,
                orgTaxId,
                sale.StoreId,
                storeTitle,
                sale.PartnerId,
                sale.PartnerTitle,
                chosenRegister?.Id,
                req.IssueFiscalReceipt,
                trimmedReason,
                now,
                returnLines,
                FiscalReceipt: null,
                FiscalError: null,
                DebtOffsetAmount: req.DebtOffsetAmount);
        }

        if (!req.IssueFiscalReceipt || chosenRegister is null)
        {
            return Results.Ok(committedResult);
        }

        var (fiscalReceipt, fiscalError) = await TryIssueAndPersistFiscalReceiptAsync(
            db, fiscalPos, audit, req.Id, returnNumber, chosenRegister, receiptGoods,
            req.CashAmount, req.CardAmount, 0m, req.DebtOffsetAmount, isReturn: true, ct);

        return Results.Ok(committedResult with
        {
            FiscalReceipt = fiscalReceipt,
            FiscalError = fiscalError,
        });
    }

    private static async Task<IResult> RetryReturnFiscalizeAsync(
        Guid id,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        CancellationToken ct)
    {
        var existing = await LoadExistingPosReturnAsync(db, id, forUpdate: false, ct);
        if (existing is null) return Results.NotFound();

        var storeTitle = await db.Database.SqlQuery<string>(
            $"SELECT title AS \"Value\" FROM accounting.references WHERE id = {existing.StoreId}").SingleAsync(ct);
        var orgTaxIds = await LoadOrgTaxIdsAsync(db, ct);
        var saleNumber = ExtractPosString(existing.Details, "saleNumber") ?? "";

        var current = ToReturnResult(existing, saleNumber, storeTitle, orgTaxIds.GetValueOrDefault(existing.OrgId));
        if (current.FiscalReceipt is { FiscalCode: not null })
        {
            return Results.Ok(current);
        }

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        PosRegisterInfo? register = current.RegisterId is { } rid && rid != Guid.Empty
            ? registers.SingleOrDefault(r => r.Id == rid)
            : registers.FirstOrDefault(r => r.OrgId == existing.OrgId && r.ActiveInPos && r.Enabled)
              ?? registers.FirstOrDefault(r => r.OrgId == existing.OrgId && r.Enabled);

        if (register is null)
            return Conflict("ПРРО для фіскалізації цього повернення не знайдено.");

        var goods = ExtractGoodsFromDetails(existing.Details);
        if (goods.Count == 0)
            return Conflict("У документі повернення відсутні товарні позиції для фіскалізації.");

        var (fiscalReceipt, fiscalError) = await TryIssueAndPersistFiscalReceiptAsync(
            db, fiscalPos, audit, id, existing.Number, register, goods,
            current.CashAmount, current.CardAmount, 0m, current.DebtOffsetAmount, isReturn: true, ct);

        return Results.Ok(current with
        {
            FiscalReceipt = fiscalReceipt,
            FiscalError = fiscalError,
        });
    }

    private static async Task<IResult> GetShiftAsync(Guid registerId, IFiscalPosService fiscalPos, CancellationToken ct)
    {
        try
        {
            return Results.Ok(await fiscalPos.GetShiftStatusAsync(registerId, ct));
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            return ProviderError("Не вдалося отримати стан зміни Checkbox", ex.Message);
        }
    }

    private static async Task<IResult> OpenShiftAsync(
        Guid registerId,
        IFiscalPosService fiscalPos,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        try
        {
            var status = await fiscalPos.OpenShiftAsync(registerId, ct);
            audit.Record("pos.shift_opened", "FiscalRegister", registerId.ToString(), status);
            await db.SaveChangesAsync(ct);
            return Results.Ok(status);
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            return ProviderError("Не вдалося відкрити зміну Checkbox", ex.Message);
        }
    }

    private static async Task<IResult> CloseShiftAsync(
        Guid registerId,
        IFiscalPosService fiscalPos,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        try
        {
            var status = await fiscalPos.CloseShiftAsync(registerId, ct);
            audit.Record("pos.shift_closed", "FiscalRegister", registerId.ToString(), status);
            await db.SaveChangesAsync(ct);
            return Results.Ok(status);
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            return ProviderError("Не вдалося закрити зміну Checkbox (Z-звіт)", ex.Message);
        }
    }

    private static async Task<(PosFiscalReceiptDto? Receipt, string? Error)> TryIssueAndPersistFiscalReceiptAsync(
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        Guid documentId,
        string number,
        PosRegisterInfo register,
        IReadOnlyList<PosReceiptGood> goods,
        decimal cashAmount,
        decimal cardAmount,
        decimal giftCertificateAmount,
        decimal debtAmount,
        bool isReturn,
        CancellationToken ct)
    {
        var payments = new List<PosReceiptPayment>(4);
        if (cashAmount > 0) payments.Add(new PosReceiptPayment("CASH", cashAmount, "Готівка"));
        if (cardAmount > 0) payments.Add(new PosReceiptPayment("CASHLESS", cardAmount, "Картка"));
        if (giftCertificateAmount > 0) payments.Add(new PosReceiptPayment("CASHLESS", giftCertificateAmount, "Подарунковий сертифікат"));
        if (debtAmount > 0) payments.Add(new PosReceiptPayment("CASHLESS", debtAmount, "Післяоплата (борг)"));

        var request = new PosReceiptRequest(
            documentId,
            isReturn ? $"Повернення {number}" : $"Чек {number}",
            goods,
            payments);

        try
        {
            var issued = isReturn
                ? await fiscalPos.IssueReturnReceiptAsync(register.Id, request, ct)
                : await fiscalPos.IssuePosReceiptAsync(register.Id, request, ct);

            var receiptDto = new PosFiscalReceiptDto(
                issued.ProviderReceiptId,
                issued.FiscalCode,
                issued.ReceiptUrl,
                register.Label,
                register.FiscalNumber,
                issued.IsStub);

            var receiptJson = JsonSerializer.Serialize(receiptDto, Json);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.documents
                SET details = (details - 'fiscalError') || jsonb_build_object('fiscalReceipt', {receiptJson}::jsonb)
                WHERE id = {documentId}
                """, ct);

            audit.Record(
                isReturn ? "pos.return_receipt_fiscalized" : "pos.receipt_fiscalized",
                "AccountingDocument",
                documentId.ToString(),
                new
                {
                    register.Id,
                    register.Label,
                    issued.ProviderReceiptId,
                    issued.FiscalCode,
                    issued.IsStub,
                    isReturn,
                });
            await db.SaveChangesAsync(ct);

            return (receiptDto, null);
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            var message = string.IsNullOrWhiteSpace(ex.Message)
                ? isReturn
                    ? "Checkbox не відповів. Повернення збережено — натисніть «Повторити чек»."
                    : "Checkbox не відповів. Продаж збережено — натисніть «Повторити чек»."
                : ex.Message;

            try
            {
                var errorJson = JsonSerializer.Serialize(message, Json);
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.documents
                    SET details = details || jsonb_build_object('fiscalError', {errorJson}::jsonb)
                    WHERE id = {documentId}
                    """, ct);
            }
            catch
            {
                // Keep original fiscal error even if storing diagnostic metadata fails.
            }

            return (null, message);
        }
    }

    internal static async Task<Dictionary<Guid, string?>> LoadOrgTaxIdsAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var json = await db.Set<PlatformSetting>().AsNoTracking()
            .Where(s => s.Key == OrganizationRequisites.Key)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(json)) return [];

        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<Guid, StoredOrgRequisites>>(json);
            if (map is null) return [];
            return map.ToDictionary(kv => kv.Key, kv => kv.Value?.TaxId);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static async Task<List<PosRecentSaleDto>> LoadRecentSalesAsync(
        PoliValkoDbContext db,
        Dictionary<Guid, string?> orgTaxIds,
        CancellationToken ct)
    {
        var sales = await db.Database.SqlQuery<RecentPosDocRow>($"""
            SELECT d.id, d.number, d.day, d.total,
                   d.native_org_id AS org_id, d.organization,
                   d.native_store_id AS store_id, coalesce(s.title, '') AS store_title,
                   d.native_partner_id AS partner_id, d.partner_title, p.phone AS partner_phone,
                   d.parent_ref, d.details::text AS details
            FROM accounting.documents d
            LEFT JOIN accounting.references s ON s.id = d.native_store_id
            LEFT JOIN accounting.partners p ON p.id = d.native_partner_id
            WHERE d.source_account = 'polivalko-native'
              AND d.entity_type = 'invoice'
              AND d.kind = 'out'
              AND d.status = 'posted'
              AND d.details->>'origin' = 'pos'
            ORDER BY CASE WHEN (d.details->'pos'->>'createdAt') ~ '^[0-9][0-9][0-9][0-9]-' THEN (d.details->'pos'->>'createdAt')::timestamptz END DESC NULLS LAST, d.day DESC, d.id DESC
            LIMIT 30
            """).ToListAsync(ct);

        return await HydrateRecentSalesAsync(db, sales, orgTaxIds, ct);
    }

    internal static async Task<List<PosRecentSaleDto>> LoadSalesByIdsAsync(
        PoliValkoDbContext db,
        IReadOnlyList<Guid> saleIds,
        Dictionary<Guid, string?> orgTaxIds,
        CancellationToken ct)
    {
        if (saleIds.Count == 0) return [];
        var idArray = saleIds.ToArray();
        var sales = await db.Database.SqlQuery<RecentPosDocRow>($"""
            SELECT d.id, d.number, d.day, d.total,
                   d.native_org_id AS org_id, d.organization,
                   d.native_store_id AS store_id, coalesce(s.title, '') AS store_title,
                   d.native_partner_id AS partner_id, d.partner_title, p.phone AS partner_phone,
                   d.parent_ref, d.details::text AS details
            FROM accounting.documents d
            LEFT JOIN accounting.references s ON s.id = d.native_store_id
            LEFT JOIN accounting.partners p ON p.id = d.native_partner_id
            WHERE d.id = ANY({idArray})
            """).ToListAsync(ct);

        var orderMap = saleIds
            .Select((id, idx) => (id, idx))
            .ToDictionary(x => x.id, x => x.idx);
        sales = sales.OrderBy(s => orderMap.GetValueOrDefault(s.Id, int.MaxValue)).ToList();
        return await HydrateRecentSalesAsync(db, sales, orgTaxIds, ct);
    }

    private static async Task<List<PosRecentSaleDto>> HydrateRecentSalesAsync(
        PoliValkoDbContext db,
        List<RecentPosDocRow> sales,
        Dictionary<Guid, string?> orgTaxIds,
        CancellationToken ct)
    {
        if (sales.Count == 0) return [];

        var saleIdRefs = sales.Select(s => s.Id.ToString().ToLowerInvariant()).ToArray();
        var returns = await db.Database.SqlQuery<RecentPosDocRow>($"""
            SELECT d.id, d.number, d.day, d.total,
                   d.native_org_id AS org_id, d.organization,
                   d.native_store_id AS store_id, coalesce(s.title, '') AS store_title,
                   d.native_partner_id AS partner_id, d.partner_title, NULL::text AS partner_phone,
                   d.parent_ref, d.details::text AS details
            FROM accounting.documents d
            LEFT JOIN accounting.references s ON s.id = d.native_store_id
            WHERE d.source_account = 'polivalko-native'
              AND d.parent_kind = 'invoice'
              AND lower(d.parent_ref) = ANY({saleIdRefs})
              AND d.entity_type = 'customerReturn'
              AND d.kind = 'customerReturn'
              AND d.status = 'posted'
              AND d.details->>'origin' = 'pos'
            ORDER BY CASE WHEN (d.details->'pos'->>'createdAt') ~ '^[0-9][0-9][0-9][0-9]-' THEN (d.details->'pos'->>'createdAt')::timestamptz END DESC NULLS LAST, d.day DESC, d.id DESC
            """).ToListAsync(ct);

        var saleIdGuids = sales.Select(s => s.Id).ToArray();
        var duesBySale = (await db.Database.SqlQuery<SaleDueRow>($"""
            SELECT id, coalesce(due, 0) AS due
            FROM accounting.invoice_operations
            WHERE id = ANY({saleIdGuids})
            """).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.Due);

        var returnsBySale = returns
            .Where(r => r.ParentRef is not null && Guid.TryParse(r.ParentRef, out _))
            .GroupBy(r => Guid.Parse(r.ParentRef!))
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = new List<PosRecentSaleDto>(sales.Count);
        foreach (var sale in sales)
        {
            var saleReturnsRaw = returnsBySale.GetValueOrDefault(sale.Id, []);
            var returnedByProduct = new Dictionary<Guid, decimal>();
            var returnDtos = new List<PosRecentReturnDto>(saleReturnsRaw.Count);

            foreach (var ret in saleReturnsRaw)
            {
                var retLines = ParseProductLines(ret.Details)
                    .Select(pl => new PosReturnLineDto(pl.ProductId, pl.Name, pl.Sku, pl.Quantity, pl.Price, pl.Total))
                    .ToList();
                foreach (var rl in retLines)
                {
                    returnedByProduct[rl.ProductId] = returnedByProduct.GetValueOrDefault(rl.ProductId) + rl.Quantity;
                }

                var retMeta = ParsePosMetadata(ret.Details);
                returnDtos.Add(new PosRecentReturnDto(
                    ret.Id,
                    ret.Number,
                    ret.Day,
                    retMeta.CreatedAt,
                    ret.Total,
                    retMeta.CashAmount,
                    retMeta.CardAmount,
                    retMeta.Reason,
                    retMeta.IssueFiscalReceipt,
                    retMeta.FiscalReceipt,
                    retMeta.FiscalError,
                    retLines,
                    DebtOffsetAmount: retMeta.DebtOffsetAmount));
            }

            var saleMeta = ParsePosMetadata(sale.Details);
            var parsedSaleLines = ParseProductLines(sale.Details);
            var remainingReturnedTracker = new Dictionary<Guid, decimal>(returnedByProduct);
            var saleLineDtos = new List<PosRecentSaleLineDto>(parsedSaleLines.Count);

            foreach (var pl in parsedSaleLines)
            {
                var alreadyRet = remainingReturnedTracker.GetValueOrDefault(pl.ProductId);
                var appliedRet = Math.Min(pl.Quantity, alreadyRet);
                remainingReturnedTracker[pl.ProductId] = Math.Max(0m, alreadyRet - appliedRet);
                var remaining = Math.Max(0m, pl.Quantity - appliedRet);
                saleLineDtos.Add(new PosRecentSaleLineDto(
                    pl.ProductId,
                    pl.Name,
                    pl.Sku,
                    pl.Quantity,
                    appliedRet,
                    remaining,
                    pl.Price,
                    pl.ListPrice,
                    pl.Total));
            }

            var computedSubtotal = saleMeta.Subtotal > 0m
                ? saleMeta.Subtotal
                : saleLineDtos.Sum(l => decimal.Round(l.Quantity * l.ListPrice, 2, MidpointRounding.AwayFromZero));
            var computedDiscountAmount = saleMeta.DiscountAmount > 0m
                ? saleMeta.DiscountAmount
                : Math.Max(0m, computedSubtotal - sale.Total);

            result.Add(new PosRecentSaleDto(
                sale.Id,
                sale.Number,
                sale.Day,
                saleMeta.CreatedAt,
                computedSubtotal,
                saleMeta.DiscountPercent,
                computedDiscountAmount,
                sale.Total,
                saleMeta.CashAmount,
                saleMeta.CardAmount,
                sale.OrgId,
                sale.Organization,
                orgTaxIds.GetValueOrDefault(sale.OrgId),
                sale.StoreId,
                sale.StoreTitle,
                sale.PartnerTitle,
                saleMeta.RegisterId,
                saleMeta.IssueFiscalReceipt,
                saleMeta.OrderNumber,
                saleMeta.FiscalReceipt,
                saleMeta.FiscalError,
                saleLineDtos,
                returnDtos,
                PartnerId: sale.PartnerId,
                PartnerPhone: sale.PartnerPhone,
                DebtAmount: saleMeta.DebtAmount,
                GiftCertificateCode: saleMeta.GiftCertificateCode,
                GiftCertificateAmount: saleMeta.GiftCertificateAmount,
                ShiftId: saleMeta.ShiftId,
                CurrentDue: Math.Max(0m, duesBySale.GetValueOrDefault(sale.Id, 0m))));
        }

        return result;
    }

    private static async Task<Guid?> ResolveFallbackOrgIdAsync(
        PoliValkoDbContext db,
        IReadOnlyList<PosRegisterInfo> registers,
        IReadOnlyList<OrgAccountRow>? activeAccounts,
        CancellationToken ct)
    {
        var fromRegister = registers.FirstOrDefault(r => r.ActiveInPos && r.Enabled && r.OrgId is { } id && id != Guid.Empty)?.OrgId
            ?? registers.FirstOrDefault(r => r.Enabled && r.OrgId is { } id && id != Guid.Empty)?.OrgId
            ?? registers.FirstOrDefault(r => r.OrgId is { } id && id != Guid.Empty)?.OrgId;
        if (fromRegister is { } regOrgId)
        {
            return regOrgId;
        }

        var orgIds = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value"
            FROM accounting.references
            WHERE kind = 'organization'
            ORDER BY title, id
            LIMIT 2
            """).ToListAsync(ct);
        if (orgIds.Count == 1)
        {
            return orgIds[0];
        }

        if (activeAccounts is not null)
        {
            var firstAccOrg = activeAccounts.FirstOrDefault(a => a.OrgId != Guid.Empty)?.OrgId;
            if (firstAccOrg is { } accOrg)
            {
                return accOrg;
            }
        }
        else
        {
            var accOrgs = await db.Database.SqlQuery<Guid>($"""
                SELECT org_id AS "Value"
                FROM accounting.money_accounts
                WHERE NOT is_archived
                ORDER BY title, id
                LIMIT 1
                """).ToListAsync(ct);
            if (accOrgs.Count == 1 && accOrgs[0] != Guid.Empty)
            {
                return accOrgs[0];
            }
        }

        return null;
    }

    internal static async Task<AccountLockInfo?> ResolveMoneyAccountAsync(
        PoliValkoDbContext db,
        Guid orgId,
        string kind,
        Guid? requestedId,
        DateOnly day,
        CancellationToken ct)
    {
        if (requestedId is { } explicitId && explicitId != Guid.Empty)
        {
            var acc = await MoneyAccounts.LoadAccountAsync(db, explicitId, forUpdate: true, ct);
            if (acc is null || acc.IsArchived || acc.OrgId != orgId || acc.Kind != kind || acc.OpeningDay > day)
                return null;
            return acc;
        }

        return (await db.Database.SqlQuery<AccountLockInfo>($"""
            SELECT id, org_id, title, kind, currency, opening_day, is_archived
            FROM accounting.money_accounts
            WHERE org_id = {orgId} AND kind = {kind} AND NOT is_archived AND opening_day <= {day}
            ORDER BY title, id
            LIMIT 1
            FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();
    }

    private static async Task<PartnerInfoRow?> ResolveOrCreatePartnerAsync(
        PoliValkoDbContext db,
        Guid? requestedPartnerId,
        IAuditLog audit,
        CancellationToken ct)
    {
        if (requestedPartnerId is { } pid && pid != Guid.Empty)
        {
            return await db.Database.SqlQuery<PartnerInfoRow>($"""
                SELECT id, title, source_id, phone
                FROM accounting.partners
                WHERE id = {pid} AND merged_into IS NULL
                """).SingleOrDefaultAsync(ct);
        }

        var existing = await db.Database.SqlQuery<PartnerInfoRow>($"""
            SELECT id, title, source_id, phone
            FROM accounting.partners
            WHERE merged_into IS NULL AND lower(trim(title)) = lower({WalkInPartnerName})
            ORDER BY id
            LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (existing is not null) return existing;

        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('pos.walkin.partner', 0))", ct);

        existing = await db.Database.SqlQuery<PartnerInfoRow>($"""
            SELECT id, title, source_id, phone
            FROM accounting.partners
            WHERE merged_into IS NULL AND lower(trim(title)) = lower({WalkInPartnerName})
            ORDER BY id
            LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (existing is not null) return existing;

        var newId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.partners(id, source_account, source_id, title, kind, details)
            VALUES ({newId}, 'polivalko-native', {newId.ToString()}, {WalkInPartnerName}, 'individual', jsonb_build_object('origin', 'pos'))
            """, ct);
        audit.Record("accounting.partner_created", "AccountingPartner", newId.ToString(), new { origin = "pos", title = WalkInPartnerName });
        return new PartnerInfoRow(newId, WalkInPartnerName, newId.ToString(), null);
    }

    private static async Task RecordPosMoneyMovementAsync(
        PoliValkoDbContext db,
        Guid documentId,
        DateOnly day,
        decimal amount,
        bool isInflow,
        string method,
        AccountLockInfo account,
        string category,
        string reference,
        string staffName,
        CancellationToken ct,
        Guid? orderId = null,
        Guid? orderRefundId = null)
    {
        var paymentId = Guid.CreateVersion7();
        await SettlementOperationKeys.ReserveAsync(db, "payment", paymentId, ct);

        var trimmedRef = reference.Length > 150 ? reference[..150] : reference;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.invoice_payments(id, document_id, opening_id, day, amount, method, account_title, reference, account_id)
            VALUES({paymentId}, {documentId}, NULL, {day}, {amount}, {method}, {account.Title}, {trimmedRef}, {account.Id})
            """, ct);

        var signedAmount = isInflow ? amount : -amount;
        var txId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_transactions(
                id, account_id, day, kind, amount, category, reference,
                invoice_payment_id, order_id, order_refund_id, created_by)
            VALUES(
                {txId}, {account.Id}, {day}, 'invoice_payment', {signedAmount}, {category}, {trimmedRef},
                {paymentId}, {orderId}, {orderRefundId}, {staffName})
            """, ct);
    }

    private static Task<ExistingPosDocRow?> LoadExistingPosSaleAsync(PoliValkoDbContext db, Guid id, bool forUpdate, CancellationToken ct) =>
        forUpdate
            ? db.Database.SqlQuery<ExistingPosDocRow>($"""
                SELECT id, number, day, status, total, native_org_id AS org_id, organization,
                       native_store_id AS store_id, native_partner_id AS partner_id, partner_title,
                       partner_ref, parent_ref, details::text AS details
                FROM accounting.documents
                WHERE id = {id}
                  AND source_account = 'polivalko-native'
                  AND entity_type = 'invoice'
                  AND kind = 'out'
                  AND details->>'origin' = 'pos'
                FOR UPDATE
                """).SingleOrDefaultAsync(ct)
            : db.Database.SqlQuery<ExistingPosDocRow>($"""
                SELECT id, number, day, status, total, native_org_id AS org_id, organization,
                       native_store_id AS store_id, native_partner_id AS partner_id, partner_title,
                       partner_ref, parent_ref, details::text AS details
                FROM accounting.documents
                WHERE id = {id}
                  AND source_account = 'polivalko-native'
                  AND entity_type = 'invoice'
                  AND kind = 'out'
                  AND details->>'origin' = 'pos'
                """).SingleOrDefaultAsync(ct);

    private static Task<ExistingPosDocRow?> LoadExistingPosReturnAsync(PoliValkoDbContext db, Guid id, bool forUpdate, CancellationToken ct) =>
        forUpdate
            ? db.Database.SqlQuery<ExistingPosDocRow>($"""
                SELECT id, number, day, status, total, native_org_id AS org_id, organization,
                       native_store_id AS store_id, native_partner_id AS partner_id, partner_title,
                       partner_ref, parent_ref, details::text AS details
                FROM accounting.documents
                WHERE id = {id}
                  AND source_account = 'polivalko-native'
                  AND entity_type = 'customerReturn'
                  AND kind = 'customerReturn'
                  AND details->>'origin' = 'pos'
                FOR UPDATE
                """).SingleOrDefaultAsync(ct)
            : db.Database.SqlQuery<ExistingPosDocRow>($"""
                SELECT id, number, day, status, total, native_org_id AS org_id, organization,
                       native_store_id AS store_id, native_partner_id AS partner_id, partner_title,
                       partner_ref, parent_ref, details::text AS details
                FROM accounting.documents
                WHERE id = {id}
                  AND source_account = 'polivalko-native'
                  AND entity_type = 'customerReturn'
                  AND kind = 'customerReturn'
                  AND details->>'origin' = 'pos'
                """).SingleOrDefaultAsync(ct);

    private sealed record SaleDueRow(Guid Id, decimal Due);

    private sealed record ParsedPosMetadata(
        decimal CashAmount,
        decimal CardAmount,
        decimal DebtAmount,
        decimal DebtOffsetAmount,
        string? GiftCertificateCode,
        decimal GiftCertificateAmount,
        Guid? ShiftId,
        decimal Subtotal,
        decimal DiscountPercent,
        decimal DiscountAmount,
        Guid? RegisterId,
        bool IssueFiscalReceipt,
        string? OrderNumber,
        string? Reason,
        DateTimeOffset? CreatedAt,
        PosFiscalReceiptDto? FiscalReceipt,
        string? FiscalError);

    private static ParsedPosMetadata ParsePosMetadata(string detailsJson)
    {
        decimal cashAmount = 0;
        decimal cardAmount = 0;
        decimal debtAmount = 0;
        decimal debtOffsetAmount = 0;
        string? giftCertificateCode = null;
        decimal giftCertificateAmount = 0;
        Guid? shiftId = null;
        decimal subtotal = 0;
        decimal discountPercent = 0;
        decimal discountAmount = 0;
        Guid? registerId = null;
        var issueFiscalReceipt = false;
        string? orderNumber = null;
        string? reason = null;
        DateTimeOffset? createdAt = null;
        PosFiscalReceiptDto? fiscalReceipt = null;
        string? fiscalError = null;

        using var parsed = JsonDocument.Parse(detailsJson);
        var root = parsed.RootElement;
        if (root.TryGetProperty("pos", out var posEl) && posEl.ValueKind == JsonValueKind.Object)
        {
            if (posEl.TryGetProperty("cashAmount", out var ca) && ca.TryGetDecimal(out var cashVal)) cashAmount = cashVal;
            if (posEl.TryGetProperty("cardAmount", out var cd) && cd.TryGetDecimal(out var cardVal)) cardAmount = cardVal;
            if (posEl.TryGetProperty("debtAmount", out var dbValEl) && dbValEl.TryGetDecimal(out var debtVal)) debtAmount = debtVal;
            if (posEl.TryGetProperty("debtOffsetAmount", out var doValEl) && doValEl.TryGetDecimal(out var debtOffVal)) debtOffsetAmount = debtOffVal;
            if (posEl.TryGetProperty("giftCertificateCode", out var gcc) && gcc.ValueKind == JsonValueKind.String)
                giftCertificateCode = gcc.GetString();
            if (posEl.TryGetProperty("giftCertificateAmount", out var gca) && gca.TryGetDecimal(out var gcaVal)) giftCertificateAmount = gcaVal;
            if (posEl.TryGetProperty("shiftId", out var shEl) && shEl.ValueKind == JsonValueKind.String && Guid.TryParse(shEl.GetString(), out var shGuid))
                shiftId = shGuid;
            if (posEl.TryGetProperty("subtotal", out var sub) && sub.TryGetDecimal(out var subVal)) subtotal = subVal;
            if (posEl.TryGetProperty("discountPercent", out var dp) && dp.TryGetDecimal(out var dpVal)) discountPercent = dpVal;
            if (posEl.TryGetProperty("discountAmount", out var da) && da.TryGetDecimal(out var daVal)) discountAmount = daVal;
            if (posEl.TryGetProperty("registerId", out var reg) && reg.ValueKind == JsonValueKind.String && Guid.TryParse(reg.GetString(), out var rid))
                registerId = rid;
            if (posEl.TryGetProperty("issueFiscalReceipt", out var ifr) && ifr.ValueKind is JsonValueKind.True or JsonValueKind.False)
                issueFiscalReceipt = ifr.GetBoolean();
            if (posEl.TryGetProperty("orderNumber", out var on) && on.ValueKind == JsonValueKind.String)
                orderNumber = on.GetString();
            if (posEl.TryGetProperty("reason", out var rs) && rs.ValueKind == JsonValueKind.String)
                reason = rs.GetString();
            if (posEl.TryGetProperty("createdAt", out var cr) && cr.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(cr.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
                createdAt = dto;
        }

        if (root.TryGetProperty("fiscalReceipt", out var frEl) && frEl.ValueKind == JsonValueKind.Object)
        {
            fiscalReceipt = JsonSerializer.Deserialize<PosFiscalReceiptDto>(frEl.GetRawText(), Json);
        }

        if (root.TryGetProperty("fiscalError", out var errEl) && errEl.ValueKind == JsonValueKind.String)
        {
            fiscalError = errEl.GetString();
        }

        return new ParsedPosMetadata(
            cashAmount,
            cardAmount,
            debtAmount,
            debtOffsetAmount,
            giftCertificateCode,
            giftCertificateAmount,
            shiftId,
            subtotal,
            discountPercent,
            discountAmount,
            registerId,
            issueFiscalReceipt,
            orderNumber,
            reason,
            createdAt,
            fiscalReceipt,
            fiscalError);
    }

    private static PosSaleResultDto ToSaleResult(ExistingPosDocRow doc, string storeTitle, string? orgTaxId)
    {
        var meta = ParsePosMetadata(doc.Details);
        var lines = ParseProductLines(doc.Details)
            .Select(l => new PosReturnLineDto(l.ProductId, l.Name, l.Sku, l.Quantity, l.Price, l.Total))
            .ToList();
        var subtotal = meta.Subtotal > 0m ? meta.Subtotal : doc.Total;

        return new PosSaleResultDto(
            doc.Id,
            doc.Number,
            doc.Day,
            doc.Total,
            meta.CashAmount,
            meta.CardAmount,
            doc.OrgId,
            doc.Organization,
            doc.StoreId,
            storeTitle,
            doc.PartnerId,
            doc.PartnerTitle,
            meta.RegisterId,
            meta.IssueFiscalReceipt,
            meta.FiscalReceipt,
            meta.FiscalError,
            Subtotal: subtotal,
            DiscountPercent: meta.DiscountPercent,
            DiscountAmount: meta.DiscountAmount,
            OrganizationTaxId: orgTaxId,
            OrderNumber: meta.OrderNumber,
            CreatedAt: meta.CreatedAt,
            Lines: lines,
            DebtAmount: meta.DebtAmount,
            GiftCertificateCode: meta.GiftCertificateCode,
            GiftCertificateAmount: meta.GiftCertificateAmount,
            ShiftId: meta.ShiftId);
    }

    private static PosReturnResultDto ToReturnResult(ExistingPosDocRow doc, string saleNumber, string storeTitle, string? orgTaxId)
    {
        var meta = ParsePosMetadata(doc.Details);
        var saleDocId = Guid.TryParse(doc.ParentRef, out var parentGuid)
            ? parentGuid
            : ExtractPosGuid(doc.Details, "saleDocumentId") ?? Guid.Empty;
        var resolvedSaleNumber = string.IsNullOrWhiteSpace(saleNumber)
            ? ExtractPosString(doc.Details, "saleNumber") ?? ""
            : saleNumber;
        var lines = ParseProductLines(doc.Details)
            .Select(l => new PosReturnLineDto(l.ProductId, l.Name, l.Sku, l.Quantity, l.Price, l.Total))
            .ToList();

        return new PosReturnResultDto(
            doc.Id,
            saleDocId,
            resolvedSaleNumber,
            doc.Number,
            doc.Day,
            doc.Total,
            meta.CashAmount,
            meta.CardAmount,
            doc.OrgId,
            doc.Organization,
            orgTaxId,
            doc.StoreId,
            storeTitle,
            doc.PartnerId,
            doc.PartnerTitle,
            meta.RegisterId,
            meta.IssueFiscalReceipt,
            meta.Reason,
            meta.CreatedAt,
            lines,
            meta.FiscalReceipt,
            meta.FiscalError,
            DebtOffsetAmount: meta.DebtOffsetAmount);
    }

    private static string? ExtractPosString(string detailsJson, string propertyName)
    {
        using var parsed = JsonDocument.Parse(detailsJson);
        if (parsed.RootElement.TryGetProperty("pos", out var posEl)
            && posEl.ValueKind == JsonValueKind.Object
            && posEl.TryGetProperty(propertyName, out var prop)
            && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        return null;
    }

    private static Guid? ExtractPosGuid(string detailsJson, string propertyName)
    {
        var raw = ExtractPosString(detailsJson, propertyName);
        return Guid.TryParse(raw, out var g) ? g : null;
    }

    private static (Dictionary<Guid, Guid> StockOrgs, Dictionary<Guid, decimal> UnlinkedDeductions) ParsePosStockMetadata(string detailsJson)
    {
        var stockOrgs = new Dictionary<Guid, Guid>();
        var unlinked = new Dictionary<Guid, decimal>();
        using var parsed = JsonDocument.Parse(detailsJson);
        if (!parsed.RootElement.TryGetProperty("pos", out var posEl) || posEl.ValueKind != JsonValueKind.Object)
            return (stockOrgs, unlinked);

        if (posEl.TryGetProperty("stockOrgs", out var soEl) && soEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in soEl.EnumerateObject())
            {
                if (Guid.TryParse(prop.Name, out var pid) && prop.Value.ValueKind == JsonValueKind.String && Guid.TryParse(prop.Value.GetString(), out var oid))
                    stockOrgs[pid] = oid;
            }
        }

        if (posEl.TryGetProperty("unlinkedDeductions", out var unEl) && unEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in unEl.EnumerateObject())
            {
                if (Guid.TryParse(prop.Name, out var pid) && prop.Value.TryGetDecimal(out var qty) && qty > 0)
                    unlinked[pid] = qty;
            }
        }

        return (stockOrgs, unlinked);
    }

    private static List<ParsedProductLine> ParseProductLines(string detailsJson)
    {
        var result = new List<ParsedProductLine>();
        using var parsed = JsonDocument.Parse(detailsJson);
        if (!parsed.RootElement.TryGetProperty("products", out var productsEl) || productsEl.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in productsEl.EnumerateArray())
        {
            if (!item.TryGetProperty("product", out var prodEl)) continue;
            if (!prodEl.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String || !Guid.TryParse(idEl.GetString(), out var pid))
                continue;
            var title = prodEl.TryGetProperty("title", out var titleEl) ? titleEl.GetString() ?? "Товар" : "Товар";
            var sku = prodEl.TryGetProperty("sku", out var skuEl) ? skuEl.GetString() ?? "" : "";
            var qty = item.TryGetProperty("quantity", out var qtyEl) && qtyEl.TryGetDecimal(out var qv) ? qv : 0m;
            var price = item.TryGetProperty("price", out var priceEl) && priceEl.TryGetDecimal(out var pv) ? pv : 0m;
            var listPrice = item.TryGetProperty("listPrice", out var lpEl) && lpEl.TryGetDecimal(out var lpv) && lpv > 0m ? lpv : price;
            var lineTotal = item.TryGetProperty("total", out var tEl) && tEl.TryGetDecimal(out var tv)
                ? tv
                : decimal.Round(qty * price, 2, MidpointRounding.AwayFromZero);
            result.Add(new ParsedProductLine(pid, title, sku, qty, price, listPrice, lineTotal));
        }

        return result;
    }

    private static List<(Guid ProductId, decimal Quantity, decimal Price)> ExtractLineTuplesFromDetails(string detailsJson) =>
        ParseProductLines(detailsJson).Select(l => (l.ProductId, l.Quantity, l.Price)).ToList();

    private static List<PosReceiptGood> ExtractGoodsFromDetails(string detailsJson) =>
        ParseProductLines(detailsJson)
            .Where(l => l.Quantity > 0)
            .Select(l => new PosReceiptGood(
                string.IsNullOrWhiteSpace(l.Sku) ? l.ProductId.ToString("N")[..8] : l.Sku,
                l.Name,
                l.Quantity,
                l.Price))
            .ToList();

    internal static DateTimeOffset ToKyivTime(DateTimeOffset utc)
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
            return TimeZoneInfo.ConvertTime(utc, tz);
        }
        catch (TimeZoneNotFoundException)
        {
            return utc;
        }
    }

    internal static DateOnly KyivToday(TimeProvider time) =>
        DateOnly.FromDateTime(ToKyivTime(time.GetUtcNow()).DateTime);

    internal static bool IsProviderFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException or InvalidOperationException or TimeoutException or CryptographicException
        || ex is OperationCanceledException && !ct.IsCancellationRequested;

    internal static IResult ValidationError(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    internal static IResult Conflict(string detail) =>
        Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);

    internal static IResult ProviderError(string title, string detail) =>
        Problems.Create(StatusCodes.Status502BadGateway, "fiscal.checkbox_error", title, detail);
}
