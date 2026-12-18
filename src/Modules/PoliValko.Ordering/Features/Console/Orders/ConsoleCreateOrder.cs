using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PoliValko.Catalog.Contracts;
using PoliValko.Content.Contracts;
using PoliValko.Customers.Contracts;
using PoliValko.Delivery.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Idempotency;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Configuration;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Shop;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Console.Orders;

public sealed record ConsoleCreateOrderRequest(
    IReadOnlyList<CartLineRequest>? Items,
    string? CustomerName,
    string? CustomerPhone,
    string? CustomerEmail,
    DeliveryRequest? Delivery,
    string? PaymentMethod,
    string? Comment = null,
    string? InternalNote = null,
    RecipientRequest? Recipient = null,
    bool NoCallback = false,
    bool InvoiceRequested = false);

internal static class ConsoleCreateOrder
{
    public static async Task<Results<Created<ConsoleOrderDto>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        ConsoleCreateOrderRequest request,
        HttpRequest http,
        ClaimsPrincipal user,
        PoliValkoDbContext db,
        ICatalogPricing pricing,
        ICatalogReservations reservations,
        IDeliveryDirectory directory,
        IDeliveryAvailability deliveryAvailability,
        IStoreAddress storeAddress,
        IOptions<SellerOptions> sellerOptions,
        ISettingsStore settings,
        ICustomerDirectory customers,
        IOutbox outbox,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        CheckoutCalculator.ValidateItems(request.Items, errors);

        var name = request.CustomerName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length is < 2 or > 100 || name.Any(char.IsControl))
            errors["customerName"] = ["Вкажіть ім'я та прізвище покупця (від 2 до 100 символів)."];

        if (!PhoneNumber.TryNormalizeUa(request.CustomerPhone, out var phone))
            errors["customerPhone"] = ["Вкажіть український номер телефону, наприклад +380 67 123 45 67."];

        var email = string.IsNullOrWhiteSpace(request.CustomerEmail) ? null : request.CustomerEmail.Trim();
        if (email is not null && !EmailAddress.IsValid(email))
            errors["customerEmail"] = ["Перевірте електронну пошту, наприклад name@example.com."];

        string? recipientName = null;
        string? recipientPhone = null;
        if (request.Recipient is { } recipient && (!string.IsNullOrWhiteSpace(recipient.Name) || !string.IsNullOrWhiteSpace(recipient.Phone)))
        {
            recipientName = recipient.Name?.Trim();
            if (string.IsNullOrEmpty(recipientName) || recipientName.Length is < 2 or > 100 || recipientName.Any(char.IsControl))
                errors["recipient.name"] = ["Вкажіть ім'я та прізвище отримувача (від 2 до 100 символів)."];
            if (!PhoneNumber.TryNormalizeUa(recipient.Phone, out var normRecPhone))
                errors["recipient.phone"] = ["Вкажіть український номер телефону отримувача."];
            else recipientPhone = normRecPhone;
        }

        var delivery = DeliveryCodes.Parse(request.Delivery?.Method);
        Settlement? settlement = null;
        Warehouse? warehouse = null;
        string? address = null;
        if (delivery is null)
        {
            errors["delivery.method"] = ["Оберіть спосіб отримання."];
        }
        else if (delivery is DeliveryMethod.NovaPoshta or DeliveryMethod.NovaPoshtaCourier)
        {
            settlement = string.IsNullOrWhiteSpace(request.Delivery!.SettlementRef)
                ? null
                : await directory.FindSettlementAsync(request.Delivery.SettlementRef, ct);
            if (settlement is null)
            {
                errors["delivery.settlementRef"] = ["Оберіть населений пункт зі списку."];
            }
            else if (delivery == DeliveryMethod.NovaPoshtaCourier)
            {
                var street = request.Delivery.Address?.Street?.Trim();
                var house = request.Delivery.Address?.House?.Trim();
                var apt = request.Delivery.Address?.Apartment?.Trim();
                if (string.IsNullOrEmpty(street) || street.Length is < 2 or > 150)
                    errors["delivery.address.street"] = ["Вкажіть вулицю."];
                if (string.IsNullOrEmpty(house) || house.Length > 20)
                    errors["delivery.address.house"] = ["Вкажіть номер будинку."];
                if (apt is { Length: > 20 })
                    errors["delivery.address.apartment"] = ["Номер квартири має бути не довшим за 20 символів."];
                if (!string.IsNullOrEmpty(street) && !string.IsNullOrEmpty(house))
                    address = string.IsNullOrEmpty(apt) ? $"{street}, буд. {house}" : $"{street}, буд. {house}, кв. {apt}";
            }
            else
            {
                warehouse = string.IsNullOrWhiteSpace(request.Delivery.WarehouseRef)
                    ? null
                    : await directory.FindWarehouseAsync(request.Delivery.WarehouseRef, ct);
                if (warehouse is null || warehouse.SettlementRef != settlement.Ref)
                    errors["delivery.warehouseRef"] = ["Оберіть відділення або поштомат зі списку."];
            }
        }

        var payment = PaymentCodes.Parse(request.PaymentMethod);
        if (payment is null)
            errors["paymentMethod"] = ["Оберіть спосіб оплати."];

        var comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
        if (comment is { Length: > 1000 }) errors["comment"] = ["Коментар має бути не довшим за 1000 символів."];
        var internalNote = string.IsNullOrWhiteSpace(request.InternalNote) ? null : request.InternalNote.Trim();
        if (internalNote is { Length: > 1000 }) errors["internalNote"] = ["Службова нотатка має бути не довшою за 1000 символів."];

        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var idempotencyKey = http.Headers[IdempotencyHeaders.Key].ToString();
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            idempotencyKey = $"console:{Guid.CreateVersion7():N}";

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.Set<Order>().AnyAsync(o => o.IdempotencyKey == idempotencyKey, ct))
        {
            return Problems.Create(StatusCodes.Status409Conflict, "idempotency.result_expired",
                "Замовлення з цим ключем уже створене", "Перевірте список замовлень перед повторним створенням.");
        }

        var itemIds = request.Items!.Select(i => i.ProductId).ToArray();
        await reservations.LockAsync(itemIds, ct);
        var products = await pricing.GetAsync(itemIds, ct);

        var issues = new List<StockIssueDto>();
        var priced = new List<(CartLineRequest Line, ProductPricing Product, decimal LineTotal)>(request.Items!.Count);
        foreach (var line in request.Items!)
        {
            if (!products.TryGetValue(line.ProductId, out var product) || product.Price <= 0 || !product.InStock)
            {
                issues.Add(new StockIssueDto(line.ProductId, line.Quantity, QuoteIssues.Unavailable));
                continue;
            }
            priced.Add((line, product, product.Price * line.Quantity));
        }

        if (issues.Count > 0)
        {
            return Problems.Create(
                StatusCodes.Status409Conflict,
                "checkout.insufficient_stock",
                "Частини товарів немає в наявності",
                "Змініть кількість або приберіть товари, яких немає в наявності.",
                [new("items", issues)]);
        }

        var subtotal = priced.Sum(p => p.LineTotal);
        var now = time.GetUtcNow();
        var number = await db.Database.SqlQuery<long>($"SELECT nextval('ordering.order_number_seq') AS \"Value\"").SingleAsync(ct);
        var (_, tokenHash) = OrderTokens.Create();
        var orderId = Guid.CreateVersion7(now);
        var supplierSettings = await pricing.GetSupplierAvailabilitySettingsAsync(ct);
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
        var pricedByProduct = priced.ToDictionary(p => p.Line.ProductId, p => p.Product);
        var requiresConfirmation = splitReservations.Any(r =>
            r.ShortageQuantity > 0
            && (supplierSettings.CheckoutPolicyWhenShort == CheckoutShortagePolicies.AwaitingConfirmation
                || (r.ReservedQuantity + r.ShortageQuantity) > pricedByProduct[r.ProductId].OwnFreeQuantity + pricedByProduct[r.ProductId].SupplierAvailableQuantity));
        var availability = await deliveryAvailability.GetAsync(ct);
        var pickup = delivery == DeliveryMethod.Pickup ? availability.Pickup : null;
        if (pickup?.Code == "bucha-store")
        {
            var addr = await storeAddress.ReadAsync(ct);
            if (!string.IsNullOrWhiteSpace(addr)) pickup = pickup with { Address = addr.Trim() };
        }

        var seller = await ShopSettingsStore.LoadSellerAsync(settings, sellerOptions.Value, ct);
        var initialStatus = requiresConfirmation
            ? OrderStatus.AwaitingConfirmation
            : payment is PaymentMethod.Card or PaymentMethod.BankTransfer
                ? OrderStatus.AwaitingPayment
                : OrderStatus.Confirmed;
        var staff = user.StaffName();

        var order = new Order
        {
            Id = orderId,
            Number = OrderNumbers.From(number),
            AccessTokenHash = tokenHash,
            IdempotencyKey = idempotencyKey,
            Status = initialStatus,
            PaymentMethod = payment!.Value,
            DeliveryMethod = delivery!.Value,
            CustomerName = name!,
            CustomerPhone = phone,
            CustomerEmail = email,
            RecipientName = recipientName,
            RecipientPhone = recipientPhone,
            SettlementRef = settlement?.Ref,
            SettlementName = settlement?.Name,
            WarehouseRef = warehouse?.Ref,
            WarehouseName = warehouse is { } w ? Clip($"{w.Name}, {w.Address}", 300) : null,
            DeliveryAddress = address,
            PickupAddress = pickup is null ? null : $"{pickup.Name}, {pickup.Address}",
            Comment = comment,
            NoCallback = request.NoCallback,
            InvoiceRequested = request.InvoiceRequested,
            SellerName = seller.Name,
            SellerTaxId = seller.TaxId,
            CreatedAt = now,
        };
        order.ReplaceItems(
            priced.Select(p => new OrderItem
            {
                Id = Guid.CreateVersion7(now),
                OrderId = orderId,
                ProductId = p.Line.ProductId,
                Sku = p.Product.Sku,
                InternalCode = p.Product.InternalCode,
                SupplierSku = p.Product.SupplierSku,
                Name = p.Product.Name,
                Slug = p.Product.Slug,
                ImageUrl = p.Product.ImageUrl,
                UnitPrice = p.Product.Price,
                Quantity = p.Line.Quantity,
                LineTotal = p.LineTotal,
            }).ToList(),
            subtotal,
            now,
            staff,
            "Замовлення створено вручну в консолі");
        order.History.Clear();
        order.History.Add(new OrderStatusChange
        {
            Id = Guid.CreateVersion7(now),
            OrderId = orderId,
            From = null,
            To = initialStatus,
            At = now,
            By = staff,
            Reason = "Створено вручну в консолі",
        });
        if (!string.IsNullOrEmpty(internalNote))
        {
            order.ChangeInternalNote(internalNote, now, staff);
        }

        order.InitPaymentStatus();
        if (email is not null && await customers.FindConfirmedIdByEmailAsync(email, ct) is { } owner)
        {
            order.LinkCustomer(owner);
        }

        db.Add(order);
        outbox.Enqueue(new OrderPlaced(order.Id));
        outbox.Enqueue(new OrderExportRequested(order.Id));
        audit.Record("order.created_manually", "Order", order.Number,
            new { order.Id, order.Total, items = order.Items.Count, payment = payment.Value, delivery = delivery.Value });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return TypedResults.Created($"/api/v1/console/orders/{order.Number}", await ConsoleOrderMapping.ToDtoAsync(db, order, reservations, ct));
    }

    private static string Clip(string value, int max) => value.Length > max ? value[..max] : value;
}
