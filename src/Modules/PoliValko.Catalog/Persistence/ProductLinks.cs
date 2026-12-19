using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Console.Products;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.Catalog.Persistence;

// One ordered, directional selection per product, kept separate from category defaults and supplier imports.
internal sealed record ProductLinks(Guid[] Complements, Guid[] Alternatives)
{
    public const int Limit = 10;
    public static readonly ProductLinks Empty = new([], []);
    private static string Key(Guid id) => $"catalog.product-links.{id:N}";
    private static ProductLinks Read(PlatformSetting? row) =>
        row is null ? Empty : JsonSerializer.Deserialize<ProductLinks>(row.Value) ?? Empty;

    public static async Task<Dictionary<Guid, ProductLinks>> LoadAsync(PoliValkoDbContext db, IEnumerable<Guid> sources, CancellationToken ct)
    {
        var byKey = sources.ToDictionary(Key);
        var keys = byKey.Keys.ToArray();
        if (keys.Length == 0) return [];
        var settings = await db.Set<PlatformSetting>().AsNoTracking().Where(s => keys.Contains(s.Key)).ToListAsync(ct);
        return settings.ToDictionary(s => byKey[s.Key], Read);
    }

    public static async Task<(ProductComplementDto[] Complements, ProductComplementDto[] Alternatives)> ForEditorAsync(
        PoliValkoDbContext db, Guid id, CancellationToken ct)
    {
        var links = (await LoadAsync(db, [id], ct)).GetValueOrDefault(id, Empty);
        var items = (await DescribeAsync(db, [.. links.Complements, .. links.Alternatives], ct)).ToDictionary(p => p.Id);
        return (links.Complements.Select(key => items[key]).ToArray(), links.Alternatives.Select(key => items[key]).ToArray());
    }

    public static async Task<ProductComplementDto[]> DescribeAsync(PoliValkoDbContext db, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var rows = await db.Set<Product>().AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Name, p.DisplayName, p.Sku, p.NavkoloId, p.SourceCode, p.IsArchived })
            .ToDictionaryAsync(p => p.Id, ct);
        ProductComplementDto Resolve(Guid key)
        {
            if (!rows.TryGetValue(key, out var p))
                return new(key, "Видалений товар", "—", null, true);
            return new(p.Id, string.IsNullOrWhiteSpace(p.DisplayName) ? p.Name : p.DisplayName,
                p.Sku, ProductIdentifiers.Resolve(p.Id, p.NavkoloId, p.SourceCode, p.Sku, null).Code, p.IsArchived);
        }
        return ids.Select(Resolve).ToArray();
    }

    public static async Task<bool> ValidTargetsAsync(PoliValkoDbContext db, Guid[] ids, IReadOnlyCollection<Guid> sources, CancellationToken ct) =>
        ids.Length == 0 || (ids.Length <= Limit && !ids.Intersect(sources).Any() && ids.Distinct().Count() == ids.Length &&
            await db.Set<Product>().CountAsync(p => ids.Contains(p.Id) && !p.IsArchived, ct) == ids.Length);

    // The caller locks source products and commits settings and edits in one transaction.
    public static async Task<Dictionary<Guid, (ProductLinks Links, PlatformSetting? Row)>> LoadForEditAsync(
        PoliValkoDbContext db, Guid[] ids, CancellationToken ct)
    {
        var keys = ids.Select(Key).ToArray();
        var rows = await db.Set<PlatformSetting>().Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, ct);
        return ids.ToDictionary(id => id, id =>
        {
            var row = rows.GetValueOrDefault(Key(id));
            return (Read(row), row);
        });
    }

    public void Save(PoliValkoDbContext db, Guid id, PlatformSetting? row, string actor, DateTimeOffset now)
    {
        if (Complements.Length == 0 && Alternatives.Length == 0)
        {
            if (row is not null) db.Remove(row);
            return;
        }
        var value = JsonSerializer.Serialize(this);
        if (row is null)
            db.Add(new PlatformSetting { Key = Key(id), Value = value, UpdatedAt = now, UpdatedBy = actor });
        else
        {
            row.Value = value;
            row.UpdatedAt = now;
            row.UpdatedBy = actor;
        }
    }

    public static async Task<bool> TrySetAsync(PoliValkoDbContext db, Guid id, UpdateProductRequest request,
        string actor, DateTimeOffset now, CancellationToken ct)
    {
        var key = Key(id);
        var row = await db.Set<PlatformSetting>().SingleOrDefaultAsync(s => s.Key == key, ct);
        var current = Read(row);
        var expected = request.ExpectedStorefront;
        static bool Conflict(Guid[] current, Guid[]? next, Guid[]? expected) =>
            next is not null && expected is not null && !current.SequenceEqual(next) && !current.SequenceEqual(expected);
        if (Conflict(current.Complements, request.ComplementIds, expected?.ComplementIds) ||
            Conflict(current.Alternatives, request.AlternativeIds, expected?.AlternativeIds)) return false;
        var links = new ProductLinks(request.ComplementIds ?? current.Complements, request.AlternativeIds ?? current.Alternatives);
        if (links.Complements.Intersect(links.Alternatives).Any()) return false;
        links.Save(db, id, row, actor, now);
        return true;
    }

    public static async Task<string?> AppendAsync(PoliValkoDbContext db, List<Product> products, Guid[] additions,
        HashSet<Guid> changed, string actor, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await LoadForEditAsync(db, products.Select(p => p.Id).ToArray(), ct);
        foreach (var product in products)
        {
            var (current, row) = rows[product.Id];
            if (current.Alternatives.Intersect(additions).Any())
                return $"У товару «{product.Name}» одна з позицій уже є аналогом. Змін не збережено.";
            var merged = current.Complements.Union(additions).ToArray();
            if (merged.Length > Limit)
                return $"У товару «{product.Name}» буде понад {Limit} супутніх товарів. Змін не збережено.";
            if (merged.Length == current.Complements.Length) continue;
            (current with { Complements = merged }).Save(db, product.Id, row, actor, now);
            changed.Add(product.Id);
        }
        return null;
    }
}
