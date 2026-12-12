using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Customers.Contracts;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Cancellation;
using PoliValko.Ordering.Persistence;

namespace PoliValko.Ordering.Features.Checkout;

internal static class CancelCustomerOrder
{
    public const string DefaultReason = "Скасовано покупцем";
    private const int MaxReasonLength = 300;

    public static async Task<Results<Ok<OrderDto>, ValidationProblem, ProblemHttpResult>> HandleGuestAsync(
        string number,
        CancelGuestOrderRequest request,
        HttpContext http,
        PoliValkoDbContext db,
        IOutbox outbox,
        ICatalogReservations reservations,
        IExternalOrderSyncStatus orderSync,
        TimeProvider time,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (string.IsNullOrEmpty(request.Token))
        {
            return OrderProblems.NotFound();
        }

        return await CancelAsync(number, customerId: null, guestToken: request.Token, request.Reason, db, outbox, reservations, orderSync, time, ct);
    }

    public static async Task<Results<Ok<OrderDto>, ValidationProblem, ProblemHttpResult>> HandleAccountAsync(
        string number,
        HttpContext http,
        PoliValkoDbContext db,
        IOutbox outbox,
        ICatalogReservations reservations,
        IExternalOrderSyncStatus orderSync,
        TimeProvider time,
        CancellationToken ct,
        [FromBody] CancelAccountOrderRequest? request = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.User.CustomerId() is not { } customerId)
        {
            return OrderProblems.NotFound();
        }

        return await CancelAsync(number, customerId, guestToken: null, request?.Reason, db, outbox, reservations, orderSync, time, ct);
    }

    public static Task<bool> HasManualPaymentsAsync(PoliValkoDbContext db, Guid orderId, CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM ordering.order_manual_payments WHERE order_id = {orderId} LIMIT 1
            """).AnyAsync(ct);

    private static async Task<Results<Ok<OrderDto>, ValidationProblem, ProblemHttpResult>> CancelAsync(
        string number,
        Guid? customerId,
        string? guestToken,
        string? rawReason,
        PoliValkoDbContext db,
        IOutbox outbox,
        ICatalogReservations reservations,
        IExternalOrderSyncStatus orderSync,
        TimeProvider time,
        CancellationToken ct)
    {
        var trimmed = rawReason?.Trim();
        if (trimmed is { Length: > MaxReasonLength })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reason"] = [$"Не більше {MaxReasonLength} символів."],
            });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number = {number} FOR UPDATE", ct);
        var order = await OrderLoader.LoadAsync(db, number, tracking: true, ct, customerId, includeRefunds: false);
        if (order is null || (guestToken is not null && !OrderTokens.Matches(guestToken, order.AccessTokenHash)))
        {
            return OrderProblems.NotFound();
        }

        var hasManualPayments = await HasManualPaymentsAsync(db, order.Id, ct);
        if (!OrderMapping.CanCustomerCancel(order, hasManualPayments))
        {
            var detail = order.Status == OrderStatus.Cancelled
                ? "Це замовлення вже скасоване."
                : order.PaymentStatus is PaymentStatus.Succeeded or PaymentStatus.PartiallyRefunded || hasManualPayments
                    ? "Замовлення вже оплачене. Для скасування й повернення коштів зверніться до магазину."
                    : order.Status is OrderStatus.Shipped or OrderStatus.ReadyForPickup or OrderStatus.Completed || order.NavkoloShippedAt is not null
                        ? "Замовлення вже підготовлено або передано в доставку. Для скасування зверніться до магазину."
                        : "Це замовлення вже не можна скасувати самостійно.";
            return Problems.Create(StatusCodes.Status409Conflict, "ordering.cannot_cancel", "Скасування недоступне", detail);
        }

        var now = time.GetUtcNow();
        var reason = string.IsNullOrEmpty(trimmed) ? DefaultReason : trimmed;
        order.ChangeStatus(OrderStatus.Cancelled, now, OrderActors.Customer, reason);
        await OrderCancellationEffects.ApplyAsync(order, outbox, reservations, await orderSync.IsEnabledAsync(ct), ct);

        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Create(StatusCodes.Status409Conflict, "ordering.concurrent_update", "Замовлення щойно змінилося", "Оновіть сторінку замовлення.");
        }

        return TypedResults.Ok(OrderMapping.ToDto(order));
    }
}
