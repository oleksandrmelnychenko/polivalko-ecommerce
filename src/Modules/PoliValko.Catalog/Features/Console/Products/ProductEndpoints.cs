using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class ProductEndpoints
{
    public static RouteGroupBuilder Map(RouteGroupBuilder catalog)
    {
        catalog.MapGroup("/product-codes")
            .RequireStaff(PermissionKeys.ProductsView, PermissionKeys.AccountingView, PermissionKeys.OrdersView,
                PermissionKeys.ProductAnalyticsView, PermissionKeys.DashboardView, PermissionKeys.CollectionsManage)
            .MapGet(string.Empty, ProductCodesAsync)
            .WithName("ConsoleProductCodes");

        var products = catalog.MapGroup("/products").RequireStaff(PermissionKeys.ProductsView);
        var bundles = products.MapGroup("/{id:guid}/bundle").RequireAuthorization(
            PermissionRequirement.PolicyName([PermissionKeys.ProductsEdit]), PermissionRequirement.PolicyName([PermissionKeys.CatalogImportRun]));
        bundles.MapGet("/", BundleEditor.ReadAsync).WithName("GetBundle");
        bundles.MapPut("/", BundleEditor.SaveAsync).WithName("SetBundle").Produces<BundleConfig>();
        var cards = products.MapGroup("/cards").RequireAuthorization(
            PermissionRequirement.PolicyName([PermissionKeys.ProductsEdit]), PermissionRequirement.PolicyName([PermissionKeys.CatalogImportRun]));
        cards.MapGet("/", ProductCardFile.ExportAsync).WithName("ConsoleExportCards").Produces<List<CardRow>>();
        cards.MapPost("/", ProductCardFile.ImportAsync).WithName("ConsoleImportCards").Produces<CardPreview>();
        cards.MapGet("/latest", ProductCardFile.LatestAsync).WithName("ConsoleLatestCards");
        cards.MapPost("/{id:guid}/undo", ProductCardFile.UndoAsync).WithName("ConsoleUndoCards");
        products.MapPost(string.Empty, ProductLifecycle.CreateAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleCreateProduct");
        products.MapPut("/{id:guid}/archive", ProductLifecycle.SetArchiveAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleSetProductArchive");
        products.MapPost("/archive", BulkProductRemoval.ArchiveAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleArchiveProducts");
        products.MapPost("/merge", MergeProducts.HandleAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .RequirePermission(PermissionKeys.ProductsDelete)
            .WithName("ConsoleMergeProducts");
        products.MapPost("/delete", BulkProductRemoval.DeleteAsync)
            .RequirePermission(PermissionKeys.ProductsDelete)
            .WithName("ConsoleDeleteProducts");
        products.MapGet(string.Empty, ListProducts.HandleAsync)
            .WithName("ConsoleListProducts")
            .WithSummary("Товари: повнотекстовий пошук за всіма полями (назва, артикул, штрихкод, бренд, категорія, опис, характеристики, постачальники) і фільтри");
        products.MapGet("/organic", OrganicCatalog.HandleAsync)
            .RequirePermission(PermissionKeys.ProductAnalyticsView)
            .WithName("ConsoleOrganicCatalog")
            .WithSummary("Семантичне ядро та якість видимих сторінок каталогу");
        products.MapPost("/visibility", SetProductsVisibility.HandleAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleSetProductsVisibility")
            .WithSummary("Показати або приховати кілька товарів одним запитом (до 200)");
        products.MapPut("/{id:guid}/availability-mode", SetProductAvailabilityMode.SetSingleAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleSetProductAvailabilityMode")
            .WithSummary("Змінити режим вітринної наявності товару")
            .ProducesProblem(StatusCodes.Status404NotFound);
        products.MapPost("/availability-mode", SetProductAvailabilityMode.SetBulkAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleSetProductsAvailabilityMode")
            .WithSummary("Масово змінити режим вітринної наявності до 200 товарів");
        products.MapPut("/{id:guid}/edited", SetProductEdited.SetSingleAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleSetProductEdited")
            .WithSummary("Позначити товар як відредагований або зняти позначку")
            .ProducesProblem(StatusCodes.Status404NotFound);
        products.MapPost("/edited", SetProductEdited.SetBulkAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleSetProductsEdited")
            .WithSummary("Масово позначити або зняти позначку редагування до 200 товарів");
        products.MapGet("/{id:guid}", GetConsoleProduct.HandleAsync)
            .WithName("ConsoleGetProduct")
            .WithSummary("Товар: поля Navkolo (лише читання) і поля сайту")
            .ProducesProblem(StatusCodes.Status404NotFound);
        products.MapPut("/{id:guid}", UpdateProduct.HandleAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleUpdateProduct")
            .WithSummary("Поля сайту: назва для вітрини, адреса, розділ, опис, характеристики, SEO, видимість")
            .ProducesProblem(StatusCodes.Status404NotFound);
        products.MapPost("/{id:guid}/images", UploadProductImage.HandleAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .DisableAntiforgery()
            .WithName("ConsoleUploadProductImage")
            .WithSummary("Завантаження фото (JPEG, PNG або WebP, до 10 МБ)")
            .ProducesProblem(StatusCodes.Status404NotFound);
        products.MapPut("/{id:guid}/images", UpdateProductImages.HandleAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleUpdateProductImages")
            .WithSummary("Порядок фото та підписи alt")
            .ProducesProblem(StatusCodes.Status404NotFound);
        products.MapDelete("/{id:guid}/images/{imageId:guid}", DeleteProductImage.HandleAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleDeleteProductImage")
            .WithSummary("Видалення фото")
            .ProducesProblem(StatusCodes.Status404NotFound);
        products.MapGet("/counts", CountProducts.HandleAsync)
            .WithName("ConsoleProductCounts")
            .WithSummary("Кількість товарів для швидких вкладок: усі, потребують заповнення, нові за 30 днів, приховані з залишком, без залишку");
        products.MapPost("/bulk", BulkUpdateProducts.HandleAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleBulkUpdateProducts")
            .WithSummary("Масова зміна до 200 товарів: розділ, бренд (порожній рядок прибирає бренд), мітки, видимість");
        products.MapPost("/links/read", ProductLinkBuilder.ReadAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleReadProductLinks")
            .WithSummary("Супутні товари й аналоги вибраних карток");
        products.MapPut("/links", ProductLinkBuilder.SaveAsync)
            .RequirePermission(PermissionKeys.ProductsEdit)
            .WithName("ConsoleSaveProductLinks")
            .WithSummary("Зберегти перевірені зміни зв’язків до 200 карток");
        products.MapPost("/stock", AdjustUpstreamStock.HandleAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleAdjustUpstreamStock")
            .WithSummary("Змінити лише залишки джерела після перевірки поточних залишків і резервів");
        products.MapPost("/price", AdjustUpstreamPrice.HandleAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun, PermissionKeys.ProductPricesAdjust)
            .WithName("ConsoleAdjustUpstreamPrice")
            .WithSummary("Змінити роздрібні ціни із перевіркою поточної ціни та збереженням стану акції");

        return catalog;
    }
    private static async Task<Dictionary<Guid, string?>> ProductCodesAsync(
        Guid[] ids, PoliValkoDbContext db, CancellationToken ct)
    {
        var requested = ids.Distinct().Take(100).ToArray();
        var rows = await db.Set<Product>().AsNoTracking()
            .Where(p => requested.Contains(p.Id))
            .Select(p => new { p.Id, p.NavkoloId, p.SourceCode, p.Sku })
            .ToListAsync(ct);
        return rows.ToDictionary(p => p.Id,
            p => ProductIdentifiers.Resolve(p.Id, p.NavkoloId, p.SourceCode, p.Sku, null).Code);
    }
}
