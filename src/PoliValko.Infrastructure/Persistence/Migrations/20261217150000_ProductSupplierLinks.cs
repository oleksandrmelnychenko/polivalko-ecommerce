using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261217150000_ProductSupplierLinks")]
public sealed class ProductSupplierLinks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.product_supplier_links (
            id uuid PRIMARY KEY,
            product_id uuid REFERENCES catalog.products(id) ON DELETE RESTRICT,
            dntrade_ref uuid,
            product_code text NOT NULL,
            product_name text NOT NULL,
            partner_id uuid NOT NULL REFERENCES accounting.partners(id) ON DELETE RESTRICT,
            effective_day date NOT NULL,
            document_reference text NOT NULL CHECK (length(btrim(document_reference)) BETWEEN 1 AND 200),
            created_at timestamptz NOT NULL DEFAULT now(),
            revoked_at timestamptz,
            CHECK (num_nonnulls(product_id, dntrade_ref) = 1),
            CHECK (dntrade_ref IS NULL OR product_code <> '')
        );
        CREATE UNIQUE INDEX product_supplier_links_catalog_day
            ON accounting.product_supplier_links(product_id, effective_day)
            WHERE revoked_at IS NULL AND product_id IS NOT NULL;
        CREATE UNIQUE INDEX product_supplier_links_archive_day
            ON accounting.product_supplier_links(dntrade_ref, effective_day)
            WHERE revoked_at IS NULL AND dntrade_ref IS NOT NULL;
        CREATE INDEX product_supplier_links_partner ON accounting.product_supplier_links(partner_id);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE accounting.product_supplier_links;");
}
