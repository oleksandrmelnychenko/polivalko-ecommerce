using System.Globalization;
using System.Xml.Linq;

namespace PoliValko.Navkolo.Features.CatalogImport;

internal readonly record struct ExcelCellFormat(bool IsDate, int Padding, bool Plain)
{
    private static int Index(string? text) => text == null ? 0 :
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n
        : throw new FormatException("Некоректний номер стилю Excel.");

    internal static ExcelCellFormat[] Read(IEnumerable<XElement> definitions, XElement? formats)
    {
        var custom = new Dictionary<int, string>();
        foreach (var entry in definitions)
        {
            var id = Index((string?)entry.Attribute("numFmtId"));
            if (entry.Attribute("formatCode")?.Value is { } value) custom[id] = value;
        }
        if (formats == null) return [];
        return formats.Elements().Where(x => x.Name.LocalName == "xf").Select(x =>
        {
            var id = Index((string?)x.Attribute("numFmtId"));
            if (id is >= 14 and <= 22 or >= 27 and <= 36 or >= 45 and <= 47 or >= 50 and <= 58 or >= 71 and <= 81)
                return new ExcelCellFormat(true, 0, false);
            if (!custom.TryGetValue(id, out var format)) return new ExcelCellFormat(false, 0, id is 0 or 1 or 49);
            var first = format.Split(';', 2)[0].Trim();
            var padding = first.Length > 0 && first.All(c => c == '0') ? first.Length : 0;
            return new ExcelCellFormat(DateTokens(format), padding, padding != 0 || first is "General" or "@");
        }).ToArray();
    }

    // Quoted literals, escapes and currency/colour tags aren't date tokens. Elapsed time brackets are.
    private static bool DateTokens(string format)
    {
        var quoted = false;
        for (int i = 0; i < format.Length; i++)
        {
            var ch = format[i];
            if (ch == '"') { quoted = !quoted; continue; }
            if (quoted) continue;
            if (ch is '\\' or '_' or '*') { i++; continue; }
            if (ch == '[' && format.IndexOf(']', i) is var end && end > i)
            {
                var tag = format[(i + 1)..end].ToLowerInvariant();
                if (tag is "h" or "hh" or "m" or "mm" or "s" or "ss" or "$-f800" or "$-f400") return true;
                i = end;
                continue;
            }
            if (char.ToLowerInvariant(ch) is 'd' or 'm' or 'y' or 'h' or 's') return true;
        }
        return false;
    }

    internal static string? ReadNumber(ExcelCellFormat[] formats, string? style, string field, ref string value)
    {
        var index = Index(style);
        if (index >= formats.Length && index != 0) return "Невідомий стиль клітинки. Введіть значення вручну.";
        var format = formats.Length == 0 ? new ExcelCellFormat(false, 0, true) : formats[index];
        if (format.IsDate) return "Замість значення вказано дату або час. Введіть правильне значення.";
        if (value.Contains('E', StringComparison.OrdinalIgnoreCase) || value.Length > 15)
            return "Число могло втратити точність. Введіть значення як текст.";
        if (field is not ("sku" or "code" or "navkolo_id" or "barcode")) return null;
        if (!format.Plain || !value.All(char.IsAsciiDigit) || format.Padding > 100)
            return "Складний формат коду. Введіть код як текст з усіма нулями.";
        if (field == "barcode" && format.Padding < 2)
            return "Збережіть штрихкод як текст, щоб зберегти всі цифри.";
        if (format.Padding > 0) value = value.PadLeft(format.Padding, '0');
        return null;
    }
}
