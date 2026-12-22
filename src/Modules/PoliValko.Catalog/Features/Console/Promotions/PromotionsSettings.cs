using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Storefront;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.Catalog.Features.Console.Promotions;

public sealed record PromotionCategoryRule(Guid CategoryId, bool IncludeSubcategories = true);

public sealed record PromotionsSettingsDto(
    string Mode,
    bool RequireDiscount,
    IReadOnlyList<PromotionCategoryRule> Categories,
    IReadOnlyList<Guid> ProductIds,
    IReadOnlyList<Guid> ExcludedProductIds);

internal sealed record ResolvedPromotionsScope(
    string Mode,
    bool RequireDiscount,
    Guid[] ExpandedCategoryIds,
    Guid[] ProductIds,
    Guid[] ExcludedProductIds)
{
    public bool HasCuratedRules => ExpandedCategoryIds.Length > 0 || ProductIds.Length > 0;
}

internal static class PromotionsSettingsStore
{
    public const string SettingsKey = "catalog.promotions";

    public static readonly IReadOnlySet<string> ValidModes =
        new HashSet<string>(["hybrid", "curated_only", "auto_only"], StringComparer.Ordinal);

    public static PromotionsSettingsDto Defaults { get; } = new("hybrid", false, [], [], []);

    public static string NormalizeMode(string? mode) =>
        mode is not null && ValidModes.Contains(mode.Trim().ToLowerInvariant())
            ? mode.Trim().ToLowerInvariant()
            : "hybrid";

    public static PromotionsSettingsDto Normalize(PromotionsSettingsDto? value)
    {
        if (value is null) return Defaults;
        var categories = (value.Categories ?? [])
            .Where(c => c is not null && c.CategoryId != Guid.Empty)
            .GroupBy(c => c.CategoryId)
            .Select(g => new PromotionCategoryRule(g.Key, g.Any(x => x.IncludeSubcategories)))
            .ToList();
        var productIds = (value.ProductIds ?? [])
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var excludedIds = (value.ExcludedProductIds ?? [])
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        return new PromotionsSettingsDto(
            NormalizeMode(value.Mode),
            value.RequireDiscount,
            categories,
            productIds,
            excludedIds);
    }

    public static async Task<PromotionsSettingsDto> LoadAsync(ISettingsStore settings, CancellationToken ct) =>
        Normalize(await settings.GetAsync<PromotionsSettingsDto>(SettingsKey, ct));

    public static async Task<Guid[]> ExpandCategoriesAsync(
        PoliValkoDbContext db,
        IReadOnlyList<PromotionCategoryRule> rules,
        CancellationToken ct)
    {
        if (rules.Count == 0) return [];
        var directIds = new HashSet<Guid>();
        var recursiveRoots = new HashSet<Guid>();
        foreach (var rule in rules)
        {
            if (rule is null || rule.CategoryId == Guid.Empty) continue;
            directIds.Add(rule.CategoryId);
            if (rule.IncludeSubcategories) recursiveRoots.Add(rule.CategoryId);
        }

        if (recursiveRoots.Count == 0) return directIds.ToArray();

        var allCats = await db.Set<Category>().AsNoTracking()
            .Select(c => new { c.Id, c.ParentId })
            .ToListAsync(ct);

        var childrenByParent = allCats
            .Where(c => c.ParentId.HasValue)
            .GroupBy(c => c.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToList());

        var queue = new Queue<Guid>(recursiveRoots);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!childrenByParent.TryGetValue(current, out var children)) continue;
            foreach (var child in children)
            {
                directIds.Add(child);
                if (recursiveRoots.Add(child))
                {
                    queue.Enqueue(child);
                }
            }
        }

        return directIds.ToArray();
    }

    public static async Task<ResolvedPromotionsScope> ResolveScopeAsync(
        PoliValkoDbContext db,
        ISettingsStore settings,
        CancellationToken ct)
    {
        var dto = await LoadAsync(settings, ct);
        var expanded = await ExpandCategoriesAsync(db, dto.Categories, ct);
        return new ResolvedPromotionsScope(
            dto.Mode,
            dto.RequireDiscount,
            expanded,
            dto.ProductIds.ToArray(),
            dto.ExcludedProductIds.ToArray());
    }

    public static IQueryable<Product> ApplySaleFilter(IQueryable<Product> products, ResolvedPromotionsScope scope)
    {
        var catIds = scope.ExpandedCategoryIds;
        var prodIds = scope.ProductIds;
        var exclIds = scope.ExcludedProductIds;

        if (scope.Mode == "auto_only")
        {
            return products.Where(HasActiveDiscount()).Where(p => !exclIds.Contains(p.Id));
        }

        if (scope.Mode == "curated_only")
        {
            if (!scope.HasCuratedRules)
            {
                return products.Where(_ => false);
            }

            var curated = products.Where(p =>
                (catIds.Contains(p.CategoryId) || prodIds.Contains(p.Id))
                && !exclIds.Contains(p.Id));

            return scope.RequireDiscount ? curated.Where(HasActiveDiscount()) : curated;
        }

        // hybrid: curated items (unless requireDiscount is enabled, in which case all must be discounted) + all discounted items (except explicitly excluded)
        if (!scope.HasCuratedRules)
        {
            return exclIds.Length > 0
                ? products.Where(HasActiveDiscount()).Where(p => !exclIds.Contains(p.Id))
                : products.Where(HasActiveDiscount());
        }

        if (scope.RequireDiscount)
        {
            return products.Where(HasActiveDiscount()).Where(p => !exclIds.Contains(p.Id));
        }

        return products.Where(p =>
            !exclIds.Contains(p.Id)
            && ((p.Price.Amount > 0m && p.Price.OldAmount != null && p.Price.OldAmount > p.Price.Amount && (p.Price.SaleUntil == null || p.Price.SaleUntil >= StorefrontProduct.Today))
                || catIds.Contains(p.CategoryId)
                || prodIds.Contains(p.Id)));
    }

    public static Expression<Func<Product, bool>> HasActiveDiscount() =>
        p => p.Price.Amount > 0m
            && p.Price.OldAmount != null
            && p.Price.OldAmount > p.Price.Amount
            && (p.Price.SaleUntil == null || p.Price.SaleUntil >= StorefrontProduct.Today);

    public static bool MatchesRow(
        ResolvedPromotionsScope scope,
        Guid productId,
        Guid categoryId,
        bool hasActiveDiscount)
    {
        var isExcluded = scope.ExcludedProductIds.Contains(productId);
        if (isExcluded) return false;
        if (scope.Mode == "auto_only") return hasActiveDiscount;

        var isCurated = scope.ProductIds.Contains(productId) || scope.ExpandedCategoryIds.Contains(categoryId);

        if (scope.Mode == "curated_only")
        {
            if (!scope.HasCuratedRules) return false;
            return scope.RequireDiscount ? (isCurated && hasActiveDiscount) : isCurated;
        }

        // hybrid
        if (!scope.HasCuratedRules || scope.RequireDiscount) return hasActiveDiscount;
        return hasActiveDiscount || isCurated;
    }
}
