using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Sync;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Import;

internal sealed class CatalogFileIndex
{
    private static readonly StringComparer Compare = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, Guid> ids = new(Compare);
    private readonly Dictionary<string, Guid> codes = new(Compare);
    private readonly Dictionary<string, Guid> skus = new(Compare);
    private readonly Dictionary<string, Guid> barcodes = new(Compare);
    private readonly HashSet<string> fileIds = new(Compare);
    private readonly HashSet<string> fileCodes = new(Compare);
    private readonly HashSet<string> fileSkus = new(Compare);
    private readonly HashSet<string> fileBarcodes = new(Compare);
    private readonly HashSet<Guid> targets = [];
    private readonly HashSet<Guid> archived = [];
    public HashSet<string> Slugs { get; } = new(StringComparer.Ordinal);

    private static void Store(Dictionary<string, Guid> index, string? key, Guid id)
    {
        if (!string.IsNullOrWhiteSpace(key) && !index.TryAdd(key.Trim(), id) && index[key.Trim()] != id)
            index[key.Trim()] = Guid.Empty; // Ambiguous key, never select an arbitrary owner.
    }

    public static async Task<CatalogFileIndex> LoadAsync(PoliValkoDbContext db, bool checkBarcodes, CancellationToken ct)
    {
        var index = new CatalogFileIndex();
        var products = await db.Set<Product>().Select(p => new { p.Id, p.NavkoloId, p.SourceCode, p.Sku, p.Slug, p.IsArchived }).ToListAsync(ct);
        foreach (var p in products)
        {
            Store(index.ids, p.NavkoloId, p.Id);
            Store(index.codes, ProductIdentifiers.Resolve(p.Id, p.NavkoloId, p.SourceCode, p.Sku, null).Code, p.Id);
            Store(index.skus, p.Sku, p.Id);
            index.Slugs.Add(p.Slug);
            if (p.IsArchived) index.archived.Add(p.Id);
        }
        if (checkBarcodes)
        {
            var attributes = await db.Set<ProductAttribute>().Where(a =>
                SearchBarcodeParser.BarcodeAttributeNames.Contains(a.Name.Trim().ToLower()))
                .Select(a => new { a.ProductId, a.Value }).ToListAsync(ct);
            foreach (var a in attributes)
                foreach (var key in SearchBarcodeParser.ExpandBarcodeVariants(a.Value))
                    Store(index.barcodes, key, a.ProductId);
        }
        return index;
    }

    public static bool IsBarcode(string name) =>
        SearchBarcodeParser.BarcodeAttributeNames.Contains(name.Trim(), Compare);

    public static NavkoloProductRecord Normalize(NavkoloProductRecord r)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var id = Clean(r.NavkoloId);
        var code = Clean(r.SourceCode) ?? (id != null && id.StartsWith("dntrade-code:", StringComparison.OrdinalIgnoreCase)
            ? Clean(id["dntrade-code:".Length..]) : null);
        return r with
        {
            NavkoloId = id, SourceCode = code, Sku = Clean(r.Sku), Name = Clean(r.Name),
            GroupRef = Clean(r.GroupRef), Brand = Clean(r.Brand), Description = Clean(r.Description),
            VariantGroup = Clean(r.VariantGroup), VariantLabel = Clean(r.VariantLabel), Barcode = Clean(r.Barcode),
        };
    }

    public Guid? Lookup(NavkoloProductRecord r) =>
        r.NavkoloId != null && ids.TryGetValue(r.NavkoloId, out var id) ? id :
        r.SourceCode != null && codes.TryGetValue(r.SourceCode, out var codeId) ? codeId : null;

    public string? CheckIdentity(NavkoloProductRecord r, Product? product, ProductImportExclusions exclusions, bool allowCreate)
    {
        if (r.NavkoloId == null && r.SourceCode == null) return "Вкажіть code або navkolo_id.";
        var target = Lookup(r);
        if (target == Guid.Empty) return "Неоднозначний код. Перевірте картки в каталозі.";
        if (target.HasValue && (product == null || archived.Contains(target.Value) || product.IsArchived)
            || exclusions.Contains(r.NavkoloId, r.SourceCode, product == null ? r.Sku : null))
            return "Товар в архіві або виключений з імпорту.";
        if (r.NavkoloId != null && !fileIds.Add(r.NavkoloId) || r.SourceCode != null && !fileCodes.Add(r.SourceCode)
            || target.HasValue && !targets.Add(target.Value)) return "Дублікат ID, коду або картки у файлі.";
        if (product != null)
        {
            var code = ProductIdentifiers.Resolve(product.Id, product.NavkoloId, product.SourceCode, product.Sku, null).Code;
            if (r.NavkoloId != null && !Compare.Equals(product.NavkoloId, r.NavkoloId) ||
                r.SourceCode != null && !Compare.Equals(code, r.SourceCode))
                return "Код та ID не відповідають одній картці.";
            return null;
        }
        if (!allowCreate) return "Товар не знайдено. Перевірте код або дозвольте створення.";
        if (r.NavkoloId == null) return "Для нового товару потрібен navkolo_id.";
        if (r.NavkoloId.StartsWith("dntrade-code:", StringComparison.OrdinalIgnoreCase) &&
            (r.SourceCode == null || !Compare.Equals("dntrade-code:" + r.SourceCode, r.NavkoloId)))
            return "Код не збігається з ID DNTrade.";
        if (codes.ContainsKey(r.NavkoloId) || !Compare.Equals(r.SourceCode, r.NavkoloId) &&
            (fileCodes.Contains(r.NavkoloId) || r.SourceCode != null && (ids.ContainsKey(r.SourceCode) || fileIds.Contains(r.SourceCode))))
            return "Код або ID збігається з іншим товаром.";
        return null;
    }

    public string? CheckKeys(string? sku, string? barcode, Product? product)
    {
        if (sku != null && !Compare.Equals(sku, product?.Sku) &&
            (skus.ContainsKey(sku) || !fileSkus.Add(sku))) return "Дублікат артикула у файлі або каталозі.";
        if (barcode == null) return null;
        if (barcode.Length is < 4 or > 64 || barcode.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            return "Штрихкод має містити від 4 до 64 цифр, латинських літер, дефісів або підкреслень.";
        var existing = product?.Attributes.Where(a => IsBarcode(a.Name))
            .Select(a => a.Value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (existing?.Length > 1) return "У картці кілька різних штрихкодів. Пропустіть це поле або відредагуйте картку окремо.";
        if (existing?.SingleOrDefault() == barcode) return null;
        if (barcode.Length is 8 or 12 or 13 or 14 && barcode.All(char.IsAsciiDigit)
            && !SearchBarcodeParser.IsValidGtinChecksum(barcode)) return "Хибна контрольна цифра EAN / UPC / GTIN.";
        foreach (var key in SearchBarcodeParser.ExpandBarcodeVariants(barcode))
            if (barcodes.TryGetValue(key, out var owner) && owner != product?.Id || !fileBarcodes.Add(key))
                return "Штрихкод або його еквівалент уже є в іншого товару.";
        return null;
    }
}
