using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261209140000_AddPaymentBills")]
public sealed class AddPaymentBills : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SEQUENCE IF NOT EXISTS accounting.payment_bill_numbers;

        CREATE TABLE IF NOT EXISTS accounting.payment_bills (
            id uuid PRIMARY KEY,
            number text NOT NULL,
            day date NOT NULL,
            valid_until date NULL,
            status text NOT NULL DEFAULT 'issued',
            organization_id uuid NOT NULL,
            store_id uuid NULL,
            partner_id uuid NULL,
            buyer_name text NOT NULL,
            buyer_tax_id text NULL,
            buyer_phone text NULL,
            note text NULL,
            total numeric(18, 2) NOT NULL DEFAULT 0,
            converted_document_id uuid NULL,
            created_by text NULL,
            created_at timestamptz NOT NULL DEFAULT now(),
            updated_at timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT ck_payment_bills_status CHECK (status IN ('issued', 'paid', 'shipped', 'cancelled'))
        );

        CREATE TABLE IF NOT EXISTS accounting.payment_bill_lines (
            bill_id uuid NOT NULL REFERENCES accounting.payment_bills(id) ON DELETE CASCADE,
            position int NOT NULL,
            product_id uuid NULL,
            sku text NULL,
            title text NOT NULL,
            unit text NOT NULL DEFAULT 'шт',
            quantity numeric(18, 3) NOT NULL,
            price numeric(18, 2) NOT NULL,
            total numeric(18, 2) NOT NULL,
            PRIMARY KEY (bill_id, position)
        );

        CREATE INDEX IF NOT EXISTS ix_payment_bills_day_id ON accounting.payment_bills (day DESC, id DESC);
        CREATE INDEX IF NOT EXISTS ix_payment_bills_status ON accounting.payment_bills (status);
        CREATE INDEX IF NOT EXISTS ix_payment_bills_partner ON accounting.payment_bills (partner_id) WHERE partner_id IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE IF EXISTS accounting.payment_bill_lines;
        DROP TABLE IF EXISTS accounting.payment_bills;
        DROP SEQUENCE IF EXISTS accounting.payment_bill_numbers;
        """);
}
