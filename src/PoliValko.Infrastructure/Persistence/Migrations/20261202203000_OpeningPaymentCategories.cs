using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261202203000_OpeningPaymentCategories")]
public sealed class OpeningPaymentCategories : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        Rename(migrationBuilder, "Оплата початкового боргу (від клієнта)", "Надходження за початковим боргом",
            "Оплата початкового боргу (постачальнику)", "Виплата за початковим боргом");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        Rename(migrationBuilder, "Надходження за початковим боргом", "Оплата початкового боргу (від клієнта)",
            "Виплата за початковим боргом", "Оплата початкового боргу (постачальнику)");

    private static void Rename(MigrationBuilder migrationBuilder, string oldIncome, string newIncome,
        string oldExpense, string newExpense) => migrationBuilder.Sql($"""
        UPDATE accounting.money_transactions t
        SET category = CASE WHEN t.amount > 0 THEN '{newIncome}' ELSE '{newExpense}' END
        FROM accounting.invoice_payments p
        WHERE t.kind = 'invoice_payment' AND t.invoice_payment_id = p.id AND p.opening_id IS NOT NULL
          AND ((t.amount > 0 AND t.category = '{oldIncome}') OR (t.amount < 0 AND t.category = '{oldExpense}'));
        """);
}
