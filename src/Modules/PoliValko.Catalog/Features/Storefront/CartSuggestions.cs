using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.Catalog.Features.Storefront;

internal static class CartSuggestions
{
    private static string Key(Guid id) => $"catalog.complements.{id:N}";

    public static async Task<Guid[]> GetAsync(Guid id, ISettingsStore settings, CancellationToken ct) =>
        await settings.GetAsync<Guid[]>(Key(id), ct) ?? [];

    public static async Task<IResult> SaveAsync(Guid id, Guid[] related, PoliValkoDbContext db, ISettingsStore settings,
        ClaimsPrincipal user, CancellationToken ct)
    {
        var ids = related.Append(id).ToArray();
        if (related.Length > 5 || ids.Distinct().Count() != ids.Length ||
            await db.Set<Category>().CountAsync(c => ids.Contains(c.Id), ct) != ids.Length)
            return TypedResults.BadRequest();
        await settings.SaveAsync(Key(id), related, user.StaffName(), ct);
        return TypedResults.Ok(related);
    }

    public static async Task<List<ProductListItemDto>> AvailableAsync(PoliValkoDbContext db, IQueryable<Product> visible,
        Guid[] ids, TimeProvider time, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var chosen = await ProductListing.ListItems(visible.Where(p => p.IsVisible && ids.Contains(p.Id))).ToListAsync(ct);
        var cards = await ProductListing.ToListItemsAsync(db, visible, chosen, time, ct);
        return cards.Where(p => p.InStock).OrderBy(p => Array.IndexOf(ids, p.Id)).ToList();
    }

    public static async Task<List<ProductListItemDto>> ListAsync(string products, PoliValkoDbContext db,
        ISettingsStore settings, TimeProvider time, CancellationToken ct)
    {
        if (products.Length > 3700) return [];
        var ids = products.Split(',').Select(x => Guid.TryParse(x, out var id) ? id : Guid.Empty).Distinct().ToArray();
        if (ids.Length > 100 || ids.Contains(Guid.Empty)) return [];
        var visible = await CatalogVisibility.ProductsAsync(db, ct);
        var cart = await visible.Where(p => ids.Contains(p.Id) && p.IsVisible)
            .Select(p => new { p.Id, p.CategoryId }).ToDictionaryAsync(p => p.Id, ct);
        var selections = await ProductLinks.LoadAsync(db, cart.Keys, ct);
        var manualIds = ids.Where(selections.ContainsKey)
            .SelectMany(id => selections[id].Complements.Select((target, position) => (target, position)))
            .OrderBy(link => link.position).Select(link => link.target).Distinct().Except(ids).ToArray();
        var picks = (await AvailableAsync(db, visible, manualIds, time, ct)).Take(ProductLinks.Limit).ToList();

        // A configured product contributes only its selected accessories. Keep category defaults for other cart lines.
        var sources = cart.Values.Where(p => selections.GetValueOrDefault(p.Id, ProductLinks.Empty).Complements.Length == 0)
            .Select(p => p.CategoryId).Distinct().Order().Take(3).ToList();
        const int automaticLimit = 6;
        if (picks.Count >= automaticLimit || sources.Count == 0) return picks;
        var related = new List<Guid>();
        foreach (var source in sources)
            related.AddRange(await GetAsync(source, settings, ct));
        var groups = related.Concat(sources).Distinct().Take(6).ToArray();

        // Keep one slot per category before filling spare slots with the cheapest alternatives.
        var excluded = ids.Concat(manualIds).Concat(selections.Values.SelectMany(s => s.Alternatives)).Distinct().ToArray();
        var candidates = visible.Where(ProductListing.Purchasable)
            .Where(p => p.IsVisible && !excluded.Contains(p.Id) && groups.Contains(p.CategoryId));
        var shortList = await candidates.GroupBy(p => p.CategoryId)
            .Select(g => g.OrderBy(p => p.Price.Amount).ThenBy(p => p.Id).Take(automaticLimit).Select(p => p.Id).ToList())
            .ToListAsync(ct);
        var pool = shortList.SelectMany(g => g).ToArray();
        var rows = await ProductListing.ListItems(candidates.Where(p => pool.Contains(p.Id))).ToListAsync(ct);
        var automatic = rows.GroupBy(x => x.CategoryId)
            .SelectMany(g => g.OrderBy(x => x.Amount).ThenBy(x => x.Id).Select((row, i) => (row, i)))
            .OrderBy(x => x.i).ThenBy(x => Array.IndexOf(groups, x.row.CategoryId))
            .Take(automaticLimit - picks.Count).Select(x => x.row).ToList();
        picks.AddRange((await ProductListing.ToListItemsAsync(db, visible, automatic, time, ct)).Where(p => p.InStock));
        return picks;
    }
}
