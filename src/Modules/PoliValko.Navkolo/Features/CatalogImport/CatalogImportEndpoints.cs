using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Navkolo.Features.CatalogImport;

internal static class CatalogImportEndpoints
{
    public static RouteGroupBuilder Map(RouteGroupBuilder console)
    {
        var group = console.MapGroup("/integration/navkolo").WithTags("Console").RequireStaff(PermissionKeys.CatalogImportRun);
        group.MapGet("/import/suppliers", (Catalog.Contracts.ICatalogImporter importer, CancellationToken ct) =>
                importer.FilePartnersAsync(ct))
            .RequirePermission(PermissionKeys.ProductsView)
            .RequirePermission(PermissionKeys.AccountingView)
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.ProductAnalyticsView)
            .WithName("ConsoleCatalogImportSuppliers");
        group.MapPost("/import/preview", ImportCatalogFile.PreviewAsync)
            .RequirePermission(PermissionKeys.ProductsView)
            .DisableAntiforgery()
            .WithName("ConsolePreviewCatalogImport")
            .Produces<Catalog.Contracts.CatalogFilePreview>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        group.MapPost("/import/confirm", ImportCatalogFile.ConfirmAsync)
            .RequirePermission(PermissionKeys.ProductsView)
            .DisableAntiforgery()
            .WithName("ConsoleConfirmCatalogImport")
            .Produces<Contracts.ImportRunDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/import", ImportCatalogFile.HandleAsync)
            .DisableAntiforgery()
            .WithName("ConsoleImportCatalog")
            .WithSummary("Імпорт каталогу з файлу JSON або CSV зі звітом помилок")
            .Produces<Contracts.ImportRunDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        return console;
    }
}
