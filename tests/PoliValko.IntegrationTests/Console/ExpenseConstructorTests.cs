using System.Net;
using System.Net.Http.Json;
using PoliValko.Console.Features.Accounting;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.IntegrationTests;

public sealed class ExpenseConstructorTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/accounting";

    [Fact]
    public async Task Manager_can_record_an_operating_expense_without_reading_plans_or_accessing_accounts()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = await Staff.AdminAsync(api);
        using var manager = await Staff.ManagerAsync(api);
        async Task<ExpenseCategoryRow> Category(bool owner) =>
            await (await admin.PostAsJsonAsync(Root + "/expense-categories",
                new UpsertExpenseCategoryRequest("Витрата " + Guid.NewGuid().ToString("N"), "Інші", owner, false, 100m, null, 10), ct))
                .ReadAsync<ExpenseCategoryRow>();
        var active = await Category(false);
        var personal = await Category(true);
        var options = await manager.ReadAsync<List<ExpenseEntryOption>>(Root + "/expenses/entry-options");
        options.ShouldContain(o => o.Id == active.Id);
        options.ShouldNotContain(o => o.Id == personal.Id);
        var input = new CreateDirectExpenseRequest(Guid.NewGuid(), new DateOnly(2026, 11, 21), 13.45m, active.Id, null, null, "Доставка");
        var path = Root + "/expenses/direct";
        (await manager.PostAsJsonAsync(path, input with { ExpenseCategoryId = personal.Id }, ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await manager.PostAsJsonAsync(path, input with { OrgId = Guid.NewGuid() }, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.PostAsJsonAsync(path, input, ct)).EnsureSuccessStatusCode();
        (await manager.PostAsJsonAsync(path, input, ct)).EnsureSuccessStatusCode();
        (await manager.DeleteAsync(path + "/" + input.Id, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.GetAsync(Root + "/expense-categories", ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.GetAsync(Root + "/expenses/report", ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var other = await TestRoles.LoginWithPermissionsAsync(api, admin, PermissionKeys.AccountingView, PermissionKeys.AccountingPay);
        (await other.GetAsync(Root + "/expenses/entry-options", ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await other.PostAsJsonAsync(path, input, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Expense_constructor_separates_operating_and_owner_draw_and_tracks_month_plan()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("Витрати " + suffix), ct)).ReadAsync<RegisterReference>();
        var day = new DateOnly(2028, 10, 1);
        var account = await (await admin.PostAsJsonAsync(Root + "/accounts",
            new CreateMoneyAccountRequest(Guid.Parse(org.Id), "Каса " + suffix, "cash", null, 500_000m, day), ct))
            .ReadAsync<MoneyAccountRow>();

        var rentCat = await (await admin.PostAsJsonAsync(Root + "/expense-categories",
            new UpsertExpenseCategoryRequest("Оренда тест " + suffix, "Приміщення", false, true, 75_000m, account.Id, 10), ct))
            .ReadAsync<ExpenseCategoryRow>();
        rentCat.DefaultAccountId.ShouldBe(account.Id);
        rentCat.IsRecurring.ShouldBeTrue();

        // Duplicate name rejected
        (await admin.PostAsJsonAsync(Root + "/expense-categories",
            new UpsertExpenseCategoryRequest("оренда тест " + suffix, "Приміщення", false, false, 0m, null, null), ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var ownerCat = await (await admin.PostAsJsonAsync(Root + "/expense-categories",
            new UpsertExpenseCategoryRequest("Особисте тест " + suffix, "Власні потреби", true, false, 0m, account.Id, 200), ct))
            .ReadAsync<ExpenseCategoryRow>();

        var emptyCat = await (await admin.PostAsJsonAsync(Root + "/expense-categories",
            new UpsertExpenseCategoryRequest("Тимчасова " + suffix, "Інше", false, false, 0m, null, 999), ct))
            .ReadAsync<ExpenseCategoryRow>();

        // Post operating expense, owner draw, and an uncategorized expense
        var rentTxId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/money-transactions",
            new CreateMoneyTransactionRequest(rentTxId, account.Id, new DateOnly(2028, 10, 5), "expense", 73_781m, null, "", "За жовтень", rentCat.Id), ct))
            .EnsureSuccessStatusCode();

        (await admin.PostAsJsonAsync(Root + "/money-transactions",
            new CreateMoneyTransactionRequest(Guid.NewGuid(), account.Id, new DateOnly(2028, 10, 10), "expense", 2_336.24m, null, "", null, ownerCat.Id), ct))
            .EnsureSuccessStatusCode();

        var uncatTxId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/money-transactions",
            new CreateMoneyTransactionRequest(uncatTxId, account.Id, new DateOnly(2028, 10, 12), "expense", 500m, null, "Різне", null), ct))
            .EnsureSuccessStatusCode();

        // Post direct off-account cash expense (non-working-capital cash)
        var directCashId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/expenses/direct",
            new CreateDirectExpenseRequest(directCashId, new DateOnly(2028, 10, 14), 1_200m, rentCat.Id, Guid.Parse(org.Id), null, "Готівкою власника"), ct))
            .EnsureSuccessStatusCode();

        // Set monthly plan & gross profit
        (await admin.PutAsJsonAsync(Root + "/expenses/month-plan/2028-10",
            new UpsertExpenseMonthPlanRequest(260_000m, 316_942.18m, "Жовтневий план"), ct))
            .EnsureSuccessStatusCode();

        var report = await admin.ReadAsync<ExpenseReportDto>($"{Root}/expenses/report?from=2028-10-01&to=2028-10-31&org={org.Id}");
        report.Month.ShouldBe("2028-10");
        report.OperatingTotal.ShouldBe("75481.00");
        report.OwnerDrawTotal.ShouldBe("2336.24");
        report.GrandTotal.ShouldBe("77817.24");
        report.AccountExpensesTotal.ShouldBe("76617.24");
        report.DirectCashTotal.ShouldBe("1200.00");
        report.MonthPlanTarget.ShouldBe("260000.00");
        report.EffectivePlan.ShouldBe("260000.00");
        report.GrossProfitManual.ShouldBe("316942.18");
        report.Rows.Single(r => r.CategoryId == rentCat.Id).Actual.ShouldBe("74981.00");
        report.Rows.Single(r => r.CategoryId == ownerCat.Id).Actual.ShouldBe("2336.24");
        report.Rows.Single(r => r.CategoryId is null).Actual.ShouldBe("500.00");

        // Re-categorize uncategorized tx into rentCat and verify rename propagates
        (await admin.PutAsJsonAsync($"{Root}/money-transactions/{uncatTxId}/expense-category",
            new AssignExpenseCategoryRequest(rentCat.Id), ct)).EnsureSuccessStatusCode();

        var renamed = await (await admin.PutAsJsonAsync($"{Root}/expense-categories/{rentCat.Id}",
            new UpsertExpenseCategoryRequest("Оренда оновлена " + suffix, "Приміщення", false, true, 75_000m, account.Id, 10), ct))
            .ReadAsync<ExpenseCategoryRow>();
        renamed.Title.ShouldBe("Оренда оновлена " + suffix);

        var updatedReport = await admin.ReadAsync<ExpenseReportDto>($"{Root}/expenses/report?from=2028-10-01&to=2028-10-31&org={org.Id}");
        updatedReport.Rows.Any(r => r.CategoryId is null).ShouldBeFalse();
        updatedReport.Rows.Single(r => r.CategoryId == rentCat.Id).Actual.ShouldBe("75481.00");

        // Edit direct cash expense in place, move to account, edit on account, and move back to direct cash
        var balBeforeEdit = decimal.Parse(
            (await admin.ReadAsync<List<MoneyAccountRow>>($"{Root}/accounts?org={org.Id}")).Single(a => a.Id == account.Id).Balance,
            System.Globalization.CultureInfo.InvariantCulture);

        (await admin.PutAsJsonAsync($"{Root}/expenses/direct_cash/{directCashId}",
            new UpdateExpenseRequest(new DateOnly(2028, 10, 9), 1500m, rentCat.Id, null, "Оренда ред", "Уточнено"), ct))
            .EnsureSuccessStatusCode();
        (await admin.ReadAsync<ExpenseReportDto>($"{Root}/expenses/report?from=2028-10-01&to=2028-10-31&org={org.Id}"))
            .DirectCashTotal.ShouldBe("1500.00");

        var movedToAccountId = await (await admin.PutAsJsonAsync($"{Root}/expenses/direct_cash/{directCashId}",
            new UpdateExpenseRequest(new DateOnly(2028, 10, 9), 1600m, rentCat.Id, account.Id, "Оренда з рахунку", null), ct))
            .ReadAsync<Guid>();
        var balAfterMove = decimal.Parse(
            (await admin.ReadAsync<List<MoneyAccountRow>>($"{Root}/accounts?org={org.Id}")).Single(a => a.Id == account.Id).Balance,
            System.Globalization.CultureInfo.InvariantCulture);
        balAfterMove.ShouldBe(balBeforeEdit - 1600m);

        (await admin.PutAsJsonAsync($"{Root}/expenses/account/{movedToAccountId}",
            new UpdateExpenseRequest(new DateOnly(2028, 10, 9), 1400m, rentCat.Id, account.Id, "Оренда з рахунку 2", "Оновлено"), ct))
            .EnsureSuccessStatusCode();
        var balAfterAccountEdit = decimal.Parse(
            (await admin.ReadAsync<List<MoneyAccountRow>>($"{Root}/accounts?org={org.Id}")).Single(a => a.Id == account.Id).Balance,
            System.Globalization.CultureInfo.InvariantCulture);
        balAfterAccountEdit.ShouldBe(balBeforeEdit - 1400m);

        var restoredDirectId = await (await admin.PutAsJsonAsync($"{Root}/expenses/account/{movedToAccountId}",
            new UpdateExpenseRequest(new DateOnly(2028, 10, 8), 1200m, rentCat.Id, null, "Оренда повернена", null), ct))
            .ReadAsync<Guid>();
        var balRestored = decimal.Parse(
            (await admin.ReadAsync<List<MoneyAccountRow>>($"{Root}/accounts?org={org.Id}")).Single(a => a.Id == account.Id).Balance,
            System.Globalization.CultureInfo.InvariantCulture);
        balRestored.ShouldBe(balBeforeEdit);

        // Delete direct cash expense cleanly
        (await admin.DeleteAsync($"{Root}/expenses/direct/{restoredDirectId}", ct)).EnsureSuccessStatusCode();
        var afterDelete = await admin.ReadAsync<ExpenseReportDto>($"{Root}/expenses/report?from=2028-10-01&to=2028-10-31&org={org.Id}");
        afterDelete.DirectCashTotal.ShouldBe("0.00");
        afterDelete.OperatingTotal.ShouldBe("74281.00");

        // Used category cannot be deleted, empty category can
        (await admin.DeleteAsync($"{Root}/expense-categories/{rentCat.Id}", ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.DeleteAsync($"{Root}/expense-categories/{emptyCat.Id}", ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Expense_endpoints_enforce_finance_expenses_view_and_manage_permissions()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = await Staff.AdminAsync(api);
        using var accountingOps = await TestRoles.LoginWithPermissionsAsync(
            api, admin,
            PermissionKeys.AccountingView, PermissionKeys.AccountingEdit, PermissionKeys.AccountingPost, PermissionKeys.AccountingPay);
        using var expensesViewer = await TestRoles.LoginWithLegacyPermissionsAsync(
            api, admin,
            PermissionKeys.AccountingView, PermissionKeys.FinanceExpensesView);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var createCat = new UpsertExpenseCategoryRequest("Права витрат " + suffix, "Операційні", false, false, 1000m, null, 50);

        // Accounting ops without FinanceExpensesView/Manage are blocked on reads & writes.
        (await accountingOps.GetAsync(Root + "/expense-categories", ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await accountingOps.GetAsync(Root + "/expenses/report", ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await accountingOps.PostAsJsonAsync(Root + "/expense-categories", createCat, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await accountingOps.PutAsJsonAsync(Root + "/expenses/month-plan/2028-11", new UpsertExpenseMonthPlanRequest(1000m, null, null), ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Previously assigned finance rights no longer allow access.
        (await expensesViewer.GetAsync(Root + "/expense-categories", ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await expensesViewer.GetAsync(Root + "/expenses/report", ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await expensesViewer.PostAsJsonAsync(Root + "/expense-categories", createCat, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await expensesViewer.PutAsJsonAsync(Root + "/expenses/month-plan/2028-11", new UpsertExpenseMonthPlanRequest(1000m, null, null), ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // An administrator can create/update/delete categories, direct expenses, and month plan.
        var created = await (await admin.PostAsJsonAsync(Root + "/expense-categories", createCat, ct))
            .ReadAsync<ExpenseCategoryRow>();
        var directId = Guid.NewGuid();
        (await admin.PostAsJsonAsync(Root + "/expenses/direct",
            new CreateDirectExpenseRequest(directId, new DateOnly(2028, 11, 5), 250m, created.Id, null, "Тест", null), ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await expensesViewer.DeleteAsync($"{Root}/expenses/direct/{directId}", ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.DeleteAsync($"{Root}/expenses/direct/{directId}", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync(Root + "/expenses/month-plan/2028-11", new UpsertExpenseMonthPlanRequest(1500m, null, null), ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.DeleteAsync($"{Root}/expense-categories/{created.Id}", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
