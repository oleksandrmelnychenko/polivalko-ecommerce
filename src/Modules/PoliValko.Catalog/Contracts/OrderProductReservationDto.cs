namespace PoliValko.Catalog.Contracts;

public sealed record OrderProductReservationDto(
    Guid OrderId,
    Guid ProductId,
    int ReservedQuantity,
    int ShortageQuantity,
    bool Consumed,
    bool Released,
    Guid? WarehouseOrgId,
    Guid? WarehouseStoreId);

public sealed record ShortageAllocationItemDto(
    Guid OrderId,
    Guid ProductId,
    int AllocatedQuantity,
    int RemainingShortageQuantity);
