using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261202190000_SettlementOperationKeys")]
public sealed class SettlementOperationKeys : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.settlement_operation_keys (
            kind text NOT NULL CHECK (kind IN ('payment','offset')),
            id uuid NOT NULL,
            PRIMARY KEY (kind,id)
        );
        INSERT INTO accounting.settlement_operation_keys(kind,id)
        SELECT 'payment',id FROM accounting.invoice_payments
        UNION ALL SELECT 'offset',id FROM accounting.settlement_offsets;
        INSERT INTO accounting.settlement_operation_keys(kind,id)
        SELECT kind,operation_id::uuid FROM (
            SELECT 'payment' AS kind,details->>'id' AS operation_id FROM integration.audit_log
            WHERE action IN ('accounting.payment_recorded','accounting.payment_deleted')
            UNION ALL
            SELECT 'offset',entity_id FROM integration.audit_log
            WHERE action IN ('accounting.settlement_offset_created','accounting.settlement_offset_deleted')
        ) history
        WHERE operation_id ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
        ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE accounting.settlement_operation_keys;");
}
