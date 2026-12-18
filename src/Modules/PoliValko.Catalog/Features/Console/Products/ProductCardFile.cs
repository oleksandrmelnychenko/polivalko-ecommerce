using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Text;

namespace PoliValko.Catalog.Features.Console.Products;

public sealed record CardRow(string Code, string? DisplayName = null, string? DescriptionHtml = null,
    string? SeoTitle = null, string? SeoDescription = null, string? Brand = null, string? Category = null,
    List<ProductAttributeDto>? Attributes = null, List<string>? Photos = null);
public sealed record CardFile(List<CardRow> Rows, string? Confirmation = null);
public sealed record CardIssue(int Row, string Code, string Message);
public sealed record CardPreview(int Changes, List<CardIssue> Errors, string? Confirmation);

internal static class ProductCardFile
{
    private const string Last = "catalog.card-file.last";
    private sealed record Image(Guid Id, string Url, string Alt, string? Credit);
    private sealed record Snapshot(Guid Id, string? DisplayName, string? DescriptionHtml, string? SeoTitle,
        string? SeoDescription, string? Brand, Guid CategoryId, List<ProductAttributeDto> Attributes, List<Image> Photos);
    private sealed record Change(Snapshot Before, Snapshot After);
    private sealed record Batch(Guid Id, DateTimeOffset At, List<Change> Changes);
    private static string? Code(Product p) => ProductIdentifiers.Resolve(p.Id, p.NavkoloId, p.SourceCode, p.Sku, null).Code;
    private static Snapshot Read(Product p) => new(p.Id, p.DisplayName, p.DescriptionHtml, p.SeoTitle, p.SeoDescription,
        p.Brand, p.CategoryId, p.Attributes.OrderBy(a => a.SortOrder).ThenBy(a => a.Id).Select(a => new ProductAttributeDto(a.Name, a.Value)).ToList(),
        p.Images.OrderBy(i => i.SortOrder).ThenBy(i => i.Id).Select(i => new Image(i.Id, i.Url, i.Alt, i.Credit)).ToList());
    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static string? Keep(string? value, string? original) => string.IsNullOrWhiteSpace(value) ? original : value.Trim();

    private static IQueryable<Product> Cards(PoliValkoDbContext db) => db.Set<Product>()
        .Where(p => !p.IsArchived).Include(p => p.Attributes).Include(p => p.Images).AsSplitQuery();

    public static async Task<IResult> ExportAsync(PoliValkoDbContext db, CancellationToken ct, Guid? categoryId = null)
    {
        var categories = await db.Set<Category>().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Slug, ct);
        var query = Cards(db).AsNoTracking();
        if (categoryId.HasValue) query = query.Where(p => p.CategoryId == categoryId);
        var products = await query.OrderBy(p => p.Name).ThenBy(p => p.Id).ToListAsync(ct);
        var rows = products.Where(p => Code(p) is not null).Select(p =>
        {
            var card = Read(p);
            return new CardRow(Code(p)!, card.DisplayName ?? p.Name, card.DescriptionHtml, card.SeoTitle,
                card.SeoDescription, card.Brand, categories[p.CategoryId], card.Attributes, card.Photos.Select(x => x.Url).ToList());
        }).ToList();
        return Results.Ok(rows);
    }

    private static async Task LockAsync(PoliValkoDbContext db, Guid[] ids, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(660481120)", ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM catalog.products WHERE id = ANY({ids}) ORDER BY id FOR UPDATE", ct);
    }

    public static async Task<IResult> ImportAsync(CardFile file, ClaimsPrincipal user, PoliValkoDbContext db,
        IRichTextSanitizer sanitizer, ISettingsStore settings, TimeProvider time, IAuditLog audit,
        IStorefrontCache storefront, CancellationToken ct)
    {
        if (file.Rows is not { Count: > 0 and <= 20000 } || file.Rows.Any(x => x is null))
            return Results.Problem(statusCode: 400, detail: "Очікується від 1 до 20 000 карток.");
        var apply = !string.IsNullOrEmpty(file.Confirmation);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var keys = file.Rows.ToLookup(row => row.Code?.Trim() ?? "", StringComparer.OrdinalIgnoreCase);
        var index = await db.Set<Product>().AsNoTracking().Where(p => !p.IsArchived)
            .Select(p => new { p.Id, p.NavkoloId, p.SourceCode, p.Sku }).ToListAsync(ct);
        var ids = index.Where(p => keys.Contains(ProductIdentifiers.Resolve(p.Id, p.NavkoloId, p.SourceCode, p.Sku, null).Code ?? ""))
            .Select(x => x.Id).ToArray();
        if (apply) await LockAsync(db, ids, ct);
        var products = await Cards(db).Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var byCode = products.Values.ToLookup(p => Code(p) ?? "", StringComparer.OrdinalIgnoreCase);
        var categories = await db.Set<Category>().AsNoTracking().ToDictionaryAsync(c => c.Slug, c => c.Id, ct);
        var errors = new List<CardIssue>();
        var changes = new List<Change>();
        var number = 0;
        foreach (var row in file.Rows)
        {
            number++;
            var code = row.Code?.Trim() ?? "";
            void Error(string message) => errors.Add(new(number, code, message));
            if (code.Length == 0 || !byCode.Contains(code)) { Error("Товар за кодом не знайдено."); continue; }
            if (keys[code].Count() != 1 || byCode[code].Count() != 1) { Error("Повтор коду у файлі або в каталозі."); continue; }
            var product = byCode[code].Single();
            var before = Read(product);
            var issues = new Dictionary<string, string[]>();
            var category = before.CategoryId;
            if (!string.IsNullOrWhiteSpace(row.Category) && !categories.TryGetValue(row.Category.Trim(), out category))
            { Error("Невідома адреса категорії."); continue; }
            var description = before.DescriptionHtml;
            if (!string.IsNullOrWhiteSpace(row.DescriptionHtml) && row.DescriptionHtml != description)
            {
                description = sanitizer.Sanitize(row.DescriptionHtml);
                if (string.IsNullOrWhiteSpace(description)) { Error("Після очищення HTML опис порожній."); continue; }
            }
            CatalogConsoleValidation.CheckLength(issues, "назва", row.DisplayName, 500);
            CatalogConsoleValidation.CheckLength(issues, "опис", description, 20000);
            CatalogConsoleValidation.CheckLength(issues, "SEO-заголовок", row.SeoTitle, 200);
            CatalogConsoleValidation.CheckLength(issues, "SEO-опис", row.SeoDescription, 500);
            var brand = before.Brand;
            if (!string.IsNullOrWhiteSpace(row.Brand) && row.Brand != brand)
                brand = await CatalogConsoleValidation.ResolveBrandAsync(db, row.Brand, brand, issues, ct);
            var attributes = before.Attributes.ToList();
            if (row.Attributes is { Count: > 0 } attrs && !attrs.SequenceEqual(before.Attributes))
            {
                if (attrs.Any(a => a is null)) { Error("Перевірте характеристики."); continue; }
                foreach (var a in CatalogConsoleValidation.ValidateAttributes(attrs.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToList(), issues))
                {
                    var i = attributes.FindIndex(x => x.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase));
                    if (i >= 0 && attributes[i] == a) continue;
                    if (a.Name.ToLowerInvariant() is "код товару" or "код dntrade" or "штрихкод" or "одиниця виміру" or "unit" or "од. виміру")
                    { Error("Облікові характеристики не змінюються через картки."); continue; }
                    if (i < 0) attributes.Add(a); else attributes[i] = a;
                }
                if (attributes.Count > 50) Error("Перевищено ліміт характеристик.");
            }
            var photos = before.Photos.ToList();
            foreach (var raw in row.Photos ?? [])
            {
                var url = raw?.Trim();
                if (string.IsNullOrWhiteSpace(url) || photos.Any(x => x.Url == url)) continue;
                if (url.Length > 1000 || !Uri.TryCreate(url, UriKind.Absolute, out var link) ||
                    link.Scheme != Uri.UriSchemeHttps || !link.Host.EndsWith(".public.blob.vercel-storage.com", StringComparison.OrdinalIgnoreCase))
                { Error("Для фото вкажіть HTTPS-посилання з медіасховища магазину."); continue; }
                if (photos.Count >= 20) { Error("Не більше 20 фото."); break; }
                photos.Add(new(Guid.Empty, url, product.Name, null));
            }
            foreach (var issue in issues) Error($"{issue.Key} · {issue.Value[0]}");
            var after = new Snapshot(product.Id, row.DisplayName == (before.DisplayName ?? product.Name) ? before.DisplayName : Keep(row.DisplayName, before.DisplayName),
                description, Keep(row.SeoTitle, before.SeoTitle), Keep(row.SeoDescription, before.SeoDescription), brand, category, attributes, photos);
            if (Hash(before) != Hash(after) && errors.LastOrDefault()?.Row != number) changes.Add(new(before, after));
        }

        var confirmation = errors.Count == 0 && changes.Count > 0 ? Hash(changes) : null;
        if (!apply) return Results.Ok(new CardPreview(changes.Count, errors, confirmation));
        if (confirmation is null || confirmation != file.Confirmation)
            return Results.Problem(statusCode: 409, detail: "Картки змінилися. Перевірте файл повторно.");
        var now = time.GetUtcNow();
        foreach (var change in changes)
        {
            var p = products[change.After.Id];
            Set(db, p, change.After, user, now);
        }
        await CatalogDictionarySync.AddMissingAttributesAsync(db, changes.SelectMany(x => x.After.Attributes).Select(a => a.Name).Distinct().ToList(), ct);
        var saved = new Batch(Guid.NewGuid(), now, changes.Select(x => new Change(x.Before, Read(products[x.After.Id]))).ToList());
        audit.Record("catalog.cards_imported", "Product", saved.Id.ToString(), new { count = changes.Count });
        await settings.SaveAsync(Last, saved, user.StaffName(), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await storefront.InvalidateAsync(ConsoleProductQueries.ProductTags, ct);
        return Results.Ok(new CardPreview(changes.Count, [], null));
    }

    private static void Set(PoliValkoDbContext db, Product product, Snapshot next, ClaimsPrincipal user, DateTimeOffset now)
    {
        product.DisplayName = next.DisplayName;
        product.DescriptionHtml = next.DescriptionHtml;
        product.SeoTitle = next.SeoTitle;
        product.SeoDescription = next.SeoDescription;
        product.Brand = next.Brand;
        product.CategoryId = next.CategoryId;
        if (!Read(product).Attributes.SequenceEqual(next.Attributes))
        {
            db.RemoveRange(product.Attributes);
            product.Attributes = next.Attributes.Select((a, i) => new ProductAttribute
                { Id = Guid.NewGuid(), ProductId = product.Id, Name = a.Name, Value = a.Value, SortOrder = i }).ToList();
        }
        foreach (var old in product.Images.Where(x => next.Photos.All(p => p.Id != x.Id)).ToArray())
        {
            product.Images.Remove(old);
            db.Remove(old);
        }
        foreach (var photo in next.Photos.Where(x => x.Id == Guid.Empty))
            product.Images.Add(new ProductImage { Id = Guid.NewGuid(), ProductId = product.Id, Url = photo.Url, Alt = photo.Alt,
                SortOrder = product.Images.Select(x => x.SortOrder).DefaultIfEmpty(-1).Max() + 1 });
        product.UpdatedAt = now;
        SetProductEdited.MarkEdited(product, user, now);
    }

    public static async Task<IResult> LatestAsync(ISettingsStore settings, CancellationToken ct)
    {
        var batch = await settings.GetAsync<Batch>(Last, ct, useCache: false);
        return Results.Ok(new { batch?.Id, batch?.At, Count = batch?.Changes.Count ?? 0 });
    }

    public static async Task<IResult> UndoAsync(Guid id, ClaimsPrincipal user, PoliValkoDbContext db,
        ISettingsStore settings, TimeProvider time, IAuditLog audit, IStorefrontCache storefront, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(660481120)", ct);
        var batch = await settings.GetAsync<Batch>(Last, ct, useCache: false);
        if (batch?.Id != id || batch.Changes.Count == 0)
            return Results.Problem(statusCode: 409, detail: "Останній імпорт вже змінився.");
        var ids = batch.Changes.Select(x => x.After.Id).ToArray();
        await LockAsync(db, ids, ct);
        var products = await Cards(db).Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        if (batch.Changes.Any(c => !products.TryGetValue(c.After.Id, out var product) || Hash(Read(product)) != Hash(c.After)))
            return Results.Problem(statusCode: 409, detail: "Після імпорту картки редагували. Скасування заблоковане, щоб зберегти зміни.");
        var now = time.GetUtcNow();
        foreach (var change in batch.Changes) Set(db, products[change.Before.Id], change.Before, user, now);
        audit.Record("catalog.cards_undone", "Product", id.ToString(), new { count = batch.Changes.Count });
        await settings.SaveAsync(Last, new Batch(Guid.Empty, now, []), user.StaffName(), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await storefront.InvalidateAsync(ConsoleProductQueries.ProductTags, ct);
        return Results.Ok(new { count = ids.Length });
    }
}
