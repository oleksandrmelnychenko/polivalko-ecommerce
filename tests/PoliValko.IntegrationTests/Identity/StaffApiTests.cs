using System.Net;
using System.Net.Http.Json;
using PoliValko.Identity.Features.Auth;
using PoliValko.Identity.Features.Staff;

namespace PoliValko.IntegrationTests;

public sealed class StaffApiTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admin_manages_staff_and_lock_blocks_login()
    {
        var admin = await Staff.AdminAsync(api);
        var email = $"new-{Guid.NewGuid():N}@tests.polivalko.local";
        var managerRole = await Staff.RoleIdAsync(admin, "Менеджер");

        var taken = await admin.PostAsJsonAsync(
            "/api/v1/console/users",
            new CreateStaffUserRequest($"twin-{Guid.NewGuid():N}@tests.polivalko.local", "адмін тестовий", managerRole, ApiFactory.TestPassword),
            Ct);
        taken.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await taken.Content.ReadAsStringAsync(Ct)).ShouldContain("displayName");

        var weak = await admin.PostAsJsonAsync("/api/v1/console/users", new CreateStaffUserRequest(email, "Новий Менеджер", managerRole, "short"), Ct);
        weak.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var user = await (await admin.PostAsJsonAsync("/api/v1/console/users", new CreateStaffUserRequest(email, "Новий Менеджер", managerRole, ApiFactory.TestPassword), Ct))
            .ReadAsync<StaffUserDto>(HttpStatusCode.Created);
        user.RoleName.ShouldBe("Менеджер");

        var newcomer = await Staff.LoginAsync(api, email);
        (await newcomer.GetAsync("/api/v1/console/users", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var locked = await (await admin.PostAsJsonAsync($"/api/v1/console/users/{user.Id}/lock", new LockStaffUserRequest(true), Ct)).ReadAsync<StaffUserDto>();
        locked.LockedOut.ShouldBeTrue();
        var login = await api.CreateClient().PostAsJsonAsync("/api/v1/console/auth/login", new LoginRequest(email, ApiFactory.TestPassword), Ct);
        login.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var me = await admin.GetFromJsonAsync<List<StaffUserDto>>("/api/v1/console/users", TestJson.Options, Ct);
        var self = me!.Single(u => u.Email == ApiFactory.AdminEmail);
        (await admin.PostAsJsonAsync($"/api/v1/console/users/{self.Id}/lock", new LockStaffUserRequest(true), Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PutAsJsonAsync($"/api/v1/console/users/{self.Id}", new UpdateStaffUserRequest("Адмін Тестовий", managerRole), Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Multiple_managers_can_share_work_email_with_distinct_logins()
    {
        var admin = await Staff.AdminAsync(api);
        var managerRole = await Staff.RoleIdAsync(admin, "Менеджер");
        var sharedEmail = $"shop-{Guid.NewGuid():N}@polivalko.local";
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var loginA = $"manager_a_{suffix}";
        var loginB = $"manager_b_{suffix}";

        var userA = await (await admin.PostAsJsonAsync(
                "/api/v1/console/users",
                new CreateStaffUserRequest(sharedEmail, $"Менеджер А {suffix}", managerRole, ApiFactory.TestPassword, null, loginA),
                Ct))
            .ReadAsync<StaffUserDto>(HttpStatusCode.Created);
        userA.Email.ShouldBe(sharedEmail);
        userA.UserName.ShouldBe(loginA);

        var userB = await (await admin.PostAsJsonAsync(
                "/api/v1/console/users",
                new CreateStaffUserRequest(sharedEmail, $"Менеджер Б {suffix}", managerRole, ApiFactory.TestPassword, null, loginB),
                Ct))
            .ReadAsync<StaffUserDto>(HttpStatusCode.Created);
        userB.Email.ShouldBe(sharedEmail);
        userB.UserName.ShouldBe(loginB);

        // Duplicate login is rejected
        var dupLogin = await admin.PostAsJsonAsync(
            "/api/v1/console/users",
            new CreateStaffUserRequest(sharedEmail, $"Менеджер В {suffix}", managerRole, ApiFactory.TestPassword, null, loginA),
            Ct);
        dupLogin.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await dupLogin.Content.ReadAsStringAsync(Ct)).ShouldContain("userName");

        // Each manager can sign in using their personal login
        var clientA = await Staff.LoginAsync(api, loginA);
        var meA = await clientA.GetFromJsonAsync<StaffMeDto>("/api/v1/console/auth/me", TestJson.Options, Ct);
        meA!.Id.ShouldBe(userA.Id);
        meA.UserName.ShouldBe(loginA);
        meA.Email.ShouldBe(sharedEmail);

        var clientB = await Staff.LoginAsync(api, loginB);
        var meB = await clientB.GetFromJsonAsync<StaffMeDto>("/api/v1/console/auth/me", TestJson.Options, Ct);
        meB!.Id.ShouldBe(userB.Id);
        meB.UserName.ShouldBe(loginB);

        // Shared email alone is ambiguous and prompts to use personal login
        var ambiguous = await api.CreateClient().PostAsJsonAsync(
            "/api/v1/console/auth/login",
            new LoginRequest(sharedEmail, ApiFactory.TestPassword),
            Ct);
        ambiguous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ambiguous.ProblemCodeAsync()).ShouldBe("auth.ambiguous_email");
    }
}
