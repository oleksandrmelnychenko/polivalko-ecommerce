using PoliValko.Console.Features.Pos;
using Shouldly;

namespace PoliValko.UnitTests.Console;

public sealed class PosSearchParserTests
{
    [Theory]
    [InlineData("PV-105221")]
    [InlineData("125")]
    [InlineData("25 мм")]
    [InlineData("20х25")]
    [InlineData("1/2")]
    public void Code_or_measurement_only_queries_skip_fuzzy_names(string query)
    {
        var parsed = PosSearchParser.Parse(query);
        parsed.FuzzyTerm.ShouldBeEmpty();
        parsed.AltFuzzyTerm.ShouldBeNull();
    }

    [Fact]
    public void Fraction_does_not_emit_a_compact_sku()
    {
        var parsed = PosSearchParser.Parse("1/2");
        parsed.Tokens.ShouldContain("1/2");
        parsed.CompactCode.ShouldBeEmpty();
        parsed.HomoglyphCompactCode.ShouldBeEmpty();
        parsed.AltCompactCode.ShouldBeNull();
        PosSearchParser.Parse("12").CompactCode.ShouldBe("12");
    }

    [Fact]
    public void Transliterated_queries_require_both_dimensions()
    {
        var parsed = PosSearchParser.Parse("shlang 20х25");
        parsed.TranslitTokens!.ShouldContain("шланг");
        parsed.TranslitTokens!.ShouldContain("20");
        parsed.TranslitTokens!.ShouldContain("25");
    }

    [Fact]
    public void UpcA_generates_ean13_and_gtin14_box_indicator_variants_with_valid_mod10_check_digits()
    {
        // Real Hunter MP 100090: unit UPC-A 611698152850 <-> box GTIN-14 20611698152854
        var parsed = PosSearchParser.Parse("611698152850");

        parsed.IsBarcodeOnlyIntent.ShouldBeTrue();
        parsed.BarcodeCandidates.ShouldContain("611698152850");
        parsed.BarcodeCandidates.ShouldContain("0611698152850");
        parsed.BarcodeCandidates.ShouldContain("00611698152850");
        parsed.BarcodeCandidates.ShouldContain("20611698152854");
        parsed.BarcodeCandidates.ShouldContain("10611698152857");
        parsed.FuzzyTerm.ShouldBeEmpty();
    }

    [Fact]
    public void Gtin14_with_nonzero_packaging_indicator_extracts_inner_ean13_and_upca()
    {
        // Box GTIN-14 20611698152854 -> inner UPC-A 611698152850 & EAN-13 0611698152850
        var parsed = PosSearchParser.Parse("20611698152854");

        parsed.IsBarcodeOnlyIntent.ShouldBeTrue();
        parsed.BarcodeCandidates.ShouldContain("20611698152854");
        parsed.BarcodeCandidates.ShouldContain("0611698152850");
        parsed.BarcodeCandidates.ShouldContain("611698152850");

        // Box GTIN-14 14744201013546 -> inner EAN-13 4744201013549
        var tape = PosSearchParser.Parse("14744201013546");
        tape.BarcodeCandidates.ShouldContain("4744201013549");
    }

    [Fact]
    public void Glued_stale_prefix_and_15_digit_dntrade_double_scan_are_rescued()
    {
        var glued = PosSearchParser.Parse("газоно611698159668");
        glued.IsBarcodeOnlyIntent.ShouldBeTrue();
        glued.BarcodeCandidates.ShouldContain("611698159668");
        glued.BarcodeCandidates.ShouldContain("0611698159668");

        var doubleScanned = PosSearchParser.Parse("482307371011148");
        doubleScanned.IsBarcodeOnlyIntent.ShouldBeTrue();
        doubleScanned.BarcodeCandidates.ShouldContain("482307371011148");
        doubleScanned.BarcodeCandidates.ShouldContain("4823073710111");
    }

    [Fact]
    public void Homoglyph_folding_bridges_cyrillic_and_latin_technical_skus()
    {
        var latin = PosSearchParser.Parse("MP 100090");
        var cyrillic = PosSearchParser.Parse("МР 100090");

        latin.HomoglyphCompactCode.ShouldBe("mp100090");
        cyrillic.HomoglyphCompactCode.ShouldBe("mp100090");
        cyrillic.HomoglyphTokens.ShouldContain("mp");
        cyrillic.HomoglyphTokens.ShouldContain("100090");

        PosSearchParser.FoldHomoglyphs("irriteс 32 х 1").ShouldBe("irritec 32 x 1");
    }

    [Fact]
    public void Spaced_text_with_digits_unit_measures_and_transliteration_keep_full_search_signals()
    {
        var spacedDigits = PosSearchParser.Parse("шланг 12345678");
        spacedDigits.IsBarcodeOnlyIntent.ShouldBeFalse();
        spacedDigits.Tokens.ShouldContain("шланг");
        spacedDigits.Tokens.ShouldContain("12345678");

        var measured = PosSearchParser.Parse("шланг 30 м");
        measured.Tokens.ShouldContain("шланг");
        measured.Tokens.ShouldContain("30");

        var dimension = PosSearchParser.Parse("труба 20х25");
        dimension.Tokens.ShouldContain("труб");
        dimension.Tokens.ShouldContain("20");
        dimension.Tokens.ShouldContain("25");

        var translit = PosSearchParser.Parse("shlang");
        translit.TranslitTokens.ShouldNotBeNull();
        translit.TranslitTokens.ShouldContain("шланг");
    }
}
