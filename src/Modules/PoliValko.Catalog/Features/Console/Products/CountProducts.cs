using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class CountProducts
{
    private sealed record ProductCountsRow(
        int AllCount,
        int NeedsFilling,
        int Recent,
        int HiddenWithStock,
        int OutOfStock,
        int NotEdited);

    public static async Task<Ok<ConsoleProductCountsDto>> HandleAsync(PoliValkoDbContext db, TimeProvider time, CancellationToken ct)
    {
        var recentSince = time.GetUtcNow().AddDays(-ProductFillFilters.RecentDays);
        var row = await db.Database.SqlQuery<ProductCountsRow>($"""
            SELECT count(*)::int AS all_count,
                   coalesce(sum(CASE WHEN
                       NOT EXISTS (SELECT 1 FROM catalog.product_images i WHERE i.product_id = p.id)
                       OR NOT EXISTS (SELECT 1 FROM catalog.product_attributes a WHERE a.product_id = p.id)
                       OR p.description_html IS NULL
                       OR p.description_html = ''
                       OR length(btrim(regexp_replace(regexp_replace(p.description_html, '<[^>]+>', ' ', 'g'), '(&nbsp;|\s)+', ' ', 'g'))) = 0
                   THEN 1 ELSE 0 END), 0)::int AS needs_filling,
                   count(*) FILTER (WHERE p.created_at >= {recentSince})::int AS recent,
                   count(*) FILTER (WHERE NOT p.is_visible AND (s.quantity - s.reserved_quantity) > 0)::int AS hidden_with_stock,
                   count(*) FILTER (WHERE (s.quantity - s.reserved_quantity) <= 0)::int AS out_of_stock,
                   count(*) FILTER (WHERE p.edited_at IS NULL)::int AS not_edited
            FROM catalog.products p
            JOIN catalog.product_stock s ON s.product_id = p.id
            WHERE NOT p.is_archived
            """).SingleAsync(ct);

        return TypedResults.Ok(new ConsoleProductCountsDto(
            row.AllCount,
            row.NeedsFilling,
            row.Recent,
            row.HiddenWithStock,
            row.OutOfStock,
            row.NotEdited,
            row.AllCount - row.NotEdited));
    }
}
