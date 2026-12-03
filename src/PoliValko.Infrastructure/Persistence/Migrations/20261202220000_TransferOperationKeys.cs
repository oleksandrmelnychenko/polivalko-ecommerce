using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261202220000_TransferOperationKeys")]
public sealed class TransferOperationKeys : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE accounting.settlement_operation_keys DROP CONSTRAINT settlement_operation_keys_kind_check,
            ADD CONSTRAINT settlement_operation_keys_kind_check CHECK (kind IN ('payment','offset','transfer'));
        INSERT INTO accounting.settlement_operation_keys(kind,id)
        SELECT 'transfer',transfer_pair_id FROM accounting.money_transactions WHERE transfer_pair_id IS NOT NULL
        UNION
        SELECT 'transfer',entity_id::uuid FROM integration.audit_log
        WHERE action='accounting.money_transfer_created'
          AND entity_id ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
        ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM accounting.settlement_operation_keys WHERE kind='transfer';
        ALTER TABLE accounting.settlement_operation_keys DROP CONSTRAINT settlement_operation_keys_kind_check,
            ADD CONSTRAINT settlement_operation_keys_kind_check CHECK (kind IN ('payment','offset'));
        """);
}
