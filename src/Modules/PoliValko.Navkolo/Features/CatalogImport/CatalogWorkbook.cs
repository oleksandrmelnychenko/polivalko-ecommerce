using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace PoliValko.Navkolo.Features.CatalogImport;

internal static class CatalogWorkbook
{
    private const long XmlLimit = 48 * 1024 * 1024;

    public static IEnumerable<(int Line, List<string> Cells)> Read(Stream stream, CancellationToken ct,
        Action<int, string, string> report)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > 3000 || zip.Entries.Sum(e => e.Length) > XmlLimit)
            throw new FormatException("Книга Excel завелика. Залиште лише аркуш із товарами.");
        XmlReader Open(string path)
        {
            var entry = zip.GetEntry(path) ?? throw new FormatException("Перевірте структуру книги Excel.");
            return XmlReader.Create(entry.Open(), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true,
                MaxCharactersInDocument = XmlLimit,
            });
        }

        IEnumerable<XElement> Elements(string path, string name)
        {
            using var xml = Open(path);
            while (xml.Read())
            {
                if (xml.NodeType != XmlNodeType.Element || xml.LocalName != name) continue;
                ct.ThrowIfCancellationRequested();
                using var part = xml.ReadSubtree();
                yield return XElement.Load(part);
            }
        }

        static string Text(XElement element) =>
            string.Concat(element.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value));

        var sheet = Elements("xl/workbook.xml", "sheet").FirstOrDefault()
            ?? throw new FormatException("Книга без аркушів.");
        var id = sheet.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
        var target = Elements("xl/_rels/workbook.xml.rels", "Relationship")
            .FirstOrDefault(r => id != null && (string?)r.Attribute("Id") == id)?.Attribute("Target")?.Value;
        if (target == null) throw new FormatException("Не знайдено перший аркуш.");
        var path = target.StartsWith('/') ? target[1..] : "xl/" + target;
        var shared = zip.GetEntry("xl/sharedStrings.xml") is null ? [] :
            Elements("xl/sharedStrings.xml", "si").Select(Text).ToList();

        int last = 0;
        long characters = 0;
        const string styles = "xl/styles.xml";
        var formats = zip.GetEntry(styles) == null ? [] :
            ExcelCellFormat.Read(Elements(styles, "numFmt"), Elements(styles, "cellXfs").FirstOrDefault());
        var columns = new Dictionary<int, string>();
        var header = false;
        foreach (var row in Elements(path, "row"))
        {
            var line = (int?)row.Attribute("r") ?? last + 1;
            if (line <= last || line > 1048576) throw new FormatException("Порушений порядок рядків Excel.");
            last = line;
            var cells = new List<string>();
            foreach (var cell in row.Elements().Where(e => e.Name.LocalName == "c"))
            {
                var reference = (string?)cell.Attribute("r");
                var column = 0;
                if (reference == null) column = cells.Count + 1;
                else foreach (var c in reference)
                {
                    if (c is < 'A' or > 'Z') break;
                    column = column * 26 + c - 'A' + 1;
                    if (column > CatalogFileParser.MaxColumns) break;
                }
                if (column <= cells.Count || column > CatalogFileParser.MaxColumns)
                    throw new FormatException($"Рядок {line}. Перевірте колонки Excel.");
                while (cells.Count + 1 < column) cells.Add("");
                var ns = cell.Name.Namespace;
                var type = (string?)cell.Attribute("t");
                var value = cell.Element(ns + "v")?.Value ?? "";
                var field = columns.GetValueOrDefault(column, "");
                string? problem = null;
                if (type == "d") problem = "Дата або час замість значення.";
                else if (cell.Element(ns + "f") != null || type is "e" or "b")
                    problem = "Замініть формули й помилки на готові значення.";
                else if (type == "s")
                    value = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                        && index < shared.Count ? shared[index] : throw new FormatException($"Хибне посилання {reference}.");
                else if (type == "inlineStr") value = Text(cell);
                else if (type is null or "n" && value.Length > 0)
                    problem = ExcelCellFormat.ReadNumber(formats, (string?)cell.Attribute("s"), field, ref value);
                if (problem != null)
                {
                    var message = $"Клітинка {reference ?? $"{line}, колонка {column}"}. {problem}";
                    if (!header || field.Length == 0) throw new FormatException(message);
                    report(line, field, message);
                    value = "";
                }
                if (!header) columns[column] = CatalogFileParser.HeaderKey(value);
                characters += value.Length;
                if (characters > XmlLimit) throw new FormatException("Забагато тексту в таблиці.");
                cells.Add(value);
            }
            if (!cells.All(string.IsNullOrWhiteSpace)) header = true;
            yield return (line, cells);
        }
    }
}
