using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;
using PoliValko.Ordering.Configuration;

namespace PoliValko.Ordering.Features.Shop;

internal static class GetShopSettings
{
    public static async Task<Ok<ShopSettingsDto>> HandleAsync(ISettingsStore settings, IOptions<SellerOptions> seller, HttpContext http, CancellationToken ct)
    {
        var value = await ShopSettingsStore.LoadAsync(settings, seller.Value, ct);
        return TypedResults.Ok(await http.IsStaffAdminAsync(ct) ? value : WithoutIban(value));
    }

    internal static ShopSettingsDto WithoutIban(ShopSettingsDto value) =>
        value with { Seller = value.Seller with { Iban = null } };
}
