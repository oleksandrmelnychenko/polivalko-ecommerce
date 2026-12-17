using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Analytics;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Accounting;

public sealed record SupplierLinkInput(DateOnly From, DateOnly To, DateOnly Day, Guid PartnerId,
    string Document, string[] Keys);
public sealed record SupplierLinkOption(Guid Id, string Title);
public sealed record SupplierLinkItem(string Key, string Code, string Name, decimal Net);
public sealed record SupplierLinkHistory(Guid Id, string Code, string Name, string Partner, DateOnly Day,
    string Document, DateTimeOffset? RevokedAt);
public sealed record SupplierLinkList(List<SupplierLinkItem> Products, List<SupplierLinkOption> Partners,
    List<SupplierLinkHistory> History);

internal static class SupplierLinks
{
    internal static void Map(RouteGroupBuilder accounting)
    {
        var group = accounting.MapGroup("/supplier-links")
            .RequireAuthorization(PermissionRequirement.PolicyName([PermissionKeys.AccountingEdit]),
                PermissionRequirement.PolicyName([PermissionKeys.ProductAnalyticsView]));
        group.MapGet("", List).WithName("ConsoleListSupplierLinks").Produces<SupplierLinkList>();
        group.MapPost("", Create).WithName("ConsoleCreateSupplierLinks").Produces<int>();
        group.MapDelete("/{id:guid}", Revoke).WithName("ConsoleRevokeSupplierLink").Produces<Guid>();
    }

    private static IQueryable<SupplierLinkOption> Partners(PoliValkoDbContext db) =>
        db.Database.SqlQuery<SupplierLinkOption>($"""
            SELECT p.id, p.title FROM accounting.partners p
            WHERE p.archived_at IS NULL AND p.merged_into IS NULL AND btrim(p.title)<>''
              AND (p.details->'category'->>'title'='Постачальники' OR EXISTS (
                SELECT 1 FROM accounting.purchase_lines pl WHERE pl.partner_id=p.id
                  AND pl.kind='in' AND pl.cost_eligible))
            """);

    private sealed record Candidate(Guid? ProductId, string? ExternalRef, string Code, string Name, decimal Net)
    {
        public string Key => ProductId is Guid id ? id.ToString() : "dntrade:" + ExternalRef;
    }

    private static async Task<List<Candidate>> Missing(DateOnly from, DateOnly to, PoliValkoDbContext db,
        BusinessAnalyticsClient analytics, CancellationToken ct)
    {
        var scope = await analytics.SupplierScopeAsync(Reports.GetSalesReport.UnassignedSupplier, to, ct);
        var ids = scope.Ids.ToArray();
        // Historical products have no catalog row. Keep their immutable source ID, never match by name or SKU.
        var rows = await db.Database.SqlQuery<Candidate>($"""
            WITH sales AS (
                SELECT l.catalog_product_id AS product_id,
                    CASE WHEN l.catalog_product_id IS NULL AND d.source_account='valko-dntrade'
                         THEN lower(d.details->'products'->(l.position-1)->'product'->>'id') END AS external_ref,
                    l.product_code, l.product_name, l.day,
                    CASE WHEN l.doc_kind='return' THEN -abs(l.line_total) ELSE abs(l.line_total) END AS net
                FROM accounting.sales_lines_view l JOIN accounting.documents d ON d.id=l.document_id
                WHERE l.counts_in_revenue AND l.is_uah AND l.day BETWEEN {from} AND {to}
                  AND (l.catalog_product_id=ANY({ids}) OR l.catalog_product_id IS NULL)
            )
            SELECT product_id, external_ref,
                   coalesce((array_agg(product_code ORDER BY day DESC))[1],'') AS code,
                   coalesce((array_agg(product_name ORDER BY day DESC))[1],'') AS name,
                   sum(net) AS net
            FROM sales GROUP BY product_id,external_ref ORDER BY sum(net) DESC, code
            """).ToListAsync(ct);
        return rows.Where(r => r.ProductId.HasValue || (r.Code.Length > 0 && Guid.TryParse(r.ExternalRef, out _)
            && scope.IncludesArchive(r.ExternalRef))).ToList();
    }

    private static bool ValidPeriod(DateOnly from, DateOnly to) => from.Year >= 1900 && from <= to;
    internal static bool Valid(SupplierLinkInput input, DateOnly today) =>
        ValidPeriod(input.From, input.To) && input.Day.Year >= 1900 && input.Day <= today && input.Day <= input.To
        && input.PartnerId != Guid.Empty && !string.IsNullOrWhiteSpace(input.Document)
        && input.Document.Trim().Length <= 200 && !input.Document.Any(char.IsControl)
        && input.Keys is { Length: > 0 and <= 100 } && input.Keys.All(k => !string.IsNullOrWhiteSpace(k))
        && input.Keys.Distinct(StringComparer.Ordinal).Count() == input.Keys.Length;

    private static async Task<IResult> List(DateOnly from, DateOnly to, PoliValkoDbContext db,
        BusinessAnalyticsClient analytics, CancellationToken ct)
    {
        if (!ValidPeriod(from, to)) return Results.Problem(statusCode: 400, detail: "Перевірте період.");
        var products = await Missing(from, to, db, analytics, ct);
        var partners = await Partners(db).OrderBy(p => p.Title).ThenBy(p => p.Id).ToListAsync(ct);
        var history = await db.Database.SqlQuery<SupplierLinkHistory>($"""
            SELECT l.id,l.product_code AS code,l.product_name AS name,coalesce(m.title,p.title) AS partner,
                   l.effective_day AS day,l.document_reference AS document,l.revoked_at
            FROM accounting.product_supplier_links l
            JOIN accounting.partners p ON p.id=l.partner_id
            LEFT JOIN accounting.partners m ON m.id=p.merged_into
            ORDER BY l.created_at DESC,l.product_code,l.id
            """).ToListAsync(ct);
        return Results.Ok(new SupplierLinkList(products.Select(p =>
            new SupplierLinkItem(p.Key, p.Code, p.Name, p.Net)).ToList(), partners, history));
    }

    private static IResult Conflict() => Results.Problem(statusCode: 409,
        detail: "Список змінився або прив’язка вже існує. Оновіть список та перевірте товари.");

    private static async Task<IResult> Create(SupplierLinkInput input, PoliValkoDbContext db,
        BusinessAnalyticsClient analytics, TimeProvider time, IAuditLog audit, CancellationToken ct)
    {
        if (!Valid(input, KyivTime.Today(time)))
            return Results.Problem(statusCode: 400, detail: "Перевірте товари, постачальника, дату та документ.");
        var selected = (await Missing(input.From, input.To, db, analytics, ct))
            .Where(p => input.Keys.Contains(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        if (selected.Count != input.Keys.Length) return Conflict();
        var document = input.Document.Trim();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Partners(db).AnyAsync(p => p.Id == input.PartnerId, ct))
            return Results.Problem(statusCode: 400, detail: "Виберіть чинного постачальника.");
        foreach (var product in selected)
        {
            var id = Guid.CreateVersion7();
            Guid? external = product.ExternalRef is null ? null : Guid.Parse(product.ExternalRef);
            var added = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.product_supplier_links
                    (id, product_id, dntrade_ref, product_code, product_name, partner_id, effective_day, document_reference)
                VALUES ({id}, {product.ProductId}, {external}, {product.Code}, {product.Name},
                        {input.PartnerId}, {input.Day}, {document})
                ON CONFLICT DO NOTHING
                """, ct);
            if (added != 1) return Conflict();
            audit.Record("accounting.supplier_link_created", "SupplierLink", id.ToString(),
                new { product.Key, product.Code, input.PartnerId, input.Day, Document = document });
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(selected.Count);
    }

    private static async Task<IResult> Revoke(Guid id, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.product_supplier_links SET revoked_at=now() WHERE id={id} AND revoked_at IS NULL
            """, ct);
        if (changed != 1) return Conflict();
        audit.Record("accounting.supplier_link_revoked", "SupplierLink", id.ToString(), new { id });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }
}
