using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Sync;

namespace PoliValko.Catalog.Features.Console.Products;

public sealed record MergeProductsRequest(Guid PrimaryId, Guid DuplicateId, bool Confirmed);

internal static class MergeProducts
{
    public static async Task<Results<NoContent, ValidationProblem>> HandleAsync(
        MergeProductsRequest input, PoliValkoDbContext db, ICatalogReservations reservations,
        IAuditLog audit, IStorefrontCache storefront, TimeProvider time, CancellationToken ct)
    {
        static ValidationProblem Error(string reason) =>
            TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["duplicateId"] = [reason] });

        var primary = input.PrimaryId;
        var duplicate = input.DuplicateId;
        if (!input.Confirmed || primary == duplicate || primary == Guid.Empty || duplicate == Guid.Empty)
            return Error("Виберіть два різні товари й підтвердьте об’єднання.");

        Guid[] ids = [primary, duplicate];
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ProductImportExclusions.LockAsync(db, ct);
        await reservations.LockAsync(ids, ct);
        var products = await db.Set<Product>().FromSql($"""
            SELECT * FROM catalog.products WHERE id = ANY({ids}) ORDER BY id FOR UPDATE
            """).ToListAsync(ct);
        if (products.Count != 2 || products.Any(p => p.IsArchived))
            return Error("Потрібні два активні товари. Оновіть список.");

        if (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM catalog.product_merges
            WHERE duplicate_id = ANY({ids}) OR primary_id = {duplicate}
            """).AnyAsync(ct))
            return Error("Цей товар уже бере участь в об’єднанні. Залиште основною картку, до якої раніше додавали дублікати.");

        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM accounting.warehouse_stock WHERE product_id = {duplicate} FOR UPDATE
            """, ct);
        if (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM catalog.product_stock
              WHERE product_id = {duplicate} AND (quantity <> 0 OR reserved_quantity <> 0)
            UNION ALL SELECT 1 FROM accounting.warehouse_stock WHERE product_id = {duplicate} AND quantity <> 0
            UNION ALL SELECT 1 FROM catalog.stock_reservations WHERE product_id = {duplicate} AND NOT released AND NOT consumed
            """).AnyAsync(ct))
            return Error("На дублікаті є залишок або активний резерв. Спочатку звірте всі склади й замовлення.");

        var source = products.Single(p => p.Id == duplicate);
        var target = products.Single(p => p.Id == primary);
        var now = time.GetUtcNow();
        source.IsArchived = true;
        source.IsVisible = false;
        source.UpdatedAt = target.UpdatedAt = now;
        var code = ProductIdentifiers.Resolve(source.Id, source.NavkoloId, source.SourceCode, source.Sku, null).Code;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO catalog.product_merges(duplicate_id, primary_id, old_code, old_sku)
            VALUES ({duplicate}, {primary}, {code}, {source.Sku})
            """, ct);
        audit.Record("catalog.product_merged", "Product", target.Sku,
            new { primary, duplicate, duplicateSku = source.Sku, duplicateCode = code });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await storefront.InvalidateAsync([.. ConsoleProductQueries.ProductTags, StorefrontTags.Catalog, StorefrontTags.Stock], ct);
        return TypedResults.NoContent();
    }
}
