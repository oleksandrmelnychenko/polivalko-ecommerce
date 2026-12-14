using System.Security.Claims;
using Microsoft.AspNetCore.Http;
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

internal static class InvoiceTask
{
    internal static IQueryable<Order> Pending(IQueryable<Order> orders) =>
        orders.Where(o => o.InvoiceRequested && o.InvoiceSentAt == null && o.Status != OrderStatus.Cancelled);

    public static async Task<IResult> HandleAsync(string number, InvoiceTaskRequest request,
        PoliValkoDbContext db, ICatalogReservations reservations, IAuditLog audit, TimeProvider time,
        ClaimsPrincipal user, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number = {number} FOR UPDATE", ct);
        var order = await OrderLoader.LoadAsync(db, number, tracking: true, ct);
        if (order is null) return ConsoleOrderMapping.NotFound(number);
        if (order.Status == OrderStatus.Cancelled || (request.Sent && !order.InvoiceRequested))
            return Problems.Create(409, "ordering.invoice_unavailable", "Завдання недоступне",
                "Замовлення скасовано або запит на рахунок відсутній.");

        // Retrying a request must never reopen a completed task or replace its timestamp.
        if (!order.InvoiceRequested || (request.Sent && order.InvoiceSentAt == null))
        {
            order.InvoiceRequested = true;
            if (request.Sent) order.InvoiceSentAt = DateTimeOffset.FromUnixTimeMilliseconds(time.GetUtcNow().ToUnixTimeMilliseconds());
            audit.Record(request.Sent ? "order.invoice_sent" : "order.invoice_requested", "Order", number,
                new { by = user.StaffName(), order.InvoiceSentAt });
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return Results.Ok(await ConsoleOrderMapping.ToDtoAsync(db, order, reservations, ct));
    }
}
