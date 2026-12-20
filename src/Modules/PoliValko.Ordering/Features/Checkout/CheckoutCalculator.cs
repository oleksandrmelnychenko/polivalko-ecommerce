using PoliValko.Catalog.Contracts;
using PoliValko.Delivery.Contracts;
using PoliValko.Ordering.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Checkout;

internal sealed class CheckoutCalculator(ICatalogPricing pricing)
{
    public const int MaxLines = 50;
    public const int MaxQuantity = 9999;

    public static IReadOnlyList<DeliveryMethodOptionDto> DeliveryOptions(IReadOnlyList<CardPaymentOption> cards, DeliveryAvailability availability, bool bankTransfer = false, DeliveryPrepaymentDto? prepayment = null) =>
        DeliveryOptions(availability, cards.Count > 0, cards, bankTransfer, prepayment);

    public static IReadOnlyList<DeliveryMethodOptionDto> DeliveryOptions(DeliveryAvailability availability, bool card, IReadOnlyList<CardPaymentOption>? cardOptions = null, bool bankTransfer = false, DeliveryPrepaymentDto? prepayment = null)
    {
        var options = new List<DeliveryMethodOptionDto>(3);
        var full = prepayment?.OnDelivery == MoneyDto.Hryvnia(0m) ? "Повна передоплата" : null;
        if (availability.NovaPoshta && Payments(availability, card, cardOptions, bankTransfer, full ?? "Післяплата у відділенні") is { Count: > 0 } branch)
        {
            options.Add(new(DeliveryCodes.NovaPoshta, "Нова пошта: відділення або поштомат", branch));
        }

        if (availability.Courier && Payments(availability, card, cardOptions, bankTransfer, full ?? "Післяплата кур'єру") is { Count: > 0 } courier)
        {
            options.Add(new(
                DeliveryCodes.NovaPoshtaCourier,
                "Кур'єр Нової пошти",
                courier,
                availability.CourierArea,
                availability.CourierPriceNote));
        }

        if (availability.Pickup is not null)
        {
            var pickupPayments = new List<PaymentMethodOptionDto>(3);
            if (card) pickupPayments.Add(CardOption(cardOptions));
            if (bankTransfer) pickupPayments.Add(new(PaymentCodes.BankTransfer, "За реквізитами (IBAN)"));
            pickupPayments.Add(new(PaymentCodes.PayOnPickup, "Під час самовивозу"));
            options.Add(new(DeliveryCodes.Pickup, "Самовивіз", pickupPayments));
        }

        return options;
    }

    public async Task<(IReadOnlyList<PricedLine> Lines, decimal Subtotal)> PriceAsync(IReadOnlyList<CartLineRequest> items, CancellationToken ct)
    {
        var products = await pricing.GetAsync(items.Select(i => i.ProductId).ToList(), ct);
        return Price(items, products);
    }

    public Task<SupplierAvailabilitySettings> GetSupplierAvailabilitySettingsAsync(CancellationToken ct) =>
        pricing.GetSupplierAvailabilitySettingsAsync(ct);

    internal static (IReadOnlyList<PricedLine> Lines, decimal Subtotal) Price(
        IReadOnlyList<CartLineRequest> items, IReadOnlyDictionary<Guid, ProductPricing> products)
    {
        var lines = new List<PricedLine>(items.Count);

        foreach (var item in items)
        {
            products.TryGetValue(item.ProductId, out var product);
            var inStock = product is { IsVisible: true, Price: > 0, InStock: true };
            var issue = inStock ? null : QuoteIssues.Unavailable;
            var unitPrice = product?.Price ?? 0m;
            var lineTotal = issue == QuoteIssues.Unavailable ? 0m : unitPrice * item.Quantity;
            var deliveryNote = inStock ? product!.DeliveryNote : null;
            lines.Add(new PricedLine(item.ProductId, product, item.Quantity, inStock, deliveryNote, unitPrice, lineTotal, issue));
        }

        return (lines, lines.Sum(l => l.LineTotal));
    }

    internal static QuoteLineDto ToQuoteLine(PricedLine line, SupplierAvailabilitySettings settings)
    {
        var item = ToDto(line);
        if (line.Issue is not null || line.Product is not { } product || line.Quantity <= product.OwnFreeQuantity)
            return item;

        var missing = line.Quantity - product.OwnFreeQuantity;
        var confirm = settings.CheckoutPolicyWhenShort == CheckoutShortagePolicies.AwaitingConfirmation
            || missing > product.SupplierAvailableQuantity;
        return item with { Shortage = new StockShortageDto(missing, confirm) };
    }

    public static string DeliveryRestriction(IReadOnlyList<PricedLine> lines) =>
        DeliveryRestrictions.Strictest(lines.Select(line => line.Product?.DeliveryRestriction ?? DeliveryRestrictions.Standard));

    public static bool AllowsDelivery(string restriction, DeliveryMethod method, WarehouseType? warehouse = null) =>
        method == DeliveryMethod.Pickup || (restriction != DeliveryRestrictions.PickupOnly &&
            !(restriction == DeliveryRestrictions.NoPostomat && method == DeliveryMethod.NovaPoshta && warehouse == WarehouseType.Postomat));

    public static bool IsOffered(DeliveryAvailability availability, bool card, DeliveryMethod delivery, bool bankTransfer = false) =>
        DeliveryOptions(availability, card, null, bankTransfer).Any(o => o.Code == DeliveryCodes.From(delivery));

    public static bool IsAllowed(DeliveryAvailability availability, bool card, DeliveryMethod delivery, PaymentMethod payment, bool bankTransfer = false) =>
        DeliveryOptions(availability, card, null, bankTransfer)
            .Where(o => o.Code == DeliveryCodes.From(delivery))
            .SelectMany(o => o.PaymentMethods)
            .Any(p => p.Code == PaymentCodes.From(payment));

    public static void ValidateItems(IReadOnlyList<CartLineRequest>? items, Dictionary<string, string[]> errors)
    {
        if (items is null || items.Count == 0)
        {
            errors["items"] = ["Кошик порожній."];
        }
        else if (items.Count > MaxLines)
        {
            errors["items"] = [$"Не більше {MaxLines} позицій в одному замовленні."];
        }
        else if (items.Any(i => i is null || i.ProductId == Guid.Empty))
        {
            errors["items"] = ["У кошику є рядок без товару."];
        }
        else if (items.Any(i => i.Quantity is < 1 or > MaxQuantity))
        {
            errors["items"] = [$"Кількість має бути від 1 до {MaxQuantity}."];
        }
        else if (items.Select(i => i.ProductId).Distinct().Count() != items.Count)
        {
            errors["items"] = ["Кожен товар має бути в кошику один раз."];
        }
    }

    public static QuoteLineDto ToDto(PricedLine line) => new(
        line.ProductId,
        line.Product?.Slug ?? string.Empty,
        line.Product?.SupplierSku ?? string.Empty,
        line.Product?.Name ?? "Товар недоступний",
        line.Product?.ImageUrl,
        MoneyDto.Hryvnia(line.UnitPrice),
        line.Quantity,
        line.InStock,
        MoneyDto.Hryvnia(line.LineTotal),
        line.Issue,
        line.DeliveryNote, line.Product?.InternalCode, line.Product?.SupplierSku, line.Product?.ByMetre == true,
        line.Product?.OldPrice is { } old ? MoneyDto.Hryvnia(old) : null);

    /// <summary>Online payment, with the banks and wallets the buyer picks from when they are known.</summary>
    private static PaymentMethodOptionDto CardOption(IReadOnlyList<CardPaymentOption>? options) => new(
        PaymentCodes.Card,
        options?.Any(o => o.Code == "wallet") == true ? "Онлайн: картка, Apple Pay, Google Pay" : "Онлайн карткою",
        options?.Select(o => new CardPaymentOptionDto(o.Code, o.Name, o.Hint)).ToList());

    private static List<PaymentMethodOptionDto> Payments(DeliveryAvailability availability, bool card, IReadOnlyList<CardPaymentOption>? cardOptions, bool bankTransfer, string cashOnDelivery)
    {
        var methods = new List<PaymentMethodOptionDto>(3);
        if (card)
        {
            methods.Add(CardOption(cardOptions));
        }

        if (bankTransfer)
        {
            methods.Add(new(PaymentCodes.BankTransfer, "За реквізитами (IBAN)"));
        }

        if (availability.CashOnDelivery)
        {
            methods.Add(new(PaymentCodes.CashOnDelivery, cashOnDelivery));
        }

        return methods;
    }

    internal sealed record PricedLine(
        Guid ProductId,
        ProductPricing? Product,
        int Quantity,
        bool InStock,
        string? DeliveryNote,
        decimal UnitPrice,
        decimal LineTotal,
        string? Issue);
}
