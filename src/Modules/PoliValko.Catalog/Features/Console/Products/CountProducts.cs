using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class CountProducts
{
    public static async Task<Ok<ConsoleProductCountsDto>> HandleAsync(PoliValkoDbContext db, TimeProvider time, CancellationToken ct)
    {
        var products = db.Set<Product>().AsNoTracking().Where(p => !p.IsArchived);
        var all = await products.CountAsync(ct);
        var notEdited = await products.CountAsync(p => p.EditedAt == null, ct);
        return TypedResults.Ok(new ConsoleProductCountsDto(
            all,
            await ConsoleProductFilter.CountNeedsFillingAsync(db, ct),
            await products.CreatedSince(time.GetUtcNow(), ProductFillFilters.RecentDays).CountAsync(ct),
            await products.HiddenWithStock().CountAsync(ct),
            await products.CountAsync(p => p.Stock.Quantity - p.Stock.ReservedQuantity <= 0, ct),
            notEdited,
            all - notEdited));
    }
}
