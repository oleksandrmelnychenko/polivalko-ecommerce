using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261212163000_AddRefundCancelOrderOnSuccess")]
public sealed class AddRefundCancelOrderOnSuccess : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "cancel_order_on_success",
            schema: "ordering",
            table: "order_refunds",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "cancel_order_on_success",
            schema: "ordering",
            table: "order_refunds");
    }
}
