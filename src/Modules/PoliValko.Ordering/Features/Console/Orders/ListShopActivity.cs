using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Customers.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Console.Orders;

public sealed record ConsoleShopActivitySummary(
    int CartAdds24h,
    int CompareAdds24h,
    int FavoriteAdds24h,
    int ActiveVisitors15m,
    int OpenCartsCount,
    MoneyDto OpenCartsSubtotal);

public sealed record ConsoleShopActivityTopProduct(
    Guid ProductId,
    string Sku,
    string Name,
    string Slug,
    string? ImageUrl,
    MoneyDto Price,
    int CartAdds,
    int CompareAdds,
    int FavoriteAdds,
    int TotalScore);

public sealed record ConsoleShopActivityItem(
    Guid Id,
    string Kind,
    int Quantity,
    DateTimeOffset OccurredAt,
    string Device,
    bool IsGuest,
    string VisitorTag,
    Guid? CustomerId,
    string? CustomerName,
    string? CustomerPhone,
    string? CustomerEmail,
    Guid ProductId,
    string ProductSku,
    string ProductName,
    string ProductSlug,
    string? ProductImageUrl,
    MoneyDto ProductPrice);

public sealed record ConsoleShopActivityResponse(
    ConsoleShopActivitySummary Summary,
    IReadOnlyList<ConsoleShopActivityTopProduct> TopProducts,
    PagedResponse<ConsoleShopActivityItem> Events);

internal static class ListShopActivity
{
    private const int TopProductsCount = 8;

    private static readonly SearchQueryOptions ActivitySearchOptions = new(
        MaxTokens: 8,
        EnableSynonyms: true,
        EnableTransliteration: true,
        EnableKeyboardLayout: true,
        EnableBarcodeParsing: false,
        AllowSingleLetterFallback: false);

    private sealed record OpenCartRow(string ItemsJson);

    private sealed record ActivityEventRow(
        Guid Id,
        string Kind,
        string VisitorKey,
        string VisitorTag,
        Guid? CustomerId,
        Guid ProductId,
        int Quantity,
        string Device,
        DateTimeOffset OccurredAt);

    public static async Task<Results<Ok<ConsoleShopActivityResponse>, ValidationProblem>> HandleAsync(
        string? kind,
        string? search,
        int? page,
        int? pageSize,
        DateOnly? from,
        DateOnly? to,
        string? device,
        bool? isGuest,
        string? sort,
        HttpResponse response,
        PoliValkoDbContext db,
        ICatalogPricing pricing,
        ICustomerDirectory customers,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (from is { } startDay && to is { } endDay && startDay > endDay)
        {
            errors["from"] = ["Дата «з» не може бути пізнішою за дату «по»."];
        }

        var normalizedKind = kind?.Trim().ToLowerInvariant();
        string[]? allowedKinds = normalizedKind switch
        {
            null or "" or "all" => null,
            "cart" => [ShopActivityKinds.CartAdd, ShopActivityKinds.CartRemove],
            "compare" => [ShopActivityKinds.CompareAdd, ShopActivityKinds.CompareRemove],
            "favorite" => [ShopActivityKinds.FavoriteAdd, ShopActivityKinds.FavoriteRemove],
            ShopActivityKinds.CartAdd => [ShopActivityKinds.CartAdd],
            ShopActivityKinds.CartRemove => [ShopActivityKinds.CartRemove],
            ShopActivityKinds.CompareAdd => [ShopActivityKinds.CompareAdd],
            ShopActivityKinds.CompareRemove => [ShopActivityKinds.CompareRemove],
            ShopActivityKinds.FavoriteAdd => [ShopActivityKinds.FavoriteAdd],
            ShopActivityKinds.FavoriteRemove => [ShopActivityKinds.FavoriteRemove],
            _ => [],
        };
        if (allowedKinds is { Length: 0 })
        {
            errors["kind"] = ["Допустимі значення: all, cart, compare, favorite, cart_add, cart_remove, compare_add, compare_remove, favorite_add, favorite_remove."];
        }

        var normalizedSort = string.IsNullOrWhiteSpace(sort) ? "newest" : sort.Trim().ToLowerInvariant();
        if (normalizedSort is not ("newest" or "oldest"))
        {
            errors["sort"] = ["Допустимі значення: newest, oldest."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        response.Headers.CacheControl = "private, no-store";
        var now = time.GetUtcNow();
        var since24h = now.AddHours(-24);
        var since15m = now.AddMinutes(-15);
        var since7d = now.AddDays(-7);
        var paging = PageRequest.From(page, Math.Clamp(pageSize ?? 30, 10, 100));

        // 1. Summary counters (last 24h & active 15m)
        var recentCounts = await db.Set<ShopActivityEvent>()
            .AsNoTracking()
            .Where(e => e.OccurredAt >= since24h)
            .GroupBy(e => e.Kind)
            .Select(g => new { Kind = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var cartAdds24h = recentCounts.FirstOrDefault(x => x.Kind == ShopActivityKinds.CartAdd)?.Count ?? 0;
        var compareAdds24h = recentCounts.FirstOrDefault(x => x.Kind == ShopActivityKinds.CompareAdd)?.Count ?? 0;
        var favoriteAdds24h = recentCounts.FirstOrDefault(x => x.Kind == ShopActivityKinds.FavoriteAdd)?.Count ?? 0;

        var activeVisitors15m = await db.Set<ShopActivityEvent>()
            .AsNoTracking()
            .Where(e => e.OccurredAt >= since15m)
            .Select(e => e.VisitorKey)
            .Distinct()
            .CountAsync(ct);

        // 2. Open carts summary
        var openCartRows = await db.Database.SqlQuery<OpenCartRow>($"""
            SELECT items_json::text AS items_json
            FROM ordering.carts WHERE jsonb_array_length(items_json) > 0
            """).ToListAsync(ct);
        var openCartLines = openCartRows
            .Select(r => JsonSerializer.Deserialize<List<CartLineRequest>>(r.ItemsJson) ?? [])
            .Where(lines => lines.Count > 0)
            .ToList();

        // 3. Top products by interest over last 7 days
        var topRaw = await db.Set<ShopActivityEvent>()
            .AsNoTracking()
            .Where(e => e.OccurredAt >= since7d
                && (e.Kind == ShopActivityKinds.CartAdd
                    || e.Kind == ShopActivityKinds.CompareAdd
                    || e.Kind == ShopActivityKinds.FavoriteAdd))
            .GroupBy(e => e.ProductId)
            .Select(g => new
            {
                ProductId = g.Key,
                CartAdds = g.Count(e => e.Kind == ShopActivityKinds.CartAdd),
                CompareAdds = g.Count(e => e.Kind == ShopActivityKinds.CompareAdd),
                FavoriteAdds = g.Count(e => e.Kind == ShopActivityKinds.FavoriteAdd),
            })
            .OrderByDescending(x => x.CartAdds * 3 + x.CompareAdds * 2 + x.FavoriteAdds)
            .ThenByDescending(x => x.CartAdds)
            .ThenBy(x => x.ProductId)
            .Take(TopProductsCount)
            .ToListAsync(ct);

        // 4. Filtered event feed query (full-database SQL search — no 500-row cap)
        var hasFrom = from.HasValue;
        var fromBound = from.HasValue ? KyivTime.StartOfDay(from.Value) : DateTimeOffset.MinValue;
        var hasTo = to.HasValue;
        var toBound = to.HasValue ? KyivTime.StartOfDay(to.Value.AddDays(1)) : DateTimeOffset.MaxValue;
        var deviceTrimmed = string.IsNullOrWhiteSpace(device) ? string.Empty : device.Trim().ToLowerInvariant();
        var hasDevice = deviceTrimmed.Length > 0;
        var hasGuestFilter = isGuest.HasValue;
        var guestValue = isGuest ?? false;
        var needle = search?.Trim();

        List<ActivityEventRow> pageEvents;
        int totalEvents;

        if (string.IsNullOrEmpty(needle))
        {
            var query = db.Set<ShopActivityEvent>().AsNoTracking();
            if (allowedKinds is not null)
            {
                query = query.Where(e => allowedKinds.Contains(e.Kind));
            }

            if (hasFrom)
            {
                query = query.Where(e => e.OccurredAt >= fromBound);
            }

            if (hasTo)
            {
                query = query.Where(e => e.OccurredAt < toBound);
            }

            if (hasDevice)
            {
                query = query.Where(e => e.Device.ToLower() == deviceTrimmed);
            }

            if (hasGuestFilter)
            {
                query = guestValue
                    ? query.Where(e => e.CustomerId == null)
                    : query.Where(e => e.CustomerId != null);
            }

            totalEvents = await query.CountAsync(ct);
            var ordered = normalizedSort == "oldest"
                ? query.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
                : query.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id);

            pageEvents = await ordered
                .Skip(paging.Skip)
                .Take(paging.PageSize)
                .Select(e => new ActivityEventRow(
                    e.Id,
                    e.Kind,
                    e.VisitorKey,
                    e.VisitorTag,
                    e.CustomerId,
                    e.ProductId,
                    e.Quantity,
                    e.Device,
                    e.OccurredAt))
                .ToListAsync(ct);
        }
        else
        {
            var terms = SqlSearch.Build(needle, ActivitySearchOptions);
            var kindsFilter = allowedKinds ?? [];
            var hasKindsFilter = allowedKinds is not null;
            var requiredStems = terms.RequiredStems.Length > 0
                ? terms.RequiredStems
                : [SearchTextNormalizer.Normalize(needle)];
            var altStems = terms.AltStems;
            var translitStems = terms.TranslitStems;
            var homoglyphStems = terms.HomoglyphStems;
            var hasPhone = terms.PhoneDigits is not null;
            var phoneDigits = terms.PhoneDigits ?? string.Empty;
            var normFrom = SqlSearch.NormalizeFrom;
            var normTo = SqlSearch.NormalizeTo;
            var homoFrom = SqlSearch.HomoglyphFrom;
            var homoTo = SqlSearch.HomoglyphTo;

            totalEvents = await db.Database.SqlQuery<int>($"""
                WITH base AS (
                    SELECT
                        e.id,
                        translate(
                            lower(
                                coalesce(p.display_name, '') || ' ' ||
                                coalesce(p.name, '') || ' ' ||
                                coalesce(p.sku, '') || ' ' ||
                                coalesce(p.slug, '') || ' ' ||
                                coalesce(p.brand, '') || ' ' ||
                                coalesce(p.navkolo_id, '') || ' ' ||
                                coalesce(c.name, '') || ' ' ||
                                coalesce(c.phone, '') || ' ' ||
                                coalesce(c.email, '') || ' ' ||
                                coalesce(e.visitor_tag, '') || ' ' ||
                                coalesce(e.device, '')
                            ),
                            {normFrom},
                            {normTo}
                        ) AS hay,
                        coalesce(c.phone, '') AS raw_phone
                    FROM ordering.shop_activity_events e
                    LEFT JOIN catalog.products p ON p.id = e.product_id
                    LEFT JOIN customers.customers c ON c.id = e.customer_id
                    WHERE ({hasKindsFilter} = false OR e.kind = ANY({kindsFilter}))
                      AND ({hasFrom} = false OR e.occurred_at >= {fromBound})
                      AND ({hasTo} = false OR e.occurred_at < {toBound})
                      AND ({hasDevice} = false OR lower(e.device) = {deviceTrimmed})
                      AND ({hasGuestFilter} = false OR (e.customer_id IS NULL) = {guestValue})
                )
                SELECT count(*)::int AS "Value"
                FROM base b
                WHERE (
                    ({hasPhone} = true AND strpos(b.raw_phone, {phoneDigits}) > 0)
                    OR NOT EXISTS (
                        SELECT 1 FROM unnest({requiredStems}) AS tok WHERE strpos(b.hay, tok) = 0
                    )
                    OR (cardinality({altStems}) > 0 AND NOT EXISTS (
                        SELECT 1 FROM unnest({altStems}) AS tok WHERE strpos(b.hay, tok) = 0
                    ))
                    OR (cardinality({translitStems}) > 0 AND NOT EXISTS (
                        SELECT 1 FROM unnest({translitStems}) AS tok WHERE strpos(b.hay, tok) = 0
                    ))
                    OR (cardinality({homoglyphStems}) > 0 AND NOT EXISTS (
                        SELECT 1 FROM unnest({homoglyphStems}) AS tok
                        WHERE strpos(translate(b.hay, {homoFrom}, {homoTo}), tok) = 0
                    ))
                )
                """).SingleAsync(ct);

            pageEvents = totalEvents == 0
                ? []
                : normalizedSort == "oldest"
                    ? await db.Database.SqlQuery<ActivityEventRow>($"""
                        WITH base AS (
                            SELECT
                                e.id,
                                e.kind,
                                e.visitor_key,
                                e.visitor_tag,
                                e.customer_id,
                                e.product_id,
                                e.quantity,
                                e.device,
                                e.occurred_at,
                                translate(
                                    lower(
                                        coalesce(p.display_name, '') || ' ' ||
                                        coalesce(p.name, '') || ' ' ||
                                        coalesce(p.sku, '') || ' ' ||
                                        coalesce(p.slug, '') || ' ' ||
                                        coalesce(p.brand, '') || ' ' ||
                                        coalesce(p.navkolo_id, '') || ' ' ||
                                        coalesce(c.name, '') || ' ' ||
                                        coalesce(c.phone, '') || ' ' ||
                                        coalesce(c.email, '') || ' ' ||
                                        coalesce(e.visitor_tag, '') || ' ' ||
                                        coalesce(e.device, '')
                                    ),
                                    {normFrom},
                                    {normTo}
                                ) AS hay,
                                coalesce(c.phone, '') AS raw_phone
                            FROM ordering.shop_activity_events e
                            LEFT JOIN catalog.products p ON p.id = e.product_id
                            LEFT JOIN customers.customers c ON c.id = e.customer_id
                            WHERE ({hasKindsFilter} = false OR e.kind = ANY({kindsFilter}))
                              AND ({hasFrom} = false OR e.occurred_at >= {fromBound})
                              AND ({hasTo} = false OR e.occurred_at < {toBound})
                              AND ({hasDevice} = false OR lower(e.device) = {deviceTrimmed})
                              AND ({hasGuestFilter} = false OR (e.customer_id IS NULL) = {guestValue})
                        )
                        SELECT b.id, b.kind, b.visitor_key, b.visitor_tag, b.customer_id, b.product_id, b.quantity, b.device, b.occurred_at
                        FROM base b
                        WHERE (
                            ({hasPhone} = true AND strpos(b.raw_phone, {phoneDigits}) > 0)
                            OR NOT EXISTS (
                                SELECT 1 FROM unnest({requiredStems}) AS tok WHERE strpos(b.hay, tok) = 0
                            )
                            OR (cardinality({altStems}) > 0 AND NOT EXISTS (
                                SELECT 1 FROM unnest({altStems}) AS tok WHERE strpos(b.hay, tok) = 0
                            ))
                            OR (cardinality({translitStems}) > 0 AND NOT EXISTS (
                                SELECT 1 FROM unnest({translitStems}) AS tok WHERE strpos(b.hay, tok) = 0
                            ))
                            OR (cardinality({homoglyphStems}) > 0 AND NOT EXISTS (
                                SELECT 1 FROM unnest({homoglyphStems}) AS tok
                                WHERE strpos(translate(b.hay, {homoFrom}, {homoTo}), tok) = 0
                            ))
                        )
                        ORDER BY b.occurred_at ASC, b.id ASC
                        LIMIT {paging.PageSize} OFFSET {paging.Skip}
                        """).ToListAsync(ct)
                    : await db.Database.SqlQuery<ActivityEventRow>($"""
                        WITH base AS (
                            SELECT
                                e.id,
                                e.kind,
                                e.visitor_key,
                                e.visitor_tag,
                                e.customer_id,
                                e.product_id,
                                e.quantity,
                                e.device,
                                e.occurred_at,
                                translate(
                                    lower(
                                        coalesce(p.display_name, '') || ' ' ||
                                        coalesce(p.name, '') || ' ' ||
                                        coalesce(p.sku, '') || ' ' ||
                                        coalesce(p.slug, '') || ' ' ||
                                        coalesce(p.brand, '') || ' ' ||
                                        coalesce(p.navkolo_id, '') || ' ' ||
                                        coalesce(c.name, '') || ' ' ||
                                        coalesce(c.phone, '') || ' ' ||
                                        coalesce(c.email, '') || ' ' ||
                                        coalesce(e.visitor_tag, '') || ' ' ||
                                        coalesce(e.device, '')
                                    ),
                                    {normFrom},
                                    {normTo}
                                ) AS hay,
                                coalesce(c.phone, '') AS raw_phone
                            FROM ordering.shop_activity_events e
                            LEFT JOIN catalog.products p ON p.id = e.product_id
                            LEFT JOIN customers.customers c ON c.id = e.customer_id
                            WHERE ({hasKindsFilter} = false OR e.kind = ANY({kindsFilter}))
                              AND ({hasFrom} = false OR e.occurred_at >= {fromBound})
                              AND ({hasTo} = false OR e.occurred_at < {toBound})
                              AND ({hasDevice} = false OR lower(e.device) = {deviceTrimmed})
                              AND ({hasGuestFilter} = false OR (e.customer_id IS NULL) = {guestValue})
                        )
                        SELECT b.id, b.kind, b.visitor_key, b.visitor_tag, b.customer_id, b.product_id, b.quantity, b.device, b.occurred_at
                        FROM base b
                        WHERE (
                            ({hasPhone} = true AND strpos(b.raw_phone, {phoneDigits}) > 0)
                            OR NOT EXISTS (
                                SELECT 1 FROM unnest({requiredStems}) AS tok WHERE strpos(b.hay, tok) = 0
                            )
                            OR (cardinality({altStems}) > 0 AND NOT EXISTS (
                                SELECT 1 FROM unnest({altStems}) AS tok WHERE strpos(b.hay, tok) = 0
                            ))
                            OR (cardinality({translitStems}) > 0 AND NOT EXISTS (
                                SELECT 1 FROM unnest({translitStems}) AS tok WHERE strpos(b.hay, tok) = 0
                            ))
                            OR (cardinality({homoglyphStems}) > 0 AND NOT EXISTS (
                                SELECT 1 FROM unnest({homoglyphStems}) AS tok
                                WHERE strpos(translate(b.hay, {homoFrom}, {homoTo}), tok) = 0
                            ))
                        )
                        ORDER BY b.occurred_at DESC, b.id DESC
                        LIMIT {paging.PageSize} OFFSET {paging.Skip}
                        """).ToListAsync(ct);
        }

        // 5. Bulk hydrate products & customers once across open carts, top products, and current page events
        var productIds = pageEvents.Select(e => e.ProductId)
            .Concat(topRaw.Select(t => t.ProductId))
            .Concat(openCartLines.SelectMany(l => l.Select(x => x.ProductId)))
            .Distinct()
            .ToArray();
        var products = productIds.Length > 0
            ? await pricing.GetAsync(productIds, ct)
            : new Dictionary<Guid, ProductPricing>();

        var customerIds = pageEvents
            .Where(e => e.CustomerId.HasValue)
            .Select(e => e.CustomerId!.Value)
            .Distinct()
            .ToArray();
        var briefs = customerIds.Length > 0
            ? await customers.GetBriefsAsync(customerIds, ct)
            : new Dictionary<Guid, CustomerBrief>();

        decimal openCartsSubtotal = 0m;
        foreach (var cart in openCartLines)
        {
            var (_, subtotal) = CheckoutCalculator.Price(cart, products);
            openCartsSubtotal += subtotal;
        }

        var summary = new ConsoleShopActivitySummary(
            cartAdds24h,
            compareAdds24h,
            favoriteAdds24h,
            activeVisitors15m,
            openCartLines.Count,
            MoneyDto.Hryvnia(openCartsSubtotal));

        var topProducts = topRaw
            .Select(t =>
            {
                products.TryGetValue(t.ProductId, out var p);
                return new ConsoleShopActivityTopProduct(
                    t.ProductId,
                    p?.Sku ?? string.Empty,
                    p?.Name ?? "Товар видалено",
                    p?.Slug ?? string.Empty,
                    p?.ImageUrl,
                    MoneyDto.Hryvnia(p?.Price ?? 0m),
                    t.CartAdds,
                    t.CompareAdds,
                    t.FavoriteAdds,
                    t.CartAdds * 3 + t.CompareAdds * 2 + t.FavoriteAdds);
            })
            .ToList();

        var mapped = pageEvents.Select(e =>
        {
            products.TryGetValue(e.ProductId, out var p);
            CustomerBrief? c = e.CustomerId.HasValue && briefs.TryGetValue(e.CustomerId.Value, out var found) ? found : null;
            return new ConsoleShopActivityItem(
                e.Id,
                e.Kind,
                e.Quantity,
                e.OccurredAt,
                e.Device,
                !e.CustomerId.HasValue,
                e.VisitorTag,
                e.CustomerId,
                c?.Name,
                c?.Phone,
                c?.Email,
                e.ProductId,
                p?.Sku ?? string.Empty,
                p?.Name ?? "Товар видалено",
                p?.Slug ?? string.Empty,
                p?.ImageUrl,
                MoneyDto.Hryvnia(p?.Price ?? 0m));
        }).ToList();

        return TypedResults.Ok(new ConsoleShopActivityResponse(
            summary,
            topProducts,
            PagedResponse<ConsoleShopActivityItem>.Create(mapped, paging, totalEvents)));
    }
}
