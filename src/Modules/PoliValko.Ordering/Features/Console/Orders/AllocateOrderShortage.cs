using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Persistence;

namespace PoliValko.Ordering.Features.Console.Orders;

internal static class AllocateOrderShortage
{
    public static async Task<Results<Ok<ConsoleOrderDto>, ProblemHttpResult>> HandleAsync(
        string number,
        ClaimsPrincipal user,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number = {number} FOR UPDATE", ct);
        var order = await OrderLoader.LoadAsync(db, number, tracking: true, ct);
        if (order is null)
        {
            return ConsoleOrderMapping.NotFound(number);
        }

        if (order.Status is OrderStatus.Cancelled or OrderStatus.Shipped or OrderStatus.Completed)
        {
            return Problems.Create(
                StatusCodes.Status409Conflict,
                "ordering.allocate_shortage_invalid_status",
                "Розподіл дефіциту недоступний",
                "Не можна розподіляти складський резерв для скасованого або вже відвантаженого замовлення.");
        }

        var allocations = await reservations.AllocateShortageAsync([order.Id], null, ct);
        if (allocations.Count > 0)
        {
            var now = time.GetUtcNow();
            var allocatedQty = allocations.Sum(a => a.AllocatedQuantity);
            var remainingQty = allocations.Sum(a => a.RemainingShortageQuantity);
            order.History.Add(new OrderStatusChange
            {
                Id = Guid.CreateVersion7(now),
                OrderId = order.Id,
                From = order.Status,
                To = order.Status,
                At = now,
                By = user.StaffName(),
                Reason = $"Закрито дефіцит зі складу: {allocatedQty} шт." + (remainingQty > 0 ? $" (залишок дозабору: {remainingQty} шт.)" : string.Empty),
            });
            audit.Record("order.shortage_allocated", "Order", order.Number,
                new { allocated = allocatedQty, remaining = remainingQty, lines = allocations.Count });
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return TypedResults.Ok(await ConsoleOrderMapping.ToDtoAsync(db, order, reservations, ct));
    }
}
