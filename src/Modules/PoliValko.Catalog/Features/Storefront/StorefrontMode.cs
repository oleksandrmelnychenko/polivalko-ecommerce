using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Storefront;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Storefront;

public sealed record StorefrontModeDto(string Mode, DateOnly? Through, Guid Revision, Guid[]? PinnedProductIds = null);
public sealed record ChangeStorefrontMode(string Mode, DateOnly? Through, Guid ExpectedRevision, Guid[]? PinnedProductIds = null);

/// <summary>A product of the preview with its season on the day looked at and what decided it.</summary>
/// <param name="Season">in_season | all_year | off_season</param>
/// <param name="Source">rule | product | category | department | rule_capped | none</param>
public sealed record StorefrontPreviewItemDto(ProductListItemDto Product, string Season, string Source);
public sealed record StorefrontPreviewCountsDto(int InSeason, int AllYear, int OffSeason);
/// <param name="Counts">The whole catalog by season. Absent when the preview looks products up by name.</param>
/// <param name="MissingSections">Sections named by seasonal rules that the catalog does not have.</param>
public sealed record StorefrontPreviewDto(IReadOnlyList<StorefrontPreviewItemDto> Items, StorefrontPreviewCountsDto? Counts,
    IReadOnlyList<string> MissingSections);

internal static class StorefrontMode
{
    private const string Key = "catalog.storefront_mode";
    private static readonly StorefrontModeDto Default = new(ProductSort.Seasonal, null, Guid.Empty);

    public static async Task<StorefrontModeDto> CurrentAsync(PoliValkoDbContext db, DateOnly today, CancellationToken ct)
    {
        var value = await db.Set<PlatformSetting>().Where(s => s.Key == Key).Select(s => s.Value).SingleOrDefaultAsync(ct);
        return value is null ? Default : InForce(JsonSerializer.Deserialize<StorefrontModeDto>(value, JsonSerializerOptions.Web)!, today);
    }

    /// <summary>
    /// The mode for a storefront listing, through the settings cache: every default-sorted listing asks for it, and
    /// saving the mode clears the cache entry. The console and the save itself read the table directly.
    /// </summary>
    public static async Task<StorefrontModeDto> ForListingAsync(ISettingsStore settings, DateOnly today, CancellationToken ct) =>
        await settings.GetAsync<StorefrontModeDto>(Key, ct) is { } saved ? InForce(saved, today) : Default;

    // A third mode, by the purchases of the last week, was retired: a setting saved with it reads as the default.
    private static StorefrontModeDto InForce(StorefrontModeDto saved, DateOnly today) =>
        saved.Through < today || !ProductSort.IsMode(saved.Mode) ? saved with { Mode = ProductSort.Seasonal, Through = null } : saved;

    public static void MapConsole(RouteGroupBuilder catalog)
    {
        var group = catalog.MapGroup("/storefront-mode").RequireStaff(PermissionKeys.CollectionsManage);
        group.MapGet("", Read).WithName("ConsoleStorefrontMode");
        group.MapGet("/preview", Preview).WithName("PreviewStorefrontMode");
        group.MapPut("", Save).WithName("SetStorefrontMode");
    }

    public static Task<StorefrontModeDto> Read(HttpResponse response, PoliValkoDbContext db, TimeProvider time, CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        return CurrentAsync(db, KyivTime.Today(time), ct);
    }

    private const int PreviewSize = 48;

    private static async Task<Results<Ok<StorefrontPreviewDto>, BadRequest>> Preview(string mode, int? month,
        [Microsoft.AspNetCore.Mvc.FromQuery] Guid[]? pinned, string? q, HttpResponse response,
        PoliValkoDbContext db, CatalogSearchIndex searchIndex, ISettingsStore settings, SeasonalMerchandising merchandising, IMemoryCache cache, TimeProvider time, CancellationToken ct)
    {
        if (!ProductSort.IsMode(mode) || pinned is { Length: > 12 } ||
            month is < 1 or > 12 ||
            q is { Length: > 128 } || q?.Any(char.IsControl) == true) return TypedResults.BadRequest();
        response.Headers.CacheControl = "private, no-store";
        var supplierSettings = await SupplierAvailability.LoadSettingsAsync(settings, ct);
        var supplierSummaries = await SupplierAvailability.LoadEligibleSummariesAsync(db, supplierSettings, time.GetUtcNow(), ct);
        var supplierEligibleIds = supplierSummaries.Keys.ToArray();
        var categories = await CategoryQueries.LoadVisibleCategoriesAsync(db, ct);
        var products = CatalogVisibility.Products(db, categories.Select(c => c.Id).ToArray());
        var today = KyivTime.Today(time);
        var seasonDate = month is { } selected && selected != today.Month
            ? new DateOnly(today.Year + (selected < today.Month ? 1 : 0), selected, 15)
            : today;
        // A name, SKU, barcode, attribute or category looks products up with the exact same engine as the live storefront.
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        IQueryable<Domain.Product> listed = products;
        IReadOnlyList<Guid[]>? relevance = null;
        Guid[]? about = null;
        IReadOnlyDictionary<Guid, double>? searchScores = null;
        if (term is not null)
        {
            var searchResult = await searchIndex.SearchStorefrontProductsAsync(db, term, allowedProductIds: null, ct);
            var ranking = SearchRanking.FromResult(searchResult);
            var matchedIds = ranking.Ids.ToArray();
            relevance = ranking.Better;
            about = ranking.About.ToArray();
            searchScores = ranking.Scores;
            listed = matchedIds.Length == 0
                ? products.Where(_ => false)
                : products.Where(p => matchedIds.Contains(p.Id));
        }
        listed = await PackGroups.OneCardEachAsync(listed, ct, supplierEligibleIds, searchScores);
        var ranked = await merchandising.SortAsync(listed, categories, term, db, today, ct, mode,
            pinned: term is null ? pinned : null, seasonDate: seasonDate, relevance: relevance, about: about, supplierEligibleIds: supplierEligibleIds);
        var rows = await ProductListing.ListItems(ranked.Take(PreviewSize)).ToListAsync(ct);
        var items = await ProductListing.ToListItemsAsync(db, products, rows, time, ct, supplierSettings, supplierSummaries);
        // Matching every rule against every product is the costly part (0.6 s on 4 900 products). The catalog is
        // read once, for the counts and the products shown alike; a lookup asks about the products it found only.
        var seasons = await (await SeasonClassifier.QueryAsync(products, categories, db, cache, today, seasonDate, ct,
            only: term is null ? null : items.Select(item => item.Id).ToArray())).ToListAsync(ct);
        var states = seasons.ToDictionary(row => row.ProductId);
        var counts = seasons.CountBy(row => row.State).ToDictionary();
        // A product that became visible between the two reads has no row and is shown as one nothing is known about.
        var unknown = new SeasonRow { State = (int)Season.AllYear };
        return TypedResults.Ok(new StorefrontPreviewDto(
            items.Select(item =>
            {
                var state = states.GetValueOrDefault(item.Id, unknown);
                return new StorefrontPreviewItemDto(item, SeasonClassifier.Name(state.State), SeasonClassifier.Source(state));
            }).ToList(),
            term is null
                ? new StorefrontPreviewCountsDto(counts.GetValueOrDefault((int)Season.In),
                    counts.GetValueOrDefault((int)Season.AllYear), counts.GetValueOrDefault((int)Season.Off))
                : null,
            SeasonalPurpose.MissingSections(categories)));
    }

    private static async Task<Results<Ok<StorefrontModeDto>, ValidationProblem, Conflict>> Save(
        ChangeStorefrontMode input, HttpContext http, PoliValkoDbContext db, ISettingsStore settings,
        IAuditLog audit, IStorefrontCache storefront, TimeProvider time, CancellationToken ct)
    {
        var today = KyivTime.Today(time);
        if (!ProductSort.IsMode(input.Mode) || input.Through < today || (input.Mode == ProductSort.Seasonal && input.Through.HasValue))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["mode"] = ["Перевірте режим і дату його завершення."] });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Key},0))", ct);
        var before = await CurrentAsync(db, today, ct);
        if (before.Revision != input.ExpectedRevision) return TypedResults.Conflict();
        var pins = input.PinnedProductIds ?? before.PinnedProductIds;
        if (pins is { Length: > 0 })
        {
            var categories = await CategoryQueries.LoadVisibleCategoriesAsync(db, ct);
            var visible = CatalogVisibility.Products(db, categories.Select(c => c.Id).ToArray());
            if (pins.Length > 12 || await visible.CountAsync(p => pins.Contains(p.Id), ct) != pins.Length)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> {
                    ["pinnedProductIds"] = ["Оберіть до 12 різних опублікованих товарів."] });
        }
        var next = new StorefrontModeDto(input.Mode, input.Through, Guid.NewGuid(), pins is { Length: > 0 } ? pins : null);
        audit.Record("catalog.storefront_mode_changed", "Storefront", Key, new { before, after = next });
        await settings.SaveAsync(Key, next, http.User.StaffName(), ct);
        await tx.CommitAsync(ct);
        await storefront.InvalidateAsync([StorefrontTags.Catalog, StorefrontTags.Products, StorefrontTags.Collections], ct);
        return TypedResults.Ok(next);
    }
}
