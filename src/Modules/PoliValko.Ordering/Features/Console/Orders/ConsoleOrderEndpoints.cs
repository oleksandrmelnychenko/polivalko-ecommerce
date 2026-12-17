using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PoliValko.Infrastructure.Idempotency;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;

namespace PoliValko.Ordering.Features.Console.Orders;

internal static class ConsoleOrderEndpoints
{
    public static RouteGroupBuilder Map(RouteGroupBuilder console)
    {
        var group = console.MapGroup("/orders").WithTags("Console").RequireStaff(PermissionKeys.OrdersView);

        group.MapGet("/open-carts", ListOpenCarts.HandleAsync).RequireAuthorization(StaffPolicies.Admin).WithName("ConsoleListOpenCarts")
            .WithSummary("Відкриті кошики покупців із поточними цінами й доступними залишками");

        group.MapGet("/activity", ListShopActivity.HandleAsync).RequireAuthorization(StaffPolicies.Admin).WithName("ConsoleListShopActivity")
            .WithSummary("Жива стрічка дій покупців на вітрині: додавання в кошик, порівняння, обране (лайки) і топ інтересу");

        group.MapGet("/activity/stream", StreamShopActivity.HandleAsync).RequireAuthorization(StaffPolicies.Admin)
            .WithName("ConsoleStreamShopActivity")
            .ExcludeFromDescription();

        group.MapGet(string.Empty, ListOrders.HandleAsync)
            .WithName("ConsoleListOrders")
            .WithEnumQuery<OrderStatus>("status")
            .WithEnumQuery<PaymentStatus>("paymentStatus")
            .WithSummary("Замовлення: пошук за номером, телефоном або іменем покупця, фільтри за статусом, оплатою, способом отримання й датами");

        group.MapGet("/counts", CountOrders.HandleAsync)
            .WithName("ConsoleOrderCounts")
            .WithEnumQuery<PaymentStatus>("paymentStatus")
            .WithSummary("Кількість замовлень за статусами з тими самими фільтрами, що й у списку");

        group.MapGet("/export", ExportOrders.HandleAsync)
            .RequirePermission(PermissionKeys.OrdersExport)
            .WithName("ConsoleExportOrders")
            .WithEnumQuery<OrderStatus>("status")
            .WithEnumQuery<PaymentStatus>("paymentStatus")
            .Produces<string>(StatusCodes.Status200OK, "text/csv")
            .WithSummary("Вивантаження замовлень у CSV для Excel (UTF-8 з BOM, роздільник «;», до 5000 рядків)");

        group.MapPost(string.Empty, ConsoleCreateOrder.HandleAsync)
            .RequirePermission(PermissionKeys.OrdersStatusChange)
            .RequireIdempotency<ConsoleCreateOrderRequest>()
            .WithName("ConsoleCreateOrder")
            .WithSummary("Створення замовлення вручну менеджером у консолі з резервуванням залишків")
            .Produces<ConsoleOrderDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/{number}", GetConsoleOrder.HandleAsync)
            .WithName("ConsoleGetOrder")
            .WithSummary("Картка замовлення з історією обробки, поверненнями й передачею в Navkolo")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{number}/items", UpdateOrderItems.HandleAsync)
            .RequirePermission(PermissionKeys.OrdersStatusChange)
            .WithName("ConsoleUpdateOrderItems")
            .WithSummary("Редагування товарного складу неоплаченого й невідвантаженого замовлення з атомарним перерахунком резервів")
            .Produces<ConsoleOrderDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/payment-accounts", OrderManualPayments.AccountsAsync)
            .WithName("ConsoleOrderPaymentAccounts").Produces<List<OrderPaymentAccount>>()
            .WithSummary("Активні каси та рахунки для оплати або повернення замовлення");

        group.MapGet("/{number}/manual-payments", OrderManualPayments.ListAsync)
            .WithName("ConsoleListOrderManualPayments")
            .WithSummary("Зафіксовані ручні оплати (післяплата, готівка, IBAN) за замовленням")
            .Produces<List<OrderManualPaymentDto>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{number}/manual-payments", OrderManualPayments.RecordAsync)
            .WithName("ConsoleRecordOrderManualPayment")
            .WithSummary("Фіксація ручної оплати (післяплата, готівка, IBAN) із проводкою у касу або банківський рахунок")
            .Produces<ConsoleOrderDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/{number}/manual-payments/{paymentId:guid}", OrderManualPayments.DeleteAsync)
            .WithName("ConsoleDeleteOrderManualPayment")
            .WithSummary("Сторнування ручної оплати замовлення")
            .Produces<ConsoleOrderDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{number}/waybills", CreateWaybill.HandleAsync)
            .RequirePermission(PermissionKeys.OrdersStatusChange)
            .WithName("ConsoleCreateWaybill")
            .Produces<CreatedWaybill>().ProducesProblem(409).ProducesProblem(503);

        group.MapPost("/{number}/invoice-task", InvoiceTask.HandleAsync)
            .RequirePermission(PermissionKeys.OrdersStatusChange)
            .WithName("ConsoleOrderInvoiceTask")
            .Produces<ConsoleOrderDto>().ProducesProblem(409).ProducesProblem(404);

        group.MapPost("/{number}/status", ChangeOrderStatus.HandleAsync)
            .RequirePermission(PermissionKeys.OrdersStatusChange)
            .WithName("ConsoleChangeOrderStatus")
            .WithSummary("Зміна статусу за таблицею переходів. Статус оплати тут не змінюється.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{number}/allocate-shortage", AllocateOrderShortage.HandleAsync)
            .RequirePermission(PermissionKeys.OrdersStatusChange)
            .WithName("ConsoleAllocateOrderShortage")
            .WithSummary("Покриття дефіциту дозабору з вільного залишку на складі")
            .Produces<ConsoleOrderDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{number}/refunds", CreateRefund.HandleAsync)
            .RequirePermission(PermissionKeys.OrdersRefundCreate)
            .RequireIdempotency<CreateRefundRequest>()
            .WithName("ConsoleCreateRefund")
            .WithSummary("Повне або часткове повернення за позиціями: на картку через провайдера або фіксація готівкового повернення")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/{number}/note", UpdateOrderNote.HandleAsync)
            .RequirePermission(PermissionKeys.OrdersStatusChange)
            .WithName("ConsoleUpdateOrderNote")
            .WithSummary("Службова нотатка до замовлення (бачать лише працівники); зміна пишеться в історію")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return console;
    }
}
