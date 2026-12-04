using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261204160000_DirectCashExpenses")]
public sealed class DirectCashExpenses : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.direct_expenses (
            id uuid PRIMARY KEY,
            day date NOT NULL,
            amount numeric(14,2) NOT NULL CHECK (amount > 0 AND amount = round(amount, 2)),
            expense_category_id uuid NULL REFERENCES accounting.expense_categories(id),
            category text NULL,
            org_id uuid NULL REFERENCES accounting.references(id),
            payment_source text NOT NULL DEFAULT 'cash_direct' CHECK (payment_source IN ('cash_direct')),
            reference text NOT NULL,
            note text NULL,
            created_by text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_direct_expenses_day
            ON accounting.direct_expenses (day DESC, created_at DESC, id DESC);
        CREATE INDEX ix_direct_expenses_category
            ON accounting.direct_expenses (expense_category_id)
            WHERE expense_category_id IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE IF EXISTS accounting.direct_expenses;
        """);
}
