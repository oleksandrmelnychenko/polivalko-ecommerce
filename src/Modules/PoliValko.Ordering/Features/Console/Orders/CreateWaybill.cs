using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Checkout;
using PoliValko.Ordering.Persistence;

namespace PoliValko.Ordering.Features.Console.Orders;

public sealed record WaybillRequest(bool Confirmed, decimal? ExpectedCod, decimal? ExpectedTotal,
    decimal Weight, int Length, int Width, int Height, string Description, string FirstName, string LastName,
    string? MiddleName = null);
public sealed record CreatedWaybill(string Number);

internal static class CreateWaybill
{
    internal static Task<string?> ExistingAsync(PoliValkoDbContext db, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<string>($"""
            SELECT coalesce(number, 'pending') AS "Value" FROM ordering.waybill_requests WHERE order_id={id}
            """).SingleOrDefaultAsync(ct);

    internal static async Task ReconcileAsync(PoliValkoDbContext db, IWaybillRegistry registry, Order order, CancellationToken ct)
    {
        if (await ExistingAsync(db, order.Id, ct) != "pending") return;
        if (await registry.FindAsync(order.Number, ct) is [var number] && !string.IsNullOrWhiteSpace(number))
            await db.Database.ExecuteSqlAsync($"""
                UPDATE ordering.waybill_requests SET number={number} WHERE order_id={order.Id} AND number IS NULL
                """, ct);
    }

    private static IResult Error(string detail, int status = 409) =>
        Problems.Create(status, "ordering.waybill", "ТТН не створено або не підтверджено", detail);

    public static async Task<IResult> HandleAsync(string number, WaybillRequest request, ClaimsPrincipal user,
        PoliValkoDbContext db, ICatalogReservations reservations, IWaybillRegistry registry,
        NovaWaybillClient carrier, NovaSettings settings, CancellationToken ct)
    {
        if (!request.Confirmed || request.Weight is <= 0 or > 30 || request.Length is <= 0 or > 120
            || request.Width is <= 0 or > 120 || request.Height is <= 0 or > 120
            || string.IsNullOrWhiteSpace(request.Description) || request.Description.Length > 36
            || !OrderContact.IsNamePart(request.FirstName) || !OrderContact.IsNamePart(request.LastName)
            || (!string.IsNullOrWhiteSpace(request.MiddleName) && !OrderContact.IsNamePart(request.MiddleName)))
            return Error("Перевірте одержувача, вагу, габарити та опис одного місця. Підтвердьте створення ТТН.");

        carrier.Configure(await settings.LoadAsync(ct));
        Order order;
        decimal cod;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number={number} FOR UPDATE", ct);
            var loaded = await OrderLoader.LoadAsync(db, number, tracking: false, ct);
            if (loaded is null) return ConsoleOrderMapping.NotFound(number);
            order = loaded;
            if (await ExistingAsync(db, order.Id, ct) is { } prior)
                return prior == "pending" ? Error("Запит уже надіслано. Звірте реєстр Нової пошти.") : Results.Ok(new CreatedWaybill(prior));
            if (order.DeliveryMethod != DeliveryMethod.NovaPoshta || order.NavkoloShippedAt != null
                || order.NavkoloCancelledAt != null || !OrderTransitions.IsAllowed(order, OrderStatus.Shipped)
                || !Guid.TryParse(order.WarehouseRef, out _) || order.RefundedAmount != 0
                || order.Refunds.Any(r => r.Status == RefundStatus.Pending))
                return Error("Потрібне підтверджене замовлення без повернень з доставкою у відділення або поштомат.");
            var received = order.PaymentMethod == PaymentMethod.CashOnDelivery
                ? await DeliveryPrepayment.ReceivedAsync(db, order.Id, ct)
                : order.PaymentStatus == PaymentStatus.Succeeded ? order.Total : 0;
            if (order.PaymentMethod == PaymentMethod.CashOnDelivery ? DeliveryPrepayment.Outstanding(order.Total, received) > 0
                : received < order.Total)
                return Error("Спочатку отримайте оплату.");
            cod = Math.Max(0, order.Total - received);
            if (request.ExpectedCod != cod || request.ExpectedTotal != order.Total)
                return Error("Сума змінилася. Оновіть замовлення і перевірте післяплату.");
            if (await reservations.HasUnfulfilledShortageAsync(order.Id, ct))
                return Error("Спочатку поповніть залишки товарів.");
            if (!carrier.Ready) return Error("Налаштуйте відправника та відділення Нової пошти.", 503);
            var manager = user.StaffName();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO ordering.waybill_requests(order_id,manager,cod) VALUES ({order.Id},{manager},{cod})
                """, ct);
            await tx.CommitAsync(ct);
        }

        // Keep the reservation on any ambiguous save, including a timeout or a lost response.
        var sent = false;
        try
        {
            if (await registry.FindAsync(number, ct) is not { Length: 0 })
                return Error("Реєстр недоступний або ТТН уже існує. Перевірте ТТН.");
            var result = await carrier.CreateAsync(order, request, cod, () => sent = true, ct);
            if (result is null)
            {
                sent = false;
                return Error("Нова пошта відхилила дані. Перевірте одержувача, відділення та параметри посилки.");
            }
            await db.Database.ExecuteSqlAsync($"""
                UPDATE ordering.waybill_requests SET number={result} WHERE order_id={order.Id}
                """, CancellationToken.None);
            return Results.Ok(new CreatedWaybill(result));
        }
        catch (NovaCheckException ex) when (!sent)
        {
            return Error(ex.Message);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException or KeyNotFoundException or IndexOutOfRangeException)
        {
            return Error(sent ? "Результат невідомий. Звірте реєстр перед подальшими діями." : "Не вдалося перевірити дані Нової пошти.", 503);
        }
        finally
        {
            if (!sent)
                await db.Database.ExecuteSqlAsync($"DELETE FROM ordering.waybill_requests WHERE order_id={order.Id} AND number IS NULL", CancellationToken.None);
        }
    }
}
