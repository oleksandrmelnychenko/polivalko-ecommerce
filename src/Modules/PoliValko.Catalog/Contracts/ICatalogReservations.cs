namespace PoliValko.Catalog.Contracts;

public interface ICatalogReservations
{
    // All calls participate in the caller's transaction; lock before checking availability.
    Task LockAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct);
    Task ReserveAsync(Guid orderId, IReadOnlyDictionary<Guid, int> quantities, CancellationToken ct);
    Task<IReadOnlyList<OrderProductReservationDto>> ReserveSplitAsync(Guid orderId, IReadOnlyDictionary<Guid, int> quantities, CancellationToken ct);
    Task AdjustReservationAsync(Guid orderId, IReadOnlyDictionary<Guid, int> newQuantities, CancellationToken ct);
    Task ReleaseAsync(Guid orderId, CancellationToken ct);
    Task ConsumeAsync(Guid orderId, CancellationToken ct);
    Task ReconcileFulfilledAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken ct);
    Task ApplyRefundAsync(Guid orderId, IReadOnlyDictionary<Guid, int> quantities, bool returnToStock, CancellationToken ct);
    Task RestockAsync(Guid orderId, CancellationToken ct);
    Task<IReadOnlyList<ShortageAllocationItemDto>> AllocateShortageAsync(
        IReadOnlyCollection<Guid>? orderIds,
        IReadOnlyCollection<Guid>? productIds,
        CancellationToken ct);
    Task<IReadOnlyList<OrderProductReservationDto>> GetOrderReservationsAsync(Guid orderId, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<OrderProductReservationDto>>> GetOrdersReservationsAsync(
        IReadOnlyCollection<Guid> orderIds,
        CancellationToken ct);
    Task<bool> HasUnfulfilledShortageAsync(Guid orderId, CancellationToken ct);
    Task<IReadOnlySet<Guid>> FilterOrdersWithShortageAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken ct);
}
