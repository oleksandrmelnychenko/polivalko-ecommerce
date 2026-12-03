using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using PoliValko.Delivery.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Features.Shop;

namespace PoliValko.Ordering.Features.Checkout;

internal static class GetDeliveryMethods
{
    public static async Task<Ok<IReadOnlyList<DeliveryMethodOptionDto>>> HandleAsync(
        IDeliveryAvailability delivery, ICardPayments cards, PoliValkoDbContext db, CancellationToken ct) =>
        TypedResults.Ok(CheckoutCalculator.DeliveryOptions(
            await cards.GetOptionsAsync(ct),
            await delivery.GetAsync(ct),
            BankTransferSettingsStore.IsReady(await BankTransferSettingsStore.LoadAsync(db, ct))));
}

internal sealed class DeliveryCheckout(ICardPayments cards, PoliValkoDbContext db) : IDeliveryCheckout
{
    public async Task<bool> HasMethodAsync(DeliveryAvailability availability, CancellationToken ct) =>
        CheckoutCalculator.DeliveryOptions(await cards.GetOptionsAsync(ct), availability,
            BankTransferSettingsStore.IsReady(await BankTransferSettingsStore.LoadAsync(db, ct))).Count > 0;
}
