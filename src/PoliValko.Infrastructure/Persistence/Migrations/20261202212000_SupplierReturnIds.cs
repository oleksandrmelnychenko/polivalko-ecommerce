using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261202212000_SupplierReturnIds")]
public sealed class SupplierReturnIds : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.supplier_return_ids (id uuid PRIMARY KEY);
        INSERT INTO accounting.supplier_return_ids(id)
        SELECT document_id FROM accounting.supplier_returns
        UNION
        SELECT entity_id::uuid FROM integration.audit_log
        WHERE action='accounting.supplier_return_deleted' AND entity_type='AccountingDocument'
          AND entity_id ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE accounting.supplier_return_ids;");
}
