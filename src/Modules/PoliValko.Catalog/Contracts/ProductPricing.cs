namespace PoliValko.Catalog.Contracts;

public sealed record ProductPricing(
    Guid Id,
    string Slug,
    string Sku,
    string Name,
    string? ImageUrl,
    decimal Price,
    decimal Stock,
    bool IsVisible,
    int OwnFreeQuantity = 0,
    int SupplierAvailableQuantity = 0,
    bool InStock = false,
    string? DeliveryNote = null,
    string AvailabilityMode = ProductAvailabilityModes.Auto,
    string? InternalCode = null,
    string? SupplierSku = null, bool ByMetre = false, decimal? OldPrice = null,
    string DeliveryRestriction = DeliveryRestrictions.Standard);
