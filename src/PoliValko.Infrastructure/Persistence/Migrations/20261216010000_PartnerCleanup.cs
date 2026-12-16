using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261216010000_PartnerCleanup")]
public sealed class PartnerCleanup : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE accounting.partners ADD COLUMN archived_at timestamptz;
        CREATE TABLE accounting.partner_import_exclusions (
            source_account text NOT NULL, source_id text NOT NULL,
            excluded_at timestamptz NOT NULL DEFAULT now(),
            PRIMARY KEY(source_account,source_id)
        );

        -- Both nightly DNTrade sync and the legacy archive copy function insert into this table.
        CREATE FUNCTION accounting.skip_excluded_partner() RETURNS trigger LANGUAGE plpgsql AS $guard$
        BEGIN
            IF EXISTS (SELECT 1 FROM accounting.partner_import_exclusions
                       WHERE source_account=NEW.source_account AND source_id=lower(NEW.source_id)) THEN
                RETURN NULL;
            END IF;
            RETURN NEW;
        END; $guard$;
        CREATE TRIGGER skip_excluded_partner BEFORE INSERT ON accounting.partners
            FOR EACH ROW WHEN (NEW.source_account <> 'polivalko-native')
            EXECUTE FUNCTION accounting.skip_excluded_partner();
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER skip_excluded_partner ON accounting.partners;
        DROP FUNCTION accounting.skip_excluded_partner();
        DROP TABLE accounting.partner_import_exclusions;
        ALTER TABLE accounting.partners DROP COLUMN archived_at;
        """);
}
