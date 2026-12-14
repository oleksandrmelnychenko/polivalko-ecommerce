using System.Security.Claims;
using PoliValko.Catalog.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Cancellation;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Persistence;

namespace PoliValko.Ordering.Features.Console.Orders;

internal static class ChangeOrderStatus
{
    public static async Task<Results<Ok<ConsoleOrderDto>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        string number,
        ChangeOrderStatusRequest request,
        ClaimsPrincipal user,
        PoliValkoDbContext db,
        IOutbox outbox,
        ICatalogReservations reservations,
        IExternalOrderSyncStatus orderSync,
        IWaybillRegistry registry,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (request.Status is not { } target)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Оберіть новий статус."] });
        }

        if (request.Reason is { Length: > 500 })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["Не більше 500 символів."] });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number = {number} FOR UPDATE", ct);
        var order = await OrderLoader.LoadAsync(db, number, tracking: true, ct);
        if (order is null)
        {
            return ConsoleOrderMapping.NotFound(number);
        }

        var allowed = OrderTransitions.Allowed(order);
        if (!OrderTransitions.IsAllowed(order, target))
        {
            var detail = target == OrderStatus.Cancelled && !OrderTransitions.CanCancel(order)
                ? "Замовлення оплачене онлайн: спочатку оформіть повне повернення коштів."
                : allowed.Count == 0
                    ? "Замовлення в кінцевому статусі. Подальші переходи недоступні."
                    : $"Із поточного статусу дозволено: {string.Join(", ", allowed.Select(OrderCsv.StatusLabel))}.";
            return Problems.Create(StatusCodes.Status409Conflict, "ordering.invalid_transition", "Такий перехід статусу недоступний", detail);
        }

        if (target is OrderStatus.Shipped or OrderStatus.ReadyForPickup or OrderStatus.Completed
            && await reservations.HasUnfulfilledShortageAsync(order.Id, ct))
        {
            return Problems.Create(
                StatusCodes.Status409Conflict,
                "ordering.shortage_unfulfilled",
                "Непокритий дефіцит на дозакупівлю",
                "Замовлення має непокритий дефіцит товарів на дозакупівлю. Спершу оприбуткуйте поставку на склад і закрийте дефіцит.");
        }

        if (target == OrderStatus.Shipped && await DeliveryPrepayment.ReadAsync(db, order, ct) is { IsDue: true } plan)
        {
            return Problems.Create(StatusCodes.Status409Conflict, "ordering.prepayment_required",
                "Потрібна передоплата", $"До відправлення зафіксуйте ще {plan.Due.Value} грн передоплати.");
        }

        if (target == OrderStatus.Shipped && order.DeliveryMethod == DeliveryMethod.NovaPoshta)
        {
            await CreateWaybill.ReconcileAsync(db, registry, order, ct);
            var cod = order.PaymentMethod == PaymentMethod.CashOnDelivery
                ? Math.Max(0, order.Total - await DeliveryPrepayment.ReceivedAsync(db, order.Id, ct)) : 0m;
            if (await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM ordering.waybill_requests WHERE order_id={order.Id}
                    AND (cod <> {cod} OR number IS NULL)
                """).AnyAsync(ct))
                return Problems.Create(409, "ordering.waybill_check", "Перевірте ТТН",
                    "Створення ТТН ще не підтверджено або сума післяплати змінилася.");
        }

        var from = order.Status;
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        var now = time.GetUtcNow();
        var staff = user.StaffName();
        if (from == OrderStatus.AwaitingConfirmation
            && target == OrderStatus.Confirmed
            && order.PaymentMethod is PaymentMethod.Card or PaymentMethod.BankTransfer
            && order.PaymentStatus is PaymentStatus.Pending or PaymentStatus.Failed)
        {
            order.ChangeStatus(OrderStatus.Confirmed, now, staff, reason);
            target = OrderStatus.AwaitingPayment;
            order.ChangeStatus(OrderStatus.AwaitingPayment, now.AddTicks(1), staff, "Відкрито оплату після підтвердження замовлення");
        }
        else
        {
            order.ChangeStatus(target, now, staff, reason);
        }

        if (target == OrderStatus.Completed && (order.PaymentMethod is not (PaymentMethod.Card or PaymentMethod.BankTransfer) || order.PaymentStatus is PaymentStatus.Succeeded or PaymentStatus.PartiallyRefunded))
        {
            outbox.Enqueue(new FiscalReceiptRequested(order.Id, FiscalTrigger.Completion));
        }

        if (target == OrderStatus.Cancelled)
        {
            await OrderCancellationEffects.ApplyAsync(order, outbox, reservations, await orderSync.IsEnabledAsync(ct), ct);
            if (from == OrderStatus.Shipped)
            {
                if (request.ReturnToStock)
                {
                    await reservations.RestockAsync(order.Id, ct);
                }
                else
                {
                    var quantities = order.Items
                        .GroupBy(i => i.ProductId)
                        .ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
                    await reservations.ApplyRefundAsync(order.Id, quantities, returnToStock: false, ct);
                }
            }
        }

        if (target is OrderStatus.Shipped or OrderStatus.Completed)
        {
            try
            {
                await reservations.ConsumeAsync(order.Id, ct);
            }
            catch (StockShortageException ex)
            {
                return Problems.Create(StatusCodes.Status409Conflict, "ordering.stock_shortage", "Недостатньо залишку на складі", ex.Message);
            }
        }

        audit.Record("order.status_changed", "Order", order.Number,
            new { from, to = target, reason, returnToStock = target == OrderStatus.Cancelled && from == OrderStatus.Shipped ? request.ReturnToStock : (bool?)null });
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Create(StatusCodes.Status409Conflict, "ordering.concurrent_update", "Замовлення щойно змінилося", "Оновіть картку замовлення.");
        }

        return TypedResults.Ok(await ConsoleOrderMapping.ToDtoAsync(db, order, reservations, ct));
    }
}
