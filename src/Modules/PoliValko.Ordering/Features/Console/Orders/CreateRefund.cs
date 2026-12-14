using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Cancellation;
using PoliValko.Ordering.Persistence;

namespace PoliValko.Ordering.Features.Console.Orders;

internal static class CreateRefund
{
    public static async Task<Results<Ok<ConsoleOrderDto>, ValidationProblem, ProblemHttpResult, ForbidHttpResult>> HandleAsync(
        string number,
        CreateRefundRequest request,
        HttpContext http,
        ClaimsPrincipal user,
        IStaffAccessResolver accessResolver,
        PoliValkoDbContext db,
        IOutbox outbox,
        ICatalogReservations reservations,
        IExternalOrderSyncStatus orderSync,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (request.CancelOrderOnSuccess)
        {
            var access = await accessResolver.GetStaffAccessAsync(http.User, http.Items, ct);
            if (access is null || !access.Has(PermissionKeys.OrdersStatusChange))
            {
                return TypedResults.Forbid();
            }
        }
        // A card refund adds rows but leaves the order row unchanged, so its version check never fires.
        // The row lock makes parallel requests see each other's refunds when they count what is still refundable.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number = {number} FOR UPDATE", ct);
        var order = await OrderLoader.LoadAsync(db, number, tracking: true, ct);
        if (order is null)
        {
            return ConsoleOrderMapping.NotFound(number);
        }

        if (order.Status is OrderStatus.Confirmed or OrderStatus.Paid
            && await CreateWaybill.ExistingAsync(db, order.Id, ct) != null)
            return Problems.Create(409, "ordering.waybill_check", "Перевірте ТТН",
                "Повернення до відправлення змінить суму оформленої ТТН.");

        var available = await ConsoleOrderMapping.RefundLimitAsync(db, order, ct);
        if (ConsoleOrderMapping.RefundMethodFor(order, available) is not { } method)
        {
            return Problems.Create(
                StatusCodes.Status409Conflict,
                "ordering.refund_not_available",
                "Повернення недоступне",
                "Перевірте підтверджену оплату та залишок доступних до повернення коштів.");
        }

        var errors = new Dictionary<string, string[]>();
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
        {
            errors["reason"] = ["Вкажіть причину повернення (до 500 символів)."];
        }

        var refundable = ConsoleOrderMapping.Refundable(order, available).ToDictionary(r => r.ProductId, r => r.Quantity);
        var requested = request.Lines ?? [];
        var lines = requested.Where(l => l is not null && l.Quantity != 0).ToList();
        if (lines.Count == 0)
        {
            errors["lines"] = ["Оберіть товари й кількість для повернення."];
        }
        else if (requested.Any(l => l is null)
                 || lines.Select(l => l.ProductId).Distinct().Count() != lines.Count
                 || lines.Any(l => l.Quantity < 0 || !refundable.TryGetValue(l.ProductId, out var max) || l.Quantity > max))
        {
            errors["lines"] = ["Кількість для повернення не може перевищувати куплену й ще не повернуту."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = time.GetUtcNow();
        var refundId = Guid.CreateVersion7(now);
        var refundLines = lines.Select(l =>
        {
            var item = order.Items.Single(i => i.ProductId == l.ProductId);
            return new OrderRefundLine { Id = Guid.CreateVersion7(now), RefundId = refundId, OrderItemId = item.Id, Quantity = l.Quantity, Amount = item.UnitPrice * l.Quantity };
        }).ToList();
        var amount = refundLines.Sum(l => l.Amount);
        if (amount > available)
            return Problems.Create(StatusCodes.Status409Conflict, "ordering.refund_limit", "Сума перевищує доступний залишок",
                "Перевірте суму підтверджених оплат і попередніх повернень.");

        if (request.CancelOrderOnSuccess)
        {
            if (order.Status is not (OrderStatus.Paid or OrderStatus.ReadyForPickup) || order.NavkoloShippedAt is not null)
            {
                return Problems.Create(
                    StatusCodes.Status409Conflict,
                    "ordering.cannot_cancel_with_refund",
                    "Скасування разом із поверненням недоступне",
                    "Автоматично скасувати замовлення після повернення можна лише для оплачених і ще не відвантажених замовлень.");
            }

            var completed = Math.Max(order.RefundedAmount, order.Refunds.Where(r => r.Status == RefundStatus.Succeeded).Sum(r => r.Amount));
            if (completed + amount < order.Total)
            {
                return Problems.Create(
                    StatusCodes.Status409Conflict,
                    "ordering.partial_refund_cannot_cancel",
                    "Скасування доступне лише для повного повернення",
                    "Щоб скасувати замовлення разом із поверненням, оберіть усі неповернені позиції на повну суму замовлення.");
            }
        }

        var refund = new OrderRefund
        {
            Id = refundId,
            OrderId = order.Id,
            Method = method,
            Status = RefundStatus.Pending,
            Amount = amount,
            Reason = reason!,
            RequestedBy = user.StaffName(),
            ReturnToStock = request.ReturnToStock,
            CancelOrderOnSuccess = request.CancelOrderOnSuccess,
            CreatedAt = now,
            Lines = refundLines,
        };
        order.Refunds.Add(refund);

        if (method == RefundMethod.Provider)
        {
            // Card refunds mutate reservations/stock only once the payment provider confirms success
            // (see OrderPayments.CompleteRefundAsync), so rejected refunds never leave phantom stock.
            outbox.Enqueue(new RefundRequested(order.Id, refund.Id));
        }
        else
        {
            if (request.AccountId is not Guid accountId)
                return TypedResults.ValidationProblem(new Dictionary<string,string[]> { ["accountId"] = ["Оберіть касу або рахунок для повернення."] });
            var refundDay = request.PaymentDay ?? DateOnly.FromDateTime(PoliValko.SharedKernel.KyivTime.ToLocal(now).DateTime);
            var owners = await db.Database.SqlQuery<Guid>($"""
                SELECT org_id AS "Value" FROM accounting.money_accounts
                WHERE id = {accountId} AND NOT is_archived AND opening_day <= {refundDay} FOR SHARE
                """).ToListAsync(ct);
            if (owners.Count == 0)
            {
                return Problems.Create(StatusCodes.Status409Conflict, "ordering.invalid_account",
                    "Обрану касу або рахунок не знайдено", "Оберіть активну касу чи банківський рахунок.");
            }

            // An order can have receipts for several owners. A backdated payout must
            // leave enough of this owner's receipts to cover any later booked refunds.
            if (await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM ordering.order_receipts WHERE order_id={order.Id}
                """).AnyAsync(ct))
            {
                var orgId = owners.Single();
                var capacity = await db.Database.SqlQuery<decimal>($"""
                    WITH daily AS (
                        SELECT greatest(t.day,{refundDay}) AS day,sum(t.amount) AS change
                        FROM accounting.money_transactions t JOIN accounting.money_accounts a ON a.id=t.account_id
                        WHERE t.order_id={order.Id} AND a.org_id={orgId} AND t.kind IN ('order_payment','order_refund')
                        GROUP BY 1
                    ), balances AS (
                        SELECT sum(coalesce(d.change,0)) OVER (ORDER BY dates.day) AS available
                        FROM (SELECT {refundDay}::date AS day UNION SELECT day FROM daily) dates
                        LEFT JOIN daily d ON d.day=dates.day
                    ) SELECT min(available) AS "Value" FROM balances
                    """).SingleAsync(ct);
                if (amount > capacity)
                    return Problems.Create(StatusCodes.Status409Conflict, "ordering.refund_owner_balance",
                        "Недостатньо оплат цього отримувача", "Звірте ФОП, дату виплати й оплати за цим замовленням.");
            }
            order.ApplySucceededRefund(refund, now);
            outbox.Enqueue(new FiscalReceiptRequested(order.Id, FiscalTrigger.Refund, refund.Id));
            await reservations.ApplyRefundAsync(
                order.Id,
                lines.ToDictionary(l => l.ProductId, l => l.Quantity),
                request.ReturnToStock,
                ct);
            var txId = Guid.CreateVersion7(now);
            var refText = $"Повернення за замовленням {order.Number}";
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, note, order_id, order_refund_id, created_by)
                VALUES ({txId}, {accountId}, {refundDay}, 'order_refund', {-refund.Amount}, 'Повернення покупцю', {refText}, {reason}, {order.Id}, {refund.Id}, {user.StaffName()})
                ON CONFLICT (order_refund_id) WHERE order_refund_id IS NOT NULL DO NOTHING
                """, ct);

            if (refund.CancelOrderOnSuccess
                && order.PaymentStatus == PaymentStatus.Refunded
                && order.Status is OrderStatus.Paid or OrderStatus.ReadyForPickup
                && order.NavkoloShippedAt is null)
            {
                var fromStatus = order.Status;
                order.ChangeStatus(OrderStatus.Cancelled, now, user.StaffName(), reason!);
                await OrderCancellationEffects.ApplyAsync(order, outbox, reservations, await orderSync.IsEnabledAsync(ct), ct);
                audit.Record("order.status_changed", "Order", order.Number,
                    new { from = fromStatus, to = OrderStatus.Cancelled, reason, viaRefundId = refund.Id });
            }
        }

        audit.Record("order.refund_created", "Order", order.Number, new { refund.Id, method, amount = refund.Amount, reason, lines = lines.Count, returnToStock = request.ReturnToStock, cancelOrderOnSuccess = request.CancelOrderOnSuccess });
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
