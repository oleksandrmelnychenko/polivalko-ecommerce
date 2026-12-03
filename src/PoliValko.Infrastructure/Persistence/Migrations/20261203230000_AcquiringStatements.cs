using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261203230000_AcquiringStatements")]
public sealed class AcquiringStatements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.payout_statements (
            id uuid PRIMARY KEY, account_id uuid NOT NULL REFERENCES accounting.money_accounts(id),
            reference text NOT NULL, day date NOT NULL, net numeric(18,2) NOT NULL, fingerprint text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now(), created_by text NOT NULL,
            UNIQUE(account_id,reference)
        );
        CREATE TABLE accounting.payout_lines (
            transaction_id uuid PRIMARY KEY CONSTRAINT fk_payout_line_transaction REFERENCES accounting.money_transactions(id),
            statement_id uuid NOT NULL REFERENCES accounting.payout_statements(id)
        );
        CREATE INDEX ix_payout_lines_statement ON accounting.payout_lines(statement_id);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE accounting.payout_lines;
        DROP TABLE accounting.payout_statements;
        """);
}
