using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Console.Features.Accounting;

internal static class SupplierReturnSettlements
{
    // The caller owns the posting transaction and locks both documents in UUID order.
    // The return and receipt keep separate balances. Only their outstanding amounts may be offset.
    internal static async Task<decimal> ApplyAsync(PoliValkoDbContext db, Guid returnId, Guid receiptId,
        string staffName, CancellationToken ct)
    {
        var amount = await db.Database.SqlQuery<decimal>($"""
            SELECT greatest(0,least(r.due,p.due)) AS "Value"
            FROM accounting.supplier_returns link
            JOIN accounting.invoice_operations r ON r.id=link.document_id
            JOIN accounting.invoice_operations p ON p.id=link.receipt_id
            WHERE r.id={returnId} AND p.id={receiptId} AND r.status='posted' AND p.status='posted'
                AND r.kind='supplierReturn' AND p.kind='in' AND r.org_id=p.org_id AND r.partner_id=p.partner_id
                AND r.currency='UAH' AND p.currency=r.currency AND r.day>=p.day
            """).SingleAsync(ct);
        if (amount == 0m) return 0m;

        var offsetId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.settlement_operation_keys(kind,id) VALUES('offset',{offsetId});
            INSERT INTO accounting.settlement_offsets
                (id,org_id,partner_id,day,amount,receivable_document_id,payable_document_id,is_automatic,note,created_by)
            SELECT {offsetId},native_org_id,native_partner_id,day,{amount},id,{receiptId},true,
                'Залік за поверненням постачальнику',{staffName}
            FROM accounting.documents WHERE id={returnId}
            """, ct);
        return amount;
    }

    internal static async Task<string?> ReverseAsync(PoliValkoDbContext db, Guid returnId, CancellationToken ct)
    {
        var hasSettlements = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM accounting.invoice_payments WHERE document_id={returnId})
                OR EXISTS (SELECT 1 FROM accounting.settlement_offsets
                           WHERE (receivable_document_id={returnId} OR payable_document_id={returnId}) AND NOT is_automatic) AS "Value"
            """).SingleAsync(ct);
        if (hasSettlements)
            return "Спочатку сторнуйте отримані кошти й ручні взаємозаліки за цим поверненням.";

        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM accounting.settlement_offsets WHERE receivable_document_id={returnId} AND is_automatic
            """, ct);
        return null;
    }
}
