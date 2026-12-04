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
    string? BankAccountTitle);

public sealed record PosStoreOptionDto(Guid Id, string Title);

public sealed record PosContextDto(
    List<PosRegisterContextDto> Registers,
    List<PosStoreOptionDto> Stores,
    Guid? DefaultStoreId,
    string? DefaultStoreTitle,
    Guid? DefaultStockOrgId,
    Guid? WalkInPartnerId,
    string WalkInPartnerTitle);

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
    string? Comment = null);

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
    string? FiscalError);

public static class PosEndpoints
{
    private const string WalkInPartnerName = "Кінцевий споживач";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record OrgAccountRow(Guid Id, Guid OrgId, string Title, string Kind);
    private sealed record StoreRow(Guid Id, string Title);
    private sealed record PartnerInfoRow(Guid Id, string Title, string SourceId);
    private sealed record ProductCatalogRow(Guid Id, string Name, string Sku);
    private sealed record WarehouseStockCandidate(Guid OrgId, Guid ProductId, decimal Quantity);
    private sealed record CatalogStockRow(Guid ProductId, decimal Quantity, decimal ReservedQuantity, Guid? WarehouseOrgId, Guid? WarehouseStoreId);
    private sealed record ExistingPosDocRow(
        Guid Id,
        string Number,
        DateOnly Day,
        decimal Total,
        Guid OrgId,
        string Organization,
        Guid StoreId,
        Guid PartnerId,
        string PartnerTitle,
        string Details);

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
            .WithSummary("Контекст робочого місця касира: ПРРО з касами/рахунками ФОПів, склад за замовчуванням і кінцевий споживач.")
            .Produces<PosContextDto>();

        group.MapGet("/lookup", LookupAsync)
            .WithName("ConsolePosLookup")
            .WithSummary("Швидкий пошук товарів для каси за точним штрихкодом, артикулом або назвою (до 15 позицій).")
            .Produces<List<PosLookupItemDto>>();

        group.MapPost("/sales", CreateSaleAsync)
            .WithName("ConsolePosCreateSale")
            .WithSummary("Провести роздрібний продаж: видаткова накладна, атомарне списання складу, зарахування коштів у касу/банк ФОПа та чек Checkbox.")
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

        var registerDtos = registers.Select(r =>
        {
            OrgAccountRow? cash = null;
            OrgAccountRow? bank = null;
            if (r.OrgId is { } oid && accountsByOrg.TryGetValue(oid, out var orgAccounts))
            {
                cash = orgAccounts.FirstOrDefault(a => a.Kind == "cash");
                bank = orgAccounts.FirstOrDefault(a => a.Kind == "bank");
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
                bank?.Title);
        }).ToList();

        var stores = await db.Database.SqlQuery<StoreRow>($"""
            SELECT id, title FROM accounting.references WHERE kind = 'store' ORDER BY title, id
            """).ToListAsync(ct);

        var defaultWh = await warehouseSource.GetDefaultWarehouseAsync(ct);
        Guid? defaultStoreId = defaultWh?.StoreId;
        string? defaultStoreTitle = defaultWh?.Store;
        Guid? defaultStockOrgId = defaultWh?.OrgId;

        if (defaultStoreId is null && stores.Count > 0)
        {
            var preferred = stores.FirstOrDefault(s =>
                s.Title.Contains("Буча", StringComparison.OrdinalIgnoreCase)
                || s.Title.Contains("Головний", StringComparison.OrdinalIgnoreCase)) ?? stores[0];
            defaultStoreId = preferred.Id;
            defaultStoreTitle = preferred.Title;
        }

        var walkIn = await db.Database.SqlQuery<PartnerInfoRow>($"""
            SELECT id, title, source_id
            FROM accounting.partners
            WHERE merged_into IS NULL AND lower(trim(title)) = lower({WalkInPartnerName})
            ORDER BY id
            LIMIT 1
            """).SingleOrDefaultAsync(ct);

        return Results.Ok(new PosContextDto(
            registerDtos,
            stores.Select(s => new PosStoreOptionDto(s.Id, s.Title)).ToList(),
            defaultStoreId,
            defaultStoreTitle,
            defaultStockOrgId,
            walkIn?.Id,
            walkIn?.Title ?? WalkInPartnerName));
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
        var lower = term.ToLowerInvariant();

        var rows = await db.Database.SqlQuery<LookupSqlRow>($"""
            WITH candidates AS (
                SELECT
                    p.id,
                    coalesce(nullif(p.display_name, ''), p.name) AS name,
                    p.sku,
                    (SELECT a.value FROM catalog.product_attributes a
                     WHERE a.product_id = p.id
                       AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'barcode', 'ean', 'gtin')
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
                          AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'barcode', 'ean', 'gtin')
                          AND lower(trim(a.value)) = {lower}
                    ) AS exact_barcode,
                    (lower(trim(p.sku)) = {lower}) AS exact_sku,
                    ps.quantity AS cat_qty,
                    ps.reserved_quantity AS cat_reserved,
                    ps.warehouse_org_id AS linked_org_id,
                    ps.warehouse_store_id AS linked_store_id
                FROM catalog.products p
                LEFT JOIN catalog.product_prices pp ON pp.product_id = p.id
                LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
                WHERE NOT p.is_archived
                  AND (
                      lower(trim(p.sku)) = {lower}
                      OR strpos(lower(p.sku), {lower}) > 0
                      OR strpos(lower(p.name), {lower}) > 0
                      OR strpos(lower(coalesce(p.display_name, '')), {lower}) > 0
                      OR EXISTS (
                          SELECT 1 FROM catalog.product_attributes a
                          WHERE a.product_id = p.id
                            AND lower(trim(a.name)) IN ('штрихкод', 'штрих-код', 'barcode', 'ean', 'gtin')
                            AND strpos(lower(a.value), {lower}) > 0
                      )
                  )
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
                        (SELECT max(w.quantity)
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
                (strpos(lower(c.name), {lower}) = 1) DESC,
                c.name,
                c.id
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
        if (req.CashAmount < 0 || decimal.Round(req.CashAmount, 2) != req.CashAmount)
            return ValidationError("cashAmount", "Сума готівки має бути невід’ємною, до копійки.");
        if (req.CardAmount < 0 || decimal.Round(req.CardAmount, 2) != req.CardAmount)
            return ValidationError("cardAmount", "Сума карткою має бути невід’ємною, до копійки.");
        if (req.Comment is { Length: > 500 })
            return ValidationError("comment", "Коментар має бути до 500 символів.");

        var total = req.Lines.Sum(l => decimal.Round(l.Quantity * l.Price, 2, MidpointRounding.AwayFromZero));
        if (total <= 0)
            return ValidationError("lines", "Сума продажу має бути більшою за 0.");
        if (req.CashAmount + req.CardAmount != total)
            return ValidationError("payment", $"Сума оплати ({req.CashAmount + req.CardAmount:F2} грн) має дорівнювати сумі чека ({total:F2} грн).");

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
        if (sellingOrgId is not { } orgId || orgId == Guid.Empty)
            return ValidationError("orgId", "Для обраного ПРРО не вказано організацію (ФОП). Прив’яжіть ФОП у налаштуваннях ПРРО.");

        var today = KyivToday(time);
        var number = $"POS-{today:yyyyMMdd}-{req.Id.ToString("N")[..6].ToUpperInvariant()}";
        var trimmedComment = string.IsNullOrWhiteSpace(req.Comment) ? null : req.Comment.Trim();

        PosSaleResultDto committedResult;
        List<PosReceiptGood> receiptGoods;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var existing = await LoadExistingPosSaleAsync(db, req.Id, ct);
            if (existing is not null)
            {
                var storeTitleExisting = await db.Database.SqlQuery<string>(
                    $"SELECT title AS \"Value\" FROM accounting.references WHERE id = {existing.StoreId}").SingleAsync(ct);
                var existingResult = ToSaleResult(existing, storeTitleExisting);
                var existingLines = ExtractLineTuplesFromDetails(existing.Details);
                var requestedLines = req.Lines.Select(l => (l.ProductId, l.Quantity, l.Price)).ToList();

                if (existing.Total != total
                    || existing.OrgId != orgId
                    || existing.StoreId != req.StoreId
                    || existingResult.CashAmount != req.CashAmount
                    || existingResult.CardAmount != req.CardAmount
                    || existingResult.RegisterId != register?.Id
                    || existingResult.IssueFiscalReceipt != req.IssueFiscalReceipt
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

            var distinctProductIds = req.Lines.Select(l => l.ProductId).Distinct().ToArray();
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

            // Aggregate needed quantity per product and determine stock owner org on the selected store.
            var neededByProduct = req.Lines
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
            var positions = req.Lines.Select(l => new
            {
                product = new { id = l.ProductId, title = products[l.ProductId].Name, sku = products[l.ProductId].Sku },
                store = new { external_id = req.StoreId.ToString(), title = storeTitle },
                quantity = l.Quantity,
                price = l.Price,
                total = decimal.Round(l.Quantity * l.Price, 2, MidpointRounding.AwayFromZero),
            }).ToList();

            var draftRequest = new NewDraft(
                req.Id,
                partner.Id,
                "out",
                number,
                today,
                orgId.ToString(),
                req.StoreId.ToString(),
                req.Lines.Select(l => new NewLine(l.ProductId, l.Quantity, l.Price)).ToList());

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
                    cashAmount = req.CashAmount,
                    cardAmount = req.CardAmount,
                    issueFiscalReceipt = req.IssueFiscalReceipt,
                    comment = trimmedComment,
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

            // Acquire all product_stock locks upfront in deterministic global order to prevent AB-BA deadlocks across orgs.
            await reservations.LockAsync(distinctProductIds.OrderBy(x => x).ToArray(), ct);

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
                await RecordPosPaymentAsync(db, req.Id, today, req.CashAmount, "cash", cashAccount, $"{number} (Готівка)", staffName, ct);
            }

            if (req.CardAmount > 0 && bankAccount is not null)
            {
                await RecordPosPaymentAsync(db, req.Id, today, req.CardAmount, "bank", bankAccount, $"{number} (Картка)", staffName, ct);
            }

            audit.Record("pos.sale_completed", "AccountingDocument", req.Id.ToString(), new
            {
                number,
                total,
                req.CashAmount,
                req.CardAmount,
                orgId,
                req.StoreId,
                registerId = register?.Id,
                req.IssueFiscalReceipt,
            });

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            receiptGoods = req.Lines.Select(l => new PosReceiptGood(
                string.IsNullOrWhiteSpace(products[l.ProductId].Sku) ? l.ProductId.ToString("N")[..8] : products[l.ProductId].Sku,
                products[l.ProductId].Name,
                l.Quantity,
                l.Price)).ToList();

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
                FiscalError: null);
        }

        if (!req.IssueFiscalReceipt || register is null)
        {
            return Results.Ok(committedResult);
        }

        var (fiscalReceipt, fiscalError) = await TryIssueAndPersistFiscalReceiptAsync(
            db, fiscalPos, audit, req.Id, number, register, receiptGoods, req.CashAmount, req.CardAmount, ct);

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
        var existing = await LoadExistingPosSaleAsync(db, id, ct);
        if (existing is null) return Results.NotFound();

        var storeTitle = await db.Database.SqlQuery<string>(
            $"SELECT title AS \"Value\" FROM accounting.references WHERE id = {existing.StoreId}").SingleAsync(ct);

        var current = ToSaleResult(existing, storeTitle);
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
            db, fiscalPos, audit, id, existing.Number, register, goods, current.CashAmount, current.CardAmount, ct);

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
        CancellationToken ct)
    {
        var payments = new List<PosReceiptPayment>(2);
        if (cashAmount > 0) payments.Add(new PosReceiptPayment("CASH", cashAmount, "Готівка"));
        if (cardAmount > 0) payments.Add(new PosReceiptPayment("CASHLESS", cardAmount, "Картка"));

        try
        {
            var issued = await fiscalPos.IssuePosReceiptAsync(
                register.Id,
                new PosReceiptRequest(documentId, $"Чек {number}", goods, payments),
                ct);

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

            audit.Record("pos.receipt_fiscalized", "AccountingDocument", documentId.ToString(), new
            {
                register.Id,
                register.Label,
                issued.ProviderReceiptId,
                issued.FiscalCode,
                issued.IsStub,
            });
            await db.SaveChangesAsync(ct);

            return (receiptDto, null);
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            var message = string.IsNullOrWhiteSpace(ex.Message)
                ? "Checkbox не відповів. Продаж збережено — натисніть «Повторити чек»."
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

    private static async Task<AccountLockInfo?> ResolveMoneyAccountAsync(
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
                SELECT id, title, source_id
                FROM accounting.partners
                WHERE id = {pid} AND merged_into IS NULL
                """).SingleOrDefaultAsync(ct);
        }

        var existing = await db.Database.SqlQuery<PartnerInfoRow>($"""
            SELECT id, title, source_id
            FROM accounting.partners
            WHERE merged_into IS NULL AND lower(trim(title)) = lower({WalkInPartnerName})
            ORDER BY id
            LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (existing is not null) return existing;

        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('pos.walkin.partner', 0))", ct);

        existing = await db.Database.SqlQuery<PartnerInfoRow>($"""
            SELECT id, title, source_id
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
        return new PartnerInfoRow(newId, WalkInPartnerName, newId.ToString());
    }

    private static async Task RecordPosPaymentAsync(
        PoliValkoDbContext db,
        Guid documentId,
        DateOnly day,
        decimal amount,
        string method,
        AccountLockInfo account,
        string reference,
        string staffName,
        CancellationToken ct)
    {
        var paymentId = Guid.CreateVersion7();
        await SettlementOperationKeys.ReserveAsync(db, "payment", paymentId, ct);

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.invoice_payments(id, document_id, opening_id, day, amount, method, account_title, reference, account_id)
            VALUES({paymentId}, {documentId}, NULL, {day}, {amount}, {method}, {account.Title}, {reference}, {account.Id})
            """, ct);

        var txId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, invoice_payment_id, created_by)
            VALUES({txId}, {account.Id}, {day}, 'invoice_payment', {amount}, 'Оплата від клієнта', {reference}, {paymentId}, {staffName})
            """, ct);
    }

    private static Task<ExistingPosDocRow?> LoadExistingPosSaleAsync(PoliValkoDbContext db, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<ExistingPosDocRow>($"""
            SELECT id, number, day, total, native_org_id AS org_id, organization,
                   native_store_id AS store_id, native_partner_id AS partner_id, partner_title, details::text AS details
            FROM accounting.documents
            WHERE id = {id}
              AND source_account = 'polivalko-native'
              AND entity_type = 'invoice'
              AND kind = 'out'
              AND details->>'origin' = 'pos'
            """).SingleOrDefaultAsync(ct);

    private static PosSaleResultDto ToSaleResult(ExistingPosDocRow doc, string storeTitle)
    {
        decimal cashAmount = 0;
        decimal cardAmount = 0;
        Guid? registerId = null;
        var issueFiscalReceipt = false;
        PosFiscalReceiptDto? fiscalReceipt = null;
        string? fiscalError = null;

        using var parsed = JsonDocument.Parse(doc.Details);
        var root = parsed.RootElement;
        if (root.TryGetProperty("pos", out var posEl) && posEl.ValueKind == JsonValueKind.Object)
        {
            if (posEl.TryGetProperty("cashAmount", out var ca) && ca.TryGetDecimal(out var cashVal)) cashAmount = cashVal;
            if (posEl.TryGetProperty("cardAmount", out var cd) && cd.TryGetDecimal(out var cardVal)) cardAmount = cardVal;
            if (posEl.TryGetProperty("registerId", out var reg) && reg.ValueKind == JsonValueKind.String && Guid.TryParse(reg.GetString(), out var rid))
                registerId = rid;
            if (posEl.TryGetProperty("issueFiscalReceipt", out var ifr) && ifr.ValueKind is JsonValueKind.True or JsonValueKind.False)
                issueFiscalReceipt = ifr.GetBoolean();
        }

        if (root.TryGetProperty("fiscalReceipt", out var frEl) && frEl.ValueKind == JsonValueKind.Object)
        {
            fiscalReceipt = JsonSerializer.Deserialize<PosFiscalReceiptDto>(frEl.GetRawText(), Json);
        }

        if (root.TryGetProperty("fiscalError", out var errEl) && errEl.ValueKind == JsonValueKind.String)
        {
            fiscalError = errEl.GetString();
        }

        return new PosSaleResultDto(
            doc.Id,
            doc.Number,
            doc.Day,
            doc.Total,
            cashAmount,
            cardAmount,
            doc.OrgId,
            doc.Organization,
            doc.StoreId,
            storeTitle,
            doc.PartnerId,
            doc.PartnerTitle,
            registerId,
            issueFiscalReceipt,
            fiscalReceipt,
            fiscalError);
    }

    private static List<(Guid ProductId, decimal Quantity, decimal Price)> ExtractLineTuplesFromDetails(string detailsJson)
    {
        var result = new List<(Guid, decimal, decimal)>();
        using var parsed = JsonDocument.Parse(detailsJson);
        if (!parsed.RootElement.TryGetProperty("products", out var productsEl) || productsEl.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in productsEl.EnumerateArray())
        {
            if (!item.TryGetProperty("product", out var prodEl)) continue;
            if (!prodEl.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String || !Guid.TryParse(idEl.GetString(), out var pid))
                continue;
            var qty = item.TryGetProperty("quantity", out var qtyEl) && qtyEl.TryGetDecimal(out var qv) ? qv : 0m;
            var price = item.TryGetProperty("price", out var priceEl) && priceEl.TryGetDecimal(out var pv) ? pv : 0m;
            result.Add((pid, qty, price));
        }

        return result;
    }

    private static List<PosReceiptGood> ExtractGoodsFromDetails(string detailsJson)
    {
        var result = new List<PosReceiptGood>();
        using var parsed = JsonDocument.Parse(detailsJson);
        if (!parsed.RootElement.TryGetProperty("products", out var productsEl) || productsEl.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in productsEl.EnumerateArray())
        {
            if (!item.TryGetProperty("product", out var prodEl)) continue;
            var sku = prodEl.TryGetProperty("sku", out var skuEl) ? skuEl.GetString() : null;
            var id = prodEl.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var title = prodEl.TryGetProperty("title", out var titleEl) ? titleEl.GetString() : "Товар";
            var qty = item.TryGetProperty("quantity", out var qtyEl) && qtyEl.TryGetDecimal(out var qv) ? qv : 0m;
            var price = item.TryGetProperty("price", out var priceEl) && priceEl.TryGetDecimal(out var pv) ? pv : 0m;
            if (qty <= 0) continue;
            result.Add(new PosReceiptGood(
                string.IsNullOrWhiteSpace(sku) ? (id?[..Math.Min(8, id.Length)] ?? "POS") : sku,
                title ?? "Товар",
                qty,
                price));
        }

        return result;
    }

    private static DateOnly KyivToday(TimeProvider time)
    {
        var utcNow = time.GetUtcNow();
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcNow, tz).DateTime);
        }
        catch (TimeZoneNotFoundException)
        {
            return DateOnly.FromDateTime(utcNow.UtcDateTime);
        }
    }

    private static bool IsProviderFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException or InvalidOperationException or TimeoutException or CryptographicException
        || ex is OperationCanceledException && !ct.IsCancellationRequested;

    private static IResult ValidationError(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Conflict(string detail) =>
        Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);

    private static IResult ProviderError(string title, string detail) =>
        Problems.Create(StatusCodes.Status502BadGateway, "fiscal.checkbox_error", title, detail);
}
