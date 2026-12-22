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
        // Read names only, never the raw document. Payment operators and import jobs are not authors.
        var documentIds = items.Select(i => i.DocumentId).Distinct().ToArray();
        var actors = await db.Database.SqlQuery<DocumentActor>($$"""
            WITH events AS (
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
            WHERE entity_type = 'AccountingDocument' AND entity_id = ANY({{ids}})
            GROUP BY entity_id
            )
            SELECT d.id::text AS entity_id,
                coalesce(nullif(btrim(e.author), ''), nullif(btrim(jsonb_extract_path_text(d.details, 'author', 'name')), ''),
                    nullif(btrim(jsonb_extract_path_text(d.details, 'user', 'name')), ''),
                    CASE WHEN d.entity_type = 'receipt' THEN nullif(btrim(jsonb_extract_path_text(d.details, 'cashier', 'name')), '') END,
                    CASE WHEN jsonb_typeof(d.details->'author') = 'string' THEN nullif(btrim(d.details->>'author'), '') END
                ) AS author,
                coalesce(nullif(btrim(e.created_by), ''), nullif(btrim(jsonb_extract_path_text(d.details, 'created_by', 'name')), ''),
                    nullif(btrim(jsonb_extract_path_text(d.details, 'createdBy', 'name')), ''), sr.created_by) AS created_by
            FROM accounting.documents d
            LEFT JOIN events e ON e.entity_id = d.id::text
            LEFT JOIN accounting.supplier_returns sr ON sr.document_id = d.id
            WHERE d.id = ANY({{documentIds}})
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

    // A DNTrade reference can look like a native UUID. Resolve it within its source account.
    private static async Task<Guid?> ResolveHistoryProductAsync(PoliValkoDbContext db, string account, string productRef, CancellationToken ct)
    {
        if (account == "polivalko-native" && Guid.TryParse(productRef, out var id))
            return await db.Database.SqlQuery<Guid?>($"""
                SELECT id AS "Value" FROM catalog.products WHERE id = {id}
                """).FirstOrDefaultAsync(ct);

        var matches = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT coalesce(m.primary_id, l.catalog_product_id) AS "Value"
            FROM accounting.product_document_lines l
            LEFT JOIN catalog.product_merges m ON m.duplicate_id = l.catalog_product_id
            WHERE l.source_account = {account} AND l.product_ref = lower({productRef})
              AND l.catalog_product_id IS NOT NULL
            LIMIT 2
            """).ToListAsync(ct);
        // Never assign another item's price history to an ambiguous archive reference.
        return matches.Count == 1 ? matches[0] : null;
    }

    private static async Task<IResult> ProductChangesByReference(string account, string productRef, PoliValkoDbContext db,
        CancellationToken ct, int page = 1, DateOnly? from = null, DateOnly? to = null)
    {
        if (InvalidPage(page, null) || from > to || string.IsNullOrWhiteSpace(account) || account.Length > 64 ||
            string.IsNullOrWhiteSpace(productRef) || productRef.Length > 200) return Invalid();
        var id = await ResolveHistoryProductAsync(db, account.Trim(), productRef.Trim(), ct);
        if (id is null) return Results.Ok(new RegisterPage<ProductChange>([], 0));
        return await ProductChanges(id.Value, db, ct, page, from, to);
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
              AND lower(coalesce(e.v->>'productId', e.v->>'id')) = ANY({ids})
              AND ({from}::date IS NULL OR a.at >= ({from}::date::timestamp AT TIME ZONE 'Europe/Kyiv'))
              AND ({to}::date IS NULL OR a.at < (({to}::date + 1)::timestamp AT TIME ZONE 'Europe/Kyiv'))
            """);
        var total = await events.CountAsync(ct);
        var rows = await events.OrderByDescending(e => e.At).ThenBy(e => e.Action)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(new RegisterPage<ProductChange>(rows, total));
    }
}
