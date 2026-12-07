using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Storefront;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class SetProductAvailabilityMode
{
    public const int MaxProducts = 200;

    public static async Task<Results<Ok<ConsoleProductDto>, ValidationProblem, ProblemHttpResult>> SetSingleAsync(
        Guid id,
        SetProductAvailabilityModeRequest request,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        IOutbox outbox,
        IAuditLog audit,
        IStorefrontCache storefront,
        TimeProvider time,
        CancellationToken ct)
    {
        var mode = request.AvailabilityMode?.Trim().ToLowerInvariant();
        if (!ProductAvailabilityModes.IsValid(mode))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["availabilityMode"] = [$"Допустимі режими: {string.Join(", ", ProductAvailabilityModes.All)}."],
            });
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await reservations.LockAsync([id], ct);
        var product = await ConsoleProductQueries.LoadProductAsync(db, id, tracking: true, ct);
        if (product is null)
        {
            return ConsoleProductQueries.ProductNotFound();
        }

        var now = time.GetUtcNow();
        var changed = product.Stock.AvailabilityMode != mode;
        if (changed)
        {
            var previous = product.Stock.AvailabilityMode;
            product.Stock.AvailabilityMode = mode!;
            product.Stock.UpdatedAt = now;
            product.UpdatedAt = now;
            outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });
            audit.Record("catalog.product_availability_mode_changed", "Product", product.Sku, new
            {
                id,
                before = previous,
                after = mode,
            });
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        if (changed)
        {
            await storefront.InvalidateAsync([StorefrontTags.Catalog, .. ConsoleProductQueries.ProductTags], ct);
        }

        return TypedResults.Ok(await ConsoleProductQueries.ToDtoAsync(db, product, now, ct));
    }

    public static async Task<Results<Ok<SetProductsAvailabilityModeResult>, ValidationProblem>> SetBulkAsync(
        SetProductsAvailabilityModeRequest request,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        IOutbox outbox,
        IAuditLog audit,
        IStorefrontCache storefront,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var ids = (request.ProductIds ?? []).Distinct().OrderBy(x => x).ToList();
        if (ids.Count is 0 or > MaxProducts)
        {
            errors["productIds"] = [$"Оберіть від 1 до {MaxProducts} товарів."];
        }

        var mode = request.AvailabilityMode?.Trim().ToLowerInvariant();
        if (!ProductAvailabilityModes.IsValid(mode))
        {
            errors["availabilityMode"] = [$"Допустимі режими: {string.Join(", ", ProductAvailabilityModes.All)}."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await reservations.LockAsync(ids, ct);
        var products = await db.Set<Product>().Include(p => p.Stock).Where(p => !p.IsArchived && ids.Contains(p.Id)).ToListAsync(ct);
        if (products.Count != ids.Count)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["productIds"] = ["Частину товарів не знайдено."] });
        }

        var now = time.GetUtcNow();
        var updatedSkus = new List<string>();
        foreach (var product in products)
        {
            if (product.Stock.AvailabilityMode == mode) continue;
            product.Stock.AvailabilityMode = mode!;
            product.Stock.UpdatedAt = now;
            product.UpdatedAt = now;
            updatedSkus.Add(product.Sku);
        }

        if (updatedSkus.Count > 0)
        {
            outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });
            audit.Record("catalog.products_availability_mode_bulk_changed", "Product", null, new
            {
                availabilityMode = mode,
                skus = updatedSkus,
            });
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        if (updatedSkus.Count > 0)
        {
            await storefront.InvalidateAsync([StorefrontTags.Catalog, .. ConsoleProductQueries.ProductTags], ct);
        }

        return TypedResults.Ok(new SetProductsAvailabilityModeResult(updatedSkus.Count));
    }
}
