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
        var items = lines.Select(line => CheckoutCalculator.ToQuoteLine(line, supplierSettings)).ToList();
        var requiresConfirmation = !fresh || items.Any(item => item.Shortage?.RequiresConfirmation == true);
        var bankTransferReady = BankTransferSettingsStore.IsReady(await BankTransferSettingsStore.LoadAsync(db, ct));
        var restriction = CheckoutCalculator.DeliveryRestriction(lines);
        var prepayment = DeliveryPrepayment.Calculate(subtotal);
        var methods = CheckoutCalculator.DeliveryOptions(await cards.GetOptionsAsync(ct), await delivery.GetAsync(ct), bankTransferReady, prepayment)
            .Where(option => DeliveryCodes.Parse(option.Code) is { } method && CheckoutCalculator.AllowsDelivery(restriction, method))
            .Select(option => option.Code == DeliveryCodes.NovaPoshta && restriction == DeliveryRestrictions.NoPostomat
                ? option with { Name = "Нова пошта: відділення" } : option)
            .ToList();
        return TypedResults.Ok(new QuoteDto(
            items,
            MoneyDto.Hryvnia(subtotal),
            MoneyDto.Hryvnia(subtotal),
            methods,
            fresh,
            requiresConfirmation,
            restriction == DeliveryRestrictions.PickupOnly ? null : "Доставку оплачуєте за тарифами перевізника",
            prepayment, restriction));
    }
}
