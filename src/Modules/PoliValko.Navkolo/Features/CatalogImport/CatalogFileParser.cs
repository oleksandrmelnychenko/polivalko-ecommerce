using System.Text;
using System.Text.Json;
using PoliValko.Catalog.Contracts;

namespace PoliValko.Navkolo.Features.CatalogImport;

internal static class CatalogFileParser
{
    internal const int MaxRows = 20000;
    internal const int MaxColumns = 128;

    public static async Task<List<CatalogFileRow>> ParseAsync(Stream stream, string fileName, CancellationToken ct,
        CatalogFileOptions? settings = null)
    {
        var problems = new Dictionary<int, Dictionary<string, string>>();
        void Report(int line, string field, string message)
        {
            if (settings == null) throw new FormatException(message);
            if (!problems.TryGetValue(line, out var fields)) problems[line] = fields = [];
            fields[field] = message;
        }
        var rows = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".csv" => await ParseCsvAsync(stream, ct, problems, Report),
            ".xlsx" => ParseTable(CatalogWorkbook.Read(stream, ct, Report), true, problems, Report),
            ".json" => await ParseJsonAsync(stream, ct),
            _ => throw new FormatException("Виберіть файл XLSX, CSV або JSON."),
        };
        if (rows.Count == 0) throw new FormatException("У файлі немає товарів.");
        return CatalogFileDraft.Apply(rows, settings?.Corrections);
    }

    private static async Task<List<CatalogFileRow>> ParseJsonAsync(Stream stream, CancellationToken ct)
    {
        using var doc = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { AllowDuplicateProperties = false }, ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new FormatException("Потрібен масив товарів.");
        if (doc.RootElement.GetArrayLength() > MaxRows) throw new FormatException("До 20 000 товарів за один імпорт.");
        var result = new List<CatalogFileRow>();
        foreach (var obj in doc.RootElement.EnumerateArray())
        {
            var line = result.Count + 1;
            if (obj.ValueKind != JsonValueKind.Object || obj.EnumerateObject().Select(p => p.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != obj.EnumerateObject().Count())
                throw new FormatException($"Перевірте об’єкт №{line} та повтори назв полів.");
            var product = obj.Deserialize<NavkoloProductRecord>(JsonSerializerOptions.Web)!;
            result.Add(new(line, product));
        }
        return result;
    }

    private static async Task<List<CatalogFileRow>> ParseCsvAsync(Stream stream, CancellationToken ct,
        Dictionary<int, Dictionary<string, string>> problems, Action<int, string, string> report)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        try
        {
            return ParseTable(ParseCsv(await reader.ReadToEndAsync(ct)), false, problems, report);
        }
        catch (DecoderFallbackException)
        {
            throw new FormatException("Збережіть файл у форматі CSV UTF-8.");
        }
    }

    internal static string HeaderKey(string value) => value.Trim().ToLowerInvariant() switch
    {
        "navkoloid" => "navkolo_id",
        "sourcecode" => "code",
        "groupref" => "group",
        "oldprice" => "old_price",
        "variantgroup" => "variant_group",
        "variantlabel" => "variant_label",
        var name when SearchBarcode(name) => "barcode",
        var name => name,
    };

    private static List<CatalogFileRow> ParseTable(IEnumerable<(int Line, List<string> Cells)> rows, bool excel,
        Dictionary<int, Dictionary<string, string>> problems, Action<int, string, string> report)
    {
        var result = new List<CatalogFileRow>();
        Dictionary<string, int> header = new(StringComparer.Ordinal);
        foreach (var (line, cells) in rows)
        {
            if (cells.All(string.IsNullOrWhiteSpace) && !problems.ContainsKey(line)) continue;
            if (header.Count == 0)
            {
                for (var i = 0; i < cells.Count; i++)
                {
                    var key = HeaderKey(cells[i]);
                    if (key.Length == 0 || !header.TryAdd(key, i))
                        throw new FormatException($"Порожня або повторна назва колонки №{i + 1}.");
                }
                if (!header.ContainsKey("navkolo_id") && !header.ContainsKey("code"))
                    throw new FormatException("Додайте колонку code або navkolo_id.");
                continue;
            }
            if (cells.Count > header.Count || (!excel && cells.Count < header.Count))
                throw new FormatException($"Рядок {line}. Очікується {header.Count} колонок, отримано {cells.Count}.");
            if (result.Count >= MaxRows) throw new FormatException("До 20 000 товарів за один імпорт.");
            string? Cell(string key) => header.TryGetValue(key, out var index) && index < cells.Count
                && !string.IsNullOrWhiteSpace(cells[index]) ? cells[index].Trim() : null;
            decimal? Number(string key)
            {
                var value = Cell(key)?.Replace(',', '.');
                if (value is null) return null;
                if (CatalogFileDraft.Number(value, out var number)) return number;
                report(line, key, $"Рядок {line}. Перевірте число в колонці «{key}».");
                return null;
            }

            result.Add(new(line, new NavkoloProductRecord(Cell("navkolo_id"), Cell("sku"), Cell("name"),
                Cell("group"), Number("price"), Number("old_price"), Number("stock"), Cell("brand"),
                Cell("variant_group"), Cell("variant_label"), Cell("description"), SourceCode: Cell("code"),
                Barcode: Cell("barcode")), problems.GetValueOrDefault(line)));
        }
        return result;
    }

    internal static bool SearchBarcode(string name) =>
        Infrastructure.Text.Search.SearchBarcodeParser.BarcodeAttributeNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<(int Line, List<string> Cells)> ParseCsv(string text)
    {
        var first = text.TrimStart('\r', '\n').Split('\n', 2)[0];
        var separator = first.Count(c => c == ';') >= first.Count(c => c == ',') ? ';' : ',';
        var cells = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        var closed = false;
        int line = 1, start = 1;
        for (var i = 0; i <= text.Length; i++)
        {
            var ch = i == text.Length ? '\n' : text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { value.Append('"'); i++; }
                else if (ch == '"') { quoted = false; closed = true; }
                else { value.Append(ch); if (ch == '\n') line++; }
            }
            else if (ch == separator || ch is '\r' or '\n')
            {
                if (cells.Count >= MaxColumns) throw new FormatException("Забагато колонок.");
                cells.Add(value.ToString());
                value.Clear();
                closed = false;
                if (ch == separator) continue;
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                yield return (start, cells);
                cells = [];
                start = ++line;
            }
            else if (ch == '"' && value.Length == 0 && !closed) quoted = true;
            else if (ch == '"' || closed) throw new FormatException($"Рядок {start}. Перевірте лапки CSV.");
            else value.Append(ch);
        }
        if (quoted) throw new FormatException($"Рядок {start}. Не закрито лапки CSV.");
    }
}
