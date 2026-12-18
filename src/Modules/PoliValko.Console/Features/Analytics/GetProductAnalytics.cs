using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Web;
using PoliValko.Navkolo.Contracts;
using PoliValko.Ordering.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Analytics;

internal static class GetProductAnalytics
{
    private static readonly int[] AllowedDays = [30, 90, 180, 365];
    private static readonly HashSet<string> AllowedSorts = new(StringComparer.Ordinal)
    {
        "relevance", "net_desc", "net_asc", "units_desc", "units_asc",
        "name_asc", "name_desc", "sku_asc", "sku_desc",
        "stock_desc", "stock_asc", "cover_asc", "cover_desc", "trend_desc",
    };

    public static async Task<Results<Ok<ProductAnalyticsDto>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        string? source, int? days, string? product, string? search, int? page, DateOnly? end,
        string? sort, int? pageSize, string? category, string? q, string? supplier,
        [FromServices] BusinessAnalyticsClient suppliers,
        [FromServices] IWebsiteProductSales website, [FromServices] IDnTradeProductSales archive,
        [FromServices] ICatalogReporting catalog, [FromServices] ProductAnalyticsSourceCache cache,
        [FromServices] ProductAnalyticsClient analytics, [FromServices] ILoggerFactory loggers,
        HttpContext http, TimeProvider time, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        source = NullIfBlank(source)?.ToLowerInvariant() ?? "web";
        var length = days ?? 90;
        var pageNumber = page ?? 1;
        var yesterday = KyivTime.Today(time).AddDays(-1);
        var to = end ?? yesterday;
        product = NullIfBlank(product);
        search = NullIfBlank(search) ?? NullIfBlank(q);
        sort = NullIfBlank(sort)?.ToLowerInvariant();
        category = NullIfBlank(category);

        Dictionary<string, string[]> errors = [];
        if (source is not ("web" or "dntrade")) errors["source"] = ["Оберіть джерело web або dntrade."];
        if (!AllowedDays.Contains(length)) errors["days"] = ["Допустимі періоди: 30, 90, 180 або 365 днів."];
        if (to > yesterday || to.Year < 2000) errors["end"] = ["Дата має бути між 2000 роком і вчорашнім днем включно."];
        if (pageNumber < 1) errors["page"] = ["Номер сторінки має бути додатним."];
        if (pageSize is < 1 or > 200) errors["pageSize"] = ["Розмір сторінки має бути від 1 до 200."];
        if (product?.Length > 512) errors["product"] = ["Задовгий ідентифікатор товару."];
        if (search?.Length > 120) errors["search"] = ["Скоротіть пошук до 120 символів."];
        if (sort is not null && !AllowedSorts.Contains(sort)) errors["sort"] = [$"Допустимі значення: {string.Join(", ", AllowedSorts)}."];
        if (category?.Length > 200) errors["category"] = ["Задовгий фільтр категорії."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        if (!analytics.IsConfigured) return ServiceUnavailable();

        var timer = Stopwatch.StartNew();
        var historyFrom = new DateOnly(to.Year, to.Month, 1).AddMonths(-36);
        var sales = await cache.ReadAsync(source, historyFrom, to, source == "web" ? website.ReadAsync : archive.ReadAsync, ct);
        if (end is null && source == "dntrade" && sales.LastSourceDay is { Year: >= 2000 } last && last < to)
        {
            to = last;
            var archiveStart = new DateOnly(to.Year, to.Month, 1).AddMonths(-36);
            if (archiveStart < historyFrom)
                sales = await cache.ReadAsync(source, archiveStart, to, archive.ReadAsync, ct);
        }
        var salesMs = timer.ElapsedMilliseconds;
        var from = to.AddDays(1 - length);
        var previousFrom = from.AddDays(-length);

        if (Guid.TryParse(product, out var productId))
        {
            product = productId.ToString("D");
        }

        var currentEnd = to == yesterday;
        void LogSlowRequest(string mode, long scopeMs, long catalogEndMs)
        {
            var totalMs = timer.ElapsedMilliseconds;
            if (totalMs < 1000) return;
            loggers.CreateLogger(typeof(GetProductAnalytics)).LogInformation(
                "Slow product analytics {Source} {Mode} sales_ms={SalesMs} scope_ms={ScopeMs} catalog_ms={CatalogMs} report_ms={ReportMs}",
                source, mode, salesMs, scopeMs, catalogEndMs - salesMs - scopeMs, totalMs - catalogEndMs);
        }

        if (!string.IsNullOrWhiteSpace(supplier))
        {
            var scope = await suppliers.SupplierScopeAsync(supplier, to, ct);
            var ids = scope.Ids;
            // The source and its cached report are shared across users. Build a separate projection.
            var selected = sales with
            {
                Rows = sales.Rows.Where(r => scope.IncludesSalesRow(r.CatalogProductId, r.ProductKey)).ToArray(),
                IgnoredDocuments = 0,
                UnmatchedLines = 0,
            };
            var scopeMs = timer.ElapsedMilliseconds - salesMs;
            var products = await catalog.GetAnalyticsProductsAsync(ids, ct);
            var inventoryCounts = await catalog.GetSupplierInventoryAsync(ids, ct);
            var scopedCatalogEndMs = timer.ElapsedMilliseconds;
            var scoped = await analytics.BuildAsync(new ProductAnalyticsRequest(
                source, from, to, previousFrom, currentEnd, product, search, pageNumber, selected, products,
                inventoryCounts, sort, pageSize, category), ct);
            LogSlowRequest("supplier", scopeMs, scopedCatalogEndMs);
            if (scoped is null) return ServiceUnavailable();
            return TypedResults.Ok(scoped);
        }

        if (cache.TryGetReport(sales, source, from, to, currentEnd, product, search, pageNumber, sort, pageSize, category, out var cachedReport)
            && cachedReport is not null)
        {
            LogSlowRequest("cached", 0, salesMs);
            return TypedResults.Ok(cachedReport);
        }

        var (catalogProducts, inventory) = await cache.ReadCatalogSnapshotAsync(
            sales,
            productId,
            token =>
            {
                var catalogIds = sales.Rows
                    .Select(row => row.CatalogProductId).OfType<Guid>().ToHashSet();
                if (productId != Guid.Empty) catalogIds.Add(productId);
                return catalog.GetAnalyticsProductsAsync(catalogIds, token);
            },
            catalog.GetAnalyticsInventoryAsync,
            ct);
        var catalogEndMs = timer.ElapsedMilliseconds;
        var report = await analytics.BuildAsync(new ProductAnalyticsRequest(
            source, from, to, previousFrom, currentEnd, product, search, pageNumber, sales, catalogProducts, inventory, sort, pageSize, category), ct);
        LogSlowRequest("standard", 0, catalogEndMs);
        if (report is null) return ServiceUnavailable();
        cache.SetReport(sales, source, from, to, currentEnd, product, search, pageNumber, sort, pageSize, category, report);
        return TypedResults.Ok(report);
    }

    private static ProblemHttpResult ServiceUnavailable() => Problems.Create(StatusCodes.Status503ServiceUnavailable,
        "analytics.unavailable", "Аналітика тимчасово недоступна", "Спробуйте оновити звіт за кілька хвилин.");

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
