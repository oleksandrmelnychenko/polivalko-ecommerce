using System.Globalization;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Import;

internal sealed partial class CatalogImporter
{
    private static readonly string[] FileFields =
        ["name", "sku", "group", "brand", "description", "barcode", "price", "oldPrice", "stock", "variantGroup", "variantLabel", "media"];

    private static Dictionary<string, string> DraftValues(NavkoloProductRecord r) => new()
    {
        ["code"] = r.SourceCode ?? "", ["navkolo_id"] = r.NavkoloId ?? "", ["sku"] = r.Sku ?? "",
        ["barcode"] = r.Barcode ?? r.Attributes?.FirstOrDefault(a => a != null && !string.IsNullOrWhiteSpace(a.Name)
            && CatalogFileIndex.IsBarcode(a.Name))?.Value ?? "",
        ["name"] = r.Name ?? "", ["group"] = r.GroupRef ?? "", ["brand"] = r.Brand ?? "",
        ["price"] = r.Price?.ToString(CultureInfo.InvariantCulture) ?? "",
        ["old_price"] = r.OldPrice?.ToString(CultureInfo.InvariantCulture) ?? "",
        ["stock"] = r.Stock?.ToString(CultureInfo.InvariantCulture) ?? "",
        ["variant_group"] = r.VariantGroup ?? "", ["variant_label"] = r.VariantLabel ?? "",
        ["description"] = r.Description ?? "",
    };

    private static string? ValidateFileRow(NavkoloProductRecord row, Product? product, bool changeStock)
    {
        static bool Invalid(decimal? value, int digits, decimal limit) =>
            value.HasValue && (value < 0 || value >= limit || value != decimal.Round(value.Value, digits));

        if (product == null)
        {
            if (row.Name == null) return "Немає назви товару.";
            if (row.Sku == null && row.SourceCode == null) return "Немає артикула або коду.";
            if (row.GroupRef == null) return "Немає групи товарів.";
            if (row.Price == null) return "Немає ціни.";
            if (string.IsNullOrEmpty(Transliteration.ToSlug(row.Name + (row.Sku ?? row.SourceCode))))
                return "Перевірте назву й артикул товару.";
        }
        if (row is { NavkoloId.Length: > 100 } or { SourceCode.Length: > 100 } or { Sku.Length: > 100 }
            or { GroupRef.Length: > 100 } or { VariantGroup.Length: > 100 } or { VariantLabel.Length: > 100 })
            return "ID, код, артикул, група та варіанти мають містити до 100 символів.";
        if (row.Name?.Length > 500 || row.Brand?.Length > 200) return "Назва до 500 символів, бренд до 200.";
        if (new[] { row.Name, row.Sku, row.NavkoloId, row.SourceCode, row.GroupRef, row.Brand, row.VariantGroup, row.VariantLabel }
            .Any(s => s?.Any(char.IsControl) == true) || row.Description?.Contains('\0') == true)
            return "Неприпустимі службові символи в рядку.";
        if (Invalid(row.Price, 2, 10000000000m) || Invalid(row.OldPrice, 2, 10000000000m))
            return "Перевірте ціну та стару ціну. Допустимо від 0 до 9 999 999 999,99 грн і до 2 знаків після коми.";
        if (Invalid(row.Stock, 3, 1000000000m)) return "Перевірте залишок. Допустимо від 0 до 999 999 999,999.";
        if (changeStock && product != null && product.Stock.WarehouseStoreId == null && row.Stock < product.Stock.ReservedQuantity)
            return $"Залишок менший за резерв ({product.Stock.ReservedQuantity:0.###}).";
        if (row.Attributes?.Count > 50 || row.Attributes?.Any(a => a == null || string.IsNullOrWhiteSpace(a.Name)
            || string.IsNullOrWhiteSpace(a.Value) || a.Name.Length > 100 || a.Value.Length > 300
            || a.Name.Contains('\0') || a.Value.Contains('\0')) == true)
            return "Перевірте характеристики. До 50 значень, назва до 100 символів, значення до 300.";
        if (row.ImageUrls?.Count > 20 || row.ImageUrls?.Any(u => u == null || u.Length > 1000 || u.Contains('\0')
            || !Uri.TryCreate(u, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) == true
            || row.ImageUrls?.Count > 0 && (row.Name ?? product?.Name)?.Length > 300)
            return "Перевірте адреси фото (до 20) та довжину назви (до 300 символів для фото).";
        return null;
    }

    private bool UpdateFileFields(Product p, NavkoloProductRecord r, Category? category,
        HashSet<string> fields, List<string> changes, DateTimeOffset now, bool legacy)
    {
        void Set(string field, string label, string? old, string? value, Action<string> write)
        {
            if (fields.Contains(field) && value != null && old != value)
            {
                changes.Add(field == "description" ? label : $"{label} «{old ?? "—"}» → «{value}»");
                write(value);
            }
        }
        Set("name", "Назва", p.Name, r.Name, v => p.Name = v);
        Set("sku", "Артикул", p.Sku, r.Sku, v => p.Sku = v);
        if (!legacy || p.Brand == null) Set("brand", "Бренд", p.Brand, r.Brand, v => p.Brand = v);
        Set("variantGroup", "Група варіантів", p.VariantGroup, r.VariantGroup, v => p.VariantGroup = v);
        Set("variantLabel", "Варіант", p.VariantLabel, r.VariantLabel, v => p.VariantLabel = v);
        if (fields.Contains("description") && r.Description != null && (!legacy || p.DescriptionHtml == null))
            Set("description", "Опис", p.DescriptionHtml, sanitizer.Sanitize(ImportText.TextToHtml(r.Description)), v => p.DescriptionHtml = v);
        if (category != null && (p.CategoryId != category.Id || p.NavkoloGroupRef != r.GroupRef))
        {
            p.NavkoloGroupRef = r.GroupRef;
            p.CategoryId = category.Id;
            changes.Add($"Категорія → {category.Name}");
        }
        if (fields.Contains("media") && ProductFieldWriter.FillSiteFields(p, r, now))
            changes.Add("Заповнення відсутніх фото або характеристик");
        if (fields.Contains("barcode") && r.Barcode != null)
        {
            var existing = p.Attributes.Where(a => CatalogFileIndex.IsBarcode(a.Name)).ToArray();
            if (existing.Length == 0)
            {
                changes.Add($"Штрихкод → {r.Barcode}");
                p.Attributes.Add(new ProductAttribute { Id = Guid.CreateVersion7(), ProductId = p.Id,
                    Name = "Штрихкод", Value = r.Barcode, SortOrder = p.Attributes.Count });
            }
            else
            {
                // CheckKeys has ruled out distinct barcodes. Keep duplicate aliases in sync.
                Set("barcode", "Штрихкод", existing[0].Value.Trim(), r.Barcode, v =>
                {
                    foreach (var attribute in existing) attribute.Value = v;
                });
            }
        }
        var managed = p.Stock.WarehouseStoreId.HasValue;
        if (!managed)
        {
            var price = fields.Contains("price") ? r.Price ?? p.Price.Amount : p.Price.Amount;
            var old = fields.Contains("oldPrice") ? r.OldPrice ?? p.Price.OldAmount : p.Price.OldAmount;
            if (price != p.Price.Amount) changes.Add($"Ціна {p.Price.Amount:0.00} → {price:0.00} грн");
            if (old != p.Price.OldAmount) changes.Add($"Стара ціна {p.Price.OldAmount:0.00} → {old:0.00} грн");
            ProductFieldWriter.SetPrice(p, price, old, now, skipWarehouseManaged: true);
            if (fields.Contains("stock") && r.Stock is decimal amount && p.Stock.Quantity != amount)
            {
                changes.Add($"Залишок {p.Stock.Quantity:0.###} → {amount:0.###}");
                ProductFieldWriter.SetStock(p, amount, now);
            }
        }
        var changed = changes.Count > 0;
        if (changed) p.UpdatedAt = now;
        if (managed && (fields.Contains("price") && r.Price != null || fields.Contains("oldPrice") && r.OldPrice != null
            || fields.Contains("stock") && r.Stock != null))
            changes.Add("Ціни й залишок ведуться на складі, ці поля пропущено.");
        return changed;
    }
}
