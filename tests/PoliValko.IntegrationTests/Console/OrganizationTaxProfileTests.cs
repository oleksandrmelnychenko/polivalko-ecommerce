using System.Net;
using System.Net.Http.Json;
using PoliValko.Console.Features.Accounting;

namespace PoliValko.IntegrationTests;

public sealed class OrganizationTaxProfileTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/accounting";

    [Fact]
    public async Task Cash_review_uses_the_posting_month_and_separates_transfer_legs_from_receipts()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = await Staff.AdminAsync(api);
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("Звірка " + Guid.NewGuid()), ct)).ReadAsync<RegisterReference>();
        var url = Root + "/organizations/" + org.Id + "/tax-profiles/cash-review?month=";
        (await admin.ReadAsync<List<MonthlyCashReviewRow>>(url + "2027-01-01")).ShouldBeEmpty();
        var day = new DateOnly(2027, 1, 1);
        var account = new CreateMoneyAccountRequest(Guid.Parse(org.Id), "Каса", "cash", null, 50m, day);
        var cash = await (await admin.PostAsJsonAsync(Root + "/accounts", account, ct)).ReadAsync<MoneyAccountRow>();
        var bank = await (await admin.PostAsJsonAsync(Root + "/accounts",
            account with { Title = "Банк", Kind = "bank" }, ct)).ReadAsync<MoneyAccountRow>();
        var receipt = new CreateMoneyTransactionRequest(Guid.NewGuid(), cash.Id, day, "income", 12.34m, "Оплата", "Каса", null);
        (await admin.PostAsJsonAsync(Root + "/money-transactions", receipt, ct)).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync(Root + "/money-transactions",
            receipt with { Id = Guid.NewGuid(), Day = day.AddMonths(1), Amount = 100m }, ct)).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync(Root + "/money-transfers",
            new CreateMoneyTransferRequest(Guid.NewGuid(), cash.Id, bank.Id, day.AddDays(30), 3.21m, "Внесення у банк", null), ct)).EnsureSuccessStatusCode();
        var rows = await admin.ReadAsync<List<MonthlyCashReviewRow>>(url + "2027-01-01");
        rows.Count.ShouldBe(3);
        rows.Single(r => r.Kind == "income").ShouldBe(new MonthlyCashReviewRow("UAH", 2, "income", 1, "12.34", "0"));
        rows.Single(r => r.Kind == "transfer_in").Incoming.ShouldBe("3.21");
        rows.Single(r => r.Kind == "transfer_out").Outgoing.ShouldBe("3.21");
        var inactive = (await admin.ReadAsync<List<MonthlyCashReviewRow>>(url + "2027-03-01")).Single();
        inactive.Operations.ShouldBe(0);
        inactive.Kind.ShouldBeNull();
        (await admin.GetAsync(url + "2027-01-11", ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Profiles_have_effective_dates_and_conflicting_edits_preserve_the_saved_revision()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = await Staff.AdminAsync(api);
        var org = await (await admin.PostAsJsonAsync(Root + "/references/organizations",
            new ReferenceRequest("Профілі " + Guid.NewGuid()), ct)).ReadAsync<RegisterReference>();
        var path = Root + "/organizations/" + org.Id + "/tax-profiles";
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var start = new SaveOrganizationTaxProfile(new DateOnly(2026, 1, 1), "ua", "Тестова форма", "Тестовий режим", "unknown", null);
        var first = await (await admin.PutAsJsonAsync(path + "/" + firstId, start, ct)).ReadAsync<OrganizationTaxProfile>();
        first.Country.ShouldBe("UA");
        var later = start with { EffectiveFrom = new DateOnly(2026, 4, 1), VatStatus = "registered" };
        var second = await (await admin.PutAsJsonAsync(path + "/" + secondId, later, ct)).ReadAsync<OrganizationTaxProfile>();
        (await (await admin.PutAsJsonAsync(path + "/" + secondId, later, ct)).ReadAsync<OrganizationTaxProfile>()).ShouldBe(second);
        (await admin.PutAsJsonAsync(path + "/" + Guid.NewGuid(), later, ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.ReadAsync<List<OrganizationTaxProfile>>(path + "?asOf=2025-12-31")).ShouldBeEmpty();
        (await admin.ReadAsync<List<OrganizationTaxProfile>>(path + "?asOf=2026-03-31")).Single().ShouldBe(first);
        (await admin.ReadAsync<List<OrganizationTaxProfile>>(path + "?asOf=2026-04-01")).Single().ShouldBe(second);
        var correction = later with { ExpectedRevision = second.Revision, VatStatus = "unregistered" };
        var updated = await (await admin.PutAsJsonAsync(path + "/" + secondId, correction, ct)).ReadAsync<OrganizationTaxProfile>();
        (await admin.PutAsJsonAsync(path + "/" + secondId, correction with { TaxRegime = "Інший режим" }, ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.ReadAsync<List<OrganizationTaxProfile>>(path)).ShouldBe([updated, first]);
        (await admin.PutAsJsonAsync(path + "/" + Guid.NewGuid(), start with { VatStatus = "" }, ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
