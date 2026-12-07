using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261207151500_HybridSupplierAvailabilityAndCrossDock")]
public sealed class HybridSupplierAvailabilityAndCrossDock : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE catalog.product_stock
            ADD COLUMN availability_mode varchar(32) NOT NULL DEFAULT 'auto',
            ADD CONSTRAINT ck_product_stock_availability_mode
                CHECK (availability_mode IN ('auto', 'warehouse_only', 'force_in_stock', 'force_out_of_stock'));

        ALTER TABLE catalog.stock_reservations
            ADD COLUMN shortage_quantity integer NOT NULL DEFAULT 0,
            ADD CONSTRAINT ck_stock_reservations_quantity_non_negative CHECK (quantity >= 0),
            ADD CONSTRAINT ck_stock_reservations_shortage_non_negative CHECK (shortage_quantity >= 0);

        CREATE INDEX ix_stock_reservations_shortage
            ON catalog.stock_reservations (product_id, created_at, order_id)
            WHERE NOT released AND NOT consumed AND shortage_quantity > 0;

        CREATE TABLE accounting.supplier_shop_settings (
            partner_id uuid PRIMARY KEY REFERENCES accounting.partners(id) ON DELETE CASCADE,
            shop_enabled boolean NOT NULL DEFAULT false,
            min_stock_quantity numeric(14,3) NOT NULL DEFAULT 1 CHECK (min_stock_quantity >= 0),
            freshness_days integer NULL CHECK (freshness_days IS NULL OR freshness_days > 0),
            default_lead_time_days integer NULL CHECK (default_lead_time_days IS NULL OR default_lead_time_days > 0),
            updated_at timestamptz NOT NULL DEFAULT now()
        );

        ALTER TABLE accounting.supplier_offers
            ADD COLUMN is_disabled boolean NOT NULL DEFAULT false;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE accounting.supplier_offers
            DROP COLUMN IF EXISTS is_disabled;

        DROP TABLE IF EXISTS accounting.supplier_shop_settings;

        DROP INDEX IF EXISTS catalog.ix_stock_reservations_shortage;

        ALTER TABLE catalog.stock_reservations
            DROP CONSTRAINT IF EXISTS ck_stock_reservations_shortage_non_negative,
            DROP CONSTRAINT IF EXISTS ck_stock_reservations_quantity_non_negative,
            DROP COLUMN IF EXISTS shortage_quantity;

        ALTER TABLE catalog.product_stock
            DROP CONSTRAINT IF EXISTS ck_product_stock_availability_mode,
            DROP COLUMN IF EXISTS availability_mode;
        """);
}
