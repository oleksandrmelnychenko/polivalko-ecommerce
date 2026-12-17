using System.Text.Json;
using System.Xml;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Sync;
using PoliValko.Navkolo.Contracts;

namespace PoliValko.Navkolo.Features.CatalogImport;

internal static class ImportCatalogFile
{
    public const long MaxFileBytes = 20 * 1024 * 1024;

    public static Task<IResult> PreviewAsync(IFormFile file, [FromForm] string options,
        HttpContext context, ICatalogImporter importer, CancellationToken ct) =>
        ProcessAsync(file, options, null, context, importer, ct);

    public static Task<IResult> ConfirmAsync(IFormFile file, [FromForm] string options, [FromForm] string token,
        HttpContext context, ICatalogImporter importer, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(token) ? Task.FromResult(Invalid("Спочатку перевірте файл."))
        : ProcessAsync(file, options, token, context, importer, ct);

    // Compatibility with the existing feed client. Never accept supplier changes through this route.
    public static Task<IResult> HandleAsync(IFormFile file, HttpContext context, ICatalogImporter importer, CancellationToken ct) =>
        ProcessAsync(file, null, null, context, importer, ct, legacy: true);

    private static IResult Invalid(string detail) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [detail] });

    private static async Task<IResult> ProcessAsync(IFormFile file, string? options, string? token, HttpContext context,
        ICatalogImporter importer, CancellationToken ct, bool legacy = false)
    {
        if (file.Length == 0 || file.Length > MaxFileBytes) return Invalid("Файл порожній або більший за 20 МБ.");
        var services = context.RequestServices;
        List<CatalogFileRow> rows;
        CatalogFileOptions settings;
        try
        {
            settings = legacy
                ? new(["name", "sku", "price", "oldPrice", "stock", "brand", "description", "variantGroup", "variantLabel", "media"], true)
                : JsonSerializer.Deserialize<CatalogFileOptions>(options ?? "", JsonSerializerOptions.Web)
                    ?? throw new FormatException("Перевірте параметри імпорту.");
            if (settings.Supplier != null)
            {
                var auth = services.GetRequiredService<IAuthorizationService>();
                foreach (var permission in new[] { PermissionKeys.AccountingView, PermissionKeys.AccountingEdit, PermissionKeys.ProductAnalyticsView })
                    if (!(await auth.AuthorizeAsync(context.User, context, PermissionRequirement.PolicyName([permission]))).Succeeded)
                        return Results.Forbid();
            }
            await using var stream = file.OpenReadStream();
            rows = await CatalogFileParser.ParseAsync(stream, file.FileName, ct, legacy ? null : settings);
            if (!legacy && token == null)
                return Results.Ok(await importer.ImportFileAsync(rows, settings, null, ct));
        }
        catch (JsonException) { return Invalid("Перевірте формат JSON і назви полів."); }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or OverflowException)
        {
            return Invalid("Перевірте структуру файлу Excel. Потрібен формат XLSX без пароля.");
        }
        catch (FormatException ex) { return Invalid(ex.Message); }

        var journal = services.GetRequiredService<ISyncJournal>();
        var db = services.GetRequiredService<PoliValkoDbContext>();
        // Confirmations commit together with their audit and history. A stale preview is not a failed sync.
        await using var transaction = legacy ? null : await db.Database.BeginTransactionAsync(ct);
        CatalogFilePreview? confirmed = null;
        if (!legacy)
        {
            try { confirmed = await importer.ImportFileAsync(rows, settings, token, ct); }
            catch (FormatException ex) { return Results.Problem(statusCode: 409, detail: ex.Message); }
        }
        var run = await journal.RunAsync(NavkoloJobs.Import, context.User.StaffName(), async cancellation =>
        {
            var plan = confirmed ?? await importer.ImportFileAsync(rows, settings, null, cancellation, legacy: true);
            var errors = plan.Rows.Where(r => r.Action == "error")
                .Select(r => new SyncError($"Рядок {r.Line} · {r.Code}", r.Details[0])).ToList();
            var summary = new CatalogImportResult(plan.Created, plan.Updated, plan.Unchanged, errors).Summary;
            var skipped = plan.Rows.Count(r => r.Action == "skipped");
            var skipNote = skipped > 0 ? $". Пропущено: {skipped}" : "";
            return new SyncResult($"Файл {file.FileName}, рядків: {rows.Count}. {summary}. Прив’язок: {plan.Linked}{skipNote}", errors);
        }, ct);

        services.GetRequiredService<IAuditLog>().Record("catalog.imported", "CatalogImport", run.Id.ToString(),
            new { file.FileName, rows = rows.Count, run.Status, run.ErrorCount, settings.Fields, settings.AllowCreate,
                settings.Supplier, corrections = settings.Corrections?.Count, legacy });
        await db.SaveChangesAsync(ct);
        if (run.Status == SyncRunStatus.Failed) return Results.Problem(statusCode: 500, detail: "Імпорт не завершено. Перевірте історію.");
        if (transaction != null)
        {
            await transaction.CommitAsync(ct);
            await services.GetRequiredService<IStorefrontCache>()
                .InvalidateAsync([StorefrontTags.Catalog, StorefrontTags.Products, StorefrontTags.Collections], ct);
        }
        return Results.Ok(ImportRunDto.From(run));
    }
}
