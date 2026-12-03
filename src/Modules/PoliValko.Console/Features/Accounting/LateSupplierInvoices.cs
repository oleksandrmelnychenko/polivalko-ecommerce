using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record IdentifyStockPurchase(Guid PartnerId, string Revision);
public sealed record SupplierPaper(string Number, DateOnly Day, string Revision, List<NewLine>? Lines);
internal sealed record PurchaseDocumentStamp(string Revision, bool Provisional, string? Number, DateOnly? Day);

internal static class LateSupplierInvoices
{
    private sealed record StockReceipt(string Kind, string Status, string Number, DateOnly Day, Guid Org, Guid Store,
        string Revision, Guid? Partner, string? OriginalStockRevision);
    private sealed record Purchase(string Status, Guid Org, Guid Partner, string Request, string Revision, string? Paper);
    private static IResult Conflict(string message) => Results.Problem(detail: message, statusCode: 409);

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/stock-operations/{id:guid}/identify-purchase", Identify).WithName("ConsoleIdentifyStockPurchase")
            .RequirePermission(PermissionKeys.AccountingPost).Produces<Guid>();
        group.MapPost("/documents/{id:guid}/supplier-invoice", Confirm).WithName("ConsoleConfirmSupplierInvoice")
            .RequirePermission(PermissionKeys.AccountingPost).Produces<Guid>();
    }

    // Keep the original document ID and warehouse movements when a posted stock receipt is identified as a purchase.
    private static async Task<IResult> Identify(Guid id, IdentifyStockPurchase input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var partner = (await db.Database.SqlQuery<RegisterReference>($"""
            SELECT source_id AS id,title FROM accounting.partners WHERE id={input.PartnerId} AND merged_into IS NULL FOR SHARE
            """).ToListAsync(ct)).SingleOrDefault();
        if (partner is null) return Conflict("Оберіть чинного постачальника.");
        var doc = (await db.Database.SqlQuery<StockReceipt>($"""
            SELECT kind,status,number,day,native_org_id AS org,native_store_id AS store,native_partner_id AS partner,
                md5(details::text) AS revision,details->>'originalStockRevision' AS original_stock_revision
            FROM accounting.documents WHERE id={id} AND source_account='polivalko-native'
                AND ((entity_type='stockOperation' AND kind='income') OR details ? 'originalStockRevision') FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();
        if (doc is null) return Results.NotFound();
        if (doc.Status != "posted") return Conflict("Спочатку проведіть приймання товару.");
        if (doc.OriginalStockRevision != null)
            return doc.Partner == input.PartnerId && doc.OriginalStockRevision == input.Revision ? Results.Ok(id) : Conflict("Постачальника вже вказано.");
        if (doc.Revision != input.Revision) return Conflict("Оновіть картку оприбуткування.");
        var lines = await db.Database.SqlQuery<NewLine>($"""
            SELECT product_ref::uuid AS product_id,quantity::numeric AS quantity,price::numeric AS price
            FROM accounting.document_lines WHERE document_id={id} ORDER BY position
            """).ToListAsync(ct);
        var request = JsonSerializer.Serialize(new NewDraft(id,input.PartnerId,"in",doc.Number,doc.Day,doc.Org.ToString(),doc.Store.ToString(),lines,true));
        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.documents SET entity_type='invoice',kind='in',native_partner_id={input.PartnerId},
                partner_ref={partner.Id},partner_title={partner.Title},details=details || jsonb_build_object(
                    'originalStockRequest',details->'request','originalStockRevision',{doc.Revision},'request',{request}::jsonb)
            WHERE id={id}
            """, ct);
        audit.Record("accounting.stock_purchase_identified","AccountingDocument",id.ToString(),new { input.PartnerId,doc.Number });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static async Task<IResult> Confirm(Guid id, SupplierPaper input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var number = input.Number?.Trim();
        if (string.IsNullOrEmpty(number) || number.Length > 80 || input.Day == default ||
            input.Lines is not { Count: > 0 and <= 250 } lines || lines.Any(l => l is null || l.Price is < 0 or > 100000000 || decimal.Round(l.Price,2) != l.Price))
            return Results.BadRequest(new { title = "Перевірте номер, дату та ціни накладної." });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var receipt = (await db.Database.SqlQuery<Purchase>($"""
            SELECT status,native_org_id AS org,native_partner_id AS partner,(details->'request')::text AS request,
                md5((details->'request')::text) AS revision,(details->'supplierInvoice')::text AS paper
            FROM accounting.documents WHERE id={id} AND source_account='polivalko-native' AND entity_type='invoice'
                AND kind='in' AND details->'request'->>'AwaitingSupplierInvoice'='true' FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();
        if (receipt is null) return Results.NotFound();
        if (receipt.Status != "posted" || receipt.Revision != input.Revision) return Conflict("Перевірте стан і версію приймання.");
        var original = JsonSerializer.Deserialize<NewDraft>(receipt.Request)!.Lines!;
        if (lines.Count != original.Count || !lines.Select(l => (l.ProductId,l.Quantity)).SequenceEqual(original.Select(l => (l.ProductId,l.Quantity))))
            return Conflict("Кількість і товари в накладній мають відповідати фактичному прийманню.");
        var paper = JsonSerializer.Serialize(new { number,day=input.Day,prices=lines.Select(l => l.Price) });
        if (receipt.Paper != null)
        {
            var same = await db.Database.SqlQuery<bool>($"SELECT {receipt.Paper}::jsonb={paper}::jsonb AS \"Value\"").SingleAsync(ct);
            return same ? Results.Ok(id) : Conflict("До цього приймання вже прив’язано іншу накладну або ціни.");
        }
        await db.Database.ExecuteSqlAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended(jsonb_build_array('accounting.incoming',
                {receipt.Org},{receipt.Partner},{input.Day},lower(btrim({number})))::text,0))
            """,ct);
        if (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.documents WHERE id<>{id} AND native_org_id={receipt.Org} AND native_partner_id={receipt.Partner}
                AND kind='in' AND entity_type='invoice' AND status='posted' AND (
                  ((details->'supplierInvoice'->>'day')::date={input.Day} AND lower(details->'supplierInvoice'->>'number')=lower({number}))
                  OR (coalesce(details->'request'->>'AwaitingSupplierInvoice','false')<>'true' AND day={input.Day} AND lower(btrim(number))=lower({number})))
            """).AnyAsync(ct)) return Conflict("Цю накладну постачальника вже проведено.");
        var total = lines.Sum(l => decimal.Round(l.Price*l.Quantity,2,MidpointRounding.AwayFromZero));
        var settled = await db.Database.SqlQuery<decimal>($"SELECT paid AS \"Value\" FROM accounting.invoice_operations WHERE id={id}").SingleAsync(ct);
        if (total < settled) return Conflict("Сума накладної менша за проведені оплати й заліки. Перевірте розрахунки з постачальником.");
        if (!lines.Select(l => l.Price).SequenceEqual(original.Select(l => l.Price)) &&
            await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.supplier_returns r JOIN accounting.documents d ON d.id=r.document_id
                WHERE r.receipt_id={id} AND d.status='posted'
                """).AnyAsync(ct)) return Conflict("За прийманням є проведене повернення постачальнику. Спершу узгодьте його вартість.");
        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.documents d SET total={total},details=details || jsonb_build_object('supplierInvoice',{paper}::jsonb,
                'estimatedTotal',d.total,'products',(SELECT jsonb_agg(p || jsonb_build_object('price',v.price,'total',
                    round((p->>'quantity')::numeric*v.price,2)) ORDER BY n)
                    FROM jsonb_array_elements(d.details->'products') WITH ORDINALITY AS items(p,n)
                    JOIN unnest({lines.Select(l=>l.Price).ToArray()}) WITH ORDINALITY AS v(price,pos) ON v.pos=n))
            WHERE id={id}
            """,ct);
        audit.Record("accounting.supplier_invoice_matched","AccountingDocument",id.ToString(),new { number,input.Day,total });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }
}
