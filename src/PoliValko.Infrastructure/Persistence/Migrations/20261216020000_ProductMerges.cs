using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261216020000_ProductMerges")]
public sealed class ProductMerges : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE catalog.product_merges (
            duplicate_id uuid PRIMARY KEY REFERENCES catalog.products(id) ON DELETE RESTRICT,
            primary_id uuid NOT NULL REFERENCES catalog.products(id) ON DELETE RESTRICT,
            old_code text,
            old_sku text NOT NULL,
            merged_at timestamptz NOT NULL DEFAULT now(),
            CHECK (primary_id <> duplicate_id)
        );
        CREATE INDEX product_merges_primary ON catalog.product_merges(primary_id);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE catalog.product_merges;");
}
