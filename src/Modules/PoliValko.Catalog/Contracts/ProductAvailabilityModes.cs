namespace PoliValko.Catalog.Contracts;

public static class ProductAvailabilityModes
{
    public const string Auto = "auto";
    public const string WarehouseOnly = "warehouse_only";
    public const string ForceInStock = "force_in_stock";
    public const string ForceOutOfStock = "force_out_of_stock";

    public static readonly string[] All = [Auto, WarehouseOnly, ForceInStock, ForceOutOfStock];

    public static bool IsValid(string? mode) =>
        mode is Auto or WarehouseOnly or ForceInStock or ForceOutOfStock;
}
