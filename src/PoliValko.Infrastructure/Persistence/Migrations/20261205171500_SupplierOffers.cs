using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261205171500_SupplierOffers")]
public sealed class SupplierOffers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.supplier_offers (
            id uuid PRIMARY KEY,
            partner_id uuid NOT NULL REFERENCES accounting.partners(id) ON DELETE CASCADE,
            product_id uuid NOT NULL REFERENCES catalog.products(id) ON DELETE CASCADE,
            supplier_sku text NULL,
            supplier_name text NULL,
            purchase_price numeric(14,2) NOT NULL CHECK (purchase_price >= 0 AND purchase_price = round(purchase_price, 2)),
            stock_quantity numeric(14,3) NOT NULL DEFAULT 0 CHECK (stock_quantity >= 0 AND stock_quantity = round(stock_quantity, 3)),
            lead_time_days integer NULL CHECK (lead_time_days IS NULL OR (lead_time_days >= 0 AND lead_time_days <= 365)),
            note text NULL,
            updated_at timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT uq_supplier_offers_partner_product UNIQUE (partner_id, product_id)
        );
        CREATE INDEX ix_supplier_offers_product
            ON accounting.supplier_offers (product_id, stock_quantity DESC, purchase_price ASC);
        CREATE INDEX ix_supplier_offers_partner_sku
            ON accounting.supplier_offers (partner_id, lower(supplier_sku))
            WHERE supplier_sku IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE IF EXISTS accounting.supplier_offers;
        """);
}
