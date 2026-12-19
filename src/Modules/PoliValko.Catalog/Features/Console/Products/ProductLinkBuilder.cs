using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Storefront;

namespace PoliValko.Catalog.Features.Console.Products;

public sealed record ProductLinkRow(Guid ProductId, Guid[] Complements, Guid[] Alternatives);
public sealed record ProductLinkSelection(ProductLinkRow[] Rows, ProductComplementDto[] Items);
public sealed record ProductLinkChange(Guid ProductId, Guid[] Before, Guid[] After);
public sealed record SaveProductLinksRequest(string Kind, ProductLinkChange[] Changes);

internal static class ProductLinkBuilder
{
    private static ValidationProblem Invalid(string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["links"] = [message] });

    private static bool ValidIds(Guid[] ids) => ids.Length is > 0 and <= BulkUpdateProducts.MaxProducts
        && !ids.Contains(Guid.Empty) && ids.Distinct().Count() == ids.Length;

    public static async Task<Results<Ok<ProductLinkSelection>, ValidationProblem>> ReadAsync(
        Guid[] productIds, PoliValkoDbContext db, CancellationToken ct)
    {
        if (!ValidIds(productIds) ||
            await db.Set<Product>().CountAsync(p => productIds.Contains(p.Id) && !p.IsArchived, ct) != productIds.Length)
            return Invalid("Виберіть від 1 до 200 різних товарів поза архівом.");
        var links = await ProductLinks.LoadAsync(db, productIds, ct);
        var rows = productIds.Select(id =>
        {
            var value = links.GetValueOrDefault(id, ProductLinks.Empty);
            return new ProductLinkRow(id, value.Complements, value.Alternatives);
        }).ToArray();
        // Include names for sources selected on other pages of the products register.
        var ids = productIds.Concat(rows.SelectMany(r => r.Complements.Concat(r.Alternatives))).Distinct().ToArray();
        return TypedResults.Ok(new ProductLinkSelection(rows, await ProductLinks.DescribeAsync(db, ids, ct)));
    }

    public static async Task<Results<Ok<BulkUpdateProductsResult>, ValidationProblem, ProblemHttpResult>> SaveAsync(
        SaveProductLinksRequest request, ClaimsPrincipal user, PoliValkoDbContext db, IAuditLog audit,
        IStorefrontCache storefront, TimeProvider time, CancellationToken ct)
    {
        if (request.Kind is not ("complements" or "alternatives") ||
            request.Changes is not { Length: > 0 and <= BulkUpdateProducts.MaxProducts } ||
            request.Changes.Any(c => c is null || c.Before is not { Length: <= ProductLinks.Limit } ||
                c.After is not { Length: <= ProductLinks.Limit } || c.After.Contains(c.ProductId) ||
                c.After.Distinct().Count() != c.After.Length))
            return Invalid("Перевірте тип зв’язку та список. У картці може бути до 10 різних позицій без самого товару.");
        var ids = request.Changes.Select(c => c.ProductId).ToArray();
        if (!ValidIds(ids)) return Invalid("Кожну картку можна змінити лише один раз.");

        // Serialize with the card editor and bulk additions, and validate the reviewed snapshot under lock.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM catalog.products WHERE id = ANY ({ids}) ORDER BY id FOR UPDATE", ct);
        var products = await db.Set<Product>().Where(p => ids.Contains(p.Id) && !p.IsArchived).ToDictionaryAsync(p => p.Id, ct);
        if (products.Count != ids.Length) return Invalid("Частина вибраних карток уже недоступна. Оновіть список.");
        var additions = request.Changes.SelectMany(c => c.After.Except(c.Before)).Distinct().ToArray();
        if (additions.Length > 0 && await db.Set<Product>().CountAsync(p => additions.Contains(p.Id) && !p.IsArchived, ct) != additions.Length)
            return Invalid("Один із доданих товарів видалено або переміщено в архів. Оновіть список.");

        var now = time.GetUtcNow();
        var rows = await ProductLinks.LoadForEditAsync(db, ids, ct);
        var complements = request.Kind == "complements";
        var changed = new List<ProductLinkChange>();
        foreach (var change in request.Changes)
        {
            var (links, row) = rows[change.ProductId];
            var current = complements ? links.Complements : links.Alternatives;
            var product = products[change.ProductId];
            if (!current.SequenceEqual(change.Before) || change.After.Intersect(complements ? links.Alternatives : links.Complements).Any())
                return TypedResults.Problem(statusCode: 409,
                    detail: $"У картці «{product.Name}» змінилися зв’язки або позиція вже є в іншому списку. Оновіть перегляд. Змін не збережено.");
            if (current.SequenceEqual(change.After)) continue;
            var updated = complements ? links with { Complements = change.After } : links with { Alternatives = change.After };
            updated.Save(db, change.ProductId, row, user.StaffName(), now);
            product.UpdatedAt = now;
            changed.Add(change);
        }
        if (changed.Count == 0) return TypedResults.Ok(new BulkUpdateProductsResult(0));
        audit.Record("catalog.product_links_updated", "Product", null, new { request.Kind, changes = changed });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await storefront.InvalidateAsync([StorefrontTags.Catalog, .. ConsoleProductQueries.ProductTags], ct);
        return TypedResults.Ok(new BulkUpdateProductsResult(changed.Count));
    }
}
