using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261202230000_OrganizationTaxProfiles")]
public sealed class OrganizationTaxProfiles : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.organization_tax_profiles (
            org_id uuid NOT NULL REFERENCES accounting.references(id),
            id uuid NOT NULL, effective_from date NOT NULL,
            country text NOT NULL CHECK (country ~ '^[A-Z]{2}$'),
            legal_form text NOT NULL CHECK (length(legal_form) BETWEEN 1 AND 120),
            tax_regime text NOT NULL CHECK (length(tax_regime) BETWEEN 1 AND 160),
            vat_status text NOT NULL CHECK (vat_status IN ('registered','unregistered','unknown')),
            revision uuid NOT NULL,
            PRIMARY KEY (org_id,id), UNIQUE (org_id,effective_from)
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE accounting.organization_tax_profiles;");
}
