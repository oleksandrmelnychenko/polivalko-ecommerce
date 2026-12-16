using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261216021000_BuchaStorePhone")]
public sealed class SeparateBuchaStorePhone : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE content.contacts ADD COLUMN bucha_phone varchar(30);
        UPDATE content.contacts
        SET updated_at = now(), bucha_phone = '+38 (063) 818-52-22',
            address = regexp_replace(address, '[,; ]*тел[.]?\s*[+]38\s*[(]063[)]-818-52-22\s*$', '', 'i')
        WHERE id = 1 AND address ~* 'тел[.]?\s*[+]38\s*[(]063[)]-818-52-22\s*$';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE content.contacts SET address = concat_ws(', ', nullif(address, ''), 'тел. ' || bucha_phone)
        WHERE bucha_phone IS NOT NULL;
        ALTER TABLE content.contacts DROP COLUMN bucha_phone;
        """);
}
