using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using PoliValko.Catalog.Contracts;
using PoliValko.Delivery.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Features.Shop;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Checkout;

internal static class QuoteCheckout
{
    public static async Task<Results<Ok<QuoteDto>, ValidationProblem>> HandleAsync(
        QuoteRequest request,
        CheckoutCalculator calculator,
        ICatalogFreshness freshness,
        IDeliveryAvailability delivery,
        ICardPayments cards,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        CheckoutCalculator.ValidateItems(request.Items, errors);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var (lines, subtotal) = await calculator.PriceAsync(request.Items!, ct);
        var supplierSettings = await calculator.GetSupplierAvailabilitySettingsAsync(ct);
        var fresh = await freshness.IsFreshAsync(ct);
        var requiresConfirmation = !fresh || CheckoutCalculator.RequiresConfirmationForShortage(lines, supplierSettings);
        var bankTransferReady = BankTransferSettingsStore.IsReady(await BankTransferSettingsStore.LoadAsync(db, ct));
        return TypedResults.Ok(new QuoteDto(
            lines.Select(CheckoutCalculator.ToDto).ToList(),
            MoneyDto.Hryvnia(subtotal),
            MoneyDto.Hryvnia(subtotal),
            CheckoutCalculator.DeliveryOptions(await cards.GetOptionsAsync(ct), await delivery.GetAsync(ct), bankTransferReady),
            fresh,
            requiresConfirmation,
            "Доставку оплачуєте за тарифами перевізника",
            DeliveryPrepayment.Calculate(subtotal)));
    }
}
