using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.Ordering.Persistence;

namespace PoliValko.UnitTests.Ordering;

public sealed class ConsoleOrderFilterTests
{
    [Fact]
    public void Filter_parses_payment_method_and_extended_sort_keys_and_rejects_invalid_values()
    {
        var errors = new Dictionary<string, string[]>();
        var filter = ConsoleOrderFilter.Parse(
            q: "Коваль",
            status: "confirmed",
            paymentStatus: "succeeded",
            delivery: "nova_poshta",
            from: new DateOnly(2026, 12, 1),
            to: new DateOnly(2026, 12, 7),
            sort: "customer_asc",
            errors: errors,
            paymentMethod: "card");

        errors.ShouldBeEmpty();
        filter.Status.ShouldBe(OrderStatus.Confirmed);
        filter.PaymentStatus.ShouldBe(PaymentStatus.Succeeded);
        filter.PaymentMethod.ShouldBe(PaymentMethod.Card);
        filter.Delivery.ShouldBe(DeliveryMethod.NovaPoshta);
        filter.Sort.ShouldBe(ConsoleOrderSorts.CustomerAsc);
        filter.HasExplicitSort.ShouldBeTrue();

        var badErrors = new Dictionary<string, string[]>();
        ConsoleOrderFilter.Parse(
            q: null,
            status: null,
            paymentStatus: null,
            delivery: null,
            from: new DateOnly(2026, 12, 10),
            to: new DateOnly(2026, 12, 1),
            sort: "unknown_sort",
            errors: badErrors,
            paymentMethod: "bitcoin");

        badErrors.ShouldContainKey("from");
        badErrors.ShouldContainKey("sort");
        badErrors.ShouldContainKey("paymentMethod");
    }

    [Fact]
    public void Order_search_guards_single_letter_prevents_short_phone_blowup_and_normalizes_numbers()
    {
        using var db = CreateContext();

        var singleCyrillicSql = db.Set<Order>().MatchingNumberPhoneOrName("П").Select(o => o.Id).ToQueryString();
        singleCyrillicSql.ShouldContain("FALSE");
        singleCyrillicSql.ShouldNotContain("customer_name");

        var shortPhoneSql = db.Set<Order>().MatchingNumberPhoneOrName("067").Select(o => o.Id).ToQueryString();
        shortPhoneSql.ShouldNotContain("customer_phone");

        var spacedOrderNumSql = db.Set<Order>().MatchingNumberPhoneOrName("4827 1593").Select(o => o.Id).ToQueryString();
        spacedOrderNumSql.ShouldContain("48271593");
        spacedOrderNumSql.ShouldContain("number");

        var formattedPhoneSql = db.Set<Order>().MatchingNumberPhoneOrName("+38 (067) 123-45-67").Select(o => o.Id).ToQueryString();
        formattedPhoneSql.ShouldContain("380671234567");
        formattedPhoneSql.ShouldContain("customer_phone");

        var multiTokenSql = db.Set<Order>().MatchingNumberPhoneOrName("секатор коваль").Select(o => o.Id).ToQueryString();
        multiTokenSql.ShouldContain("order_items");
        multiTokenSql.ShouldContain("customer_name");
    }

    private static PoliValkoDbContext CreateContext() =>
        new(
            new DbContextOptionsBuilder<PoliValkoDbContext>()
                .UseNpgsql("Host=localhost;Database=model-only")
                .UseSnakeCaseNamingConvention()
                .EnableServiceProviderCaching(false)
                .Options,
            [new OrderingModelConfigurator()]);
}
