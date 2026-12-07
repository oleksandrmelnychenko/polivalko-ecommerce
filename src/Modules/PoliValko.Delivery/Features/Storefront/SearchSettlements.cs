using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using PoliValko.Delivery.Contracts;

namespace PoliValko.Delivery.Features.Storefront;

internal static class SearchSettlements
{
    public static async Task<Ok<List<SettlementDto>>> HandleAsync(
        string? q,
        int? limit,
        IDeliveryDirectory directory,
        CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 20, 1, 50);
        var settlements = await directory.SearchSettlementsAsync(q, take, ct);
        return TypedResults.Ok(settlements.Select(s => new SettlementDto(s.Ref, s.Name, s.Area)).ToList());
    }
}
