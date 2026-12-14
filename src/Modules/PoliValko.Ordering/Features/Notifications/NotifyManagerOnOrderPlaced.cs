using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Notifications.Contracts;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;

namespace PoliValko.Ordering.Features.Notifications;

internal sealed class NotifyManagerOnOrderPlaced(PoliValkoDbContext db, IManagerNotifier notifier) : IOutboxHandler<OrderPlaced>
{
    public async Task HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
    {
        var order = await db.Set<Order>().AsNoTracking().Include(o => o.Items)
            .SingleAsync(o => o.Id == message.OrderId, cancellationToken);

        var delivery = order.DeliveryMethod switch
        {
            DeliveryMethod.Pickup => "Самовивіз",
            DeliveryMethod.NovaPoshtaCourier => $"Кур'єр Нової пошти: {order.SettlementName}, {order.DeliveryAddress}",
            _ => $"Нова пошта: {order.SettlementName}, {order.WarehouseName}",
        };
        var payment = order.PaymentMethod switch
        {
            PaymentMethod.Card => "онлайн карткою",
            PaymentMethod.CashOnDelivery => "післяплата",
            PaymentMethod.BankTransfer => "за реквізитами (IBAN)",
            _ => "під час самовивозу",
        };
        var noCallback = order.NoCallback ? "\nПросить не передзвонювати." : string.Empty;
        var invoice = order.InvoiceRequested && order.InvoiceSentAt == null && order.Status != OrderStatus.Cancelled
            ? "\nЗавдання: надіслати рахунок на оплату." : string.Empty;
        var attention = order.Status == OrderStatus.AwaitingConfirmation ? "\nПотрібно підтвердити ціну й наявність." : string.Empty;
        var body = $"{order.Items.Count} поз. на {OrderMoney.Money(order.Total)}\n{delivery}\nОплата: {payment}\n{order.CustomerName}, {order.CustomerPhone}{invoice}{noCallback}{attention}";

        await notifier.NotifyAsync(new ManagerNotification($"Нове замовлення {order.Number}", body, ManagerEvent.NewOrder), cancellationToken);
    }
}
