using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Sync;
using PoliValko.Navkolo.Integrations.NavkoloApi;
using PoliValko.SharedKernel;

namespace PoliValko.Navkolo.Features.NightlyStockSync;

/// <summary>
/// Temporary, strictly non-destructive nightly sync from DNTrade (while migrating off DNTrade).
/// Existing products: updates ONLY stock quantity across product_stock, warehouse_stock, and stock_openings.
/// NEVER modifies existing product names, display_name, descriptions, images, attributes, categories, prices,
/// visibility, edited_at, or availability_mode.
/// New products (when ImportNewProducts is enabled): inserted as hidden (is_visible = false) with initial price &amp; stock.
/// </summary>
internal sealed class DnTradeNightlyStockSync(
    PoliValkoDbContext db,
    DnTradeNightlyStockSettings settingsStore,
    IHttpClientFactory httpFactory,
    DnTradeRequestGate gate,
    IStorefrontCache storefront,
    TimeProvider time)
{
    private static readonly Guid FallbackUncategorizedId = Guid.Parse("01a1f3c0-0626-7154-bc16-2406ba950927");

    private sealed record DnTradeItem(
        string Code,
        string Sku,
        string Title,
        string? CategoryId,
        string? CategoryTitle,
        decimal Quantity,
        decimal Price);

    private sealed record ExistingProductRow(
        Guid Id,
        string NavkoloId,
        string Slug,
        Guid CategoryId,
        decimal Stock);

    public async Task<SyncResult> RunAsync(CancellationToken ct)
    {
        var config = await settingsStore.ResolveAsync(ct);
        if (string.IsNullOrWhiteSpace(config.ApiKey))
        {
            throw new NavkoloUnavailableException("API-ключ DNTrade не налаштовано. Вставте ключ у налаштуваннях нічної синхронізації.");
        }

        var pulled = await PullProductsAsync(config.ApiKey, config.StoreId, ct);
        if (pulled.Count < config.MinProductsGuard)
        {
            throw new NavkoloUnavailableException(
                $"DNTrade повернув лише {pulled.Count} товарів (мінімальний поріг безпеки: {config.MinProductsGuard}). Оновлення залишків зупинено.");
        }

        var now = time.GetUtcNow();
        var kyivToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, ResolveKyivTimeZone()).DateTime);
        var openingRef = $"Нічна синхронізація DNTrade на {kyivToday:yyyy-MM-dd}";

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"navkolo.inventory-sync"}, 0))", ct);

        var existingRows = await db.Database.SqlQuery<ExistingProductRow>($"""
            SELECT p.id, p.navkolo_id, p.slug, p.category_id, coalesce(ps.quantity, 0) AS stock
            FROM catalog.products p
            LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
            """).ToListAsync(ct);

        var existingByCode = new Dictionary<string, ExistingProductRow>(existingRows.Count, StringComparer.Ordinal);
        var usedSlugs = new HashSet<string>(existingRows.Count + 64, StringComparer.Ordinal);
        foreach (var row in existingRows)
        {
            usedSlugs.Add(row.Slug);
            const string prefix = "dntrade-code:";
            if (row.NavkoloId.StartsWith(prefix, StringComparison.Ordinal))
            {
                var code = row.NavkoloId[prefix.Length..];
                existingByCode.TryAdd(code, row);
            }
        }

        // Majority-vote map from DNTrade category UUID -> catalog.categories.id using existing products
        var categoryVotes = new Dictionary<string, Dictionary<Guid, int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in pulled.Values)
        {
            if (item.CategoryId is not null && existingByCode.TryGetValue(item.Code, out var existing))
            {
                if (!categoryVotes.TryGetValue(item.CategoryId, out var counts))
                {
                    counts = [];
                    categoryVotes[item.CategoryId] = counts;
                }
                counts[existing.CategoryId] = counts.GetValueOrDefault(existing.CategoryId) + 1;
            }
        }

        Guid? fallbackCategoryId = null;
        if (config.ImportNewProducts)
        {
            fallbackCategoryId = await db.Set<Category>().AsNoTracking()
                .Where(c => c.Id == FallbackUncategorizedId)
                .Select(c => (Guid?)c.Id)
                .FirstOrDefaultAsync(ct)
                ?? await db.Set<Category>().AsNoTracking()
                    .OrderBy(c => c.SortOrder)
                    .Select(c => (Guid?)c.Id)
                    .FirstOrDefaultAsync(ct);
        }

        var stockUpdated = 0;
        var stockIncreased = 0;
        var stockDecreased = 0;
        var newCreated = 0;
        var skippedNew = 0;

        foreach (var item in pulled.Values)
        {
            if (existingByCode.TryGetValue(item.Code, out var existing))
            {
                if (existing.Stock == item.Quantity)
                {
                    continue;
                }

                if (item.Quantity > existing.Stock) stockIncreased++;
                else stockDecreased++;

                // SURGICAL: update ONLY quantity across the 3 synchronized stock tables.
                // NEVER touch catalog.products, product_prices, product_images, product_attributes, edited_at, or availability_mode.
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.warehouse_stock (org_id, store_id, product_id, quantity)
                    VALUES ({config.WarehouseOrgId}, {config.WarehouseStoreId}, {existing.Id}, {item.Quantity})
                    ON CONFLICT (org_id, store_id, product_id) DO UPDATE SET quantity = EXCLUDED.quantity
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.stock_openings (id, org_id, store_id, product_id, quantity, day, reference)
                    VALUES ({Guid.CreateVersion7()}, {config.WarehouseOrgId}, {config.WarehouseStoreId}, {existing.Id}, {item.Quantity}, {kyivToday}, {openingRef})
                    ON CONFLICT (org_id, store_id, product_id) DO UPDATE SET
                        quantity = EXCLUDED.quantity,
                        day = EXCLUDED.day,
                        reference = EXCLUDED.reference
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    UPDATE catalog.product_stock
                    SET quantity = {item.Quantity},
                        updated_at = {now}
                    WHERE product_id = {existing.Id}
                    """, ct);

                stockUpdated++;
            }
            else if (config.ImportNewProducts && fallbackCategoryId is { } defaultCatId)
            {
                var catId = item.CategoryId is not null && categoryVotes.TryGetValue(item.CategoryId, out var counts) && counts.Count > 0
                    ? counts.OrderByDescending(kv => kv.Value).First().Key
                    : defaultCatId;

                var productId = Guid.CreateVersion7();
                var navkoloId = $"dntrade-code:{item.Code}";
                var slug = BuildUniqueSlug(item.Title, item.Code, usedSlugs);
                var groupRef = item.CategoryTitle is { Length: > 100 } t ? t[..100] : item.CategoryTitle;

                // FK-safe order: products -> prices -> warehouse_stock -> stock_openings -> product_stock
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO catalog.products (
                        id, navkolo_id, sku, name, slug, category_id,
                        is_visible, created_at, navkolo_group_ref, updated_at, is_archived)
                    VALUES (
                        {productId}, {navkoloId}, {item.Sku}, {item.Title}, {slug}, {catId},
                        FALSE, {now}, {groupRef}, {now}, FALSE)
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO catalog.product_prices (product_id, amount, updated_at)
                    VALUES ({productId}, {item.Price}, {now})
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.warehouse_stock (org_id, store_id, product_id, quantity)
                    VALUES ({config.WarehouseOrgId}, {config.WarehouseStoreId}, {productId}, {item.Quantity})
                    ON CONFLICT (org_id, store_id, product_id) DO UPDATE SET quantity = EXCLUDED.quantity
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.stock_openings (id, org_id, store_id, product_id, quantity, day, reference)
                    VALUES ({Guid.CreateVersion7()}, {config.WarehouseOrgId}, {config.WarehouseStoreId}, {productId}, {item.Quantity}, {kyivToday}, {openingRef})
                    ON CONFLICT (org_id, store_id, product_id) DO UPDATE SET
                        quantity = EXCLUDED.quantity,
                        day = EXCLUDED.day,
                        reference = EXCLUDED.reference
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO catalog.product_stock (
                        product_id, quantity, updated_at, reserved_quantity,
                        warehouse_org_id, warehouse_store_id, availability_mode)
                    VALUES (
                        {productId}, {item.Quantity}, {now}, 0.0,
                        {config.WarehouseOrgId}, {config.WarehouseStoreId}, {ProductAvailabilityModes.Auto})
                    """, ct);

                newCreated++;
            }
            else
            {
                skippedNew++;
            }
        }

        await tx.CommitAsync(ct);

        if (stockUpdated + newCreated > 0)
        {
            await storefront.InvalidateAsync([StorefrontTags.Catalog, StorefrontTags.Products, StorefrontTags.Collections], ct);
        }

        var newSummary = config.ImportNewProducts
            ? $"нових додано: {newCreated} (приховані)"
            : $"нових пропущено: {skippedNew}";

        return new SyncResult(
            $"DNTrade: отримано {pulled.Count} товарів. Залишків оновлено: {stockUpdated} (+{stockIncreased} / -{stockDecreased}), {newSummary}. Контент і ціни існуючих не змінювались.",
            []);
    }

    private async Task<Dictionary<string, DnTradeItem>> PullProductsAsync(string apiKey, string storeId, CancellationToken ct)
    {
        var http = httpFactory.CreateClient("DNTrade");
        var byCode = new Dictionary<string, DnTradeItem>(5200, StringComparer.Ordinal);
        const int limit = 100;

        for (var offset = 0; offset < 1_000_000; offset += limit)
        {
            using var json = await SendPageAsync(http, apiKey, storeId, limit, offset, ct);
            if (!json.RootElement.TryGetProperty("products", out var productsEl) || productsEl.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var batchCount = 0;
            foreach (var p in productsEl.EnumerateArray())
            {
                batchCount++;
                var code = ReadString(p, "code");
                if (string.IsNullOrWhiteSpace(code)) continue;

                var titleRaw = ReadString(p, "title") ?? $"Товар {code}";
                var title = titleRaw.Trim();
                if (title.Length > 500) title = title[..500];

                var skuRaw = ReadString(p, "sku");
                var sku = string.IsNullOrWhiteSpace(skuRaw) ? code : skuRaw.Trim();
                if (sku.Length > 100) sku = sku[..100];

                string? catId = null;
                string? catTitle = null;
                if (p.TryGetProperty("category", out var catEl) && catEl.ValueKind == JsonValueKind.Object)
                {
                    catId = ReadString(catEl, "category_id");
                    catTitle = ReadString(catEl, "title");
                }

                var balance = ReadDecimal(p, "balance");
                var booked = ReadDecimal(p, "booked");
                var qty = Math.Max(0m, Math.Round(balance - booked, 3, MidpointRounding.AwayFromZero));
                var price = Math.Max(0m, Math.Round(ReadDecimal(p, "price"), 2, MidpointRounding.AwayFromZero));

                byCode[code] = new DnTradeItem(code, sku, title, catId, catTitle, qty, price);
            }

            if (batchCount < limit)
            {
                break;
            }
        }

        return byCode;
    }

    private async Task<JsonDocument> SendPageAsync(HttpClient http, string apiKey, string storeId, int limit, int offset, CancellationToken ct)
    {
        var path = $"products/list?store_id={Uri.EscapeDataString(storeId)}&limit={limit}&offset={offset}";
        for (var attempt = 0; ; attempt++)
        {
            await gate.WaitAsync(ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(new { }),
            };
            request.Headers.Add("ApiKey", apiKey);

            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 4)
            {
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(61);
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 5, 125)), time, ct);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new NavkoloUnavailableException($"DNTrade HTTP {(int)response.StatusCode} при отриманні залишків (offset={offset}).");
            }

            var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (ReadDecimal(json.RootElement, "status") != 1m)
            {
                json.Dispose();
                throw new NavkoloUnavailableException("DNTrade відхилив запит залишків (status != 1). Перевірте API-ключ.");
            }
            return json;
        }
    }

    private static string BuildUniqueSlug(string title, string code, HashSet<string> usedSlugs)
    {
        var baseSlug = Transliteration.ToSlug(title);
        if (baseSlug.Length > 220) baseSlug = baseSlug[..220].TrimEnd('-');
        var candidate = string.IsNullOrWhiteSpace(baseSlug) ? $"dntrade-{code}" : $"{baseSlug}-{code}";
        var suffix = 2;
        while (!usedSlugs.Add(candidate))
        {
            candidate = $"{(string.IsNullOrWhiteSpace(baseSlug) ? $"dntrade-{code}" : $"{baseSlug}-{code}")}-{suffix++}";
        }
        return candidate.Length <= 300 ? candidate : candidate[..300];
    }

    private static string? ReadString(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null,
        };
    }

    private static decimal ReadDecimal(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return 0m;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var n)) return n;
        if (el.ValueKind == JsonValueKind.String
            && decimal.TryParse(el.GetString()?.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return 0m;
    }

    internal static TimeZoneInfo ResolveKyivTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"); }
        catch (TimeZoneNotFoundException)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Kiev"); }
            catch (TimeZoneNotFoundException)
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById("FLE Standard Time"); }
                catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
            }
        }
    }
}
