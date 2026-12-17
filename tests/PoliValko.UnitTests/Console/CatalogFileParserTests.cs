using System.IO.Compression;
using System.Text;
using PoliValko.Catalog.Contracts;
using PoliValko.Navkolo.Features.CatalogImport;

namespace PoliValko.UnitTests.Console;

public sealed class CatalogFileParserTests
{
    private static async Task<List<CatalogFileRow>> Parse(string body, string extension = "csv")
    {
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
        return await CatalogFileParser.ParseAsync(stream, "товари." + extension, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("code;price\n", "csv")]
    [InlineData("code;price;PRICE\n1;2;3", "csv")]
    [InlineData("code,name,price\n1,Товар,45,60", "csv")]
    [InlineData("code;name\n1;\"назва", "csv")]
    [InlineData("code;name\n1;\"назва\"текст", "csv")]
    [InlineData("code;price\n1;1.2.3", "csv")]
    [InlineData("code;price\n1", "csv")]
    [InlineData("[]", "json")]
    [InlineData("[null]", "json")]
    [InlineData("[]", "xls")]
    public async Task Malformed_or_empty_files_are_rejected(string file, string extension) =>
        await Should.ThrowAsync<FormatException>(() => Parse(file, extension));

    [Theory]
    [InlineData(14, "0")]
    [InlineData(22, "0")]
    [InlineData(45, "0")]
    [InlineData(165, "dd.mm.yyyy")]
    [InlineData(165, "[$-409]mmm d, yyyy")]
    [InlineData(165, "[h]:mm:ss")]
    public async Task Excel_preserves_padded_identifiers_and_requires_an_explicit_replacement_for_dates(int format, string mask)
    {
        await using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string xml)
            {
                using var writer = new StreamWriter(archive.CreateEntry("xl/" + path).Open());
                writer.Write(xml);
            }
            Add("workbook.xml", """<workbook xmlns:r="urn:rel"><sheets><sheet r:id="r1"/></sheets></workbook>""");
            Add("_rels/workbook.xml.rels", """<Relationships><Relationship Id="r1" Target="worksheets/sheet1.xml"/></Relationships>""");
            Add("styles.xml", $"""
                <styleSheet><numFmts><numFmt numFmtId="164" formatCode="00000000"/>
                <numFmt numFmtId="165" formatCode="{mask}"/><numFmt numFmtId="166" formatCode="0.00 &quot;USD&quot;"/></numFmts>
                <cellStyleXfs><xf numFmtId="0"/></cellStyleXfs>
                <cellXfs><xf numFmtId="0"/><xf numFmtId="164"/><xf numFmtId="{format}"/><xf numFmtId="166"/></cellXfs></styleSheet>
                """);
            Add("worksheets/sheet1.xml", """
                <worksheet><sheetData><row r="1">
                <c t="inlineStr"><is><t>code</t></is></c><c t="inlineStr"><is><t>sku</t></is></c>
                <c t="inlineStr"><is><t>price</t></is></c><c t="inlineStr"><is><t>stock</t></is></c>
                <c t="inlineStr"><is><t>old_price</t></is></c></row>
                <row r="8"><c r="A8" s="1"><v>11642</v></c><c r="B8" t="n" s="1"><v>12345</v></c>
                <c r="C8" s="2"><v>46373</v></c><c r="D8" t="d"><v>2026-12-17</v></c>
                <c r="E8" s="3"><v>63.50</v></c></row></sheetData></worksheet>
                """);
        }
        async Task<CatalogFileRow> Read(CatalogFileOptions? settings)
        {
            stream.Position = 0;
            return (await CatalogFileParser.ParseAsync(stream, "file.xlsx", TestContext.Current.CancellationToken, settings)).Single();
        }
        await Should.ThrowAsync<FormatException>(() => Read(null));
        var invalid = await Read(new(["price"]));
        invalid.Product.SourceCode.ShouldBe("00011642");
        invalid.Product.Sku.ShouldBe("00012345");
        invalid.Product.Price.ShouldBeNull();
        invalid.Product.OldPrice.ShouldBe(63.5m);
        invalid.Problems.ShouldNotBeNull().Count.ShouldBe(2);
        var corrected = await Read(new(["price"], Corrections: new()
        {
            [8] = new(false, new() { ["price"] = "31,25", ["stock"] = "" }),
        }));
        corrected.Problems.ShouldBeNull();
        corrected.Product.Price.ShouldBe(31.25m);
        corrected.Product.Stock.ShouldBeNull();
    }

    [Fact]
    public async Task Preserves_quoted_values_blank_cells_line_numbers_and_json_barcodes()
    {
        var items = await Parse("code;name;price;stock;barcode\r\n\r\n007;\"Одна \"\"річ\"\"\nу коробці\";12,30;;00123\r\n008;Тест;8;0;");
        items[0].Line.ShouldBe(3);
        items[1].Line.ShouldBe(5);
        items[0].Product.Name.ShouldBe("Одна \"річ\"\nу коробці");
        items[0].Product.Price.ShouldBe(12.3m);
        items[0].Product.Stock.ShouldBeNull();
        items[0].Product.SourceCode.ShouldBe("007");
        items[1].Product.Stock.ShouldBe(0);
        var json = await Parse("""[{"sourceCode":"007","barcode":"00123"}]""", "json");
        json.Single().Product.Barcode.ShouldBe(items[0].Product.Barcode);
    }

    [Theory]
    [InlineData("t=\"s\"><v>1</v>", true)]
    [InlineData("t=\"n\"><v>12345</v>", false)]
    [InlineData("t=\"str\"><f>A2</f><v>12345</v>", false)]
    public async Task Excel_resolves_first_sheet_sparse_rows_shared_and_inline_strings(string barcode, bool valid)
    {
        await using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string xml)
            {
                using var writer = new StreamWriter(archive.CreateEntry("xl/" + path).Open());
                writer.Write(xml);
            }
            Add("workbook.xml", """<workbook xmlns:r="urn:rel"><sheets><sheet r:id="r2"/></sheets></workbook>""");
            Add("_rels/workbook.xml.rels", """<Relationships><Relationship Id="r2" Target="/xl/worksheets/sheet2.xml"/></Relationships>""");
            Add("sharedStrings.xml", "<sst><si><t>code</t></si><si><t>0012345</t></si></sst>");
            Add("worksheets/sheet2.xml", $"""
                <worksheet><sheetData><row r="1">
                <c r="A1" t="s"><v>0</v></c><c r="B1" t="inlineStr"><is><t>stock</t></is></c>
                <c r="C1" t="inlineStr"><is><t>barcode</t></is></c></row>
                <row r="5"><c r="A5" t="inlineStr"><is><t>0005</t></is></c><c r="C5" {barcode}</c></row>
                </sheetData></worksheet>
                """);
        }
        stream.Position = 0;
        var parse = CatalogFileParser.ParseAsync(stream, "Items.XLSX", TestContext.Current.CancellationToken);
        if (!valid) { await Should.ThrowAsync<FormatException>(() => parse); return; }
        var row = (await parse).Single();
        row.Line.ShouldBe(5);
        row.Product.SourceCode.ShouldBe("0005");
        row.Product.Stock.ShouldBeNull();
        row.Product.Barcode.ShouldBe("0012345");
    }
}
