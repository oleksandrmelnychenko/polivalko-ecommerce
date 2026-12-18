using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261218180000_ProductDeliveryRestriction")]
public sealed class ProductDeliveryRestriction : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE catalog.products ADD COLUMN delivery_restriction text NOT NULL DEFAULT 'standard'
            CHECK (delivery_restriction IN ('standard', 'no_postomat', 'pickup_only'));
        ALTER TABLE ordering.orders ADD COLUMN is_postomat boolean NOT NULL DEFAULT false;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE ordering.orders DROP COLUMN is_postomat;
        ALTER TABLE catalog.products DROP COLUMN delivery_restriction;
        """);
}
