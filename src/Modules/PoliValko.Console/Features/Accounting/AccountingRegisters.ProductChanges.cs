using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record ProductChange(DateTimeOffset At, string Actor, string Action, string? Before, string? After,
    string? PreviousCompareAt, string? CompareAt);

public static partial class AccountingRegisters
{
    private sealed record DocumentActor(string EntityId, string? Author, string? CreatedBy);

    private static async Task<IResult> WithAuthors(List<ProductMovement> items, int total,
        PoliValkoDbContext db, HttpContext http, CancellationToken ct)
    {
        var ids = items.Select(i => i.DocumentId.ToString()).Distinct().ToArray();
        if (ids.Length == 0) return Results.Ok(new RegisterPage<ProductMovement>(items, total));
        // One indexed lookup per page. Later payments and other edits must not replace the posting author.
        var actors = await db.Database.SqlQuery<DocumentActor>($"""
            SELECT entity_id,
                (array_agg(actor ORDER BY at DESC, id DESC) FILTER (WHERE action IN
                  ('accounting.invoice_posted','accounting.invoice_unposted','accounting.stock_operation_posted',
                   'accounting.stock_operation_unposted','accounting.supplier_return_posted','accounting.supplier_return_unposted',
                   'accounting.dropship_incoming_posted','accounting.dropship_outgoing_posted',
                   'pos.return_completed','pos.sale_completed')))[1] AS author,
                (array_agg(actor ORDER BY at, id) FILTER (WHERE action IN
                  ('accounting.draft_created','accounting.stock_operation_created','accounting.supplier_return_created',
                   'accounting.crossdock_purchase_draft_created','pos.return_completed','pos.sale_completed')))[1] AS created_by
            FROM integration.audit_log
            WHERE entity_type = 'AccountingDocument' AND entity_id = ANY({ids})
            GROUP BY entity_id
            """).ToDictionaryAsync(x => x.EntityId, ct);
        var admin = await http.IsStaffAdminAsync(ct);
        var result = items.Select(item =>
        {
            actors.TryGetValue(item.DocumentId.ToString(), out var actor);
            var purchase = item.EntityType == "supplierReturn" ||
                (item.EntityType == "invoice" && item.Kind is "in" or "back_from_provider");
            return item with
            {
                Author = actor?.Author, CreatedBy = actor?.CreatedBy,
                Price = admin || purchase ? item.Price : null, Total = admin || purchase ? item.Total : null,
            };
        }).ToList();
        return Results.Ok(new RegisterPage<ProductMovement>(result, total));
    }

    private static async Task<IResult> ProductChanges(Guid id, PoliValkoDbContext db, CancellationToken ct,
        int page = 1, DateOnly? from = null, DateOnly? to = null)
    {
        if (InvalidPage(page, null) || from > to) return Invalid();
        const int size = 50;
        var ids = await db.Database.SqlQuery<string>($"""
            SELECT id::text AS "Value" FROM catalog.products WHERE id={id}
            UNION SELECT duplicate_id::text FROM catalog.product_merges WHERE primary_id={id}
            """).ToArrayAsync(ct);
        if (ids.Length == 0) return Results.NotFound();
        // Read only the matching item of a batch. Never return raw audit payloads or other products.
        var events = db.Database.SqlQuery<ProductChange>($"""
            SELECT a.at, a.actor, a.action,
                CASE WHEN jsonb_typeof(e.v->'before')='number' THEN e.v->>'before' END AS before,
                CASE WHEN jsonb_typeof(e.v->'after')='number' THEN e.v->>'after'
                     WHEN jsonb_typeof(e.v->'price')='number' THEN e.v->>'price' END AS after,
                e.v->>'previousCompareAt' AS previous_compare_at, coalesce(e.v->>'compareAt',e.v->>'oldPrice') AS compare_at
            FROM integration.audit_log a
            CROSS JOIN LATERAL jsonb_array_elements(
                CASE WHEN jsonb_typeof(a.details->'changes') = 'array' THEN a.details->'changes'
                     ELSE jsonb_build_array(a.details) END) e(v)
            WHERE a.entity_type='Product' AND a.action IN (
                'catalog.upstream_price_adjusted','catalog.upstream_stock_adjusted','catalog.price_imported',
                'catalog.price_discounted','catalog.price_restored','catalog.price_expired',
                'catalog.product_created','catalog.product_archived','catalog.product_restored','catalog.product_updated')
              AND coalesce(e.v->>'productId', e.v->>'id') = ANY({ids})
              AND ({from}::date IS NULL OR a.at >= ({from}::date::timestamp AT TIME ZONE 'Europe/Kyiv'))
              AND ({to}::date IS NULL OR a.at < (({to}::date + 1)::timestamp AT TIME ZONE 'Europe/Kyiv'))
            """);
        var total = await events.CountAsync(ct);
        var rows = await events.OrderByDescending(e => e.At).ThenBy(e => e.Action)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(new RegisterPage<ProductChange>(rows, total));
    }
}
