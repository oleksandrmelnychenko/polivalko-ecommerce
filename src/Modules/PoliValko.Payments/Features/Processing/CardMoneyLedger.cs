using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.SharedKernel;

namespace PoliValko.Payments.Features.Processing;

internal static class CardMoneyLedger
{
    internal static async Task RecordAsync(PoliValkoDbContext db, Guid orderId, string orderNumber,
        Guid? paymentId, Guid? refundId, decimal amount, string category, string note, DateTimeOffset at,
        Guid? configuredAccount, CancellationToken ct)
    {
        var day = DateOnly.FromDateTime(KyivTime.ToLocal(at).DateTime);
        if (paymentId is Guid payment)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.card_payment_sources(payment_id,day) VALUES({payment},{day})
                ON CONFLICT DO NOTHING
                """, ct);
        }
        else
        {
            // A later change of payment gateway settings must not move a refund to another seller.
            configuredAccount = await db.Database.SqlQuery<Guid?>($"""
                SELECT account_id AS "Value" FROM accounting.card_order_accounts WHERE order_id={orderId} AND accounts=1
                """).SingleOrDefaultAsync(ct);
        }
        if (configuredAccount is not Guid accountId) return;
        var owner = (await db.Database.SqlQuery<Guid>($"""
            SELECT org_id AS "Value" FROM accounting.money_accounts
            WHERE id={accountId} AND kind='bank' AND NOT is_archived AND opening_day<={day} FOR SHARE
            """).ToListAsync(ct)).SingleOrDefault();
        if (owner == Guid.Empty) return;
        await db.Database.ExecuteSqlAsync($"SELECT accounting.lock_tax_organization({owner},false)", ct);
        var month = new DateOnly(day.Year, day.Month, 1);
        if (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.tax_month_closures WHERE org_id={owner} AND month={month}
            """).AnyAsync(ct)) return;
        var kind = paymentId.HasValue ? "order_payment" : "order_refund";
        var entry = Guid.CreateVersion7(at);
        var reference = $"Замовлення {orderNumber}";
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.money_transactions(id,account_id,day,kind,amount,category,reference,note,
                order_id,order_payment_id,order_refund_id,created_by,created_at)
            VALUES({entry},{accountId},{day},{kind},{amount},{category},{reference},{note},{orderId},
                {paymentId},{refundId},'Онлайн-оплата',{at}) ON CONFLICT DO NOTHING
            """, ct);
    }
}
