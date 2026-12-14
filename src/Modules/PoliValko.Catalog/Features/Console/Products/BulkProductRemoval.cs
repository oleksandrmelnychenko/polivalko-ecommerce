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

public sealed record RemoveProductsRequest(Guid[]? ProductIds);
public sealed record RemovalConflict(Guid Id, string Sku, string Reason);
public sealed record RemoveProductsResult(int Updated, List<RemovalConflict> Skipped);

internal static class BulkProductRemoval
{
    public static Task<Results<Ok<RemoveProductsResult>, ValidationProblem>> ArchiveAsync(
        RemoveProductsRequest input, PoliValkoDbContext db, ICatalogReservations reservations,
        IAuditLog audit, IStorefrontCache storefront, TimeProvider time, CancellationToken ct) =>
        ApplyAsync(input, false, db, reservations, audit, storefront, time, ct);

    public static Task<Results<Ok<RemoveProductsResult>, ValidationProblem>> DeleteAsync(
        RemoveProductsRequest input, PoliValkoDbContext db, ICatalogReservations reservations,
        IAuditLog audit, IStorefrontCache storefront, TimeProvider time, CancellationToken ct) =>
        ApplyAsync(input, true, db, reservations, audit, storefront, time, ct);

    private static async Task<Results<Ok<RemoveProductsResult>, ValidationProblem>> ApplyAsync(
        RemoveProductsRequest input, bool permanent, PoliValkoDbContext db, ICatalogReservations reservations,
        IAuditLog audit, IStorefrontCache storefront, TimeProvider time, CancellationToken ct)
    {
        var ids = (input.ProductIds ?? []).Distinct().ToArray();
        if (ids.Length is 0 or > 200 || ids.Contains(Guid.Empty))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["productIds"] = ["Оберіть від 1 до 200 товарів."] });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ProductImportExclusions.LockAsync(db, ct);
        await reservations.LockAsync(ids, ct);
        var products = await db.Set<Product>().FromSql($"""
            SELECT * FROM catalog.products WHERE id = ANY({ids}) ORDER BY id FOR UPDATE
            """).ToListAsync(ct);
        if (products.Count != ids.Length)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["productIds"] = ["Список товарів змінився. Оновіть сторінку."] });

        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM accounting.warehouse_stock WHERE product_id = ANY({ids}) ORDER BY product_id FOR UPDATE
            """, ct);
        var busy = (await db.Database.SqlQuery<Guid>($"""
            SELECT product_id AS "Value" FROM catalog.product_stock
              WHERE product_id = ANY({ids}) AND (reserved_quantity > 0 OR ({permanent} AND quantity <> 0))
            UNION SELECT product_id FROM accounting.warehouse_stock
              WHERE product_id = ANY({ids}) AND quantity <> 0
            UNION SELECT product_id FROM catalog.stock_reservations
              WHERE product_id = ANY({ids}) AND ({permanent} OR (NOT released AND NOT consumed AND shortage_quantity > 0))
            """).ToListAsync(ct)).ToHashSet();
        HashSet<Guid> linked = permanent ? await LinkedAsync(db, ids, ct) : [];
        var skipped = new List<RemovalConflict>();
        var changed = new List<Guid>();
        var now = time.GetUtcNow();
        foreach (var product in products)
        {
            var id = product.Id;
            var reason = busy.Contains(id) ? "Є залишки або резерви."
                : linked.Contains(id) ? "Є замовлення, документи або інші зв’язки."
                : !permanent && product.IsArchived ? "Уже в архіві." : null;
            if (reason != null)
            {
                skipped.Add(new(id, product.Sku, reason));
                continue;
            }
            if (!permanent)
            {
                product.IsArchived = true;
                product.IsVisible = false;
                product.UpdatedAt = now;
            }
            changed.Add(id);
            audit.Record(permanent ? "catalog.product_deleted" : "catalog.product_archived", "Product", product.Sku, new { id });
        }
        if (permanent && changed.Count > 0)
        {
            var targets = changed.ToArray();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO catalog.deleted_products(navkolo_id, sku)
                SELECT navkolo_id, sku FROM catalog.products WHERE id = ANY({targets})
                ON CONFLICT (navkolo_id) DO NOTHING
                """, ct);
            // Remove empty links in FK order. Sales, documents and movements are never deleted.
            await db.Database.ExecuteSqlAsync($"DELETE FROM catalog.product_stock WHERE product_id = ANY({targets})", ct);
            await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.warehouse_stock WHERE product_id = ANY({targets}) AND quantity = 0", ct);
            await db.Database.ExecuteSqlAsync($"DELETE FROM catalog.products WHERE id = ANY({targets})", ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (changed.Count > 0)
            await storefront.InvalidateAsync([.. ConsoleProductQueries.ProductTags, StorefrontTags.Catalog, StorefrontTags.Stock], ct);
        return TypedResults.Ok(new RemoveProductsResult(changed.Count, skipped));
    }

    private static async Task<HashSet<Guid>> LinkedAsync(PoliValkoDbContext db, Guid[] ids, CancellationToken ct) =>
        (await db.Database.SqlQuery<Guid>($"""
            WITH selected AS (SELECT id, navkolo_id, sku FROM catalog.products WHERE id = ANY({ids}))
            SELECT product_id AS "Value" FROM ordering.order_items WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.sales_ledger_lines WHERE product_id = ANY({ids})
            UNION SELECT fallback_product_id FROM accounting.sales_ledger_lines WHERE fallback_product_id = ANY({ids})
            UNION SELECT s.id FROM selected s JOIN accounting.sales_ledger_lines l ON lower(l.product_code) = lower(substring(s.navkolo_id from 14))
              WHERE s.navkolo_id LIKE 'dntrade-code:%' AND l.product_id IS NULL
            UNION SELECT product_id FROM accounting.stock_movements WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.stock_openings WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.inventory_product_links WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.inventory_confirmations WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.payment_bill_lines WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.order_returns WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.order_shipments WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.product_cost_entries WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.product_last_costs WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.recommendation_offers WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM accounting.supplier_offers WHERE product_id = ANY({ids})
            UNION SELECT product_id FROM price_benchmarks.product_competitor_links WHERE product_id = ANY({ids})
            UNION SELECT catalog_product_id FROM accounting.purchase_lines WHERE catalog_product_id = ANY({ids})
            UNION SELECT catalog_product_id FROM accounting.product_document_lines WHERE catalog_product_id = ANY({ids})
            UNION SELECT s.id FROM selected s JOIN accounting.product_document_lines l ON l.product_ref = lower(s.navkolo_id)
            UNION SELECT s.id FROM selected s JOIN accounting.product_document_lines l ON l.product_ref = s.id::text
            UNION SELECT s.id FROM selected s JOIN accounting.product_document_lines l ON l.product_code = s.sku
            UNION SELECT s.id FROM selected s JOIN accounting.product_document_lines l ON 'dntrade-code:' || l.product_code = s.navkolo_id
            UNION SELECT s.id FROM selected s JOIN catalog.home_collections c ON s.id = ANY(c.product_ids)
            UNION SELECT s.id FROM selected s JOIN ordering.carts c ON c.items_json @> jsonb_build_array(jsonb_build_object('ProductId',s.id))
            """).ToListAsync(ct)).ToHashSet();
}
