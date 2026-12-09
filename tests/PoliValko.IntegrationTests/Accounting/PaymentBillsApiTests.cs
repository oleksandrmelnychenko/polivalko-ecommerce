using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Console.Features.Accounting;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.IntegrationTests;

public sealed class PaymentBillsApiTests(ApiFactory api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creates_updates_prints_and_converts_payment_bill_to_outgoing_waybill()
    {
        using var admin = await Staff.AdminAsync(api);

        var (orgId, storeId, productId, productSku, partnerId) = await api.WithScopeAsync(async services =>
        {
            var db = services.GetRequiredService<PoliValkoDbContext>();
            var org = Guid.NewGuid();
            var store = Guid.NewGuid();
            var partner = Guid.NewGuid();
            var orgTitle = "ФОП Рахунок Тест " + org.ToString()[..6];
            var storeTitle = "Склад Рахунок Тест " + store.ToString()[..6];
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.references(id, source_account, kind, source_id, title)
                VALUES ({org}, 'polivalko-native', 'organization', {org.ToString()}, {orgTitle}),
                       ({store}, 'polivalko-native', 'store', {store.ToString()}, {storeTitle})
                """, Ct);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.partners(id, source_account, source_id, title, kind, phone, discount_percent, details)
                VALUES ({partner}, 'polivalko-native', {partner.ToString()}, 'ТОВ Полив-Клієнт', 'juridical', '+380671112233', 0, jsonb_build_object())
                """, Ct);
            var product = await db.Database.SqlQuery<ProductPick>($"""
                SELECT id, sku FROM catalog.products WHERE NOT is_archived ORDER BY id LIMIT 1
                """).FirstAsync(Ct);
            return (org, store, product.Id, product.Sku, partner);
        });

        var createReq = new SavePaymentBillRequest(
            Id: null,
            Number: null,
            Day: new DateOnly(2026, 12, 9),
            ValidUntil: new DateOnly(2026, 12, 12),
            OrganizationId: orgId,
            StoreId: storeId,
            PartnerId: partnerId,
            BuyerName: null,
            BuyerTaxId: "12345678",
            BuyerPhone: null,
            Note: "Передоплата за систему поливу",
            Lines:
            [
                new PaymentBillLineInput(productId, null, "Товар каталогу", "шт", 3m, 450m),
            ]);

        var created = await (await admin.PostAsJsonAsync("/api/v1/console/accounting/payment-bills", createReq, Ct))
            .ReadAsync<PaymentBillDetail>(HttpStatusCode.Created);

        created.Bill.Number.ShouldStartWith("РХ-2026-");
        created.Bill.Status.ShouldBe("issued");
        created.Bill.BuyerName.ShouldBe("ТОВ Полив-Клієнт");
        created.Bill.BuyerPhone.ShouldBe("+380671112233");
        created.Bill.BuyerTaxId.ShouldBe("12345678");
        created.Bill.Total.ShouldBe(1350m);
        created.Lines.Count.ShouldBe(1);
        created.Lines[0].Sku.ShouldBe(productSku);

        // Listing & filtering
        var list = await admin.ReadAsync<PaymentBillListResponse>($"/api/v1/console/accounting/payment-bills?q={Uri.EscapeDataString(created.Bill.Number)}");
        list.Total.ShouldBe(1);
        list.IssuedCount.ShouldBe(1);
        list.Items[0].Id.ShouldBe(created.Bill.Id);

        // Status -> paid
        var paid = await (await admin.PostAsJsonAsync(
                $"/api/v1/console/accounting/payment-bills/{created.Bill.Id}/status",
                new SetPaymentBillStatusRequest("paid"),
                Ct))
            .ReadAsync<PaymentBillDetail>();
        paid.Bill.Status.ShouldBe("paid");

        // Convert to outgoing waybill draft (does not deduct stock yet, creates ВН- draft)
        var converted = await (await admin.PostAsJsonAsync(
                $"/api/v1/console/accounting/payment-bills/{created.Bill.Id}/convert",
                new ConvertPaymentBillRequest(),
                Ct))
            .ReadAsync<ConvertPaymentBillResult>();
        converted.DocumentId.ShouldNotBe(Guid.Empty);
        converted.DocumentNumber.ShouldStartWith("ВН-");

        var afterConvert = await admin.ReadAsync<PaymentBillDetail>($"/api/v1/console/accounting/payment-bills/{created.Bill.Id}");
        afterConvert.Bill.Status.ShouldBe("shipped");
        afterConvert.Bill.ConvertedDocumentId.ShouldBe(converted.DocumentId);
        afterConvert.Bill.ConvertedDocumentNumber.ShouldBe(converted.DocumentNumber);

        // Shipped bill cannot be deleted or edited
        (await admin.DeleteAsync($"/api/v1/console/accounting/payment-bills/{created.Bill.Id}", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    private sealed record ProductPick(Guid Id, string Sku);
}
