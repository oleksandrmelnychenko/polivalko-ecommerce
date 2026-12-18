using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261218141000_ProductBundles")]
public sealed class ProductBundles : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE catalog.products ADD COLUMN is_bundle boolean NOT NULL DEFAULT false;
        CREATE TABLE catalog.bundle_parts (
          bundle_id uuid NOT NULL REFERENCES catalog.products(id) ON DELETE RESTRICT,
          part_id uuid NOT NULL REFERENCES catalog.products(id) ON DELETE RESTRICT,
          units integer NOT NULL CHECK (units BETWEEN 1 AND 999),
          frozen boolean NOT NULL DEFAULT false,
          PRIMARY KEY (bundle_id, part_id),
          CHECK (bundle_id <> part_id)
        );
        CREATE INDEX ix_bundle_part ON catalog.bundle_parts (part_id);
        CREATE FUNCTION catalog.bundle_stock(parent uuid) RETURNS numeric
        LANGUAGE sql STABLE AS $$
          SELECT coalesce(min(CASE WHEN p.is_visible AND NOT p.is_archived AND NOT p.is_bundle
              AND s.availability_mode <> 'force_out_of_stock'
            THEN greatest(0, floor((s.quantity - s.reserved_quantity) / b.units))
            ELSE 0 END), 0)
          FROM catalog.bundle_parts b
          JOIN catalog.products p ON p.id = b.part_id
          LEFT JOIN catalog.product_stock s ON s.product_id = b.part_id
          WHERE b.bundle_id = parent;
        $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP FUNCTION catalog.bundle_stock(uuid);
        DROP TABLE catalog.bundle_parts;
        ALTER TABLE catalog.products DROP COLUMN is_bundle;
        """);
}
