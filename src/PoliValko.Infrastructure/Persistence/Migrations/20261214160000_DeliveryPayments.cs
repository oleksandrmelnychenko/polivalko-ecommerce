using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261214160000_DeliveryPayments")]
public sealed class DeliveryPayments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ordering.waybill_requests (
            order_id uuid PRIMARY KEY REFERENCES ordering.orders(id),
            created_at timestamptz NOT NULL DEFAULT now(),
            manager text NOT NULL,
            cod numeric(18,2) NOT NULL,
            number text UNIQUE
        );
        CREATE TABLE ordering.card_deposits (
            payment_id uuid PRIMARY KEY,
            order_id uuid NOT NULL REFERENCES ordering.orders(id),
            amount numeric(18,2) NOT NULL CHECK (amount >= 0)
        );
        CREATE INDEX ix_card_deposits_order ON ordering.card_deposits(order_id);
        CREATE VIEW ordering.order_receipts AS
            SELECT order_id, amount FROM ordering.order_manual_payments
            UNION ALL
            SELECT order_id, amount FROM ordering.card_deposits WHERE amount > 0;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE ordering.waybill_requests;
        DROP VIEW ordering.order_receipts;
        DROP TABLE ordering.card_deposits;
        """);
}
