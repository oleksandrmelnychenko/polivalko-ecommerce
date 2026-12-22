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

public static partial class PosEndpoints
{
    private const string WalkInPartnerName = "Кінцевий споживач";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record OrgAccountRow(Guid Id, Guid OrgId, string Title, string Kind);
    private sealed record StoreRow(Guid Id, string Title);
    private sealed record PosRefTitleRow(Guid Id, string Kind, string Title);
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

    internal sealed record UnifiedPosDocRow(
        Guid DocumentId,
        string SourceAccount,
        string Number,
        DateOnly Day,
        DateTimeOffset OccurredAt,
        decimal Subtotal,
        decimal DiscountPercent,
        decimal DiscountAmount,
        decimal Total,
        decimal CashAmount,
        decimal CardAmount,
        decimal DebtAmount,
        decimal DebtOffsetAmount,
        string? GiftCertificateCode,
        decimal GiftCertificateAmount,
        Guid OrgId,
        string Organization,
        Guid StoreId,
        string StoreTitle,
        Guid PartnerId,
        string PartnerTitle,
        string? PartnerPhone,
        Guid? ShiftId,
        Guid? RegisterId,
        bool IssueFiscalReceipt,
        string? OrderNumber,
        string? Reason,
        Guid? ParentDocumentId,
        string? FiscalReceiptJson,
        string? FiscalError);

    private sealed record UnifiedPosLineRow(
        Guid DocumentId,
        Guid ProductId,
        string Name,
        string Sku,
        decimal Quantity,
        decimal Price,
        decimal ListPrice,
        decimal Total);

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
        decimal Total,
        string? Code = null,
        decimal DiscountTotal = 0m);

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
            .RequirePermission(PermissionKeys.AccountingPay, PermissionKeys.PosSales)
            .Produces<PosSaleResultDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/sales/{id:guid}/fiscalize", RetryFiscalizeAsync)
            .WithName("ConsolePosRetryFiscalize")
            .WithSummary("Повторити фіскалізацію чека Checkbox для вже проведеного касового продажу.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingPost)
            .RequirePermission(PermissionKeys.AccountingPay, PermissionKeys.PosSales)
            .Produces<PosSaleResultDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/sales/{id:guid}/return", CreateReturnAsync)
            .WithName("ConsolePosReturnSale")
            .WithSummary("Провести повне або часткове повернення касового продажу: відновлення залишків, повернення коштів із каси/рахунку ФОПа та чек повернення Checkbox.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingPost)
            .RequirePermission(PermissionKeys.AccountingPay, PermissionKeys.PosSales)
            .Produces<PosReturnResultDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/returns/{id:guid}/fiscalize", RetryReturnFiscalizeAsync)
            .WithName("ConsolePosRetryReturnFiscalize")
            .WithSummary("Повторити фіскалізацію чека повернення Checkbox для вже проведеного касового повернення.")
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingPost)
            .RequirePermission(PermissionKeys.AccountingPay, PermissionKeys.PosSales)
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
            .RequirePermission(PermissionKeys.AccountingPay, PermissionKeys.PosSales)
            .Produces<PosShiftStatus>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapPost("/shifts/{registerId:guid}/close", CloseShiftAsync)
            .WithName("ConsolePosCloseShift")
            .WithSummary("Закрити касову зміну Checkbox (Z-звіт) для вибраного ПРРО.")
            .RequirePermission(PermissionKeys.AccountingPay, PermissionKeys.PosSales)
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
        HttpContext http,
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

        var canChooseAccounts = await http.HasStaffPermissionAsync(PermissionKeys.AccountingPay, ct);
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
                canChooseAccounts ? cash?.Id : null,
                canChooseAccounts ? cash?.Title : null,
                canChooseAccounts ? bank?.Id : null,
                canChooseAccounts ? bank?.Title : null,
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

        List<PosRecentSaleDto> recentSales = await http.IsStaffAdminAsync(ct)
            ? await LoadRecentSalesAsync(db, orgTaxIds, ct)
            : [];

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
}
