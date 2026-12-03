using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261202211000_SupplierReturnSettlements")]
public sealed class SupplierReturnSettlements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE accounting.settlement_offsets
                ADD COLUMN is_automatic boolean NOT NULL DEFAULT false,
                ADD CONSTRAINT automatic_offset_documents CHECK (NOT is_automatic OR
                    (receivable_document_id IS NOT NULL AND payable_document_id IS NOT NULL AND receivable_document_id<>payable_document_id));
            CREATE UNIQUE INDEX ux_supplier_return_automatic_offset ON accounting.settlement_offsets(receivable_document_id) WHERE is_automatic;
            """);
        ConfigureBalances(migrationBuilder, supplierReturns: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // An earlier application version cannot represent this credit or reverse its automatic settlement.
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT FROM accounting.supplier_returns) THEN
                    RAISE EXCEPTION 'Cannot remove supplier-return accounting while return documents exist';
                END IF;
            END $$;
            """);
        ConfigureBalances(migrationBuilder, supplierReturns: false);
        migrationBuilder.Sql("""
            DROP INDEX accounting.ux_supplier_return_automatic_offset;
            ALTER TABLE accounting.settlement_offsets DROP COLUMN is_automatic;
            """);
    }

    private static void ConfigureBalances(MigrationBuilder migrationBuilder, bool supplierReturns)
    {
        // PostgreSQL protects columns referenced by views. Replace the two offset projections in the
        // same migration transaction, retaining their object IDs and grants throughout the type change.
        WriteSettlementViews(migrationBuilder, supplierReturns, includeOffsets: false);
        string precision = supplierReturns ? "numeric(22,2)" : "numeric(14,2)";
        migrationBuilder.Sql($"""
            ALTER TABLE accounting.settlement_offsets ALTER COLUMN amount TYPE {precision};
            ALTER TABLE accounting.money_transactions ALTER COLUMN amount TYPE {precision};
            """);
        WriteSettlementViews(migrationBuilder, supplierReturns, includeOffsets: true);
        var receivableKinds = supplierReturns ? "('out','supplierReturn')" : "('out')";
        migrationBuilder.Sql($"""
            CREATE OR REPLACE VIEW accounting.current_partner_balances AS
            WITH debts AS (
                SELECT partner_id,org_id,currency,kind IN {receivableKinds} AS receivable,due
                FROM accounting.invoice_operations WHERE status='posted'
                UNION ALL
                SELECT partner_id,org_id,'UAH',direction='receivable',due FROM accounting.partner_opening_balances
            )
            SELECT partner_id,org_id,currency,coalesce(sum(due) FILTER(WHERE receivable),0) AS receivable,
                coalesce(sum(due) FILTER(WHERE NOT receivable),0) AS payable
            FROM debts GROUP BY partner_id,org_id,currency;

            CREATE OR REPLACE VIEW accounting.unallocated_money AS
            SELECT p.id,p.day,'order_payment'::text AS kind,o.number AS document,p.account_title,p.reference,p.amount,
                p.method AS account_kind,NULL::uuid AS org_id,o.id AS order_id
            FROM ordering.order_manual_payments p JOIN ordering.orders o ON o.id=p.order_id
            WHERE NOT EXISTS (SELECT FROM accounting.money_transactions t WHERE t.order_payment_id=p.id)
            UNION ALL
            SELECT r.id,(coalesce(r.completed_at,r.created_at) AT TIME ZONE 'Europe/Kyiv')::date,
                'order_refund',o.number,NULL::text,r.reason,-r.amount,NULL::text,NULL::uuid,o.id
            FROM ordering.order_refunds r JOIN ordering.orders o ON o.id=r.order_id
            WHERE r.method='Manual' AND r.status='Succeeded'
              AND NOT EXISTS (SELECT FROM accounting.money_transactions t WHERE t.order_refund_id=r.id)
            UNION ALL
            SELECT p.id,p.day,CASE WHEN p.document_id IS NULL THEN 'opening_payment' ELSE 'invoice_payment' END,
                coalesce(d.number,p.opening_id::text,p.document_id::text),p.account_title,p.reference,
                CASE WHEN d.kind IN {receivableKinds} OR b.direction='receivable' THEN p.amount ELSE -p.amount END,
                p.method,coalesce(d.native_org_id,b.org_id),NULL::uuid
            FROM accounting.invoice_payments p LEFT JOIN accounting.documents d ON d.id=p.document_id
            LEFT JOIN accounting.partner_openings b ON b.id=p.opening_id
            WHERE NOT EXISTS (SELECT FROM accounting.money_transactions t WHERE t.invoice_payment_id=p.id);
            """);
    }

    private static void WriteSettlementViews(MigrationBuilder migrationBuilder, bool supplierReturns, bool includeOffsets)
    {
        var documentOffsets = includeOffsets
            ? "SELECT sum(amount) AS amount FROM accounting.settlement_offsets WHERE receivable_document_id=d.id OR payable_document_id=d.id"
            : "SELECT 0::numeric AS amount";
        var openingOffsets = includeOffsets
            ? "SELECT sum(amount) AS amount FROM accounting.settlement_offsets WHERE receivable_opening_id=o.id OR payable_opening_id=o.id"
            : "SELECT 0::numeric AS amount";
        var returns = supplierReturns ? "('customerReturn','supplierReturn')" : "('customerReturn')";
        migrationBuilder.Sql($"""
            CREATE OR REPLACE VIEW accounting.invoice_operations AS
            SELECT d.id,d.status,d.kind,d.day,d.total,d.currency,d.native_partner_id AS partner_id,
                d.native_org_id AS org_id,d.native_store_id AS store_id,
                coalesce(p.paid,0)+coalesce(s.amount,0) AS paid,
                CASE WHEN d.status='posted' THEN d.total-coalesce(p.paid,0)-coalesce(s.amount,0) END AS due
            FROM accounting.documents d
            LEFT JOIN LATERAL (SELECT sum(amount) AS paid FROM accounting.invoice_payments WHERE document_id=d.id) p ON true
            LEFT JOIN LATERAL ({documentOffsets}) s ON true
            WHERE d.native_partner_id IS NOT NULL AND
              ((d.entity_type='invoice' AND d.kind IN ('in','out')) OR (d.entity_type IN {returns} AND d.kind=d.entity_type));

            CREATE OR REPLACE VIEW accounting.partner_opening_balances AS
            SELECT o.*,o.amount-coalesce(p.paid,0)-coalesce(s.amount,0) AS due FROM accounting.partner_openings o
            LEFT JOIN LATERAL (SELECT sum(amount) AS paid FROM accounting.invoice_payments WHERE opening_id=o.id) p ON true
            LEFT JOIN LATERAL ({openingOffsets}) s ON true;
            """);
    }
}
