namespace PoliValko.Catalog.Contracts;

public interface ICatalogImporter
{
    Task<List<CatalogFilePartner>> FilePartnersAsync(CancellationToken ct);

    Task<CatalogFilePreview> ImportFileAsync(IReadOnlyList<CatalogFileRow> rows, CatalogFileOptions settings,
        string? confirmation, CancellationToken ct, bool legacy = false);

    Task<CatalogImportResult> ImportProductsAsync(IReadOnlyList<NavkoloProductRecord> records, CancellationToken ct, bool disableMissing = false);

    Task<CatalogImportResult> ApplyPriceStockAsync(IReadOnlyList<PriceStockRecord> records, CancellationToken ct);
}
