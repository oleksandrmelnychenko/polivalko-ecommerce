using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261208100000_AddPosOperationsAndLoyalty")]
public sealed class AddPosOperationsAndLoyalty : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 1. Partner phone & fixed POS discount
        ALTER TABLE accounting.partners
            ADD COLUMN IF NOT EXISTS phone text NULL,
            ADD COLUMN IF NOT EXISTS phone_digits text NULL,
            ADD COLUMN IF NOT EXISTS discount_percent numeric(5,2) NOT NULL DEFAULT 0;

        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conname = 'ck_partners_discount_percent'
                  AND conrelid = 'accounting.partners'::regclass
            ) THEN
                ALTER TABLE accounting.partners
                    ADD CONSTRAINT ck_partners_discount_percent
                    CHECK (discount_percent >= 0 AND discount_percent <= 50);
            END IF;
        END $$;

        CREATE INDEX IF NOT EXISTS ix_partners_phone_digits
            ON accounting.partners (phone_digits)
            WHERE phone_digits IS NOT NULL AND merged_into IS NULL;

        CREATE INDEX IF NOT EXISTS ix_partners_phone_trgm
            ON accounting.partners USING gin (phone gin_trgm_ops)
            WHERE phone IS NOT NULL;

        -- 2. POS Shifts with opening/closing cash balances
        CREATE TABLE IF NOT EXISTS accounting.pos_shifts (
            id uuid PRIMARY KEY,
            register_id uuid NULL,
            org_id uuid NOT NULL REFERENCES accounting.references(id),
            store_id uuid NOT NULL REFERENCES accounting.references(id),
            cash_account_id uuid NULL REFERENCES accounting.money_accounts(id),
            bank_account_id uuid NULL REFERENCES accounting.money_accounts(id),
            status text NOT NULL CHECK (status IN ('open', 'closed')),
            opened_at timestamptz NOT NULL DEFAULT now(),
            opened_by text NOT NULL,
            opening_cash numeric(14,2) NOT NULL DEFAULT 0 CHECK (opening_cash >= 0 AND opening_cash = round(opening_cash, 2)),
            opening_note text NULL,
            closed_at timestamptz NULL,
            closed_by text NULL,
            expected_closing_cash numeric(14,2) NULL,
            closing_cash numeric(14,2) NULL CHECK (closing_cash IS NULL OR (closing_cash >= 0 AND closing_cash = round(closing_cash, 2))),
            cash_difference numeric(14,2) NULL,
            closing_note text NULL,
            checkbox_shift_id uuid NULL,
            closing_snapshot jsonb NULL
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_shifts_open_scope
            ON accounting.pos_shifts (org_id, store_id, coalesce(register_id, '00000000-0000-0000-0000-000000000000'::uuid))
            WHERE status = 'open';

        CREATE INDEX IF NOT EXISTS ix_pos_shifts_org_opened
            ON accounting.pos_shifts (org_id, opened_at DESC, id DESC);

        -- 3. POS Service Cash Deposit / Withdrawal Operations
        CREATE TABLE IF NOT EXISTS accounting.pos_cash_operations (
            id uuid PRIMARY KEY,
            shift_id uuid NULL REFERENCES accounting.pos_shifts(id),
            register_id uuid NULL,
            org_id uuid NOT NULL REFERENCES accounting.references(id),
            store_id uuid NOT NULL REFERENCES accounting.references(id),
            cash_account_id uuid NOT NULL REFERENCES accounting.money_accounts(id),
            counterparty_account_id uuid NULL REFERENCES accounting.money_accounts(id),
            kind text NOT NULL CHECK (kind IN ('cash_in', 'cash_out')),
            amount numeric(14,2) NOT NULL CHECK (amount > 0 AND amount = round(amount, 2)),
            reason text NOT NULL,
            day date NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now(),
            created_by text NOT NULL,
            money_transaction_id uuid NULL,
            fiscal_receipt_id text NULL,
            fiscal_code text NULL,
            fiscal_url text NULL,
            fiscal_error text NULL
        );

        CREATE INDEX IF NOT EXISTS ix_pos_cash_ops_shift
            ON accounting.pos_cash_operations (shift_id, created_at DESC)
            WHERE shift_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_pos_cash_ops_org_day
            ON accounting.pos_cash_operations (org_id, day DESC, created_at DESC);

        -- 4. POS Debt Repayments Log (links to accounting.invoice_payments + money_transactions)
        CREATE TABLE IF NOT EXISTS accounting.pos_debt_repayments (
            id uuid PRIMARY KEY,
            number text NOT NULL,
            shift_id uuid NULL REFERENCES accounting.pos_shifts(id),
            partner_id uuid NOT NULL REFERENCES accounting.partners(id),
            partner_title text NOT NULL,
            org_id uuid NOT NULL REFERENCES accounting.references(id),
            organization text NOT NULL,
            store_id uuid NULL REFERENCES accounting.references(id),
            register_id uuid NULL,
            day date NOT NULL,
            total_amount numeric(14,2) NOT NULL CHECK (total_amount > 0 AND total_amount = round(total_amount, 2)),
            cash_amount numeric(14,2) NOT NULL DEFAULT 0 CHECK (cash_amount >= 0 AND cash_amount = round(cash_amount, 2)),
            card_amount numeric(14,2) NOT NULL DEFAULT 0 CHECK (card_amount >= 0 AND card_amount = round(card_amount, 2)),
            note text NULL,
            allocations jsonb NOT NULL DEFAULT '[]'::jsonb,
            issue_fiscal_receipt boolean NOT NULL DEFAULT false,
            fiscal_receipt jsonb NULL,
            fiscal_error text NULL,
            created_by text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT ck_pos_debt_repayment_sum CHECK (cash_amount + card_amount = total_amount)
        );

        CREATE INDEX IF NOT EXISTS ix_pos_debt_repayments_partner
            ON accounting.pos_debt_repayments (partner_id, created_at DESC);

        CREATE INDEX IF NOT EXISTS ix_pos_debt_repayments_shift
            ON accounting.pos_debt_repayments (shift_id, created_at DESC)
            WHERE shift_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_pos_debt_repayments_org_day
            ON accounting.pos_debt_repayments (org_id, day DESC, created_at DESC);

        -- 5. POS Client Repeat Treatment / Application Reminders
        CREATE TABLE IF NOT EXISTS accounting.pos_client_reminders (
            id uuid PRIMARY KEY,
            partner_id uuid NULL REFERENCES accounting.partners(id),
            client_name text NOT NULL,
            phone text NULL,
            phone_digits text NULL,
            title text NOT NULL,
            note text NULL,
            remind_on date NOT NULL,
            interval_days integer NULL CHECK (interval_days IS NULL OR (interval_days >= 1 AND interval_days <= 3650)),
            status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'done', 'cancelled')),
            sale_document_id uuid NULL REFERENCES accounting.documents(id),
            sale_number text NULL,
            created_by text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now(),
            completed_by text NULL,
            completed_at timestamptz NULL
        );

        CREATE INDEX IF NOT EXISTS ix_pos_reminders_status_date
            ON accounting.pos_client_reminders (status, remind_on ASC, id ASC);

        CREATE INDEX IF NOT EXISTS ix_pos_reminders_partner
            ON accounting.pos_client_reminders (partner_id)
            WHERE partner_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_pos_reminders_phone_digits
            ON accounting.pos_client_reminders (phone_digits)
            WHERE phone_digits IS NOT NULL;

        -- 6. Gift Certificates & Redemptions
        CREATE TABLE IF NOT EXISTS accounting.gift_certificates (
            id uuid PRIMARY KEY,
            code text NOT NULL,
            nominal_amount numeric(14,2) NOT NULL CHECK (nominal_amount > 0 AND nominal_amount = round(nominal_amount, 2)),
            remaining_amount numeric(14,2) NOT NULL CHECK (remaining_amount >= 0 AND remaining_amount <= nominal_amount AND remaining_amount = round(remaining_amount, 2)),
            status text NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'redeemed', 'cancelled', 'expired')),
            org_id uuid NOT NULL REFERENCES accounting.references(id),
            store_id uuid NOT NULL REFERENCES accounting.references(id),
            register_id uuid NULL,
            shift_id uuid NULL REFERENCES accounting.pos_shifts(id),
            buyer_partner_id uuid NULL REFERENCES accounting.partners(id),
            buyer_name text NULL,
            buyer_phone text NULL,
            recipient_name text NULL,
            recipient_phone text NULL,
            note text NULL,
            cash_amount numeric(14,2) NOT NULL DEFAULT 0 CHECK (cash_amount >= 0 AND cash_amount = round(cash_amount, 2)),
            card_amount numeric(14,2) NOT NULL DEFAULT 0 CHECK (card_amount >= 0 AND card_amount = round(card_amount, 2)),
            issued_day date NOT NULL,
            expires_on date NULL,
            created_at timestamptz NOT NULL DEFAULT now(),
            created_by text NOT NULL,
            cash_transaction_id uuid NULL,
            bank_transaction_id uuid NULL,
            issue_fiscal_receipt boolean NOT NULL DEFAULT false,
            fiscal_receipt jsonb NULL,
            fiscal_error text NULL,
            CONSTRAINT ck_gift_certificate_payment_sum CHECK (cash_amount + card_amount = nominal_amount)
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_gift_certificates_code
            ON accounting.gift_certificates (lower(code));

        CREATE INDEX IF NOT EXISTS ix_gift_certificates_status_day
            ON accounting.gift_certificates (status, issued_day DESC, created_at DESC);

        CREATE INDEX IF NOT EXISTS ix_gift_certificates_shift
            ON accounting.gift_certificates (shift_id, created_at DESC)
            WHERE shift_id IS NOT NULL;

        CREATE TABLE IF NOT EXISTS accounting.gift_certificate_redemptions (
            id uuid PRIMARY KEY,
            certificate_id uuid NOT NULL REFERENCES accounting.gift_certificates(id),
            sale_document_id uuid NOT NULL REFERENCES accounting.documents(id),
            amount numeric(14,2) NOT NULL CHECK (amount > 0 AND amount = round(amount, 2)),
            redeemed_at timestamptz NOT NULL DEFAULT now(),
            redeemed_by text NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_gift_cert_redemptions_cert
            ON accounting.gift_certificate_redemptions (certificate_id, redeemed_at DESC);

        CREATE INDEX IF NOT EXISTS ix_gift_cert_redemptions_sale
            ON accounting.gift_certificate_redemptions (sale_document_id);

        -- Update invoice_operations view so gift certificate redemptions reduce document due cleanly without unallocated money
        CREATE OR REPLACE VIEW accounting.invoice_operations AS
        SELECT d.id,d.status,d.kind,d.day,d.total,d.currency,d.native_partner_id AS partner_id,
            d.native_org_id AS org_id,d.native_store_id AS store_id,
            coalesce(p.paid,0)+coalesce(s.amount,0)+coalesce(g.amount,0) AS paid,
            CASE WHEN d.status='posted' THEN d.total-coalesce(p.paid,0)-coalesce(s.amount,0)-coalesce(g.amount,0) END AS due
        FROM accounting.documents d
        LEFT JOIN LATERAL (SELECT sum(amount) AS paid FROM accounting.invoice_payments WHERE document_id=d.id) p ON true
        LEFT JOIN LATERAL (SELECT sum(amount) AS amount FROM accounting.settlement_offsets WHERE receivable_document_id=d.id OR payable_document_id=d.id) s ON true
        LEFT JOIN LATERAL (SELECT sum(amount) AS amount FROM accounting.gift_certificate_redemptions WHERE sale_document_id=d.id) g ON true
        WHERE d.native_partner_id IS NOT NULL AND
          ((d.entity_type='invoice' AND d.kind IN ('in','out')) OR (d.entity_type IN ('customerReturn','supplierReturn') AND d.kind=d.entity_type));
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE OR REPLACE VIEW accounting.invoice_operations AS
        SELECT d.id,d.status,d.kind,d.day,d.total,d.currency,d.native_partner_id AS partner_id,
            d.native_org_id AS org_id,d.native_store_id AS store_id,
            coalesce(p.paid,0)+coalesce(s.amount,0) AS paid,
            CASE WHEN d.status='posted' THEN d.total-coalesce(p.paid,0)-coalesce(s.amount,0) END AS due
        FROM accounting.documents d
        LEFT JOIN LATERAL (SELECT sum(amount) AS paid FROM accounting.invoice_payments WHERE document_id=d.id) p ON true
        LEFT JOIN LATERAL (SELECT sum(amount) AS amount FROM accounting.settlement_offsets WHERE receivable_document_id=d.id OR payable_document_id=d.id) s ON true
        WHERE d.native_partner_id IS NOT NULL AND
          ((d.entity_type='invoice' AND d.kind IN ('in','out')) OR (d.entity_type IN ('customerReturn','supplierReturn') AND d.kind=d.entity_type));

        DROP TABLE IF EXISTS accounting.gift_certificate_redemptions;
        DROP TABLE IF EXISTS accounting.gift_certificates;
        DROP TABLE IF EXISTS accounting.pos_client_reminders;
        DROP TABLE IF EXISTS accounting.pos_debt_repayments;
        DROP TABLE IF EXISTS accounting.pos_cash_operations;
        DROP TABLE IF EXISTS accounting.pos_shifts;

        DROP INDEX IF EXISTS accounting.ix_partners_phone_trgm;
        DROP INDEX IF EXISTS accounting.ix_partners_phone_digits;
        ALTER TABLE accounting.partners
            DROP CONSTRAINT IF EXISTS ck_partners_discount_percent,
            DROP COLUMN IF EXISTS discount_percent,
            DROP COLUMN IF EXISTS phone_digits,
            DROP COLUMN IF EXISTS phone;
        """);
}
