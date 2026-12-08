using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261208120000_AlignStoreSchedule")]
public sealed class AlignStoreSchedule : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE content.contacts
        SET schedule = 'Пн–Сб 09:00–18:00, Нд 10:00–17:00'
        WHERE id = 1 AND schedule = 'Пн–Сб 09:00–17:30, Нд — вихідний';

        UPDATE delivery.pickup_points
        SET schedule = 'Пн–Сб 09:00–18:00, Нд 10:00–17:00'
        WHERE code = 'bucha-store' AND schedule = 'Пн–Сб 09:00–17:30, Нд — вихідний';
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Preserve editable store schedule on rollback.
    }
}
