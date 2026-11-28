using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Persistence;

namespace PoliValko.Ordering.Features.Console.Orders;

public sealed record OrderManualPaymentDto(
    Guid Id,
    DateOnly Day,
    string Amount,
    string Method,
    Guid? AccountId,
    string AccountTitle,
    string Reference,
    string RecordedBy,
    DateTimeOffset CreatedAt);

public sealed record RecordOrderManualPaymentRequest(
    Guid Id,
    DateOnly Day,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount,
    string Method,
    Guid? AccountId,
    string? AccountTitle,
    string Reference);

internal sealed record OrderAccountInfo(Guid Id, string Title, string Kind, DateOnly OpeningDay, bool IsArchived);
internal sealed record ExistingManualPayment(Guid Id, DateOnly Day, decimal Amount, string Method, Guid? AccountId, string AccountTitle, string Reference);

internal static class OrderManualPayments
{
    public static async Task<IResult> ListAsync(string number, PoliValkoDbContext db, CancellationToken ct)
    {
        var orderId = await db.Set<Order>().AsNoTracking()
            .Where(o => o.Number == number)
            .Select(o => (Guid?)o.Id)
            .SingleOrDefaultAsync(ct);
        if (orderId is null) return ConsoleOrderMapping.NotFound(number);

        var items = await db.Database.SqlQuery<OrderManualPaymentDto>($"""
            SELECT id, day, amount::numeric(12,2)::text AS amount, method, account_id, account_title, reference, recorded_by, created_at
            FROM ordering.order_manual_payments
            WHERE order_id = {orderId.Value}
            ORDER BY day, created_at, id
            """).ToListAsync(ct);
        return Results.Ok(items);
    }

    public static async Task<IResult> RecordAsync(
        string number,
        RecordOrderManualPaymentRequest request,
        HttpContext http,
        IStaffAccessResolver accessResolver,
        PoliValkoDbContext db,
        IOutbox outbox,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var access = await accessResolver.GetStaffAccessAsync(http.User, http.Items, ct);
        if (access is null || !access.HasAny([PermissionKeys.AccountingPay, PermissionKeys.OrdersStatusChange]))
            return Results.Forbid();

        var reference = request.Reference?.Trim() ?? "";
        var accountTitle = request.AccountTitle?.Trim() ?? "";
        if (request.Id == Guid.Empty || request.Day == default ||
            request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount ||
            request.Method is not ("cash" or "bank") ||
            (request.AccountId is null && string.IsNullOrWhiteSpace(accountTitle)) ||
            accountTitle.Length > 150 || reference.Length is 0 or > 150)
            return Results.BadRequest(new { title = "Вкажіть дату, спосіб оплати, касу або рахунок, підставу і суму до копійки." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number = {number} FOR UPDATE", ct);
        var order = await OrderLoader.LoadAsync(db, number, tracking: true, ct);
        if (order is null) return ConsoleOrderMapping.NotFound(number);

        if (order.PaymentMethod == PaymentMethod.Card)
            return Conflict("Для замовлень із онлайн-оплатою карткою оплата фіксується автоматично від банку.");
        if (order.Status == OrderStatus.Cancelled)
            return Conflict("Не можна зафіксувати оплату для скасованого замовлення.");

        if (request.AccountId is Guid accId)
        {
            var account = (await db.Database.SqlQuery<OrderAccountInfo>($"""
                SELECT id, title, kind, opening_day, is_archived
                FROM accounting.money_accounts
                WHERE id = {accId}
                """).ToListAsync(ct)).SingleOrDefault();
            if (account is null) return Conflict("Обрану касу або банківський рахунок не знайдено.");
            if (account.IsArchived) return Conflict("Обрану касу або банківський рахунок перенесено до архіву.");
            if (account.Kind != request.Method) return Conflict("Тип обраної каси/рахунку не відповідає способу оплати.");
            if (request.Day < account.OpeningDay)
                return Conflict($"Дата оплати передує даті відкриття рахунку ({account.OpeningDay:yyyy-MM-dd}).");
            if (string.IsNullOrWhiteSpace(accountTitle)) accountTitle = account.Title;
        }

        var existing = (await db.Database.SqlQuery<ExistingManualPayment>($"""
            SELECT id, day, amount, method, account_id, account_title, reference
            FROM ordering.order_manual_payments
            WHERE id = {request.Id} AND order_id = {order.Id}
            """).ToListAsync(ct)).SingleOrDefault();
        if (existing is not null)
        {
            var same = existing.Day == request.Day && existing.Amount == request.Amount &&
                       existing.Method == request.Method && existing.AccountId == request.AccountId &&
                       existing.AccountTitle == accountTitle && existing.Reference == reference;
            return same ? Results.Ok(ConsoleOrderMapping.ToDto(order)) : Conflict("Оплату з цим кодом уже зареєстровано з іншими реквізитами.");
        }

        var alreadyPaid = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0) AS "Value"
            FROM ordering.order_manual_payments
            WHERE order_id = {order.Id}
            """).SingleAsync(ct);
        var remaining = order.Total - alreadyPaid;
        if (request.Amount > remaining)
            return Conflict($"Сума перевищує залишок до сплати за замовленням ({remaining.ToString("F2", CultureInfo.InvariantCulture)} грн).");

        var staff = http.User.StaffName();
        var now = time.GetUtcNow();
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO ordering.order_manual_payments(id, order_id, day, amount, method, account_id, account_title, reference, recorded_by, created_at)
            VALUES ({request.Id}, {order.Id}, {request.Day}, {request.Amount}, {request.Method}, {request.AccountId}, {accountTitle}, {reference}, {staff}, {now})
            ON CONFLICT (id) DO NOTHING
            """, ct);
        if (inserted == 0) return Conflict("Код оплати вже використано.");

        if (request.AccountId is Guid linkedAccountId)
        {
            var category = order.PaymentMethod switch
            {
                PaymentMethod.BankTransfer => "Оплата замовлення (IBAN)",
                PaymentMethod.CashOnDelivery => "Післяплата за замовлення",
                _ => "Оплата замовлення (самовивіз)",
            };
            var ledgerRef = $"Замовлення {order.Number} · {reference}";
            if (ledgerRef.Length > 150) ledgerRef = ledgerRef[..150];
            var txId = Guid.CreateVersion7(now);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.money_transactions(id, account_id, day, kind, amount, category, reference, note, order_id, order_payment_id, created_by, created_at)
                VALUES ({txId}, {linkedAccountId}, {request.Day}, 'order_payment', {request.Amount}, {category}, {ledgerRef}, {order.CustomerName}, {order.Id}, {request.Id}, {staff}, {now})
                ON CONFLICT (order_payment_id) WHERE order_payment_id IS NOT NULL DO NOTHING
                """, ct);
        }

        var newPaidTotal = alreadyPaid + request.Amount;
        if (newPaidTotal >= order.Total)
        {
            var changed = order.MarkPaid(now, staff);
            if (changed && order.PaymentMethod == PaymentMethod.BankTransfer)
            {
                outbox.Enqueue(new PaymentSucceeded(order.Id));
                outbox.Enqueue(new FiscalReceiptRequested(order.Id, FiscalTrigger.Payment));
            }
        }

        audit.Record("order.manual_payment_recorded", "Order", order.Number,
            new { request.Id, request.Day, request.Amount, request.Method, request.AccountId, accountTitle, reference, newPaidTotal });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(ConsoleOrderMapping.ToDto(order));
    }

    public static async Task<IResult> DeleteAsync(
        string number,
        Guid paymentId,
        HttpContext http,
        IStaffAccessResolver accessResolver,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var access = await accessResolver.GetStaffAccessAsync(http.User, http.Items, ct);
        if (access is null || !access.HasAny([PermissionKeys.AccountingPost, PermissionKeys.OrdersStatusChange]))
            return Results.Forbid();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number = {number} FOR UPDATE", ct);
        var order = await OrderLoader.LoadAsync(db, number, tracking: true, ct);
        if (order is null) return ConsoleOrderMapping.NotFound(number);

        if (order.Refunds.Any(r => r.Status != RefundStatus.Failed))
            return Conflict("За замовленням уже оформлено повернення коштів — сторнувати оплату не можна.");

        var deleted = await db.Database.ExecuteSqlAsync($"""
            DELETE FROM ordering.order_manual_payments
            WHERE id = {paymentId} AND order_id = {order.Id}
            """, ct);
        if (deleted == 0) return Results.NotFound();

        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM accounting.money_transactions
            WHERE order_payment_id = {paymentId}
            """, ct);

        var remainingPaid = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0) AS "Value"
            FROM ordering.order_manual_payments
            WHERE order_id = {order.Id}
            """).SingleAsync(ct);
        order.RevertManualPaymentIfUnpaid(remainingPaid, time.GetUtcNow(), http.User.StaffName());

        audit.Record("order.manual_payment_deleted", "Order", order.Number, new { paymentId, remainingPaid });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(ConsoleOrderMapping.ToDto(order));
    }

    private static IResult Conflict(string detail) =>
        Problems.Create(StatusCodes.Status409Conflict, "ordering.manual_payment_conflict", "Неможливо виконати операцію", detail);
}
