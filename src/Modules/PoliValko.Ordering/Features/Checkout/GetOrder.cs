using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Persistence;

namespace PoliValko.Ordering.Features.Checkout;

internal static class GetOrder
{
    public static async Task<Results<Ok<OrderDto>, ProblemHttpResult>> HandleAsync(
        string number,
        string? token,
        HttpContext http,
        PoliValkoDbContext db,
        ICardPayments cards,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (string.IsNullOrEmpty(token))
        {
            return OrderProblems.NotFound();
        }

        var order = await OrderLoader.LoadAsync(db, number, tracking: false, ct, includeRefunds: false);
        if (order is null || !OrderTokens.Matches(token, order.AccessTokenHash))
        {
            return OrderProblems.NotFound();
        }

        return TypedResults.Ok(await OrderMapping.CustomerViewAsync(db, order, cards, ct));
    }
}
