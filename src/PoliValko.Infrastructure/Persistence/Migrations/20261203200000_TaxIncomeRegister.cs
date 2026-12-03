using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261203200000_TaxIncomeRegister")]
public sealed class TaxIncomeRegister : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.tax_income_reviews (
            transaction_id uuid PRIMARY KEY REFERENCES accounting.money_transactions(id) ON DELETE CASCADE,
            treatment text NOT NULL CHECK(treatment IN ('receipt','refund','excluded')),
            proof text NOT NULL CHECK(length(trim(proof)) BETWEEN 1 AND 300),
            revision uuid NOT NULL
        );
        CREATE VIEW accounting.tax_income_register AS
        WITH sources AS (
          SELECT t.id,a.org_id,t.account_id,t.day,t.kind,t.amount,a.currency,a.title AS account,t.reference,t.order_id,
                 o.number AS order_number,d.id AS document_id,d.kind AS document_kind,d.entity_type,
                 coalesce(t.order_payment_id,t.order_refund_id,t.invoice_payment_id,t.transfer_pair_id,t.id) AS source_id,
                 t.transfer_pair_id,t.order_refund_id,
                 (a.currency='UAH' AND p.country='UA' AND p.legal_form='ФОП' AND (
                    (p.tax_regime='Єдиний податок, група 2' AND p.vat_status IN ('unknown','unregistered')) OR
                    (p.tax_regime='Єдиний податок, група 3' AND p.vat_status='unregistered')
                 )) IS TRUE AS supported,
                 (m.id IS NOT NULL AND m.amount=t.amount AND m.day=t.day) AS sale_receipt,
                 (r.status='Succeeded' AND r.method='Manual' AND r.amount=-t.amount AND trim(r.reason)<>'') IS TRUE AS sale_refund
          FROM accounting.money_transactions t
          JOIN accounting.money_accounts a ON a.id=t.account_id
          LEFT JOIN ordering.orders o ON o.id=t.order_id
          LEFT JOIN ordering.order_manual_payments m ON m.id=t.order_payment_id AND m.order_id=t.order_id AND m.account_id=t.account_id
          LEFT JOIN ordering.order_refunds r ON r.id=t.order_refund_id AND r.order_id=t.order_id
          LEFT JOIN accounting.invoice_payments ip ON ip.id=t.invoice_payment_id AND ip.account_id=t.account_id
          LEFT JOIN accounting.documents d ON d.id=ip.document_id AND d.native_org_id=a.org_id
          LEFT JOIN LATERAL (SELECT country,legal_form,tax_regime,vat_status FROM accounting.organization_tax_profiles
              WHERE org_id=a.org_id AND effective_from<=t.day ORDER BY effective_from DESC LIMIT 1) p ON true
        ), coverage AS (
          SELECT s.*,CASE WHEN order_id IS NOT NULL THEN
            sum(CASE WHEN kind='order_payment' AND sale_receipt AND supported THEN amount
                     WHEN kind='order_refund' THEN least(amount,0) ELSE 0 END)
            OVER (PARTITION BY org_id,order_id ORDER BY day RANGE UNBOUNDED PRECEDING) END AS order_balance
          FROM sources s
        ), classified AS (
          SELECT c.*,CASE
            WHEN kind IN ('transfer_in','transfer_out') THEN
              CASE WHEN EXISTS (
                SELECT 1 FROM accounting.money_transactions other JOIN accounting.money_accounts oa ON oa.id=other.account_id
                WHERE other.transfer_pair_id=c.transfer_pair_id AND other.account_id<>c.account_id
                  AND oa.org_id=c.org_id AND oa.currency=c.currency AND other.amount=-c.amount AND other.day=c.day
                  AND other.kind=CASE c.kind WHEN 'transfer_in' THEN 'transfer_out' ELSE 'transfer_in' END
              ) THEN 'transfer' ELSE 'unmatched_transfer' END
            WHEN NOT supported THEN 'profile'
            WHEN kind='order_payment' AND sale_receipt AND amount>0 THEN 'receipt'
            WHEN kind='order_refund' AND sale_refund AND order_balance>=0 AND amount<0 THEN 'refund'
            WHEN kind='invoice_payment' AND entity_type='invoice' AND document_kind='out' AND amount>0 THEN 'receipt'
            WHEN kind='invoice_payment' AND entity_type='invoice' AND document_kind='in' AND amount<0 THEN 'excluded'
            ELSE 'review' END AS rule
          FROM coverage c
        )
        SELECT c.id,c.org_id,c.day,c.kind,c.account,c.currency,c.amount,c.reference,c.source_id,c.order_number,c.document_id,c.rule,
               CASE WHEN c.rule='review' THEN coalesce(v.treatment,c.rule) ELSE c.rule END AS treatment,
               v.proof,v.revision
        FROM classified c LEFT JOIN accounting.tax_income_reviews v ON v.transaction_id=c.id AND c.rule='review';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP VIEW accounting.tax_income_register;
        DROP TABLE accounting.tax_income_reviews;
        """);
}
