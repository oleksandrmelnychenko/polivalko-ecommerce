using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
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
using PoliValko.Ordering.Features.Checkout;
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
    DateTimeOffset CreatedAt,
    string? Organization = null);

public sealed record RecordOrderManualPaymentRequest(
    Guid Id,
    DateOnly Day,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount,
    string Method,
    Guid? AccountId,
    string? AccountTitle,
    string Reference,
    Guid? OrgId = null);

internal sealed record OrderAccountInfo(Guid Id, Guid OrgId, string Title, string Kind, DateOnly OpeningDay, bool IsArchived);
internal sealed record ExistingManualPayment(Guid Id, DateOnly Day, decimal Amount, string Method, Guid? AccountId, string AccountTitle, string Reference);
public sealed record OrderPaymentAccount(Guid Id, Guid OrgId, string Title, string Organization, string Kind);

internal static class OrderManualPayments
{
    public static async Task<IResult> AccountsAsync(HttpContext http, IStaffAccessResolver accessResolver, PoliValkoDbContext db, CancellationToken ct)
    {
        var access = await accessResolver.GetStaffAccessAsync(http.User, http.Items, ct);
        if (access is null || !access.HasAny([PermissionKeys.AccountingPay, PermissionKeys.OrdersRefundCreate]))
            return Results.Forbid();
        return Results.Ok(await db.Database.SqlQuery<OrderPaymentAccount>($"""
            SELECT a.id,a.org_id,a.title,o.title AS organization,a.kind FROM accounting.money_accounts a
            JOIN accounting.references o ON o.id=a.org_id WHERE NOT a.is_archived ORDER BY o.title,a.title,a.id
            """).ToListAsync(ct));
    }

    public static async Task<IResult> ListAsync(string number, HttpContext http, PoliValkoDbContext db, CancellationToken ct)
    {
        var orderId = await db.Set<Order>().AsNoTracking()
            .Where(o => o.Number == number)
            .Select(o => (Guid?)o.Id)
            .SingleOrDefaultAsync(ct);
        if (orderId is null) return ConsoleOrderMapping.NotFound(number);

        var showAccount = await http.HasStaffPermissionAsync(PermissionKeys.AccountingPay, ct)
            || await http.HasStaffPermissionAsync(PermissionKeys.FinanceAccountsView, ct);
        var items = await db.Database.SqlQuery<OrderManualPaymentDto>($"""
            SELECT p.id,p.day,p.amount::numeric(12,2)::text AS amount,p.method,
                   CASE WHEN {showAccount} THEN p.account_id END AS account_id,
                   CASE WHEN {showAccount} THEN coalesce(a.title,p.account_title) ELSE '' END AS account_title,
                   p.reference,p.recorded_by,p.created_at,CASE WHEN {showAccount} THEN o.title END AS organization
            FROM ordering.order_manual_payments p LEFT JOIN accounting.money_accounts a ON a.id=p.account_id
            LEFT JOIN accounting.references o ON o.id=a.org_id
            WHERE p.order_id = {orderId.Value}
            ORDER BY p.day,p.created_at,p.id
            """).ToListAsync(ct);
        return Results.Ok(items);
    }

    public static async Task<IResult> RecordAsync(
        string number,
        RecordOrderManualPaymentRequest request,
        HttpContext http,
        IStaffAccessResolver accessResolver,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        IOutbox outbox,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var access = await accessResolver.GetStaffAccessAsync(http.User, http.Items, ct);
        if (access is null || !access.Has(PermissionKeys.AccountingPay))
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
        if (order.Status is OrderStatus.New or OrderStatus.Confirmed or OrderStatus.Paid
            && await CreateWaybill.ExistingAsync(db, order.Id, ct) != null)
            return Conflict("ТТН уже оформлюється або створена. Не змінюйте суму післяплати до відправлення.");

        if (order.PaymentMethod == PaymentMethod.Card)
            return Conflict("Для замовлень з онлайн-оплатою карткою оплата фіксується автоматично від банку.");
        if (order.Status == OrderStatus.Cancelled)
            return Conflict("Не можна зафіксувати оплату для скасованого замовлення.");

        if (request.AccountId is Guid accId)
        {
            var account = (await db.Database.SqlQuery<OrderAccountInfo>($"""
                SELECT id, org_id, title, kind, opening_day, is_archived
                FROM accounting.money_accounts
                WHERE id = {accId} FOR SHARE
                """).ToListAsync(ct)).SingleOrDefault();
            if (account is null) return Conflict("Обрану касу або банківський рахунок не знайдено.");
            if (request.OrgId is Guid orgId && orgId != account.OrgId)
                return Conflict("Обрана каса або банківський рахунок належить іншій організації.");
            if (account.IsArchived) return Conflict("Обрану касу або банківський рахунок перенесено до архіву.");
            if (account.Kind != request.Method) return Conflict("Тип обраної каси/рахунку не відповідає способу оплати.");
            if (request.Day < account.OpeningDay)
                return Conflict($"Дата оплати передує даті відкриття рахунку ({account.OpeningDay:dd.MM.yyyy}).");
            accountTitle = account.Title;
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
                       (request.AccountId.HasValue || existing.AccountTitle == accountTitle) && existing.Reference == reference;
            return same ? Results.Ok(await ConsoleOrderMapping.ToDtoAsync(db, order, reservations, ct)) : Conflict("Оплату з цим кодом уже зареєстровано з іншими реквізитами.");
        }

        if (request.AccountId is not Guid linkedAccountId)
            return Results.BadRequest(new { title = "Оберіть активну касу або банківський рахунок для оплати." });

        if (DeliveryPrepayment.Applies(order) && await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM payments.payments WHERE order_id={order.Id}
            AND status IN ('Created','Processing') AND expires_at > {time.GetUtcNow()}
            """).AnyAsync(ct))
            return Conflict("Відкрито онлайн-рахунок. Дочекайтеся результату оплати або завершення строку дії рахунку.");

        var alreadyPaid = await DeliveryPrepayment.ReceivedAsync(db, order.Id, ct);
        var remaining = order.Total - alreadyPaid;
        if (request.Amount > remaining)
            return Conflict($"Сума перевищує залишок до сплати за замовленням ({remaining.ToString("N2", CultureInfo.GetCultureInfo("uk-UA"))} грн).");

        var staff = http.User.StaffName();
        var now = time.GetUtcNow();
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO ordering.order_manual_payments(id, order_id, day, amount, method, account_id, account_title, reference, recorded_by, created_at)
            VALUES ({request.Id}, {order.Id}, {request.Day}, {request.Amount}, {request.Method}, {request.AccountId}, {accountTitle}, {reference}, {staff}, {now})
            ON CONFLICT (id) DO NOTHING
            """, ct);
        if (inserted == 0) return Conflict("Код оплати вже використано.");

        var category = order.PaymentMethod switch
        {
            PaymentMethod.BankTransfer => "Оплата замовлення (IBAN)",
            PaymentMethod.CashOnDelivery when DeliveryPrepayment.Applies(order) => "Передоплата за замовлення",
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
        return Results.Ok(await ConsoleOrderMapping.ToDtoAsync(db, order, reservations, ct));
    }

    public static async Task<IResult> DeleteAsync(
        string number,
        Guid paymentId,
        HttpContext http,
        IStaffAccessResolver accessResolver,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var access = await accessResolver.GetStaffAccessAsync(http.User, http.Items, ct);
        if (access is null || !access.Has(PermissionKeys.AccountingPost) || !access.Has(PermissionKeys.AccountingPay))
            return Results.Forbid();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ordering.orders WHERE number = {number} FOR UPDATE", ct);
        var order = await OrderLoader.LoadAsync(db, number, tracking: true, ct);
        if (order is null) return ConsoleOrderMapping.NotFound(number);
        if (order.Status is OrderStatus.New or OrderStatus.Confirmed or OrderStatus.Paid
            && await CreateWaybill.ExistingAsync(db, order.Id, ct) != null)
            return Conflict("ТТН уже оформлюється або створена. Не змінюйте суму післяплати до відправлення.");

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

        var remainingPaid = await DeliveryPrepayment.ReceivedAsync(db, order.Id, ct);
        order.RevertManualPaymentIfUnpaid(remainingPaid, time.GetUtcNow(), http.User.StaffName());

        audit.Record("order.manual_payment_deleted", "Order", order.Number, new { paymentId, remainingPaid });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(await ConsoleOrderMapping.ToDtoAsync(db, order, reservations, ct));
    }

    private static IResult Conflict(string detail) =>
        Problems.Create(StatusCodes.Status409Conflict, "ordering.manual_payment_conflict", "Неможливо виконати операцію", detail);
}
