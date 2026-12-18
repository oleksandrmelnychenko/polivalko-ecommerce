using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PoliValko.Catalog.Contracts;
using PoliValko.Content.Contracts;
using PoliValko.Customers.Contracts;
using PoliValko.Delivery.Contracts;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Configuration;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Notifications;
using PoliValko.Ordering.Features.Shop;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Checkout;

internal sealed class OrderWriter(
    PoliValkoDbContext db,
    CheckoutCalculator calculator,
    IDeliveryDirectory directory,
    IDeliveryAvailability delivery,
    IStoreAddress storeAddress,
    ICatalogFreshness freshness,
    IOptions<SellerOptions> sellerOptions,
    ISettingsStore settings,
    IOutbox outbox,
    TimeProvider time,
    ICustomerDirectory customers,
    ICatalogReservations reservations,
    ICardPayments cards,
    OrderMail mail)
{
    private static string Clip(string value, int max) => value.Length > max ? value[..max] : value;

    public async Task<Results<Created<OrderCreatedDto>, ValidationProblem, ProblemHttpResult>> WriteAsync(
        CreateOrderRequest request, HttpRequest http, string idempotencyKey, CancellationToken ct)
    {
        // The response cache expires before the order does. Never recreate an action or expose its token after expiry.
        if (await db.Set<Order>().AnyAsync(o => o.IdempotencyKey == idempotencyKey, ct))
        {
            return Problems.Create(StatusCodes.Status409Conflict, "idempotency.result_expired",
                "Замовлення з цим ключем уже створене",
                "Перевірте історію замовлень або зверніться до підтримки перед повторним оформленням.");
        }

        var availability = await delivery.GetAsync(ct);
        var bankTransferReady = BankTransferSettingsStore.IsReady(await BankTransferSettingsStore.LoadAsync(db, ct));
        var (errors, valid) = await OrderValidator.ValidateAsync(request, directory, availability, (await cards.GetOptionsAsync(ct)).Count > 0, ct, bankTransferReady);
        if (valid is null)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // Load read-only metadata before taking FOR UPDATE row locks on catalog.product_stock to minimize lock duration.
        var fresh = await freshness.IsFreshAsync(ct);
        var supplierSettings = await calculator.GetSupplierAvailabilitySettingsAsync(ct);
        var pickup = valid.Delivery == DeliveryMethod.Pickup ? availability.Pickup : null;
        if (pickup?.Code == "bucha-store")
        {
            var address = await storeAddress.ReadAsync(ct);
            if (!string.IsNullOrWhiteSpace(address)) pickup = pickup with { Address = address.Trim() };
        }

        var shop = await ShopSettingsStore.LoadAsync(settings, sellerOptions.Value, ct);
        var seller = shop.Seller!;
        var customerId = http.HttpContext.User.CustomerId()
            ?? (valid.Email.Length == 0 ? null : await customers.FindConfirmedIdByEmailAsync(valid.Email, ct));

        await reservations.LockAsync(request.Items!.Select(i => i.ProductId).ToArray(), ct);
        var (lines, subtotal) = await calculator.PriceAsync(request.Items!, ct);
        var issues = lines.Where(l => l.Issue is not null).ToList();
        if (issues.Count > 0)
        {
            return Problems.Create(
                StatusCodes.Status409Conflict,
                "checkout.insufficient_stock",
                "Частини товарів немає в наявності",
                "Змініть кількість або приберіть товари, яких немає в наявності.",
                [new("items", issues.Select(l => new StockIssueDto(l.ProductId, l.Quantity, l.Issue!)).ToList())]);
        }

        var restriction = CheckoutCalculator.DeliveryRestriction(lines);
        if (!CheckoutCalculator.AllowsDelivery(restriction, valid.Delivery, valid.Warehouse?.Type))
        {
            return Problems.Create(StatusCodes.Status409Conflict, "checkout.delivery_restricted",
                "Змініть спосіб отримання", restriction == DeliveryRestrictions.PickupOnly
                    ? "У кошику є товар, для якого доступний лише самовивіз."
                    : "Замовлення не можна доставити в поштомат. Оберіть інший спосіб отримання.");
        }

        if (subtotal != valid.ExpectedTotal)
        {
            return Problems.Create(
                StatusCodes.Status409Conflict,
                "checkout.price_changed",
                "Ціни змінилися",
                "Перевірте нову суму замовлення перед підтвердженням.",
                [new("total", MoneyDto.Hryvnia(subtotal))]);
        }

        var awaitsPayment = valid.Payment is PaymentMethod.Card or PaymentMethod.BankTransfer;
        var now = time.GetUtcNow();
        var number = await db.Database
            .SqlQuery<long>($"SELECT nextval('ordering.order_number_seq') AS \"Value\"")
            .SingleAsync(ct);
        var (token, tokenHash) = OrderTokens.Create();
        var orderId = Guid.CreateVersion7(now);
        IReadOnlyList<OrderProductReservationDto> splitReservations;
        try
        {
            splitReservations = await reservations.ReserveSplitAsync(
                orderId, request.Items!.ToDictionary(i => i.ProductId, i => i.Quantity), ct);
        }
        catch (StockShortageException ex)
        {
            return Problems.Create(StatusCodes.Status409Conflict, "checkout.insufficient_stock", "Недостатньо складових набору", ex.Message);
        }
        var pricedByProduct = lines.ToDictionary(l => l.ProductId, l => l.Product!);
        var requiresConfirmation = !fresh || splitReservations.Any(r =>
            r.ShortageQuantity > 0
            && (supplierSettings.CheckoutPolicyWhenShort == CheckoutShortagePolicies.AwaitingConfirmation
                || (r.ReservedQuantity + r.ShortageQuantity) > pricedByProduct[r.ProductId].OwnFreeQuantity + pricedByProduct[r.ProductId].SupplierAvailableQuantity));
        var status = requiresConfirmation
            ? OrderStatus.AwaitingConfirmation
            : awaitsPayment
                ? OrderStatus.AwaitingPayment
                : OrderStatus.New;

        var order = new Order
        {
            Id = orderId,
            Number = OrderNumbers.From(number),
            AccessTokenHash = tokenHash,
            IdempotencyKey = idempotencyKey,
            Status = status,
            PaymentMethod = valid.Payment,
            DeliveryMethod = valid.Delivery,
            CustomerName = valid.Name,
            CustomerPhone = valid.Phone,
            CustomerEmail = valid.Email.Length == 0 ? null : valid.Email,
            RecipientName = valid.RecipientName,
            RecipientPhone = valid.RecipientPhone,
            SettlementRef = valid.Settlement?.Ref,
            SettlementName = valid.Settlement?.Name,
            IsPostomat = valid.Warehouse?.Type == WarehouseType.Postomat,
            WarehouseRef = valid.Warehouse?.Ref,
            WarehouseName = valid.Warehouse is { } w ? Clip($"{w.Name}, {w.Address}", 300) : null,
            DeliveryAddress = valid.Address,
            PickupAddress = pickup is null ? null : $"{pickup.Name}, {pickup.Address}",
            Comment = valid.Comment,
            NoCallback = valid.NoCallback,
            InvoiceRequested = valid.InvoiceRequested,
            SellerName = seller.Name,
            SellerTaxId = seller.TaxId,
            Subtotal = subtotal,
            Total = subtotal,
            CreatedAt = now,
            Items = lines.Select(l => new OrderItem
            {
                Id = Guid.CreateVersion7(now),
                OrderId = orderId,
                ProductId = l.ProductId,
                Sku = l.Product!.Sku,
                InternalCode = l.Product!.InternalCode,
                SupplierSku = l.Product!.SupplierSku,
                Name = l.Product.Name,
                Slug = l.Product.Slug,
                ImageUrl = l.Product.ImageUrl,
                UnitPrice = l.UnitPrice,
                Quantity = l.Quantity,
                LineTotal = l.LineTotal,
            }).ToList(),
        };
        order.InitPaymentStatus();
        if (customerId is { } owner)
        {
            order.LinkCustomer(owner);
        }

        order.History.Add(new OrderStatusChange
        {
            Id = Guid.CreateVersion7(now),
            OrderId = orderId,
            From = null,
            To = status,
            At = now,
            By = OrderActors.Customer,
        });

        db.Add(order);
        outbox.Enqueue(new OrderPlaced(order.Id));
        if (shop.MetaPixelEnabled == true && shop.MetaPixelId is { Length: >= 10 and <= 20 } pixel &&
            request.ConsentedPixelId == pixel && pixel.All(char.IsAsciiDigit) &&
            request.MetaBrowserId is { Length: > 0 and <= 100 } browser &&
            System.Text.RegularExpressions.Regex.IsMatch(browser, @"\Afb\.[0-9]\.[0-9]{13}\.[0-9]{1,32}\z") &&
            http.Headers.UserAgent.ToString() is { Length: > 0 and <= 512 } agent)
        {
            outbox.Enqueue(new MetaPurchase(pixel, browser, agent, order.Number, now.ToUnixTimeSeconds(), subtotal,
                order.Items.Select(i => new ConversionItem(i.InternalCode ?? i.ProductId.ToString(), i.Quantity, i.UnitPrice)).ToArray()));
        }
        outbox.Enqueue(new OrderExportRequested(order.Id));
        await db.SaveChangesAsync(ct);
        mail.Queue(order, token, pricedByProduct.Where(x => x.Value.ByMetre).Select(x => x.Key).ToHashSet());

        return TypedResults.Created(
            $"/api/v1/orders/{order.Number}",
            new OrderCreatedDto(order.Number, token, order.Status, order.PaymentStatus, MoneyDto.Hryvnia(order.Total), OrderMapping.CanPay(order)));
    }
}
