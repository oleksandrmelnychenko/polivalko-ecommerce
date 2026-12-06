using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261206130000_OutgoingInvoiceNumbers")]
public sealed class OutgoingInvoiceNumbers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SEQUENCE IF NOT EXISTS accounting.outgoing_invoice_numbers;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP SEQUENCE IF EXISTS accounting.outgoing_invoice_numbers;
        """);
}
