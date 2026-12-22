using System.Net;
using System.Net.Http.Json;
using PoliValko.Console.Features.Search;
using PoliValko.Identity.Features.Permissions;
using PoliValko.Identity.Features.Roles;
using PoliValko.Identity.Features.Staff;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.IntegrationTests;

public sealed class RoleApiTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Catalog_and_own_permissions_reflect_the_role()
    {
        var admin = await Staff.AdminAsync(api);
        var catalog = await admin.ReadAsync<PermissionCatalogDto>("/api/v1/console/permissions/catalog");
        catalog.Version.ShouldBe(PermissionCatalog.Version);
        catalog.Permissions.Select(p => p.Key).ShouldBe(PermissionCatalog.AllKeys);

        var mine = await admin.ReadAsync<MyPermissionsDto>("/api/v1/console/permissions/me");
        mine.IsSuperuser.ShouldBeTrue();
        mine.RoleName.ShouldBe("Адміністратор");
        mine.PermissionKeys.ShouldBe(PermissionCatalog.AllKeys);

        var manager = await Staff.ManagerAsync(api);
        var managers = await manager.ReadAsync<MyPermissionsDto>("/api/v1/console/permissions/me");
        managers.IsSuperuser.ShouldBeFalse();
        managers.PermissionKeys.ShouldContain(PermissionKeys.OrdersView);
        managers.PermissionKeys.ShouldNotContain(PermissionKeys.StaffUsersManage);
        (await manager.GetAsync("/api/v1/console/roles", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Custom_role_limits_access_and_changes_apply_at_once()
    {
        var admin = await Staff.AdminAsync(api);
        var role = await (await admin.PostAsJsonAsync(
                "/api/v1/console/roles",
                new SaveStaffRoleRequest($"Склад {Guid.NewGuid():N}"[..20], "Лише замовлення", null),
                Ct))
            .ReadAsync<StaffRoleDto>(HttpStatusCode.Created);
        role.IsSystem.ShouldBeFalse();
        role.PermissionCount.ShouldBe(0);

        var protectedGrant = await admin.PutAsJsonAsync(
            $"/api/v1/console/roles/{role.Id}/permissions",
            new UpdateRolePermissionsRequest(0, [PermissionKeys.OrdersView, PermissionKeys.DashboardView]), Ct);
        protectedGrant.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await protectedGrant.ProblemCodeAsync()).ShouldBe("roles.admin_only");

        var granted = await (await admin.PutAsJsonAsync(
                $"/api/v1/console/roles/{role.Id}/permissions",
                new UpdateRolePermissionsRequest(0, [PermissionKeys.OrdersView]),
                Ct))
            .ReadAsync<RolePermissionsDto>();
        granted.Version.ShouldBe(1);
        granted.PermissionKeys.ShouldBe([PermissionKeys.OrdersView]);

        var email = $"store-{Guid.NewGuid():N}@tests.polivalko.local";
        await (await admin.PostAsJsonAsync("/api/v1/console/users", new CreateStaffUserRequest(email, "Комірник", role.Id, ApiFactory.TestPassword), Ct))
            .ReadAsync<StaffUserDto>(HttpStatusCode.Created);
        var storekeeper = await Staff.LoginAsync(api, email);

        (await storekeeper.GetAsync("/api/v1/console/orders", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await storekeeper.GetAsync("/api/v1/console/catalog/products", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await storekeeper.GetAsync("/api/v1/console/dashboard", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var search = await storekeeper.ReadAsync<ConsoleSearchDto>("/api/v1/console/search?q=лопата");
        search.Products.ShouldBeEmpty();

        await (await admin.PutAsJsonAsync(
                $"/api/v1/console/roles/{role.Id}/permissions",
                new UpdateRolePermissionsRequest(1, [PermissionKeys.OrdersView, PermissionKeys.ProductsView]),
                Ct))
            .ReadAsync<RolePermissionsDto>();
        (await storekeeper.GetAsync("/api/v1/console/catalog/products", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var stale = await admin.PutAsJsonAsync(
            $"/api/v1/console/roles/{role.Id}/permissions",
            new UpdateRolePermissionsRequest(1, [PermissionKeys.OrdersView]),
            Ct);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await stale.ProblemCodeAsync()).ShouldBe("roles.version_conflict");

        var unknown = await admin.PutAsJsonAsync(
            $"/api/v1/console/roles/{role.Id}/permissions",
            new UpdateRolePermissionsRequest(2, ["orders.everything"]),
            Ct);
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await unknown.ProblemCodeAsync()).ShouldBe("roles.unknown_permissions");
    }

    [Fact]
    public async Task Legacy_grants_and_copied_roles_cannot_expose_admin_figures()
    {
        using var admin = await Staff.AdminAsync(api);
        using var legacy = await TestRoles.LoginWithLegacyPermissionsAsync(api, admin, PermissionCatalog.AllKeys.ToArray());
        var mine = await legacy.ReadAsync<MyPermissionsDto>("/api/v1/console/permissions/me");
        mine.IsSuperuser.ShouldBeFalse();
        mine.PermissionKeys.ShouldBe(PermissionCatalog.AssignableKeys);

        var adminId = await Staff.RoleIdAsync(admin, "Адміністратор");
        var copy = await (await admin.PostAsJsonAsync("/api/v1/console/roles",
            new SaveStaffRoleRequest($"Копія {Guid.NewGuid():N}"[..20], null, adminId), Ct))
            .ReadAsync<StaffRoleDto>(HttpStatusCode.Created);
        var copied = await admin.ReadAsync<RolePermissionsDto>($"/api/v1/console/roles/{copy.Id}/permissions");
        copied.PermissionKeys.ShouldBe(PermissionCatalog.AssignableKeys);
        using var manager = await Staff.ManagerAsync(api);
        (await manager.GetAsync("/api/v1/console/accounting/accounts/options", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await legacy.GetAsync("/api/v1/console/accounting/accounts/options", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var staff in new[] { manager, legacy })
        {
            await AssertOperationalAccessAsync(staff);
        }
    }

    private static async Task AssertOperationalAccessAsync(HttpClient staff)
    {
        string[] hidden = ["dashboard", "summary", "reports/sales", "product-analytics", "business-analytics/report",
            "accounting/accounts", "accounting/expenses/report", "price-benchmarks/sites", "orders/export",
            "orders/activity", "orders/open-carts", "pos/x-report", "pos/cash-operations"];
        foreach (var route in hidden)
        {
            (await staff.GetAsync("/api/v1/console/" + route, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, route);
        }

        foreach (var route in new[] { "orders", "catalog/products", "customers" })
        {
            (await staff.GetAsync("/api/v1/console/" + route, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK, route);
        }
    }

    [Fact]
    public async Task System_and_used_roles_are_protected()
    {
        var admin = await Staff.AdminAsync(api);
        var adminRole = await Staff.RoleIdAsync(admin, "Адміністратор");
        var managerRole = await Staff.RoleIdAsync(admin, "Менеджер");

        var superuser = await admin.PutAsJsonAsync($"/api/v1/console/roles/{adminRole}/permissions", new UpdateRolePermissionsRequest(0, []), Ct);
        superuser.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await superuser.ProblemCodeAsync()).ShouldBe("roles.superuser");

        var system = await admin.DeleteAsync($"/api/v1/console/roles/{managerRole}", Ct);
        system.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await system.ProblemCodeAsync()).ShouldBe("roles.system");

        var role = await (await admin.PostAsJsonAsync(
                "/api/v1/console/roles",
                new SaveStaffRoleRequest($"Тимчасова {Guid.NewGuid():N}"[..24], null, managerRole),
                Ct))
            .ReadAsync<StaffRoleDto>(HttpStatusCode.Created);
        role.PermissionCount.ShouldBe(PermissionCatalog.ManagerDefaults.Count);

        var duplicate = await admin.PostAsJsonAsync("/api/v1/console/roles", new SaveStaffRoleRequest(role.Name.ToUpperInvariant(), null, null), Ct);
        duplicate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var email = $"temp-{Guid.NewGuid():N}@tests.polivalko.local";
        var user = await (await admin.PostAsJsonAsync("/api/v1/console/users", new CreateStaffUserRequest(email, "Тимчасовий", role.Id, ApiFactory.TestPassword), Ct))
            .ReadAsync<StaffUserDto>(HttpStatusCode.Created);

        var inUse = await admin.DeleteAsync($"/api/v1/console/roles/{role.Id}", Ct);
        inUse.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await inUse.ProblemCodeAsync()).ShouldBe("roles.in_use");

        await (await admin.PutAsJsonAsync($"/api/v1/console/users/{user.Id}", new UpdateStaffUserRequest("Тимчасовий", managerRole), Ct)).ReadAsync<StaffUserDto>();
        (await admin.DeleteAsync($"/api/v1/console/roles/{role.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Staff_without_a_right_cannot_grant_it()
    {
        var admin = await Staff.AdminAsync(api);
        var hr = await (await admin.PostAsJsonAsync("/api/v1/console/roles", new SaveStaffRoleRequest($"Кадри {Guid.NewGuid():N}"[..20], null, null), Ct))
            .ReadAsync<StaffRoleDto>(HttpStatusCode.Created);
        await (await admin.PutAsJsonAsync(
                $"/api/v1/console/roles/{hr.Id}/permissions",
                new UpdateRolePermissionsRequest(0, [PermissionKeys.StaffUsersManage, PermissionKeys.StaffRolesManage, PermissionKeys.OrdersView]),
                Ct))
            .ReadAsync<RolePermissionsDto>();
        var email = $"hr-{Guid.NewGuid():N}@tests.polivalko.local";
        await (await admin.PostAsJsonAsync("/api/v1/console/users", new CreateStaffUserRequest(email, "Кадровик", hr.Id, ApiFactory.TestPassword), Ct))
            .ReadAsync<StaffUserDto>(HttpStatusCode.Created);
        var officer = await Staff.LoginAsync(api, email);

        var role = await (await officer.PostAsJsonAsync("/api/v1/console/roles", new SaveStaffRoleRequest($"Нова {Guid.NewGuid():N}"[..20], null, null), Ct))
            .ReadAsync<StaffRoleDto>(HttpStatusCode.Created);
        var escalation = await officer.PutAsJsonAsync(
            $"/api/v1/console/roles/{role.Id}/permissions",
            new UpdateRolePermissionsRequest(0, [PermissionKeys.OrdersView, PermissionKeys.CatalogImportRun]),
            Ct);
        escalation.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await escalation.ProblemCodeAsync()).ShouldBe("roles.escalation");

        var adminRole = await Staff.RoleIdAsync(officer, "Адміністратор");
        var promote = await officer.PostAsJsonAsync(
            "/api/v1/console/users",
            new CreateStaffUserRequest($"boss-{Guid.NewGuid():N}@tests.polivalko.local", "Самопризначений", adminRole, ApiFactory.TestPassword),
            Ct);
        promote.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await promote.ProblemCodeAsync()).ShouldBe("staff.escalation");
    }

    [Fact]
    public async Task Seeded_cashier_and_warehouse_roles_restrict_finances_and_allow_operational_work()
    {
        var admin = await Staff.AdminAsync(api);
        var roles = await admin.ReadAsync<List<StaffRoleDto>>("/api/v1/console/roles");

        var cashierRole = roles.Single(r => r.Name == "Продавець / Касир");
        cashierRole.IsSystem.ShouldBeFalse();
        cashierRole.IsSuperuser.ShouldBeFalse();
        var cashierPerms = await admin.ReadAsync<RolePermissionsDto>($"/api/v1/console/roles/{cashierRole.Id}/permissions");
        cashierPerms.PermissionKeys.ShouldBe(PermissionCatalog.Order(PermissionCatalog.CashierDefaults));

        var warehouseRole = roles.Single(r => r.Name == "Комірник / Контент");
        warehouseRole.IsSystem.ShouldBeFalse();
        warehouseRole.IsSuperuser.ShouldBeFalse();
        var warehousePerms = await admin.ReadAsync<RolePermissionsDto>($"/api/v1/console/roles/{warehouseRole.Id}/permissions");
        warehousePerms.PermissionKeys.ShouldBe(PermissionCatalog.Order(PermissionCatalog.WarehouseDefaults));

        var cashierEmail = $"cashier-{Guid.NewGuid():N}@tests.polivalko.local";
        await (await admin.PostAsJsonAsync("/api/v1/console/users",
            new CreateStaffUserRequest(cashierEmail, $"Касир {Guid.NewGuid():N}"[..16], cashierRole.Id, ApiFactory.TestPassword), Ct))
            .ReadAsync<StaffUserDto>(HttpStatusCode.Created);
        using var cashier = await Staff.LoginAsync(api, cashierEmail);
        await AssertOperationalAccessAsync(cashier);

        var warehouseEmail = $"warehouse-{Guid.NewGuid():N}@tests.polivalko.local";
        await (await admin.PostAsJsonAsync("/api/v1/console/users",
            new CreateStaffUserRequest(warehouseEmail, $"Комірник {Guid.NewGuid():N}"[..18], warehouseRole.Id, ApiFactory.TestPassword), Ct))
            .ReadAsync<StaffUserDto>(HttpStatusCode.Created);
        using var warehouse = await Staff.LoginAsync(api, warehouseEmail);

        using var manager = await Staff.ManagerAsync(api);
        var accountId = await TestMoneyAccounts.CreateAsync(admin, "bank");
        var orgId = Guid.NewGuid();
        var fakeReq = new PoliValko.Console.Features.Accounting.SaveOrganizationRequisitesRequest(
            "ФОП Тест", "1234567890", null, null, null, null, null, null, null);

        // Cashier: operational sales + invoice requisites read + PRRO list + balance-free account options, NO cashboxes/payouts/expenses/requisites edit/PRRO secrets
        (await cashier.GetAsync("/api/v1/console/accounting/organizations/requisites", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await cashier.GetAsync("/api/v1/console/settings/fiscal/registers", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var cashierOptionsRes = await cashier.GetAsync("/api/v1/console/accounting/accounts/options", Ct);
        cashierOptionsRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        var cashierOptionsRaw = await cashierOptionsRes.Content.ReadAsStringAsync(Ct);
        cashierOptionsRaw.ShouldContain(accountId.ToString());
        cashierOptionsRaw.ShouldNotContain("\"balance\"");
        cashierOptionsRaw.ShouldNotContain("\"openingBalance\"");
        cashierOptionsRaw.ShouldNotContain("\"inTransit\"");
        cashierOptionsRaw.ShouldNotContain("\"iban\"");
        (await cashier.GetAsync("/api/v1/console/accounting/accounts", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await cashier.GetAsync($"/api/v1/console/accounting/accounts/{accountId}/payout-statements", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await cashier.GetAsync("/api/v1/console/accounting/money-transactions", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await cashier.GetAsync("/api/v1/console/accounting/unallocated-money", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await cashier.GetAsync("/api/v1/console/accounting/expense-categories", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await cashier.GetAsync("/api/v1/console/accounting/expenses/report", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await cashier.PutAsJsonAsync($"/api/v1/console/accounting/organizations/{orgId}/requisites", fakeReq, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await cashier.GetAsync("/api/v1/console/settings/fiscal", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Warehouse: catalog + stock/accounting read, NO PRRO/cashboxes/account options/payouts/expenses/requisites edit
        (await warehouse.GetAsync("/api/v1/console/catalog/products", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await warehouse.GetAsync("/api/v1/console/accounting/organizations/requisites", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await warehouse.GetAsync("/api/v1/console/settings/fiscal/registers", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await warehouse.GetAsync("/api/v1/console/accounting/accounts/options", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await warehouse.GetAsync("/api/v1/console/accounting/accounts", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await warehouse.GetAsync($"/api/v1/console/accounting/accounts/{accountId}/payout-statements", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await warehouse.GetAsync("/api/v1/console/accounting/expenses/report", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await warehouse.PutAsJsonAsync($"/api/v1/console/accounting/organizations/{orgId}/requisites", fakeReq, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // POS sales do not grant access to bank/cash options or order payouts.
        PermissionCatalog.ManagerDefaults.ShouldContain(PermissionKeys.PosSales);
        PermissionCatalog.ManagerDefaults.ShouldNotContain(PermissionKeys.AccountingPay);
        PermissionCatalog.ManagerDefaults.ShouldNotContain(PermissionKeys.OrdersRefundCreate);
        (await manager.GetAsync("/api/v1/console/accounting/accounts", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.GetAsync("/api/v1/console/accounting/accounts/options", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.GetAsync($"/api/v1/console/accounting/accounts/{accountId}/payout-statements", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.GetAsync("/api/v1/console/accounting/expenses/report", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.GetAsync("/api/v1/console/settings/fiscal/registers", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await manager.PutAsJsonAsync($"/api/v1/console/accounting/organizations/{orgId}/requisites", fakeReq, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
