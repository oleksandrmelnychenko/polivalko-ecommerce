using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261214090000_ProductImportExclusions")]
public sealed class ProductImportExclusions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE catalog.deleted_products (
            navkolo_id text PRIMARY KEY,
            sku text NOT NULL,
            deleted_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE VIEW catalog.import_exclusions AS
            SELECT navkolo_id, sku FROM catalog.deleted_products
            UNION ALL
            SELECT navkolo_id, sku FROM catalog.products WHERE is_archived;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP VIEW catalog.import_exclusions;
        DROP TABLE catalog.deleted_products;
        """);
}
