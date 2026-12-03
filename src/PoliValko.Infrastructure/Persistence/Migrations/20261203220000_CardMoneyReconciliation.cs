using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261203220000_CardMoneyReconciliation")]
public sealed class CardMoneyReconciliation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.card_payment_sources (
            payment_id uuid PRIMARY KEY REFERENCES payments.payments(id), day date NOT NULL
        );
        -- The journal is authoritative for previously booked receipts. For unbooked history
        -- require a real success event and a single identifiable regular invoice for the order.
        INSERT INTO accounting.card_payment_sources
            SELECT p.id,t.day FROM payments.payments p JOIN accounting.money_transactions t ON t.order_payment_id=p.id;
        WITH candidates AS (
            SELECT p.id, count(*) OVER(PARTITION BY p.order_id) AS matches,
                (SELECT min(e.received_at) FROM payments.payment_events e
                 WHERE e.payment_id=p.id AND e.state='Succeeded') AS succeeded
            FROM payments.payments p WHERE p.status IN ('Succeeded','Reversed')
              AND (p.failure_reason IS NULL OR p.failure_reason='Кошти повернуто поза сайтом.')
        )
        INSERT INTO accounting.card_payment_sources SELECT id,(succeeded AT TIME ZONE 'Europe/Kyiv')::date
            FROM candidates WHERE matches=1 AND succeeded IS NOT NULL ON CONFLICT DO NOTHING;

        CREATE VIEW accounting.card_order_accounts AS
            SELECT t.order_id,(array_agg(DISTINCT t.account_id))[1] AS account_id,
                (array_agg(DISTINCT a.org_id))[1] AS org_id, count(DISTINCT t.account_id) AS accounts
            FROM accounting.money_transactions t JOIN accounting.card_payment_sources p ON p.payment_id=t.order_payment_id
            JOIN accounting.money_accounts a ON a.id=t.account_id
            GROUP BY t.order_id HAVING count(DISTINCT a.org_id)=1;
        ALTER VIEW accounting.unallocated_money RENAME TO unallocated_noncard_money;
        CREATE VIEW accounting.unallocated_money AS
            SELECT * FROM accounting.unallocated_noncard_money
            UNION ALL
            SELECT p.id,s.day,'card_payment',p.order_number,NULL::text,p.provider,p.amount,'bank',NULL::uuid,p.order_id
            FROM accounting.card_payment_sources s JOIN payments.payments p ON p.id=s.payment_id
            WHERE NOT EXISTS (SELECT FROM accounting.money_transactions t WHERE t.order_payment_id=p.id)
            UNION ALL
            SELECT r.id,(r.completed_at AT TIME ZONE 'Europe/Kyiv')::date,'card_refund',o.number,NULL::text,
                r.reason,-r.amount,'bank',a.org_id,r.order_id
            FROM ordering.order_refunds r JOIN ordering.orders o ON o.id=r.order_id
            LEFT JOIN accounting.card_order_accounts a ON a.order_id=r.order_id
            WHERE r.method='Provider' AND r.status='Succeeded' AND r.completed_at IS NOT NULL
              AND NOT EXISTS (SELECT FROM accounting.money_transactions t WHERE t.order_refund_id=r.id);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP VIEW accounting.unallocated_money;
        ALTER VIEW accounting.unallocated_noncard_money RENAME TO unallocated_money;
        DROP VIEW accounting.card_order_accounts;
        DROP TABLE accounting.card_payment_sources;
        """);
}
