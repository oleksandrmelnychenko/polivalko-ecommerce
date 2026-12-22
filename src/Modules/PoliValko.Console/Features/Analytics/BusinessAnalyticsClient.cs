using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Infrastructure.Organic;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Analytics;

internal sealed record OrderWaybillDto(string Number, DateOnly Date);
internal sealed record OrderWaybillsDto(string Status, IReadOnlyList<OrderWaybillDto>? Waybills);

internal sealed record SupplierMovementRow(string Name, string? Code, string? Sku, decimal NetQuantity,
    string? SalesUnit, decimal? Cost, decimal CoveredCost, int Lines, int CostedLines);
internal sealed record SupplierMovementReport(DateOnly Start, DateOnly Through, List<SupplierMovementRow> Products,
    int Excluded, int IncompleteProducts);

internal sealed class BusinessAnalyticsClient(HttpClient http, PoliValko.Ordering.Contracts.INovaRegistryKey? nova = null) : PoliValko.Ordering.Contracts.IWaybillRegistry
{
    private async Task UseSenderAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (nova is null || await nova.RegistryKeyAsync(ct) is not { } key) return;
        if (!http.DefaultRequestHeaders.Contains("X-Internal-Auth") ||
            http.BaseAddress is not { } uri || (uri.Scheme != "https" && !uri.IsLoopback && uri.Host != "business-analytics"))
            throw new HttpRequestException("Private registry unavailable");
        request.RequestUri = new Uri("configured-" + request.RequestUri!.OriginalString, UriKind.Relative);
        request.Headers.Add("X-Nova-Sender-Key", key);
    }

    public async Task<string[]?> FindAsync(string number, CancellationToken ct)
    {
        if (http.BaseAddress is null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "order-waybills/" + Uri.EscapeDataString(number) + "?refresh=true");
            await UseSenderAsync(request, timeout.Token);
            using var response = await http.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<OrderWaybillsDto>(timeout.Token);
            return result is { Status: "complete", Waybills: { } bills } ? bills.Select(b => b.Number).ToArray() : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    internal sealed record SupplierScope(HashSet<Guid> Ids, HashSet<string> Archive, bool Unassigned)
    {
        public bool IncludesArchive(string? reference) =>
            Unassigned != (reference is not null && Archive.Contains(reference.ToLowerInvariant()));

        public bool IncludesSalesRow(Guid? id, string key) => id.HasValue ? Ids.Contains(id.Value)
            : IncludesArchive(key.StartsWith("dntrade:", StringComparison.OrdinalIgnoreCase) ? key[8..] : null);
    }

    internal async Task<SupplierScope> SupplierScopeAsync(string supplier, DateOnly through, CancellationToken ct)
    {
        var url = $"supplier-products?supplier={Uri.EscapeDataString(supplier.Trim())}&to={through:yyyy-MM-dd}&archive=1";
        return await http.GetFromJsonAsync<SupplierScope>(url, ct)
            ?? throw new HttpRequestException("Supplier membership is unavailable");
    }

    internal async Task<HashSet<Guid>> SupplierProductsAsync(string supplier, DateOnly through, CancellationToken ct)
    {
        var url = $"supplier-products?supplier={Uri.EscapeDataString(supplier.Trim())}&to={through:yyyy-MM-dd}";
        return await http.GetFromJsonAsync<HashSet<Guid>>(url, ct)
            ?? throw new HttpRequestException("Supplier membership is unavailable");
    }

    internal static async ValueTask<object?> RequireSupplierAccess(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        if (context.Request.Query.TryGetValue("supplier", out var values))
        {
            if (values.Count != 1 || values[0]?.Length > 160)
                return Results.BadRequest(new { title = "Перевірте постачальника" });
            var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
            foreach (var permission in new[] { PermissionKeys.AccountingView, PermissionKeys.ProductAnalyticsView })
            {
                var check = await authorization.AuthorizeAsync(context.User, context,
                    PermissionRequirement.PolicyName([permission]));
                if (!check.Succeeded) return Results.Forbid();
            }
        }
        return await next(invocation);
    }

    internal const long MaxResponseBytes = 10 * 1024 * 1024;

    internal sealed record OfferItem(Guid Id, DateOnly Last, decimal Quantity, string Unit, decimal Price, Guid? OfferId);
    private sealed record Buyer(Guid Id, List<OfferItem> Items);
    private sealed record RecommendationReport(List<Buyer> Clients);

    internal async Task<OfferItem?> FindOffer(Guid partner, Guid product, int days, CancellationToken ct)
    {
        if (http.BaseAddress is null) throw new HttpRequestException("Analytics unavailable");
        var safeDays = days is 7 or 30 or 90 ? days : 30;
        var report = await http.GetFromJsonAsync<RecommendationReport>(
            $"documents?analysis=customer-recommendations&days={safeDays}&partner={partner:D}&product={product:D}", ct);
        return report?.Clients.FirstOrDefault(c => c.Id == partner)?.Items.FirstOrDefault(i => i.Id == product);
    }

    public static void Map(RouteGroupBuilder console)
    {
        var orders = console.MapGroup("/orders").WithTags("Console").RequireStaff(PermissionKeys.OrdersView);
        orders.MapGet("/{number}/waybills", (string number, string? refresh, BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
        {
            var normalized = number.Trim().ToUpperInvariant();
            if (normalized.Length is < 4 or > 22 || !normalized.StartsWith("PV-", StringComparison.Ordinal)
                || !normalized[3..].All(char.IsAsciiDigit))
                return Task.FromResult<IResult>(Results.NotFound());
            if (!TryParseRefresh(refresh, out var forceRefresh))
            {
                return Task.FromResult<IResult>(Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["refresh"] = ["Допустимі значення: true, false, 1, 0."],
                }));
            }
            return client.Send("order-waybills/" + normalized, context, ct, forceRefresh ? "?refresh=true" : "");
        }).WithName("ConsoleOrderWaybills").WithSummary("ТТН з реєстру відправника за номером замовлення магазину")
            .Produces<OrderWaybillsDto>().Produces(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var suppliers = console.MapGroup("/business-analytics").WithTags("Console").RequireStaff(PermissionKeys.AccountingView)
            .RequireAuthorization(PermissionRequirement.PolicyName([PermissionKeys.ProductsView]));
        suppliers.MapGet("/supplier-stock", (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            {
                var query = context.Request.Query;
                if (query.Keys.Any(key => key is not ("days" or "coverDays" or "seasonal" or "stock" or "sort"
                    or "page" or "pageSize" or "supplier" or "search" or "refresh")) || query.Any(p => p.Value.Count != 1))
                    return Task.FromResult<IResult>(Results.BadRequest());
                var filters = NormalizeQuery(query);
                return client.SupplierStock("?analysis=supplier-stock" +
                    (filters.Length > 0 ? "&" + filters[1..] : ""), context, ct);
            })
            .RequirePermission(PermissionKeys.SupplierPurchasing)
            .AddEndpointFilter(RequireAccountingEditForRefreshFilter)
            .WithName("ConsoleSupplierPurchasing");
        suppliers.MapGet("/supplier-options", (DateOnly to, BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            client.Send("documents", context, ct, $"?analysis=suppliers&to={to:yyyy-MM-dd}"))
            .RequirePermission(PermissionKeys.SupplierMovement)
            .WithName("ConsoleSupplierMovementOptions");
        suppliers.MapGet("/supplier-movement", (string supplier, DateOnly from, DateOnly to,
            BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            client.Movement(supplier, from, to, context, ct))
            .RequirePermission(PermissionKeys.SupplierMovement)
            .WithName("ConsoleSupplierMovement").Produces<SupplierMovementReport>();

        var group = console.MapGroup("/business-analytics").WithTags("Console").RequireStaff(PermissionKeys.ProductAnalyticsView);
        group.MapGet("/organic", async Task<IResult> (IConfiguration config, ISettingsStore settings,
            HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Json(await OrganicReport.ReadAsync(config, settings, ct));
        })
            .RequirePermission(PermissionKeys.ProductsView)
            .RequirePermission(PermissionKeys.AccountingView)
            .WithName("BusinessOrganicSearch")
            .WithSummary("Google Search Console, індексація та органічний трафік GA4")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        foreach (var (operation, name, summary) in new[]
        {
            ("status", "BusinessAnalyticsStatus", "Стан актуальності виробничого аналітичного знімка"),
            ("report", "BusinessAnalyticsReport", "Звіт обороту, прибутку та асортименту"),
            ("forecast", "BusinessAnalyticsForecast", "Прогноз попиту, обороту та закупівель"),
            ("documents", "BusinessAnalyticsDocuments", "Аналітика за документами продажу та залишками"),
            ("yoy", "BusinessAnalyticsYoy", "Ієрархічна динаміка продажів рік до року (групи та підгрупи)"),
            ("yoy-products", "BusinessAnalyticsYoyProducts", "Товари вибраної категорії в динаміці рік до року"),
            ("yoy-product-months", "BusinessAnalyticsYoyProductMonths", "Помісячна динаміка конкретного товару за всі роки"),
            ("yoy-category-months", "BusinessAnalyticsYoyCategoryMonths", "Помісячна динаміка групи або підгрупи за всі роки"),
        })
        {
            var route = group.MapGet("/" + operation, (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
                client.Send(operation, context, ct))
                .WithName(name)
                .WithSummary(summary)
                .AddEndpointFilter(RequireAccountingEditForRefreshFilter);

            if (operation == "documents")
            {
                route.RequirePermission(PermissionKeys.AccountingView)
                    .AddEndpointFilter(async (invocation, next) =>
                    {
                        var context = invocation.HttpContext;
                        if (context.Request.Query["analysis"].Any(value =>
                                string.Equals(value?.Trim(), "stock-turnover", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(value?.Trim(), "supplier-stock", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(value?.Trim(), "supplier-delta", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(value?.Trim(), "customer-recommendations", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(value?.Trim(), "recommendation-results", StringComparison.OrdinalIgnoreCase)))
                        {
                            var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
                            var check = await authorization.AuthorizeAsync(context.User, context,
                                PermissionRequirement.PolicyName([PermissionKeys.ProductsView]));
                            if (!check.Succeeded) return Results.Forbid();
                        }
                        return await next(invocation);
                    });
            }
            else if (operation is "yoy" or "yoy-products" or "yoy-product-months" or "yoy-category-months")
            {
                route.RequirePermission(PermissionKeys.AccountingView)
                    .RequirePermission(PermissionKeys.ProductsView)
                    .Produces(StatusCodes.Status200OK)
                    .ProducesProblem(StatusCodes.Status400BadRequest)
                    .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
                if (operation is "yoy-product-months" or "yoy-category-months")
                {
                    route.ProducesProblem(StatusCodes.Status404NotFound);
                }
            }
        }
        group.MapGet("/winter", (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            client.Send("winter", context, ct))
            .RequirePermission(PermissionKeys.AccountingView)
            .AddEndpointFilter(RequireAccountingEditForRefreshFilter)
            .WithName("BusinessWinterSales");
        group.MapPost("/offer-draft", (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            client.Send("offer-draft", context, ct)).RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingView).WithName("BusinessOfferDraft");
        group.MapPost("/refresh", (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            client.Send("refresh", context, ct)).RequirePermission(PermissionKeys.AccountingEdit).WithName("BusinessAnalyticsRefresh");
        group.MapPut("/policy", (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            client.Send("policy", context, ct)).RequirePermission(PermissionKeys.AccountingEdit).WithName("BusinessAnalyticsPolicy");
    }

    private static async ValueTask<object?> RequireAccountingEditForRefreshFilter(
        EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        if (HasTruthyRefresh(context.Request.Query))
        {
            var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
            var check = await authorization.AuthorizeAsync(
                context.User,
                context,
                PermissionRequirement.PolicyName([PermissionKeys.AccountingEdit]));
            if (!check.Succeeded) return Results.Forbid();
        }
        return await next(invocation);
    }

    private static bool HasTruthyRefresh(IQueryCollection query)
    {
        if (!query.TryGetValue("refresh", out var values)) return false;
        foreach (var raw in values)
        {
            if (TryParseRefresh(raw, out var force) && force) return true;
        }
        return false;
    }

    private static bool IsAllowedUpstreamStatus(HttpStatusCode status) => status is
        HttpStatusCode.OK or
        HttpStatusCode.Accepted or
        HttpStatusCode.BadRequest or
        HttpStatusCode.NotFound or
        HttpStatusCode.Conflict or
        HttpStatusCode.ServiceUnavailable;

    private async Task<IResult> SupplierStock(string query, HttpContext context, CancellationToken ct)
    {
        if (await context.IsStaffAdminAsync(ct)) return await Send("documents", context, ct, query);
        return await ReadSupplierData("documents" + query, context, stream =>
        {
            var report = JsonNode.Parse(stream) as JsonObject;
            if (report?["suppliers"] is not JsonArray suppliers || report["products"] is not JsonArray products)
                return Unavailable();
            report.Remove("periodNet");
            foreach (var supplier in suppliers.OfType<JsonObject>()) supplier.Remove("periodNet");
            foreach (var row in products.OfType<JsonObject>())
            {
                row.Remove("net");
                row.Remove("share");
                row.Remove("margin");
                row.Remove("priorityProfit");
            }
            return Results.Ok(report);
        }, ct);
    }

    // Only project cost and quantities. Revenue, profit and unrelated dashboard totals stay private.
    private async Task<IResult> Movement(string supplier, DateOnly from, DateOnly to, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (string.IsNullOrWhiteSpace(supplier) || supplier.Length > 160 || from > to || to.DayNumber - from.DayNumber >= 366)
            return Results.BadRequest(new { title = "Оберіть постачальника та період до 366 днів." });
        if (http.BaseAddress is null) return Unavailable();
        var path = $"documents?analysis=dashboard&supplier={Uri.EscapeDataString(supplier.Trim())}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
        return await ReadSupplierData(path, context, stream =>
        {
            var report = JsonSerializer.Deserialize<SupplierMovementReport>(stream, JsonSerializerOptions.Web);
            return report?.Products is null || report.Start != from || report.Through != to ? Unavailable() : Results.Ok(report);
        }, ct);
    }

    private async Task<IResult> ReadSupplierData(string path, HttpContext context, Func<Stream, IResult> project, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (http.BaseAddress is null) return Unavailable();
        try
        {
            using var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.BadRequest)
                return Results.BadRequest(new { title = "Перевірте постачальника та дати звіту." });
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is > MaxResponseBytes)
                return Unavailable();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var body = new MemoryStream();
            if (!await CopyBoundedAsync(stream, body, MaxResponseBytes, ct)) return Unavailable();
            body.Position = 0;
            return project(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException ||
            (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return Unavailable();
        }
    }

    internal async Task<IResult> Send(string path, HttpContext context, CancellationToken ct, string? query = null)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (http.BaseAddress is null) return Unavailable();
        var effectiveQuery = query ?? NormalizeQuery(context.Request.Query);
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), path + effectiveQuery);
        try
        {
            if (path.StartsWith("order-waybills/", StringComparison.Ordinal)) await UseSenderAsync(request, ct);
            if (path == "policy")
            {
                const int limit = 16384;
                var bytes = new byte[limit + 1];
                var size = await context.Request.Body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: ct);
                if (size > limit) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                request.Content = new ByteArrayContent(bytes, 0, size);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!IsAllowedUpstreamStatus(response.StatusCode)) return Unavailable();
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is not ("application/json" or "application/problem+json")) return Unavailable();
            if (response.Content.Headers.ContentLength is > MaxResponseBytes) return Unavailable();

            var statusCode = (int)response.StatusCode;
            context.Response.StatusCode = statusCode;
            context.Response.ContentType = statusCode >= 400
                ? "application/problem+json; charset=utf-8"
                : "application/json; charset=utf-8";
            if (response.Content.Headers.ContentLength is { } contentLength)
            {
                context.Response.ContentLength = contentLength;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var copied = await CopyBoundedAsync(stream, context.Response.Body, MaxResponseBytes, ct);
            if (!copied)
            {
                if (context.Response.HasStarted)
                {
                    context.Abort();
                    return Results.Empty;
                }
                context.Response.ContentLength = null;
                return Unavailable();
            }
            return Results.Empty;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            if (context.Response.HasStarted)
            {
                context.Abort();
                return Results.Empty;
            }
            context.Response.ContentLength = null;
            return Unavailable();
        }
    }

    private static async Task<bool> CopyBoundedAsync(Stream source, Stream destination, long maxBytes, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        long total = 0;
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(), ct);
                if (read == 0) return true;
                total += read;
                if (total > maxBytes) return false;
                await destination.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static readonly Dictionary<string, string> CanonicalQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["analysis"] = "analysis",
        ["days"] = "days",
        ["coverdays"] = "coverDays",
        ["page"] = "page",
        ["pagesize"] = "pageSize",
        ["limit"] = "limit",
        ["sort"] = "sort",
        ["search"] = "search",
        ["q"] = "search",
        ["stock"] = "stock",
        ["supplier"] = "supplier",
        ["seasonal"] = "seasonal",
        ["carrier"] = "carrier",
        ["region"] = "region",
        ["year"] = "year",
        ["partnersearch"] = "partnerSearch",
        ["partnerpage"] = "partnerPage",
        ["from"] = "from",
        ["to"] = "to",
        ["compare"] = "compare",
        ["comparefrom"] = "compareFrom",
        ["compareto"] = "compareTo",
        ["compareproducts"] = "compareProducts",
        ["includeproducts"] = "includeProducts",
        ["org"] = "org",
        ["store"] = "store",
        ["category"] = "category",
        ["categoryid"] = "categoryId",
        ["product"] = "product",
        ["kind"] = "kind",
        ["origin"] = "origin",
        ["brand"] = "brand",
        ["stockout"] = "stockout",
        ["groupby"] = "groupBy",
        ["priceupqtydown"] = "priceUpQtyDown",
        ["account"] = "account",
        ["code"] = "code",
        ["refresh"] = "refresh",
        ["window"] = "window",
        ["quarter"] = "quarter",
        ["frommonth"] = "fromMonth",
        ["tomonth"] = "toMonth",
        ["baseyear"] = "baseYear",
        ["compareyear"] = "compareYear",
        ["metric"] = "metric",
        ["trend"] = "trend",
        ["scope"] = "scope",
        ["unit"] = "unit",
    };

    private static bool TryParseRefresh(string? raw, out bool forceRefresh)
    {
        forceRefresh = false;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var trimmed = raw.Trim();
        if (trimmed.Equals("1", StringComparison.Ordinal) || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            forceRefresh = true;
            return true;
        }
        if (trimmed.Equals("0", StringComparison.Ordinal) || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    internal static string NormalizeQuery(IQueryCollection query)
    {
        if (query.Count == 0) return "";
        var parts = new List<string>(query.Count);
        foreach (var (key, values) in query)
        {
            var canonicalKey = CanonicalQueryKeys.TryGetValue(key, out var mapped) ? mapped : key;
            foreach (var raw in values)
            {
                if (canonicalKey == "refresh")
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var trimmed = raw.Trim();
                    if (trimmed.Equals("1", StringComparison.Ordinal) || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase))
                    {
                        parts.Add("refresh=1");
                    }
                    else if (!trimmed.Equals("0", StringComparison.Ordinal) && !trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
                    {
                        parts.Add($"refresh={Uri.EscapeDataString(trimmed)}");
                    }
                    continue;
                }
                parts.Add($"{Uri.EscapeDataString(canonicalKey)}={Uri.EscapeDataString(raw ?? "")}");
            }
        }
        return parts.Count == 0 ? "" : "?" + string.Join('&', parts);
    }

    private static IResult Unavailable() => Results.Problem(statusCode: 503,
        title: "Сервіс виробничої аналітики недоступний");
}
