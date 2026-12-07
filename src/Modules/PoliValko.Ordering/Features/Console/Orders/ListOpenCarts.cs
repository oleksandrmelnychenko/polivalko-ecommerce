using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Customers.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Ordering.Features.Activity;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Console.Orders;

public sealed record ConsoleOpenCart(
    Guid Id,
    bool IsGuest,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<QuoteLineDto> Items,
    MoneyDto Subtotal,
    string VisitorTag = "",
    Guid? CustomerId = null,
    string? CustomerName = null,
    string? CustomerPhone = null,
    string? CustomerEmail = null);

internal static class ListOpenCarts
{
    private static readonly SearchQueryOptions CartSearchOptions = new(
        MaxTokens: 8,
        EnableSynonyms: true,
        EnableTransliteration: true,
        EnableKeyboardLayout: true,
        EnableBarcodeParsing: false,
        AllowSingleLetterFallback: false);

    internal sealed record StoredCart(Guid Id, string Owner, bool IsGuest, DateTimeOffset UpdatedAt, string ItemsJson);

    public static async Task<Results<Ok<PagedResponse<ConsoleOpenCart>>, ValidationProblem>> HandleAsync(
        int? page,
        int? pageSize,
        string? q,
        bool? isGuest,
        string? sort,
        HttpResponse response,
        PoliValkoDbContext db,
        ICatalogPricing pricing,
        ICustomerDirectory customers,
        CancellationToken ct)
    {
        var hasExplicitSort = !string.IsNullOrWhiteSpace(sort);
        var normalizedSort = hasExplicitSort ? sort!.Trim().ToLowerInvariant() : "updated_desc";
        if (normalizedSort is not ("updated_desc" or "updated_asc" or "subtotal_desc" or "subtotal_asc" or "relevance"))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["sort"] = ["Допустимі значення: updated_desc, updated_asc, subtotal_desc, subtotal_asc, relevance."],
            });
        }

        response.Headers.CacheControl = "private, no-store";
        var paging = PageRequest.From(page, Math.Clamp(pageSize ?? 20, 1, 100));
        var hasGuestFilter = isGuest.HasValue;
        var guestValue = isGuest ?? false;
        var open = db.Database.SqlQuery<StoredCart>($"""
            SELECT id, owner, owner LIKE 'guest:%' AS is_guest, updated_at, items_json::text AS items_json
            FROM ordering.carts
            WHERE jsonb_array_length(items_json) > 0
              AND ({hasGuestFilter} = false OR (owner LIKE 'guest:%') = {guestValue})
            """);

        var hasSearch = !string.IsNullOrWhiteSpace(q);
        var needsFullHydration = hasSearch || normalizedSort is "subtotal_desc" or "subtotal_asc";

        if (!needsFullHydration)
        {
            var total = await open.CountAsync(ct);
            var ordered = normalizedSort == "updated_asc"
                ? open.OrderBy(c => c.UpdatedAt).ThenBy(c => c.Id)
                : open.OrderByDescending(c => c.UpdatedAt).ThenBy(c => c.Id);
            var rows = await ordered.Skip(paging.Skip).Take(paging.PageSize).ToListAsync(ct);
            var pageCarts = await HydrateAsync(rows, pricing, customers, ct);
            return TypedResults.Ok(PagedResponse<ConsoleOpenCart>.Create(pageCarts.Select(x => x.Dto).ToList(), paging, total));
        }

        var allRows = await open.OrderByDescending(c => c.UpdatedAt).ThenBy(c => c.Id).ToListAsync(ct);
        if (allRows.Count == 0)
        {
            return TypedResults.Ok(PagedResponse<ConsoleOpenCart>.Create([], paging, 0));
        }

        var hydrated = await HydrateAsync(allRows, pricing, customers, ct);
        Dictionary<Guid, int>? relevanceOrder = null;

        if (hasSearch)
        {
            var phoneDigits = SearchTextNormalizer.ExtractPhoneSearchDigits(q);
            var docs = hydrated.Select(x =>
            {
                var c = x.Dto;
                var secondary = new List<string>();
                if (!string.IsNullOrWhiteSpace(c.CustomerPhone))
                {
                    secondary.Add(c.CustomerPhone);
                    var digits = SearchTextNormalizer.ExtractDigits(c.CustomerPhone);
                    if (digits.Length > 0)
                    {
                        secondary.Add(digits);
                    }
                }

                foreach (var item in c.Items)
                {
                    if (!string.IsNullOrWhiteSpace(item.Sku))
                    {
                        secondary.Add(item.Sku);
                    }
                }

                var fields = new List<SearchFieldInput>
                {
                    new(SearchFieldKind.DisplayName, c.CustomerName),
                    new(SearchFieldKind.Other, c.CustomerEmail),
                    new(SearchFieldKind.Code, c.CustomerPhone),
                    new(SearchFieldKind.Code, c.VisitorTag),
                    new(SearchFieldKind.Name, string.Join(' ', c.Items.Select(i => i.Name))),
                    new(SearchFieldKind.Code, string.Join(' ', c.Items.Select(i => i.Sku))),
                };

                return new SearchDocumentInput<Guid>(
                    Key: c.Id,
                    SortTitle: c.CustomerName ?? c.VisitorTag,
                    PrimaryCode: c.VisitorTag,
                    SecondaryCodes: secondary,
                    Fields: fields);
            }).ToList();

            var searchResult = AnalyticalSearchScorer.Search(docs, q, CartSearchOptions);
            var hitOrder = new Dictionary<Guid, int>(searchResult.Hits.Count);
            for (var i = 0; i < searchResult.Hits.Count; i++)
            {
                hitOrder[searchResult.Hits[i].Key] = i;
            }

            // Also include direct phone-digit substring matches when user enters a formatted/partial phone.
            if (phoneDigits is not null)
            {
                foreach (var entry in hydrated)
                {
                    if (!hitOrder.ContainsKey(entry.Dto.Id)
                        && !string.IsNullOrEmpty(entry.Dto.CustomerPhone)
                        && entry.Dto.CustomerPhone.Contains(phoneDigits, StringComparison.Ordinal))
                    {
                        hitOrder[entry.Dto.Id] = hitOrder.Count;
                    }
                }
            }

            hydrated = hydrated.Where(x => hitOrder.ContainsKey(x.Dto.Id)).ToList();
            relevanceOrder = hitOrder;
        }

        IEnumerable<(ConsoleOpenCart Dto, decimal Subtotal)> sorted = normalizedSort switch
        {
            "relevance" when relevanceOrder is not null =>
                hydrated.OrderBy(x => relevanceOrder[x.Dto.Id]).ThenByDescending(x => x.Dto.UpdatedAt).ThenBy(x => x.Dto.Id),
            _ when !hasExplicitSort && relevanceOrder is not null =>
                hydrated.OrderBy(x => relevanceOrder[x.Dto.Id]).ThenByDescending(x => x.Dto.UpdatedAt).ThenBy(x => x.Dto.Id),
            "updated_asc" => hydrated.OrderBy(x => x.Dto.UpdatedAt).ThenBy(x => x.Dto.Id),
            "subtotal_desc" => hydrated.OrderByDescending(x => x.Subtotal).ThenByDescending(x => x.Dto.UpdatedAt).ThenBy(x => x.Dto.Id),
            "subtotal_asc" => hydrated.OrderBy(x => x.Subtotal).ThenByDescending(x => x.Dto.UpdatedAt).ThenBy(x => x.Dto.Id),
            _ => hydrated.OrderByDescending(x => x.Dto.UpdatedAt).ThenBy(x => x.Dto.Id),
        };

        var totalFiltered = hydrated.Count;
        var pageItems = sorted.Skip(paging.Skip).Take(paging.PageSize).Select(x => x.Dto).ToList();
        return TypedResults.Ok(PagedResponse<ConsoleOpenCart>.Create(pageItems, paging, totalFiltered));
    }

    private static async Task<List<(ConsoleOpenCart Dto, decimal Subtotal)>> HydrateAsync(
        List<StoredCart> rows,
        ICatalogPricing pricing,
        ICustomerDirectory customers,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var carts = rows.Select(row => (row, items: JsonSerializer.Deserialize<List<CartLineRequest>>(row.ItemsJson) ?? [])).ToList();
        var ids = carts.SelectMany(c => c.items).Select(i => i.ProductId).Distinct().ToArray();
        var products = ids.Length > 0
            ? await pricing.GetAsync(ids, ct)
            : new Dictionary<Guid, ProductPricing>();
        var customerIds = carts
            .Select(c => ShopActivityRecorder.CustomerIdFromOwner(c.row.Owner))
            .OfType<Guid>()
            .Distinct()
            .ToArray();
        var briefs = customerIds.Length > 0
            ? await customers.GetBriefsAsync(customerIds, ct)
            : new Dictionary<Guid, CustomerBrief>();

        return carts.Select(c =>
        {
            var (lines, subtotal) = CheckoutCalculator.Price(c.items, products);
            var customerId = ShopActivityRecorder.CustomerIdFromOwner(c.row.Owner);
            CustomerBrief? brief = customerId.HasValue && briefs.TryGetValue(customerId.Value, out var found) ? found : null;
            var dto = new ConsoleOpenCart(
                c.row.Id,
                c.row.IsGuest,
                c.row.UpdatedAt,
                lines.Select(CheckoutCalculator.ToDto).ToArray(),
                MoneyDto.Hryvnia(subtotal),
                ShopActivityRecorder.GuestTag(c.row.Owner),
                customerId,
                brief?.Name,
                brief?.Phone,
                brief?.Email);
            return (dto, subtotal);
        }).ToList();
    }
}
