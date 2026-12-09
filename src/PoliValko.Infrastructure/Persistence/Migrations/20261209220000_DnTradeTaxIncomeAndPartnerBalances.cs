using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261209220000_DnTradeTaxIncomeAndPartnerBalances")]
public sealed class DnTradeTaxIncomeAndPartnerBalances : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE IF NOT EXISTS accounting.tax_income_document_reviews (
            entry_id uuid PRIMARY KEY,
            document_id uuid NOT NULL REFERENCES accounting.documents(id) ON DELETE CASCADE,
            treatment text NOT NULL CHECK (treatment IN ('receipt','refund','excluded')),
            proof text NOT NULL CHECK (length(trim(proof)) BETWEEN 1 AND 300),
            revision uuid NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_tax_income_doc_reviews_document
            ON accounting.tax_income_document_reviews (document_id);

        CREATE OR REPLACE VIEW accounting.tax_income_register AS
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
        ), dntrade_orgs AS (
          SELECT o.id AS org_id, lower(o.source_id) AS org_src
          FROM accounting.references o
          WHERE o.kind = 'organization'
            AND o.source_account = 'valko-dntrade'
            AND nullif(btrim(o.source_id), '') IS NOT NULL
        ), dntrade_accounts AS (
          SELECT DISTINCT ON (ma.org_id, ma.kind) ma.org_id, ma.kind, ma.title
          FROM accounting.money_accounts ma
          WHERE NOT ma.is_archived
          ORDER BY ma.org_id, ma.kind, ma.id
        ), dntrade_legs AS (
          SELECT
            leg.entry_id AS id,
            org.org_id,
            d.day,
            leg.tx_kind AS kind,
            coalesce(acc.title, CASE WHEN leg.acct_kind = 'bank' THEN 'Банк (DNTrade)' ELSE 'Каса (DNTrade)' END) AS account,
            CASE lower(btrim(coalesce(nullif(d.currency, ''), nullif(d.details->>'currency_iso', ''), 'uah')))
                WHEN '' THEN 'UAH'
                WHEN '980' THEN 'UAH'
                WHEN 'uah' THEN 'UAH'
                WHEN '840' THEN 'USD'
                WHEN '978' THEN 'EUR'
                ELSE upper(btrim(coalesce(nullif(d.currency, ''), d.details->>'currency_iso')))
            END AS currency,
            round(leg.amount, 2)::numeric(22,2) AS amount,
            leg.reference,
            d.id AS source_id,
            NULL::character varying(20) AS order_number,
            d.id AS document_id,
            CASE
              WHEN (
                CASE lower(btrim(coalesce(nullif(d.currency, ''), nullif(d.details->>'currency_iso', ''), 'uah')))
                    WHEN '' THEN 'UAH'
                    WHEN '980' THEN 'UAH'
                    WHEN 'uah' THEN 'UAH'
                    ELSE upper(btrim(coalesce(nullif(d.currency, ''), d.details->>'currency_iso')))
                END = 'UAH'
                AND tp.country = 'UA'
                AND tp.legal_form = 'ФОП'
                AND (
                    (tp.tax_regime = 'Єдиний податок, група 2' AND tp.vat_status IN ('unknown', 'unregistered')) OR
                    (tp.tax_regime = 'Єдиний податок, група 3' AND tp.vat_status = 'unregistered')
                )
              ) IS TRUE THEN leg.base_rule
              ELSE 'profile'
            END AS rule
          FROM accounting.documents d
          JOIN dntrade_orgs org
            ON org.org_src = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
          CROSS JOIN LATERAL (
            SELECT d.id AS entry_id,
                   'cash'::text AS acct_kind,
                   'order_payment'::text AS tx_kind,
                   CASE WHEN lower(coalesce(d.details->>'payment_type', '')) = 'mixed'
                        THEN abs(d.total) - coalesce(accounting.stock_number(d.details->>'cashless'), 0)
                        ELSE abs(d.total)
                   END AS amount,
                   ('Чек №' || coalesce(nullif(btrim(d.number), ''), d.source_id) || ' (DNTrade)')::text AS reference,
                   'receipt'::text AS base_rule
            WHERE d.entity_type = 'receipt'
              AND lower(coalesce(d.details->>'payment_type', 'cash')) <> 'cashless'
            UNION ALL
            SELECT CASE WHEN lower(coalesce(d.details->>'payment_type', '')) = 'mixed'
                        THEN md5(d.id::text || ':bank')::uuid
                        ELSE d.id
                   END AS entry_id,
                   'bank'::text AS acct_kind,
                   'order_payment'::text AS tx_kind,
                   CASE WHEN lower(coalesce(d.details->>'payment_type', '')) = 'mixed'
                        THEN coalesce(accounting.stock_number(d.details->>'cashless'), 0)
                        ELSE abs(d.total)
                   END AS amount,
                   ('Чек №' || coalesce(nullif(btrim(d.number), ''), d.source_id) || ' (DNTrade)')::text AS reference,
                   'receipt'::text AS base_rule
            WHERE d.entity_type = 'receipt'
              AND lower(coalesce(d.details->>'payment_type', '')) IN ('cashless', 'mixed')
            UNION ALL
            SELECT d.id AS entry_id,
                   CASE WHEN lower(coalesce(d.details->>'payment_type', '')) = 'cashless' THEN 'bank' ELSE 'cash' END AS acct_kind,
                   'order_refund'::text AS tx_kind,
                   -abs(d.total) AS amount,
                   ('Повернення №' || coalesce(nullif(btrim(d.number), ''), d.source_id) || ' (DNTrade)')::text AS reference,
                   'refund'::text AS base_rule
            WHERE d.entity_type = 'customerReturn'
            UNION ALL
            SELECT d.id AS entry_id,
                   'bank'::text AS acct_kind,
                   CASE WHEN nullif(btrim(coalesce(d.partner_ref, d.partner_title, '')), '') IS NOT NULL
                        THEN 'invoice_payment'
                        ELSE 'income'
                   END AS tx_kind,
                   abs(d.total) AS amount,
                   ('Банк №' || coalesce(nullif(btrim(d.number), ''), d.source_id)
                    || CASE WHEN nullif(btrim(coalesce(d.partner_title, '')), '') IS NOT NULL THEN ' · ' || btrim(d.partner_title) ELSE '' END
                    || ' (DNTrade)')::text AS reference,
                   CASE WHEN nullif(btrim(coalesce(d.partner_ref, d.partner_title, '')), '') IS NOT NULL
                             OR nullif(btrim(coalesce(d.parent_ref, '')), '') IS NOT NULL
                        THEN 'receipt'
                        ELSE 'review'
                   END AS base_rule
            WHERE d.entity_type = 'bankPayment'
              AND lower(coalesce(d.kind, '')) = 'in'
            UNION ALL
            SELECT d.id AS entry_id,
                   'cash'::text AS acct_kind,
                   'invoice_payment'::text AS tx_kind,
                   abs(d.total) AS amount,
                   ('ПКО №' || coalesce(nullif(btrim(d.number), ''), d.source_id)
                    || CASE WHEN nullif(btrim(coalesce(d.partner_title, '')), '') IS NOT NULL THEN ' · ' || btrim(d.partner_title) ELSE '' END
                    || ' (DNTrade)')::text AS reference,
                   'review'::text AS base_rule
            WHERE d.entity_type = 'cashOrder'
              AND lower(coalesce(d.kind, '')) = 'in'
              AND (
                  nullif(btrim(coalesce(d.parent_ref, '')), '') IS NOT NULL
                  OR (
                      nullif(btrim(coalesce(d.partner_ref, '')), '') IS NOT NULL
                      AND lower(btrim(coalesce(d.partner_title, ''))) NOT IN ('', 'клієнти', 'кінцевий споживач', 'основний роздрібний покупець', 'основеий роздрібний покупець')
                  )
              )
          ) leg
          LEFT JOIN dntrade_accounts acc ON acc.org_id = org.org_id AND acc.kind = leg.acct_kind
          LEFT JOIN LATERAL (
            SELECT country, legal_form, tax_regime, vat_status
            FROM accounting.organization_tax_profiles
            WHERE org_id = org.org_id AND effective_from <= d.day
            ORDER BY effective_from DESC
            LIMIT 1
          ) tp ON true
          WHERE d.source_account = 'valko-dntrade'
            AND lower(btrim(coalesce(d.status, ''))) = 'active'
            AND d.day IS NOT NULL
            AND d.total IS NOT NULL
            AND d.total > 0
            AND d.entity_type IN ('receipt', 'customerReturn', 'bankPayment', 'cashOrder')
            AND round(leg.amount, 2) <> 0
        )
        SELECT c.id,c.org_id,c.day,c.kind,c.account,c.currency,c.amount,c.reference,c.source_id,c.order_number,c.document_id,c.rule,
               CASE WHEN c.rule='review' THEN coalesce(v.treatment,c.rule) ELSE c.rule END AS treatment,
               v.proof,v.revision
        FROM classified c LEFT JOIN accounting.tax_income_reviews v ON v.transaction_id=c.id AND c.rule='review'
        UNION ALL
        SELECT dl.id,dl.org_id,dl.day,dl.kind,dl.account,dl.currency,dl.amount,dl.reference,dl.source_id,dl.order_number,dl.document_id,dl.rule,
               CASE WHEN dl.rule='review' THEN coalesce(dv.treatment,dl.rule) ELSE dl.rule END AS treatment,
               dv.proof,dv.revision
        FROM dntrade_legs dl LEFT JOIN accounting.tax_income_document_reviews dv ON dv.entry_id=dl.id AND dl.rule='review';

        CREATE OR REPLACE VIEW accounting.dntrade_partner_balances AS
        WITH opening_cutoff AS (
            SELECT r.day AS report_day
            FROM accounting.opening_reports o
            JOIN accounting.balance_reports r ON r.id = o.report_id
            WHERE o.source_account = 'valko-dntrade'
            LIMIT 1
        ),
        partner_map AS (
            SELECT lower(p.source_id) AS source_id_lower,
                   (array_agg(coalesce(p.merged_into, p.id)))[1] AS partner_id
            FROM accounting.partners p
            WHERE p.source_account = 'valko-dntrade'
              AND nullif(btrim(p.source_id), '') IS NOT NULL
            GROUP BY lower(p.source_id)
            HAVING count(*) = 1
        ),
        settlement_docs AS (
            SELECT coalesce(doc.native_partner_id, pm.partner_id) AS partner_id,
                   org.id AS org_id,
                   CASE lower(btrim(coalesce(doc.currency, '')))
                       WHEN '' THEN 'UAH'
                       WHEN '980' THEN 'UAH'
                       WHEN 'uah' THEN 'UAH'
                       WHEN '840' THEN 'USD'
                       WHEN '978' THEN 'EUR'
                       ELSE upper(btrim(doc.currency))
                   END AS currency,
                   doc.day,
                   CASE
                       WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('out', 'back_from_provider'))
                            OR doc.entity_type = 'supplierReturn'
                            OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) = 'out')
                       THEN round(abs(doc.total), 2)
                       ELSE 0::numeric
                   END AS debit,
                   CASE
                       WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming'))
                            OR doc.entity_type = 'customerReturn'
                            OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) = 'in')
                       THEN round(abs(doc.total), 2)
                       ELSE 0::numeric
                   END AS credit
            FROM accounting.documents doc
            LEFT JOIN partner_map pm
              ON doc.native_partner_id IS NULL
             AND doc.partner_ref IS NOT NULL
             AND pm.source_id_lower = lower(doc.partner_ref)
            JOIN accounting.references org
              ON org.kind = 'organization'
             AND org.source_account = 'valko-dntrade'
             AND nullif(coalesce(doc.organization_id, doc.details->'organization'->>'external_id'), '') IS NOT NULL
             AND lower(org.source_id) = lower(coalesce(nullif(doc.organization_id, ''), doc.details->'organization'->>'external_id'))
            LEFT JOIN opening_cutoff oc ON true
            WHERE doc.source_account = 'valko-dntrade'
              AND doc.day IS NOT NULL
              AND doc.total IS NOT NULL
              AND doc.total <> 0
              AND coalesce(doc.native_partner_id, pm.partner_id) IS NOT NULL
              AND lower(btrim(coalesce(nullif(btrim(doc.status), ''), doc.details->>'status', ''))) IN ('active', 'posted', 'активний', 'активна')
              AND (
                  (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming', 'out', 'back_from_provider'))
                  OR doc.entity_type IN ('supplierReturn', 'customerReturn')
                  OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) IN ('in', 'out'))
              )
              AND NOT (
                  lower(btrim(coalesce(doc.currency, ''))) IN ('', '980', 'uah')
                  AND (
                      EXISTS (
                          SELECT 1
                          FROM accounting.partner_openings po
                          WHERE po.partner_id = coalesce(doc.native_partner_id, pm.partner_id)
                            AND po.org_id = org.id
                            AND doc.day <= po.day
                      )
                      OR (oc.report_day IS NOT NULL AND doc.day <= oc.report_day)
                  )
              )
        )
        SELECT partner_id,
               org_id,
               currency,
               round(sum(debit - credit), 2) AS net_balance,
               count(*)::int AS doc_count,
               min(day) AS oldest_day
        FROM settlement_docs
        GROUP BY partner_id, org_id, currency
        HAVING round(sum(debit - credit), 2) <> 0;

        CREATE OR REPLACE VIEW accounting.current_partner_balances AS
        WITH debts AS (
            SELECT partner_id, org_id, currency, kind IN ('out', 'supplierReturn') AS receivable, due
            FROM accounting.invoice_operations WHERE status = 'posted'
            UNION ALL
            SELECT partner_id, org_id, 'UAH', direction = 'receivable', due
            FROM accounting.partner_opening_balances
            UNION ALL
            SELECT partner_id, org_id, currency, (net_balance > 0) AS receivable, abs(net_balance) AS due
            FROM accounting.dntrade_partner_balances
        )
        SELECT partner_id, org_id, currency,
               coalesce(sum(due) FILTER (WHERE receivable), 0) AS receivable,
               coalesce(sum(due) FILTER (WHERE NOT receivable), 0) AS payable
        FROM debts GROUP BY partner_id, org_id, currency;

        CREATE OR REPLACE VIEW accounting.dntrade_queue_documents AS
        WITH opening_cutoff AS (
            SELECT r.day AS report_day
            FROM accounting.opening_reports o
            JOIN accounting.balance_reports r ON r.id = o.report_id
            WHERE o.source_account = 'valko-dntrade'
            LIMIT 1
        ),
        partner_map AS (
            SELECT lower(p.source_id) AS source_id_lower,
                   (array_agg(coalesce(p.merged_into, p.id)))[1] AS partner_id
            FROM accounting.partners p
            WHERE p.source_account = 'valko-dntrade'
              AND nullif(btrim(p.source_id), '') IS NOT NULL
            GROUP BY lower(p.source_id)
            HAVING count(*) = 1
        )
        SELECT doc.id,
               coalesce(doc.native_partner_id, pm.partner_id) AS partner_id,
               org.id AS org_id,
               CASE lower(btrim(coalesce(doc.currency, '')))
                   WHEN '' THEN 'UAH'
                   WHEN '980' THEN 'UAH'
                   WHEN 'uah' THEN 'UAH'
                   WHEN '840' THEN 'USD'
                   WHEN '978' THEN 'EUR'
                   ELSE upper(btrim(doc.currency))
               END AS currency,
               CASE
                   WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('out', 'back_from_provider'))
                        OR doc.entity_type = 'supplierReturn'
                   THEN 'receivable'::text
                   ELSE 'payable'::text
               END AS queue_kind,
               round(abs(doc.total), 2) AS due
        FROM accounting.documents doc
        LEFT JOIN partner_map pm
          ON doc.native_partner_id IS NULL
         AND doc.partner_ref IS NOT NULL
         AND pm.source_id_lower = lower(doc.partner_ref)
        JOIN accounting.references org
          ON org.kind = 'organization'
         AND org.source_account = 'valko-dntrade'
         AND nullif(coalesce(doc.organization_id, doc.details->'organization'->>'external_id'), '') IS NOT NULL
         AND lower(org.source_id) = lower(coalesce(nullif(doc.organization_id, ''), doc.details->'organization'->>'external_id'))
        JOIN accounting.dntrade_partner_balances dpb
          ON dpb.partner_id = coalesce(doc.native_partner_id, pm.partner_id)
         AND dpb.org_id = org.id
         AND dpb.currency = CASE lower(btrim(coalesce(doc.currency, '')))
             WHEN '' THEN 'UAH'
             WHEN '980' THEN 'UAH'
             WHEN 'uah' THEN 'UAH'
             WHEN '840' THEN 'USD'
             WHEN '978' THEN 'EUR'
             ELSE upper(btrim(doc.currency))
         END
        LEFT JOIN opening_cutoff oc ON true
        WHERE doc.source_account = 'valko-dntrade'
          AND doc.day IS NOT NULL
          AND doc.total IS NOT NULL
          AND doc.total > 0
          AND lower(btrim(coalesce(nullif(btrim(doc.status), ''), doc.details->>'status', ''))) IN ('active', 'posted', 'активний', 'активна')
          AND (
              (dpb.net_balance > 0 AND ((doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('out', 'back_from_provider')) OR doc.entity_type = 'supplierReturn'))
              OR
              (dpb.net_balance < 0 AND ((doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming')) OR doc.entity_type = 'customerReturn'))
          )
          AND NOT (
              lower(btrim(coalesce(doc.currency, ''))) IN ('', '980', 'uah')
              AND (
                  EXISTS (
                      SELECT 1
                      FROM accounting.partner_openings po
                      WHERE po.partner_id = coalesce(doc.native_partner_id, pm.partner_id)
                        AND po.org_id = org.id
                        AND doc.day <= po.day
                  )
                  OR (oc.report_day IS NOT NULL AND doc.day <= oc.report_day)
              )
          );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP VIEW IF EXISTS accounting.dntrade_queue_documents;

        CREATE OR REPLACE VIEW accounting.current_partner_balances AS
        WITH debts AS (
            SELECT partner_id,org_id,currency,kind IN ('out','supplierReturn') AS receivable,due
            FROM accounting.invoice_operations WHERE status='posted'
            UNION ALL
            SELECT partner_id,org_id,'UAH',direction='receivable',due FROM accounting.partner_opening_balances
        )
        SELECT partner_id,org_id,currency,coalesce(sum(due) FILTER(WHERE receivable),0) AS receivable,
            coalesce(sum(due) FILTER(WHERE NOT receivable),0) AS payable
        FROM debts GROUP BY partner_id,org_id,currency;

        DROP VIEW IF EXISTS accounting.dntrade_partner_balances;

        CREATE OR REPLACE VIEW accounting.tax_income_register AS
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

        DROP TABLE IF EXISTS accounting.tax_income_document_reviews;
        """);
}
