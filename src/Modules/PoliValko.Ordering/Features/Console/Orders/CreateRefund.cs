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
using PoliValko.Ordering.Persistence;

namespace PoliValko.Ordering.Features.Console.Orders;

internal static class CreateRefund
{
    public static async Task<Results<Ok<ConsoleOrderDto>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        string number,
        CreateRefundRequest request,
        ClaimsPrincipal user,
        PoliValkoDbContext db,
        IOutbox outbox,
        ICatalogReservations reservations,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        // A card refund adds rows but leaves the order row unchanged, so its version check never fires.
        // The row lock makes parallel requests see each other's refunds when they count what is still refundable.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number = {number} FOR UPDATE", ct);
        var order = await OrderLoader.LoadAsync(db, number, tracking: true, ct);
        if (order is null)
        {
            return ConsoleOrderMapping.NotFound(number);
        }

        if (ConsoleOrderMapping.RefundMethodFor(order) is not { } method)
        {
            return Problems.Create(
                StatusCodes.Status409Conflict,
                "ordering.refund_not_available",
                "Повернення недоступне",
                "Повернути можна оплачене онлайн замовлення або виконане замовлення з оплатою під час отримання.");
        }

        var errors = new Dictionary<string, string[]>();
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
        {
            errors["reason"] = ["Вкажіть причину повернення (до 500 символів)."];
        }

        var refundable = ConsoleOrderMapping.Refundable(order).ToDictionary(r => r.ProductId, r => r.Quantity);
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
        var refund = new OrderRefund
        {
            Id = refundId,
            OrderId = order.Id,
            Method = method,
            Status = RefundStatus.Pending,
            Amount = refundLines.Sum(l => l.Amount),
            Reason = reason!,
            RequestedBy = user.StaffName(),
            ReturnToStock = request.ReturnToStock,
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
            if (request.AccountId is Guid accountId)
            {
                var accValid = await db.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value" FROM accounting.money_accounts
                    WHERE id = {accountId} AND NOT is_archived
                    """).AnyAsync(ct);
                if (!accValid)
                {
                    return Problems.Create(StatusCodes.Status409Conflict, "ordering.invalid_account",
                        "Обрану касу або рахунок не знайдено", "Оберіть активну касу чи банківський рахунок.");
                }
            }

            order.ApplySucceededRefund(refund, now);
            outbox.Enqueue(new FiscalReceiptRequested(order.Id, FiscalTrigger.Refund, refund.Id));
            await reservations.ApplyRefundAsync(
                order.Id,
                lines.ToDictionary(l => l.ProductId, l => l.Quantity),
                request.ReturnToStock,
                ct);
            if (request.AccountId is Guid accId)
            {
                var refundDay = DateOnly.FromDateTime(PoliValko.SharedKernel.KyivTime.ToLocal(now).DateTime);
                var txId = Guid.CreateVersion7(now);
                var refText = $"Повернення за замовленням {order.Number}";
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, note, order_id, order_refund_id, created_by)
                    VALUES ({txId}, {accId}, {refundDay}, 'order_refund', {-refund.Amount}, 'Повернення покупцю', {refText}, {reason}, {order.Id}, {refund.Id}, {user.StaffName()})
                    ON CONFLICT (order_refund_id) WHERE order_refund_id IS NOT NULL DO NOTHING
                    """, ct);
            }
        }

        audit.Record("order.refund_created", "Order", order.Number, new { refund.Id, method, amount = refund.Amount, reason, lines = lines.Count, returnToStock = request.ReturnToStock });
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Create(StatusCodes.Status409Conflict, "ordering.concurrent_update", "Замовлення щойно змінилося", "Оновіть картку замовлення.");
        }

        return TypedResults.Ok(ConsoleOrderMapping.ToDto(order));
    }
}
