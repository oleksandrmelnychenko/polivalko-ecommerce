using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class SetProductEdited
{
    public static void MarkEdited(Product product, ClaimsPrincipal? user, DateTimeOffset now)
    {
        product.EditedAt = now;
        var actor = user?.Identity?.IsAuthenticated == true ? user.StaffName().Trim() : null;
        product.EditedBy = string.IsNullOrWhiteSpace(actor)
            ? null
            : actor.Length > 200
                ? actor[..200]
                : actor;
    }

    public static async Task<Results<Ok<ConsoleProductDto>, ValidationProblem, ProblemHttpResult>> SetSingleAsync(
        Guid id,
        SetProductEditedRequest request,
        ClaimsPrincipal user,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.products WHERE id = {id} FOR UPDATE", ct);
        var product = await ConsoleProductQueries.LoadProductAsync(db, id, tracking: true, ct);
        if (product is null)
        {
            return ConsoleProductQueries.ProductNotFound();
        }

        if (product.IsArchived)
        {
            return TypedResults.Problem(statusCode: 409, detail: "Спершу відновіть товар з архіву.");
        }

        var now = time.GetUtcNow();
        if (request.Edited)
        {
            MarkEdited(product, user, now);
            audit.Record("catalog.product_edited_marked", "Product", product.Sku);
        }
        else if (product.EditedAt is not null || product.EditedBy is not null)
        {
            product.EditedAt = null;
            product.EditedBy = null;
            audit.Record("catalog.product_edited_cleared", "Product", product.Sku);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return TypedResults.Ok(await ConsoleProductQueries.ToDtoAsync(db, product, time.GetUtcNow(), ct));
    }

    public static async Task<Results<Ok<SetProductsEditedResult>, ValidationProblem>> SetBulkAsync(
        SetProductsEditedRequest request,
        ClaimsPrincipal user,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var ids = (request.ProductIds ?? []).Distinct().ToList();
        if (ids.Count is 0 or > 200)
        {
            errors["productIds"] = ["Оберіть від 1 до 200 товарів."];
        }

        if (request.Edited is null)
        {
            errors["edited"] = ["Вкажіть, позначити чи зняти позначку редагування."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var edited = request.Edited!.Value;
        var products = await db.Set<Product>().Where(p => !p.IsArchived && ids.Contains(p.Id)).ToListAsync(ct);
        if (products.Count != ids.Count)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["productIds"] = ["Частину товарів не знайдено."] });
        }

        var changed = products.Where(p => (p.EditedAt != null) != edited).ToList();
        if (changed.Count == 0)
        {
            return TypedResults.Ok(new SetProductsEditedResult(0));
        }

        var now = time.GetUtcNow();
        foreach (var product in changed)
        {
            if (edited)
            {
                MarkEdited(product, user, now);
            }
            else
            {
                product.EditedAt = null;
                product.EditedBy = null;
            }
        }

        audit.Record("catalog.products_edited_bulk_changed", "Product", null, new { edited, skus = changed.Select(p => p.Sku).ToList() });
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok(new SetProductsEditedResult(changed.Count));
    }
}
