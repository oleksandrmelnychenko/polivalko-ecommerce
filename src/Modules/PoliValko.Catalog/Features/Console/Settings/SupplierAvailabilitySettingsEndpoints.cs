using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Storefront;

namespace PoliValko.Catalog.Features.Console.Settings;

internal static class SupplierAvailabilitySettingsEndpoints
{
    public static void Map(RouteGroupBuilder console)
    {
        var group = console.MapGroup("/settings/supplier-availability")
            .WithTags("Console")
            .RequireStaff(PermissionKeys.SettingsShopManage, PermissionKeys.ProductsView, PermissionKeys.ProductsEdit, PermissionKeys.AccountingView);

        group.MapGet(string.Empty, GetAsync)
            .WithName("ConsoleGetSupplierAvailabilitySettings")
            .WithSummary("Глобальні налаштування вітринної наявності постачальників");

        group.MapPut(string.Empty, SaveAsync)
            .RequirePermission(PermissionKeys.SettingsShopManage, PermissionKeys.ProductsEdit)
            .WithName("ConsoleSaveSupplierAvailabilitySettings")
            .WithSummary("Оновити глобальні налаштування вітринної наявності постачальників");
    }

    private static async Task<Ok<SupplierAvailabilitySettings>> GetAsync(
        HttpResponse response,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(await SupplierAvailability.LoadSettingsAsync(db, ct));
    }

    private static async Task<Results<Ok<SupplierAvailabilitySettings>, ValidationProblem>> SaveAsync(
        SupplierAvailabilitySettings input,
        ClaimsPrincipal user,
        PoliValkoDbContext db,
        ISettingsStore settings,
        IOutbox outbox,
        IAuditLog audit,
        IStorefrontCache storefront,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var note = input.DefaultDeliveryNote?.Trim() ?? string.Empty;
        if (note.Length is 0 or > 120 || note.Any(char.IsControl))
        {
            errors["defaultDeliveryNote"] = ["Вкажіть текст примітки від 1 до 120 символів."];
        }

        var policy = input.CheckoutPolicyWhenShort?.Trim().ToLowerInvariant();
        if (!CheckoutShortagePolicies.IsValid(policy))
        {
            errors["checkoutPolicyWhenShort"] = [$"Допустимі значення: {string.Join(", ", CheckoutShortagePolicies.All)}."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var normalized = new SupplierAvailabilitySettings(
            input.Enabled,
            input.ShowDeliveryNoteOnShop,
            note,
            policy!,
            input.DisallowUnprofitableOffers);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var before = await SupplierAvailability.LoadSettingsAsync(db, ct);
        await settings.SaveAsync(SupplierAvailabilitySettings.SettingsKey, normalized, user.StaffName(), ct);
        outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });
        audit.Record("catalog.supplier_availability_settings_updated", "Setting", SupplierAvailabilitySettings.SettingsKey, new
        {
            before,
            after = normalized,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await storefront.InvalidateAsync([StorefrontTags.Catalog, StorefrontTags.Products, StorefrontTags.Collections, StorefrontTags.Stock], ct);
        return TypedResults.Ok(normalized);
    }
}
