using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261208130000_ReconcileLegacyStockReservations")]
public sealed class ReconcileLegacyStockReservations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        WITH leaked AS (
            UPDATE catalog.stock_reservations
            SET released = true
            WHERE consumed = true AND released = false
            RETURNING product_id, quantity
        ),
        totals AS (
            SELECT product_id, SUM(quantity)::numeric(14,3) AS qty
            FROM leaked
            GROUP BY product_id
        )
        UPDATE catalog.product_stock ps
        SET reserved_quantity = GREATEST(0::numeric(14,3), ps.reserved_quantity - t.qty),
            updated_at = now()
        FROM totals t
        WHERE ps.product_id = t.product_id;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Idempotent data-repair migration; intentionally irreversible.
    }
}
