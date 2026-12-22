using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261222190000_ManagerPosSales")]
public sealed class ManagerPosSales : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- Preserve point-of-sale access only where the role previously had payment rights.
        INSERT INTO identity.role_permissions (role_id, key)
        SELECT r.id, 'pos.sales.record'
        FROM identity.roles r JOIN identity.role_permissions p ON p.role_id = r.id
        WHERE r.is_system AND r.normalized_name = 'MANAGER' AND p.key = 'accounting.payments.record'
        ON CONFLICT DO NOTHING;

        DELETE FROM identity.role_permissions p USING identity.roles r
        WHERE r.id = p.role_id AND r.is_system AND r.normalized_name = 'MANAGER'
          AND p.key IN ('accounting.payments.record', 'orders.refund.create');

        UPDATE identity.roles SET permissions_version = permissions_version + 1
        WHERE is_system AND normalized_name = 'MANAGER' AND permissions_version > 0;
        """);

    // A rollback must never silently grant general payment or refund rights.
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM identity.role_permissions p USING identity.roles r
        WHERE r.id = p.role_id AND r.is_system AND r.normalized_name = 'MANAGER'
          AND p.key = 'pos.sales.record';
        """);
}
