using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261214190000_OrderInvoiceRequest")]
public sealed class OrderInvoiceRequest : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE ordering.orders
            ADD COLUMN invoice_requested boolean NOT NULL DEFAULT false,
            ADD COLUMN invoice_sent_at timestamptz;
        CREATE INDEX ix_orders_invoice_pending ON ordering.orders(created_at)
            WHERE invoice_requested AND invoice_sent_at IS NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE ordering.orders DROP COLUMN invoice_sent_at, DROP COLUMN invoice_requested;
        """);
}
