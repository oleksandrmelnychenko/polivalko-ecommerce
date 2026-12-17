using System.Globalization;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Navkolo.Features.CatalogImport;

internal static class CatalogFileDraft
{
    internal static bool Number(string value, out decimal result) =>
        decimal.TryParse(value.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out result);

    // Apply the same sparse changes to the original file on preview and confirmation.
    public static List<CatalogFileRow> Apply(List<CatalogFileRow> rows, Dictionary<int, CatalogFileCorrection>? corrections)
    {
        if (corrections == null || corrections.Count == 0) return rows;
        var found = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!corrections.TryGetValue(row.Line, out var correction)) continue;
            if (correction == null) throw new FormatException($"Перевірте виправлення в рядку {row.Line}.");
            found++;
            if (correction.Values == null) continue;
            var product = row.Product;
            var problems = row.Problems ?? [];
            decimal? Parse(string key, string? value)
            {
                if (value == null) return null;
                if (Number(value, out var number)) return number;
                problems[key] = $"Перевірте число «{key}».";
                return null;
            }
            foreach (var (field, raw) in correction.Values)
            {
                if (raw == null) throw new FormatException("Некоректне виправлення.");
                var value = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
                problems.Remove(field);
                product = field switch
                {
                    "code" => product with { SourceCode = value },
                    "navkolo_id" => product with { NavkoloId = value },
                    "name" => product with { Name = value },
                    "sku" => product with { Sku = value },
                    "group" => product with { GroupRef = value },
                    "barcode" => product with { Barcode = value, Attributes = product.Attributes?
                        .Where(a => a == null || string.IsNullOrWhiteSpace(a.Name) ||
                            !SearchBarcodeParser.BarcodeAttributeNames.Contains(a.Name.Trim(), StringComparer.OrdinalIgnoreCase)).ToArray() },
                    "price" => product with { Price = Parse(field, value) },
                    "old_price" => product with { OldPrice = Parse(field, value) },
                    "stock" => product with { Stock = Parse(field, value) },
                    "brand" => product with { Brand = value },
                    "description" => product with { Description = value },
                    "variant_group" => product with { VariantGroup = value },
                    "variant_label" => product with { VariantLabel = value },
                    _ => throw new FormatException("Невідоме поле виправлення."),
                };
            }
            rows[i] = row with { Product = product, Problems = problems.Count == 0 ? null : problems };
        }
        if (found != corrections.Count) throw new FormatException("Рядки змінилися. Виберіть файл знову.");
        return rows;
    }
}
