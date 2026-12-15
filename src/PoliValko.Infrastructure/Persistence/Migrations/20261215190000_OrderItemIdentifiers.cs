using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261215190000_OrderItemIdentifiers")]
public sealed class OrderItemIdentifiers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE ordering.order_items ADD COLUMN internal_code text, ADD COLUMN supplier_sku text;");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE ordering.order_items DROP COLUMN internal_code, DROP COLUMN supplier_sku;");
}
