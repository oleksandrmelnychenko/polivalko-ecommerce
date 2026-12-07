using PoliValko.Catalog.Contracts;

namespace PoliValko.Catalog.Domain;

public sealed class ProductStock
{
    public Guid ProductId { get; init; }

    public decimal Quantity { get; set; }

    public decimal ReservedQuantity { get; set; }
    public Guid? WarehouseOrgId { get; set; }
    public Guid? WarehouseStoreId { get; set; }
    public string AvailabilityMode { get; set; } = ProductAvailabilityModes.Auto;

    public DateTimeOffset UpdatedAt { get; set; }
}
