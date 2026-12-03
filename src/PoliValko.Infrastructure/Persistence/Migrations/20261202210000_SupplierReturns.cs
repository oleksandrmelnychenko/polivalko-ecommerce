using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261202210000_SupplierReturns")]
public sealed class SupplierReturns : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SEQUENCE accounting.supplier_return_numbers;
        CREATE TABLE accounting.supplier_returns (
            document_id uuid PRIMARY KEY REFERENCES accounting.documents(id) ON DELETE CASCADE,
            receipt_id uuid NOT NULL REFERENCES accounting.documents(id),
            reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 500),
            created_by text NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
            posted_by text, posted_at timestamptz, cancelled_by text, cancelled_at timestamptz,
            CHECK (receipt_id <> document_id)
        );
        CREATE INDEX supplier_returns_receipt ON accounting.supplier_returns(receipt_id,document_id);
        CREATE TABLE accounting.supplier_return_lines (
            document_id uuid NOT NULL REFERENCES accounting.supplier_returns(document_id) ON DELETE CASCADE,
            source_position integer NOT NULL CHECK (source_position > 0),
            quantity numeric NOT NULL CHECK (quantity > 0 AND round(quantity,3) = quantity),
            amount numeric NOT NULL CHECK (amount >= 0 AND round(amount,2) = amount),
            PRIMARY KEY(document_id,source_position)
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM accounting.supplier_returns) THEN
                RAISE EXCEPTION 'Supplier return documents exist; restore a pre-migration backup to roll back.';
            END IF;
        END $$;
        DROP TABLE accounting.supplier_return_lines,accounting.supplier_returns;
        DROP SEQUENCE accounting.supplier_return_numbers;
        """);
}
