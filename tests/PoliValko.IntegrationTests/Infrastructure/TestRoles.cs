using System.Net;
using System.Net.Http.Json;
using PoliValko.Identity.Features.Roles;
using PoliValko.Identity.Features.Staff;
using PoliValko.Infrastructure.Security;

namespace PoliValko.IntegrationTests;

internal static class TestRoles
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<HttpClient> LoginWithPermissionsAsync(ApiFactory api, HttpClient admin, params string[] permissions) =>
        LoginAsync(api, admin, permissions, legacy: false);

    public static Task<HttpClient> LoginWithLegacyPermissionsAsync(ApiFactory api, HttpClient admin, params string[] permissions) =>
        LoginAsync(api, admin, permissions, legacy: true);

    private static async Task<HttpClient> LoginAsync(ApiFactory api, HttpClient admin, string[] permissions, bool legacy)
    {
        var role = await (await admin.PostAsJsonAsync(
                "/api/v1/console/roles",
                new SaveStaffRoleRequest($"Тест {Guid.NewGuid():N}"[..20], null, null),
                Ct))
            .ReadAsync<StaffRoleDto>(HttpStatusCode.Created);
        if (legacy)
        {
            // Simulate grants saved before reports and finances became administrator-only.
            await api.WithDbAsync(async db =>
            {
                db.RolePermissions.AddRange(permissions.Distinct().Select(key => new StaffRolePermission { RoleId = role.Id, Key = key }));
                await db.SaveChangesAsync(Ct);
                return true;
            });
        }
        else
        {
            await (await admin.PutAsJsonAsync(
                    $"/api/v1/console/roles/{role.Id}/permissions",
                    new UpdateRolePermissionsRequest(0, permissions),
                    Ct))
                .ReadAsync<RolePermissionsDto>();
        }
        var email = $"role-{Guid.NewGuid():N}@tests.polivalko.local";
        await (await admin.PostAsJsonAsync("/api/v1/console/users", new CreateStaffUserRequest(email, $"Працівник з роллю {Guid.NewGuid():N}", role.Id, ApiFactory.TestPassword), Ct))
            .ReadAsync<StaffUserDto>(HttpStatusCode.Created);
        return await Staff.LoginAsync(api, email);
    }
}
