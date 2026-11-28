using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261128230000_OrderBankTransferAndManualPayments")]
public sealed class OrderBankTransferAndManualPayments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ordering.order_manual_payments (
            id uuid PRIMARY KEY,
            order_id uuid NOT NULL REFERENCES ordering.orders(id) ON DELETE CASCADE,
            day date NOT NULL,
            amount numeric(12,2) NOT NULL CHECK (amount > 0 AND amount = round(amount, 2)),
            method text NOT NULL CHECK (method IN ('cash', 'bank')),
            account_id uuid NULL REFERENCES accounting.money_accounts(id),
            account_title text NOT NULL,
            reference text NOT NULL,
            recorded_by text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_order_manual_payments_order
            ON ordering.order_manual_payments (order_id, day, created_at, id);
        CREATE INDEX ix_order_manual_payments_account
            ON ordering.order_manual_payments (account_id) WHERE account_id IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE IF EXISTS ordering.order_manual_payments;
        """);
}
