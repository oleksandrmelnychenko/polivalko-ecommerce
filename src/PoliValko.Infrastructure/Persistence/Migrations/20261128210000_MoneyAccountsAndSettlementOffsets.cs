using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261128210000_MoneyAccountsAndSettlementOffsets")]
public sealed class MoneyAccountsAndSettlementOffsets : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.money_accounts (
            id uuid PRIMARY KEY,
            org_id uuid NOT NULL REFERENCES accounting.references(id),
            title text NOT NULL,
            kind text NOT NULL CHECK (kind IN ('cash', 'bank')),
            currency text NOT NULL DEFAULT 'UAH',
            iban text NULL,
            opening_balance numeric(14,2) NOT NULL DEFAULT 0 CHECK (opening_balance = round(opening_balance, 2)),
            opening_day date NOT NULL,
            is_archived boolean NOT NULL DEFAULT false,
            created_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_money_accounts_org ON accounting.money_accounts (org_id, is_archived, kind);

        ALTER TABLE accounting.invoice_payments
            ADD COLUMN IF NOT EXISTS account_id uuid NULL REFERENCES accounting.money_accounts(id);
        CREATE INDEX IF NOT EXISTS ix_invoice_payments_account
            ON accounting.invoice_payments (account_id) WHERE account_id IS NOT NULL;

        CREATE TABLE accounting.money_transactions (
            id uuid PRIMARY KEY,
            account_id uuid NOT NULL REFERENCES accounting.money_accounts(id),
            day date NOT NULL,
            kind text NOT NULL CHECK (kind IN ('income', 'expense', 'transfer_in', 'transfer_out', 'invoice_payment', 'order_payment', 'order_refund')),
            amount numeric(14,2) NOT NULL CHECK (amount <> 0 AND amount = round(amount, 2)),
            category text NULL,
            reference text NOT NULL,
            note text NULL,
            transfer_pair_id uuid NULL,
            invoice_payment_id uuid NULL REFERENCES accounting.invoice_payments(id) ON DELETE CASCADE,
            order_id uuid NULL,
            order_payment_id uuid NULL,
            order_refund_id uuid NULL,
            created_by text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_money_transactions_account_day
            ON accounting.money_transactions (account_id, day DESC, created_at DESC, id DESC);
        CREATE INDEX ix_money_transactions_transfer_pair
            ON accounting.money_transactions (transfer_pair_id) WHERE transfer_pair_id IS NOT NULL;
        CREATE UNIQUE INDEX ux_money_transactions_invoice_payment
            ON accounting.money_transactions (invoice_payment_id) WHERE invoice_payment_id IS NOT NULL;
        CREATE UNIQUE INDEX ux_money_transactions_order_payment
            ON accounting.money_transactions (order_payment_id) WHERE order_payment_id IS NOT NULL;
        CREATE UNIQUE INDEX ux_money_transactions_order_refund
            ON accounting.money_transactions (order_refund_id) WHERE order_refund_id IS NOT NULL;

        CREATE TABLE accounting.settlement_offsets (
            id uuid PRIMARY KEY,
            org_id uuid NOT NULL REFERENCES accounting.references(id),
            partner_id uuid NOT NULL REFERENCES accounting.partners(id),
            day date NOT NULL,
            amount numeric(14,2) NOT NULL CHECK (amount > 0 AND amount = round(amount, 2)),
            receivable_document_id uuid NULL REFERENCES accounting.documents(id),
            receivable_opening_id uuid NULL REFERENCES accounting.partner_openings(id),
            payable_document_id uuid NULL REFERENCES accounting.documents(id),
            payable_opening_id uuid NULL REFERENCES accounting.partner_openings(id),
            note text NULL,
            created_by text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT settlement_offset_single_receivable CHECK (num_nonnulls(receivable_document_id, receivable_opening_id) = 1),
            CONSTRAINT settlement_offset_single_payable CHECK (num_nonnulls(payable_document_id, payable_opening_id) = 1)
        );
        CREATE INDEX ix_settlement_offsets_partner
            ON accounting.settlement_offsets (partner_id, org_id, day DESC);
        CREATE INDEX ix_settlement_offsets_rec_doc
            ON accounting.settlement_offsets (receivable_document_id) WHERE receivable_document_id IS NOT NULL;
        CREATE INDEX ix_settlement_offsets_rec_open
            ON accounting.settlement_offsets (receivable_opening_id) WHERE receivable_opening_id IS NOT NULL;
        CREATE INDEX ix_settlement_offsets_pay_doc
            ON accounting.settlement_offsets (payable_document_id) WHERE payable_document_id IS NOT NULL;
        CREATE INDEX ix_settlement_offsets_pay_open
            ON accounting.settlement_offsets (payable_opening_id) WHERE payable_opening_id IS NOT NULL;

        CREATE OR REPLACE VIEW accounting.invoice_operations AS
        SELECT d.id, d.status, d.kind, d.day, d.total, d.currency, d.native_partner_id AS partner_id,
            d.native_org_id AS org_id, d.native_store_id AS store_id,
            coalesce(p.paid, 0) + coalesce(o.offset_amount, 0) AS paid,
            CASE WHEN d.status = 'posted' THEN d.total - coalesce(p.paid, 0) - coalesce(o.offset_amount, 0) END AS due
        FROM accounting.documents d
        LEFT JOIN LATERAL (
            SELECT sum(amount) AS paid FROM accounting.invoice_payments WHERE document_id = d.id
        ) p ON true
        LEFT JOIN LATERAL (
            SELECT sum(amount) AS offset_amount FROM accounting.settlement_offsets
            WHERE receivable_document_id = d.id OR payable_document_id = d.id
        ) o ON true
        WHERE d.native_partner_id IS NOT NULL
          AND ((d.entity_type = 'invoice' AND d.kind IN ('in', 'out'))
               OR (d.entity_type = 'customerReturn' AND d.kind = 'customerReturn'));

        CREATE OR REPLACE VIEW accounting.partner_opening_balances AS
        SELECT o.*,
            o.amount - coalesce(p.paid, 0) - coalesce(s.offset_amount, 0) AS due
        FROM accounting.partner_openings o
        LEFT JOIN LATERAL (
            SELECT sum(amount) AS paid FROM accounting.invoice_payments WHERE opening_id = o.id
        ) p ON true
        LEFT JOIN LATERAL (
            SELECT sum(amount) AS offset_amount FROM accounting.settlement_offsets
            WHERE receivable_opening_id = o.id OR payable_opening_id = o.id
        ) s ON true;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE OR REPLACE VIEW accounting.partner_opening_balances AS
        SELECT o.*, o.amount - coalesce(p.paid, 0) AS due
        FROM accounting.partner_openings o
        LEFT JOIN LATERAL (
            SELECT sum(amount) AS paid FROM accounting.invoice_payments WHERE opening_id = o.id
        ) p ON true;

        CREATE OR REPLACE VIEW accounting.invoice_operations AS
        SELECT d.id, d.status, d.kind, d.day, d.total, d.currency, d.native_partner_id AS partner_id,
            d.native_org_id AS org_id, d.native_store_id AS store_id,
            coalesce(p.paid, 0) AS paid,
            CASE WHEN d.status = 'posted' THEN d.total - coalesce(p.paid, 0) END AS due
        FROM accounting.documents d
        LEFT JOIN LATERAL (
            SELECT sum(amount) AS paid FROM accounting.invoice_payments WHERE document_id = d.id
        ) p ON true
        WHERE d.native_partner_id IS NOT NULL
          AND ((d.entity_type = 'invoice' AND d.kind IN ('in', 'out'))
               OR (d.entity_type = 'customerReturn' AND d.kind = 'customerReturn'));

        DROP TABLE IF EXISTS accounting.settlement_offsets;
        DROP TABLE IF EXISTS accounting.money_transactions;
        DROP INDEX IF EXISTS accounting.ix_invoice_payments_account;
        ALTER TABLE accounting.invoice_payments DROP COLUMN IF EXISTS account_id;
        DROP TABLE IF EXISTS accounting.money_accounts;
        """);
}
