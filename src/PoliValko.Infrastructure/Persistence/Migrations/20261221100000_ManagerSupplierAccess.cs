using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261221100000_ManagerSupplierAccess")]
public sealed class ManagerSupplierAccess : Migration
{
    // Seed handles new databases. Existing customized roles must keep all unrelated choices.
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions (role_id, key)
        SELECT r.id, p.key FROM identity.roles r
        CROSS JOIN (VALUES ('accounting.suppliers.purchasing'),
                           ('accounting.trade.manage'),
                           ('accounting.suppliers.movement'),
                           ('finance.expenses.create'),
                           ('catalog.prices.adjust'),
                           ('catalog.products.history')) AS p(key)
        WHERE r.is_system AND r.normalized_name = 'MANAGER'
        ON CONFLICT DO NOTHING;
        UPDATE identity.roles SET permissions_version = permissions_version + 1
        WHERE is_system AND normalized_name = 'MANAGER' AND permissions_version > 0;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM identity.role_permissions p USING identity.roles r
        WHERE r.id = p.role_id AND r.is_system AND r.normalized_name = 'MANAGER'
          AND p.key IN ('accounting.suppliers.purchasing',
                         'accounting.trade.manage',
                         'accounting.suppliers.movement',
                         'finance.expenses.create',
                         'catalog.prices.adjust',
                         'catalog.products.history');
        """);
}
