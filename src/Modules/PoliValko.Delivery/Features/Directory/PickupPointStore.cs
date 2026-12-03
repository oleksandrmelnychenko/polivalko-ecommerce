using Microsoft.EntityFrameworkCore;
using PoliValko.Delivery.Contracts;
using PoliValko.Delivery.Domain;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Delivery.Features.Directory;

internal sealed class PickupPointStore(PoliValkoDbContext db)
{
    public async ValueTask<IReadOnlyList<PickupPoint>> GetActiveAsync(CancellationToken ct) =>
        await db.Set<PickupLocation>()
            .AsNoTracking()
            .Where(p => p.IsActive)
            .OrderBy(p => p.Code)
            .Select(p => new PickupPoint(p.Code, p.Name, p.Address, p.Schedule, p.Instructions, p.MapUrl))
            .ToListAsync(ct);
}
