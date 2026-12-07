using PoliValko.Catalog.Features.Console.Products;

namespace PoliValko.UnitTests.Catalog;

public sealed class ConsoleProductSearchParserTests
{
    [Fact]
    public void Extracts_slug_from_pasted_storefront_product_url()
    {
        var parsed = ConsoleProductSearchParser.Parse("https://www.poli-valko.com/product/tomat-balkonne-dyvo-seedera-0-1-h-9913/?utm=1");

        parsed.SlugCandidate.ShouldBe("tomat-balkonne-dyvo-seedera-0-1-h-9913");
        parsed.AllowFuzzyFallback.ShouldBeFalse();
    }

    [Fact]
    public void Parses_multi_word_ukrainian_stems_and_normalizes_apostrophes()
    {
        var parsed = ConsoleProductSearchParser.Parse("Добрива для м’яти");

        parsed.Tokens.ShouldContain("добрив");
        parsed.Tokens.ShouldContain("для");
        parsed.Tokens.ShouldContain("м'ят");
        parsed.AllowFuzzyFallback.ShouldBeTrue();
    }

    [Fact]
    public void Flips_keyboard_layout_and_folds_cyrillic_latin_homoglyphs()
    {
        var wrongLayout = ConsoleProductSearchParser.Parse("lj,hbdj");
        wrongLayout.LayoutAltLower.ShouldBe("добриво");
        wrongLayout.AltTokens.ShouldContain("добрив");

        var cyrillicBrand = ConsoleProductSearchParser.Parse("пфквутф");
        cyrillicBrand.LayoutAltLower.ShouldBe("gardena");
        cyrillicBrand.AltTokens.ShouldContain("gardena");

        var cyrillicCode = ConsoleProductSearchParser.Parse("МР 100090");
        var latinCode = ConsoleProductSearchParser.Parse("MP 100090");
        cyrillicCode.HomoglyphCompactCode.ShouldBe(latinCode.HomoglyphCompactCode);
        cyrillicCode.AllowFuzzyFallback.ShouldBeFalse();
    }

    [Fact]
    public void Generates_gtin_ean13_and_upca_variants_and_disables_fuzzy_for_barcodes()
    {
        var upc = ConsoleProductSearchParser.Parse("611698152850");
        upc.IsBarcodeOnlyIntent.ShouldBeTrue();
        upc.AllowFuzzyFallback.ShouldBeFalse();
        upc.BarcodeCandidates.ShouldContain("611698152850");
        upc.BarcodeCandidates.ShouldContain("0611698152850");
        upc.BarcodeCandidates.ShouldContain("20611698152854");

        var glued = ConsoleProductSearchParser.Parse("добриво4820012345678");
        glued.IsBarcodeOnlyIntent.ShouldBeTrue();
        glued.BarcodeCandidates.ShouldContain("4820012345678");
    }
}
