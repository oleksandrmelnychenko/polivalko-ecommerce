using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261202180000_MoneyReconciliation")]
public sealed class MoneyReconciliation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE accounting.money_transactions ADD COLUMN transfer_memo text;
        UPDATE accounting.money_transactions t SET transfer_memo =
            CASE WHEN t.note=p.prefix THEN '' WHEN starts_with(t.note,p.prefix || ' · ')
                 THEN substr(t.note,length(p.prefix)+4) END
        FROM (
            SELECT t1.id,CASE t1.kind WHEN 'transfer_out' THEN 'На: ' ELSE 'З: ' END || a.title AS prefix
            FROM accounting.money_transactions t1 JOIN accounting.money_transactions t2
              ON t1.transfer_pair_id=t2.transfer_pair_id AND t1.id<>t2.id
            JOIN accounting.money_accounts a ON a.id=t2.account_id
        ) p WHERE t.id=p.id;

        CREATE VIEW accounting.unallocated_money AS
        SELECT p.id, p.day, 'order_payment'::text AS kind, o.number AS document, p.account_title,
               p.reference,p.amount, p.method AS account_kind, NULL::uuid AS org_id,o.id AS order_id
        FROM ordering.order_manual_payments p JOIN ordering.orders o ON o.id=p.order_id
        WHERE NOT EXISTS (SELECT 1 FROM accounting.money_transactions t WHERE t.order_payment_id=p.id)
        UNION ALL
        SELECT r.id,(coalesce(r.completed_at,r.created_at) AT TIME ZONE 'Europe/Kyiv')::date,
               'order_refund',o.number,NULL::text,r.reason,-r.amount,NULL::text,NULL::uuid,o.id
        FROM ordering.order_refunds r JOIN ordering.orders o ON o.id=r.order_id
        WHERE r.method='Manual' AND r.status='Succeeded'
          AND NOT EXISTS (SELECT 1 FROM accounting.money_transactions t WHERE t.order_refund_id=r.id)
        UNION ALL
        SELECT p.id,p.day,CASE WHEN p.document_id IS NULL THEN 'opening_payment' ELSE 'invoice_payment' END,
               coalesce(d.number,p.opening_id::text,p.document_id::text),p.account_title,p.reference,
               CASE WHEN d.kind='out' OR b.direction='receivable' THEN p.amount ELSE -p.amount END,
               p.method,coalesce(d.native_org_id,b.org_id),NULL::uuid
        FROM accounting.invoice_payments p LEFT JOIN accounting.documents d ON d.id=p.document_id
        LEFT JOIN accounting.partner_openings b ON b.id=p.opening_id
        WHERE NOT EXISTS (SELECT 1 FROM accounting.money_transactions t WHERE t.invoice_payment_id=p.id);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP VIEW accounting.unallocated_money;
        ALTER TABLE accounting.money_transactions DROP COLUMN transfer_memo;
        """);
}
