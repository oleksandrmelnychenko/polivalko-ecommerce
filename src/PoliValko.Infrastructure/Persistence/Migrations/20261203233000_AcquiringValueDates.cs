using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261203233000_AcquiringValueDates")]
public sealed class AcquiringValueDates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE VIEW accounting.money_value_dates AS
        SELECT t.*, CASE WHEN p.payment_id IS NOT NULL OR r.id IS NOT NULL
                         THEN s.day ELSE t.day END AS value_day
        FROM accounting.money_transactions t
        LEFT JOIN accounting.card_payment_sources p ON p.payment_id=t.order_payment_id
        LEFT JOIN ordering.order_refunds r ON r.id=t.order_refund_id AND r.method='Provider'
        LEFT JOIN accounting.payout_lines l ON l.transaction_id=t.id
        LEFT JOIN accounting.payout_statements s ON s.id=l.statement_id;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP VIEW accounting.money_value_dates;");
}
