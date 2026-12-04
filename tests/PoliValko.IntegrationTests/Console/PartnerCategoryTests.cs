using System.Net;
using System.Net.Http.Json;
using PoliValko.Console.Features.Accounting;

namespace PoliValko.IntegrationTests;

public sealed class PartnerCategoryTests(ApiFactory api)
{
    private const string Root = "/api/v1/console/accounting";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreatePartner_persists_optional_category_and_stays_idempotent()
    {
        using var admin = await Staff.AdminAsync(api);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var supplier = new NewPartner(Guid.NewGuid(), $"Постачальник {suffix}", "juridical", "Постачальники");
        (await admin.PostAsJsonAsync(Root + "/partners", supplier, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        // Exact retry is idempotent.
        (await admin.PostAsJsonAsync(Root + "/partners", supplier, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        // Conflicting category for the same id returns 409 Conflict.
        (await admin.PostAsJsonAsync(Root + "/partners", supplier with { Category = "Покупці" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsJsonAsync(Root + "/partners", supplier with { Category = null }, Ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var supplierCard = await admin.ReadAsync<PartnerCard>(Root + "/partners/" + supplier.Id);
        supplierCard.Partner.Category.ShouldBe("Постачальники");

        var client = new NewPartner(Guid.NewGuid(), $"Клієнт {suffix}", "individual", "Покупці");
        (await admin.PostAsJsonAsync(Root + "/partners", client, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var clientCard = await admin.ReadAsync<PartnerCard>(Root + "/partners/" + client.Id);
        clientCard.Partner.Category.ShouldBe("Покупці");

        var other = new NewPartner(Guid.NewGuid(), $"Інший {suffix}", "individual");
        (await admin.PostAsJsonAsync(Root + "/partners", other, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(Root + "/partners", other with { Category = "   " }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var otherCard = await admin.ReadAsync<PartnerCard>(Root + "/partners/" + other.Id);
        otherCard.Partner.Category.ShouldBeNull();

        var listed = await admin.ReadAsync<RegisterPage<PartnerRow>>(Root + "/partners?q=" + suffix);
        listed.Items.Single(p => p.Id == supplier.Id).Category.ShouldBe("Постачальники");
        listed.Items.Single(p => p.Id == client.Id).Category.ShouldBe("Покупці");
        listed.Items.Single(p => p.Id == other.Id).Category.ShouldBeNull();

        var tooLong = new NewPartner(Guid.NewGuid(), $"Надто довга {suffix}", "juridical", new string('А', 121));
        (await admin.PostAsJsonAsync(Root + "/partners", tooLong, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
