using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261209120000_AddProductEditTracking")]
public sealed class AddProductEditTracking : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE catalog.products
            ADD COLUMN IF NOT EXISTS edited_at timestamp with time zone NULL,
            ADD COLUMN IF NOT EXISTS edited_by character varying(200) NULL;

        CREATE INDEX IF NOT EXISTS ix_products_edited_at
            ON catalog.products (edited_at);

        -- Backfill historical manual product/image edits from the audit log (excluding system actors).
        UPDATE catalog.products p
        SET edited_at = latest.at,
            edited_by = latest.actor
        FROM (
            SELECT DISTINCT ON (entity_id)
                entity_id,
                at,
                actor
            FROM integration.audit_log
            WHERE entity_type = 'Product'
              AND action IN ('catalog.product_updated', 'catalog.product_image_added', 'catalog.product_image_deleted')
              AND entity_id IS NOT NULL
              AND actor <> 'Система'
            ORDER BY entity_id, at DESC
        ) latest
        WHERE p.sku = latest.entity_id
          AND p.edited_at IS NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP INDEX IF EXISTS catalog.ix_products_edited_at;

        ALTER TABLE catalog.products
            DROP COLUMN IF EXISTS edited_by,
            DROP COLUMN IF EXISTS edited_at;
        """);
}
