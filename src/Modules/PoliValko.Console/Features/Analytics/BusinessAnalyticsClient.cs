using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Analytics;

internal sealed record OrderWaybillDto(string Number, DateOnly Date);
internal sealed record OrderWaybillsDto(string Status, IReadOnlyList<OrderWaybillDto>? Waybills);

internal sealed class BusinessAnalyticsClient(HttpClient http)
{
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
        var group = console.MapGroup("/business-analytics").WithTags("Console").RequireStaff(PermissionKeys.ProductAnalyticsView);
        foreach (var (operation, name) in new[]
        {
            ("status", "BusinessAnalyticsStatus"),
            ("report", "BusinessAnalyticsReport"),
            ("forecast", "BusinessAnalyticsForecast"),
            ("documents", "BusinessAnalyticsDocuments"),
            ("yoy", "BusinessAnalyticsYoy"),
            ("yoy-products", "BusinessAnalyticsYoyProducts"),
            ("yoy-product-months", "BusinessAnalyticsYoyProductMonths"),
        })
        {
            var route = group.MapGet("/" + operation, (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
                client.Send(operation, context, ct)).WithName(name);
            if (operation == "documents")
            {
                route.RequirePermission(PermissionKeys.AccountingView)
                    .AddEndpointFilter(async (invocation, next) =>
                    {
                        var context = invocation.HttpContext;
                        if (context.Request.Query["analysis"].Any(value =>
                                string.Equals(value?.Trim(), "stock-turnover", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(value?.Trim(), "supplier-stock", StringComparison.OrdinalIgnoreCase)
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
        }
        group.MapGet("/winter", (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            client.Send("winter", context, ct)).RequirePermission(PermissionKeys.AccountingView).WithName("BusinessWinterSales");
        group.MapPost("/offer-draft", (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            client.Send("offer-draft", context, ct)).RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingView).WithName("BusinessOfferDraft");
        group.MapPost("/refresh", (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            client.Send("refresh", context, ct)).RequirePermission(PermissionKeys.AccountingEdit).WithName("BusinessAnalyticsRefresh");
        group.MapPut("/policy", (BusinessAnalyticsClient client, HttpContext context, CancellationToken ct) =>
            client.Send("policy", context, ct)).RequirePermission(PermissionKeys.AccountingEdit).WithName("BusinessAnalyticsPolicy");
    }

    internal async Task<IResult> Send(string path, HttpContext context, CancellationToken ct, string? query = null)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (http.BaseAddress is null) return Unavailable();
        var effectiveQuery = query ?? NormalizeQuery(context.Request.Query);
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), path + effectiveQuery);
        try
        {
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
            if (response.Content.Headers.ContentType?.MediaType != "application/json") return Unavailable();
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = "application/json; charset=utf-8";
            if (response.Content.Headers.ContentLength is { } contentLength)
            {
                context.Response.ContentLength = contentLength;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await stream.CopyToAsync(context.Response.Body, ct);
            return Results.Empty;
        }
        catch (HttpRequestException)
        {
            if (context.Response.HasStarted)
            {
                context.Abort();
                return Results.Empty;
            }
            context.Response.ContentLength = null;
            return Unavailable();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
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
