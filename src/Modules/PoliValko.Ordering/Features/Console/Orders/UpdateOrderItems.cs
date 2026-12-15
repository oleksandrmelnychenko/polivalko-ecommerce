using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Features.Notifications;
using PoliValko.Ordering.Persistence;

namespace PoliValko.Ordering.Features.Console.Orders;

public sealed record UpdateOrderItemsRequest(IReadOnlyList<CartLineRequest>? Items, string? Reason = null);

internal static class UpdateOrderItems
{
    public static async Task<Results<Ok<ConsoleOrderDto>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        string number,
        UpdateOrderItemsRequest request,
        ClaimsPrincipal user,
        PoliValkoDbContext db,
        ICatalogPricing pricing,
        ICatalogReservations reservations,
        IOutbox outbox,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        CheckoutCalculator.ValidateItems(request.Items, errors);
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (reason is { Length: > 500 }) errors["reason"] = ["Причина має бути не довшою за 500 символів."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number = {number} FOR UPDATE", ct);
        var order = await OrderLoader.LoadAsync(db, number, tracking: true, ct);
        if (order is null) return ConsoleOrderMapping.NotFound(number);

        var hasManualPayments = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM ordering.order_receipts WHERE order_id = {order.Id}
            """).AnyAsync(ct);
        if (!ConsoleOrderMapping.CanEditItems(order) || hasManualPayments)
        {
            return Problems.Create(
                StatusCodes.Status409Conflict,
                "ordering.items_edit_blocked",
                "Редагування складу недоступне",
                "Змінювати позиції можна лише для неоплаченого й невідвантаженого замовлення без повернень і ручних оплат.");
        }

        var oldItems = order.Items.ToDictionary(i => i.ProductId);
        var requestedMap = request.Items!.ToDictionary(i => i.ProductId, i => i.Quantity);
        var allProductIds = oldItems.Keys.Union(requestedMap.Keys).Distinct().OrderBy(id => id).ToArray();
        await reservations.LockAsync(allProductIds, ct);

        var catalogProducts = await pricing.GetForConsoleAsync(requestedMap.Keys.ToList(), ct);
        var issues = new List<StockIssueDto>();
        var now = time.GetUtcNow();
        var nextItems = new List<OrderItem>(request.Items!.Count);

        foreach (var line in request.Items!)
        {
            var hasOld = oldItems.TryGetValue(line.ProductId, out var oldItem);
            var delta = line.Quantity - (hasOld ? oldItem!.Quantity : 0);

            catalogProducts.TryGetValue(line.ProductId, out var catalog);
            if (!hasOld && (catalog is null || catalog.Price <= 0 || !catalog.InStock))
            {
                issues.Add(new StockIssueDto(line.ProductId, line.Quantity, QuoteIssues.Unavailable));
                continue;
            }

            if (hasOld && delta > 0 && (catalog is null
                || catalog.AvailabilityMode == ProductAvailabilityModes.ForceOutOfStock
                || (catalog.AvailabilityMode == ProductAvailabilityModes.WarehouseOnly && catalog.OwnFreeQuantity < delta)))
            {
                issues.Add(new StockIssueDto(line.ProductId, line.Quantity, QuoteIssues.Unavailable));
                continue;
            }

            var unitPrice = hasOld ? oldItem!.UnitPrice : catalog!.Price;
            nextItems.Add(new OrderItem
            {
                Id = Guid.CreateVersion7(now),
                OrderId = order.Id,
                ProductId = line.ProductId,
                Sku = hasOld ? oldItem!.Sku : catalog!.Sku,
                InternalCode = hasOld ? oldItem!.InternalCode : catalog!.InternalCode,
                SupplierSku = hasOld ? oldItem!.SupplierSku : catalog!.SupplierSku,
                Name = hasOld ? oldItem!.Name : catalog!.Name,
                Slug = hasOld ? oldItem!.Slug : catalog!.Slug,
                ImageUrl = hasOld ? oldItem!.ImageUrl : catalog!.ImageUrl,
                UnitPrice = unitPrice,
                Quantity = line.Quantity,
                LineTotal = unitPrice * line.Quantity,
            });
        }

        if (issues.Count > 0)
        {
            return Problems.Create(
                StatusCodes.Status409Conflict,
                "checkout.insufficient_stock",
                "Недостатньо залишку для оновлення складу",
                "Зменшіть кількість або приберіть недоступні товари.",
                [new("items", issues)]);
        }

        try
        {
            await reservations.AdjustReservationAsync(order.Id, requestedMap, ct);
        }
        catch (StockShortageException ex)
        {
            return Problems.Create(StatusCodes.Status409Conflict, "ordering.stock_shortage", "Недостатньо залишку на складі", ex.Message);
        }

        var oldTotal = order.Total;
        var nextSubtotal = nextItems.Sum(i => i.LineTotal);
        var itemsChanged = oldItems.Count != nextItems.Count
            || nextItems.Any(n => !oldItems.TryGetValue(n.ProductId, out var prev) || prev.Quantity != n.Quantity || prev.UnitPrice != n.UnitPrice);
        if (itemsChanged || oldTotal != nextSubtotal)
        {
            outbox.Enqueue(new PaymentCancellationRequested(order.Id));
        }

        var historyNote = string.IsNullOrEmpty(reason)
            ? $"Оновлено склад замовлення ({OrderMoney.Money(oldTotal)} → {OrderMoney.Money(nextSubtotal)})"
            : $"Оновлено склад: {reason} ({OrderMoney.Money(oldTotal)} → {OrderMoney.Money(nextSubtotal)})";
        if (historyNote.Length > 500) historyNote = historyNote[..500];

        order.ReplaceItems(nextItems, nextSubtotal, now, user.StaffName(), historyNote);
        audit.Record("order.items_updated", "Order", order.Number,
            new { oldTotal, newTotal = nextSubtotal, lines = nextItems.Count, reason });

        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Create(StatusCodes.Status409Conflict, "ordering.concurrent_update", "Замовлення щойно змінилося", "Оновіть картку замовлення.");
        }

        return TypedResults.Ok(await ConsoleOrderMapping.ToDtoAsync(db, order, reservations, ct));
    }
}
