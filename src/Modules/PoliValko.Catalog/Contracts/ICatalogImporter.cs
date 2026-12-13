namespace PoliValko.Catalog.Contracts;

public interface ICatalogImporter
{
    Task<CatalogImportResult> ImportProductsAsync(IReadOnlyList<NavkoloProductRecord> records, CancellationToken ct, bool disableMissing = false);

    Task<CatalogImportResult> ApplyPriceStockAsync(IReadOnlyList<PriceStockRecord> records, CancellationToken ct);
}
