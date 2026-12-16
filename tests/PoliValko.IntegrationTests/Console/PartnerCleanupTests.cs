using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Console.Features.Accounting;
using PoliValko.Navkolo.Features.NightlyStockSync;

namespace PoliValko.IntegrationTests;

public sealed class PartnerCleanupTests(ApiFactory api)
{
    private const string Path = "/api/v1/console/accounting/partners";

    [Fact]
    public async Task Payment_bill_and_native_document_keep_their_cards()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = await Staff.AdminAsync(api);
        var bill = Guid.NewGuid();
        var doc = Guid.NewGuid();
        var name = $"Native{Guid.NewGuid():N}";
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.partners(id,source_account,source_id,title,details) VALUES
            ({bill},'polivalko-native',{bill.ToString()},{name},jsonb_build_object()),
            ({doc},'polivalko-native',{doc.ToString()},{name},jsonb_build_object());
            INSERT INTO accounting.payment_bills(id,number,day,organization_id,partner_id,buyer_name)
            VALUES ({Guid.NewGuid()},{name},CURRENT_DATE,{Guid.NewGuid()},{bill},{name});
            INSERT INTO accounting.documents(id,source_account,source_id,entity_type,store_ids,native_partner_id,details)
            VALUES ({Guid.NewGuid()},'polivalko-native',{name},'invoice',ARRAY[]::text[],{doc},jsonb_build_object());
            """, ct));
        var response = await admin.PostAsJsonAsync(Path + "/cleanup", new PartnerCleanupRequest([bill, doc], "remove"), ct);
        response.EnsureSuccessStatusCode();
        (await response.Content.ReadFromJsonAsync<PartnerCleanupResult>(ct)).ShouldBe(new PartnerCleanupResult(0, 2, 0, 0));
        (await admin.ReadAsync<RegisterPage<PartnerRow>>(Path + "?archived=true&pageSize=200")).Items
            .Count(row => row.Id == bill || row.Id == doc).ShouldBe(2);
    }

    [Fact]
    public async Task Cleanup_preserves_external_documents_agreements_and_system_customer_and_restores_history()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = await Staff.AdminAsync(api);
        var free = Guid.NewGuid();
        var linked = Guid.NewGuid();
        var agreement = Guid.NewGuid();
        var system = Guid.NewGuid();
        var name = $"Cleanup{Guid.NewGuid():N}";
        const string account = "valko-dntrade";
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.partners(id,source_account,source_id,title,details) VALUES
            ({free},{account},{free.ToString().ToUpperInvariant()},{name + " Free"},jsonb_build_object()),
            ({linked},{account},{linked.ToString()},{name + " Linked"},jsonb_build_object()),
            ({agreement},{account},{agreement.ToString()},{name + " Agreement"},jsonb_build_object('agreements',jsonb_build_array(jsonb_build_object('title','Test')))),
            ({system},{name},{system.ToString()},'Кінцевий споживач',jsonb_build_object());
            INSERT INTO accounting.documents(id,source_account,source_id,entity_type,store_ids,partner_ref,details)
            VALUES ({Guid.NewGuid()},{account},{name},'invoice',ARRAY[]::text[],{linked.ToString().ToUpperInvariant()},jsonb_build_object());
            """, ct));

        async Task<PartnerCleanupResult> Change(string action, params Guid[] ids)
        {
            var response = await admin.PostAsJsonAsync(Path + "/cleanup", new PartnerCleanupRequest(ids, action), ct);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PartnerCleanupResult>(ct))!;
        }

        (await Change("remove", free, linked, agreement, system, free)).ShouldBe(new PartnerCleanupResult(1, 2, 0, 1));
        (await admin.GetAsync($"{Path}/{free}", ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.ReadAsync<PartnerCard>($"{Path}/{linked}")).Archived.ShouldBeTrue();
        (await admin.ReadAsync<RegisterPage<PartnerRow>>($"{Path}?q={name}")).Total.ShouldBe(0);
        (await admin.ReadAsync<RegisterPage<PartnerRow>>($"{Path}?archived=true&q={name}")).Total.ShouldBe(2);
        await api.WithDbAsync(async db =>
        {
            (await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM accounting.partner_import_exclusions
                WHERE source_account={account} AND source_id={free.ToString()}
                """).SingleAsync(ct)).ShouldBe(1);
            return true;
        });
        var imported = Guid.NewGuid();
        await api.WithDbAsync(async db =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var result = await DnTradeNightlyStockSync.SyncPartnersAsync(db, [
                new(free.ToString().ToUpperInvariant(), name + " Free", null, "{}"),
                new(linked.ToString(), name + " Linked", null, "{}"),
                new(imported.ToString(), name + " New", null, "{}")
            ], ct);
            result.Created.ShouldBe(1);
            result.Refreshed.ShouldBe(0);
            await tx.CommitAsync(ct);
            return true;
        });
        (await admin.ReadAsync<RegisterPage<PartnerRow>>($"{Path}?q={name}")).Items.Single().SourceId.ShouldBe(imported.ToString());
        (await Change("restore", linked)).Restored.ShouldBe(1);
        (await admin.ReadAsync<PartnerCard>($"{Path}/{linked}")).Archived.ShouldBeFalse();
        (await Change("archive", linked)).Archived.ShouldBe(1);
        (await Change("remove", linked)).Skipped.ShouldBe(1);
        (await admin.PostAsJsonAsync(Path + "/cleanup", new PartnerCleanupRequest([], "remove"), ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
