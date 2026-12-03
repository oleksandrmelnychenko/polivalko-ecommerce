using PoliValko.Delivery.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PoliValko.Delivery.Configuration;
using PoliValko.Delivery.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Delivery.Features.Directory;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.Delivery.Features.Settings;

internal sealed class DeliveryAvailabilityReader(ISettingsStore settings, PickupPointStore pickup, PoliValkoDbContext db,
    IOptions<NovaPoshtaOptions> options, IHostEnvironment environment) : IDeliveryAvailability
{
    public async Task<DeliveryAvailability> GetAsync(CancellationToken ct) =>
        await ForSettingsAsync(await DeliverySettingsStore.LoadAsync(settings, ct), ct);

    public async Task<DeliveryAvailability> ForSettingsAsync(DeliverySettingsDto value, CancellationToken ct)
    {
        var point = value.Pickup.Enabled ? (await pickup.GetActiveAsync(ct)).FirstOrDefault() : null;
        var directoryReady = NovaPoshtaDirectoryChoices.For(options, environment) switch
        {
            NovaPoshtaDirectoryChoice.Demo => true,
            NovaPoshtaDirectoryChoice.Api => await db.Set<NpSettlement>().AnyAsync(s => s.IsActive && s.ActiveWarehouseCount > 0, ct),
            _ => false,
        };
        return new DeliveryAvailability(
            directoryReady && value.NovaPoshta.Enabled,
            value.NovaPoshta.CashOnDelivery,
            directoryReady && value.Courier.Enabled,
            value.Courier.Area,
            value.Courier.PriceNote,
            point);
    }
}
