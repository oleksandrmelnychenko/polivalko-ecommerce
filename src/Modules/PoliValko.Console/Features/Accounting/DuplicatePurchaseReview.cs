using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Console.Features.Accounting;

internal static class DuplicatePurchaseReview
{
    private sealed record Receipt(Guid Id, string Number);

    internal static async Task<(IResult? Conflict, Guid[] Reviewed)> Check(PoliValkoDbContext db, Guid id, PostInvoice confirmation, CancellationToken ct)
    {
        // The document row lock protects retries on one draft. This lock also serializes separate drafts
        // for one supplier's paper number. Read candidates in a new statement after acquiring the lock.
        await db.Database.ExecuteSqlAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended(jsonb_build_array(
                'accounting.incoming',native_org_id,native_partner_id,day,lower(btrim(number)))::text,0))
            FROM accounting.documents WHERE id={id} AND nullif(btrim(number),'') IS NOT NULL
            """, ct);
        var matched = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.documents t JOIN accounting.documents d
              ON d.id<>t.id AND d.native_org_id=t.native_org_id AND d.native_partner_id=t.native_partner_id
              AND (d.details->'supplierInvoice'->>'day')::date=t.day
              AND lower(d.details->'supplierInvoice'->>'number')=lower(btrim(t.number))
            WHERE t.id={id} AND coalesce(t.details->'request'->>'AwaitingSupplierInvoice','false')<>'true' AND d.status='posted'
            """).AnyAsync(ct);
        if (matched) return (Results.Problem(statusCode: 409,detail: "Цю накладну вже прив’язано до прийнятого товару."), []);
        var matches = await db.Database.SqlQuery<Receipt>($"""
            WITH draft AS (SELECT * FROM accounting.documents WHERE id={id} AND nullif(btrim(number),'') IS NOT NULL),
            candidates AS (
                SELECT d.id,d.number,d.details FROM draft t JOIN accounting.documents d
                  ON d.native_org_id=t.native_org_id AND d.native_partner_id=t.native_partner_id
                  AND d.day=t.day AND lower(btrim(d.number))=lower(btrim(t.number))
                  AND d.native_store_id=t.native_store_id AND d.total=t.total AND d.id<>t.id
                WHERE d.source_account='polivalko-native' AND d.entity_type='invoice' AND d.kind='in' AND d.status='posted'
            ), groups AS (
                SELECT d.id,p->'product'->>'id' AS product,(p->>'price')::numeric AS price,
                    sum((p->>'quantity')::numeric) AS quantity,sum((p->>'total')::numeric) AS line_total
                FROM (SELECT id,details FROM draft UNION ALL SELECT id,details FROM candidates) d
                CROSS JOIN LATERAL jsonb_array_elements(d.details->'products') p
                GROUP BY 1,2,3
            ), contents AS (
                SELECT id,jsonb_agg(jsonb_build_array(product,price,quantity,line_total) ORDER BY product,price) AS items
                FROM groups GROUP BY id
            )
            SELECT c.id,c.number FROM candidates c JOIN contents actual ON actual.id=c.id
            JOIN contents expected ON expected.id={id} AND actual.items=expected.items
            UNION
            SELECT d.id,d.number FROM draft t JOIN accounting.documents d ON d.native_org_id=t.native_org_id
                AND d.native_partner_id=t.native_partner_id AND d.native_store_id=t.native_store_id
                AND d.id<>t.id AND d.status='posted' AND d.kind='in'
            WHERE d.details->'request'->>'AwaitingSupplierInvoice'='true' AND NOT (d.details ? 'supplierInvoice')
              AND coalesce(t.details->'request'->>'AwaitingSupplierInvoice','false')<>'true'
              AND (SELECT jsonb_object_agg(product,qty) FROM (SELECT p->'product'->>'id' product,sum((p->>'quantity')::numeric) qty
                    FROM jsonb_array_elements(d.details->'products') p GROUP BY 1) x)
                = (SELECT jsonb_object_agg(product,qty) FROM (SELECT p->'product'->>'id' product,sum((p->>'quantity')::numeric) qty
                    FROM jsonb_array_elements(t.details->'products') p GROUP BY 1) x)
            ORDER BY 1
            """).ToListAsync(ct);
        if (matches.Count == 0) return (null, []);

        // A third receipt posted after review, or a different draft, needs a separate confirmation.
        var reviewed = string.Join(",", matches.Select(match => match.Id.ToString("N")));
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{id:N}:{confirmation.Revision}:{confirmation.LinkUnlinkedToShop}:{reviewed}")));
        if (string.Equals(confirmation.ReviewedDuplicateToken, token, StringComparison.Ordinal))
            return (null, matches.Select(match => match.Id).ToArray());

        return (Results.Problem(statusCode: StatusCodes.Status409Conflict,
            detail: "Перевірте попереднє приймання цих товарів. Якщо накладна стосується прийнятої партії, відкрийте її приймання та зареєструйте накладну там.",
            extensions: new Dictionary<string, object?>
            {
                ["code"] = "accounting.duplicate_purchase_receipt", ["duplicateToken"] = token,
                ["duplicateInvoices"] = matches
            }), []);
    }
}
