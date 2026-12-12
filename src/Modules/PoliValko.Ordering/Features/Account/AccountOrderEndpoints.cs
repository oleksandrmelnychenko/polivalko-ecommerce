using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PoliValko.Customers.Contracts;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Features.Checkout;

namespace PoliValko.Ordering.Features.Account;

internal static class AccountOrderEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/account/orders").WithTags("Account").RequireCustomer();

        group.MapGet(string.Empty, ListAccountOrders.HandleAsync)
            .WithName("AccountListOrders")
            .WithSummary("Замовлення покупця, від нових до старих");

        group.MapGet("/{number}", GetAccountOrder.HandleAsync)
            .WithName("AccountGetOrder")
            .WithSummary("Замовлення покупця: статус, оплата, доставка, позиції. Чужі замовлення — 404")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{number}/cancel", CancelCustomerOrder.HandleAccountAsync)
            .RequireRateLimiting(RateLimitPolicies.Forms)
            .WithName("AccountCancelOrder")
            .WithSummary("Скасування неоплаченого й невідвантаженого замовлення з кабінету покупця")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return api;
    }
}
