using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.SharedKernel;

namespace PoliValko.UnitTests.Platform;

public sealed class SharedSearchEngineTests
{
    [Theory]
    [InlineData("GRÜNTEK", "gruntek")]
    [InlineData("Ґрунт  для  розсади", "грунт для розсади")]
    [InlineData("Ёлка элитная обычная", "елка елитная обичная")]
    [InlineData("Шланг 1,5 м ½\"", "шланг 1.5 м 1/2\"")]
    [InlineData("Труба 20х25 × 2", "труба 20x25 x 2")]
    [InlineData("Фітинг Ø32 № 12", "фітинг 32 12")]
    [InlineData("М’ята ʼпольова`", "м'ята 'польова'")]
    public void Normalizer_handles_diacritics_orthography_fractions_decimals_and_dimensions(string input, string expected) =>
        SearchTextNormalizer.Normalize(input).ShouldBe(expected);

    [Fact]
    public void Normalizer_strips_html_and_entities_and_normalizes_ua_phones()
    {
        SearchTextNormalizer.StripHtml("<p>&nbsp;</p>").ShouldBe(string.Empty);
        SearchTextNormalizer.StripHtml("<p><strong>Хелат</strong>&nbsp;заліза &amp; цинку</p>").ShouldBe("Хелат заліза & цинку");

        SearchTextNormalizer.ExtractPhoneSearchDigits("+380 (67) 123-45-67").ShouldBe("380671234567");
        SearchTextNormalizer.ExtractPhoneSearchDigits("0671234567").ShouldBe("380671234567");
        SearchTextNormalizer.ExtractPhoneSearchDigits("067").ShouldBeNull(); // avoids 3-digit prefix blowup
        SearchTextNormalizer.ExtractPhoneSearchDigits("MP-100090").ShouldBeNull();
    }

    [Theory]
    [InlineData("опрыскиватель", "opryskyvatel")]
    [InlineData("ёлка", "yolka")]
    [InlineData("эмиттер", "emytter")]
    [InlineData("GRÜNTEK", "gruntek")]
    public void Transliteration_to_slug_handles_russian_letters_and_latin_diacritics(string input, string expected) =>
        Transliteration.ToSlug(input).ShouldBe(expected);

    [Fact]
    public void Unit_normalizer_unifies_glued_spaced_latin_cyrillic_and_equivalent_units()
    {
        var q1 = SearchQueryAnalyzer.Analyze("Труба 25мм");
        var q2 = SearchQueryAnalyzer.Analyze("Труба 25 мм");
        var q3 = SearchQueryAnalyzer.Analyze("Труба 25mm");
        var q4 = SearchQueryAnalyzer.Analyze("Труба 25 mm");

        q1.RequiredTokens.Select(t => t.CanonicalOrStem()).ShouldBe(["труб", "25mm"]);
        q2.RequiredTokens.Select(t => t.CanonicalOrStem()).ShouldBe(["труб", "25mm"]);
        q3.RequiredTokens.Select(t => t.CanonicalOrStem()).ShouldBe(["труб", "25mm"]);
        q4.RequiredTokens.Select(t => t.CanonicalOrStem()).ShouldBe(["труб", "25mm"]);

        var kg = SearchQueryAnalyzer.Analyze("Добриво 0,5 кг");
        kg.RequiredTokens[1].Normalized.ShouldBe("0.5kg");
        kg.RequiredTokens[1].UnitAliases.ShouldContain("500g");

        var frac = SearchQueryAnalyzer.Analyze("Кран ½\"");
        frac.RequiredTokens[1].Normalized.ShouldBe("1/2");
        frac.RequiredTokens[1].UnitAliases.ShouldContain("1/2\"");
    }

    [Fact]
    public void Keyboard_layout_handles_uk_ru_en_and_mixed_queries()
    {
        SearchKeyboardLayout.FlipQueryVariants("uhf,ks").ShouldContain("граблі");
        SearchKeyboardLayout.FlipQueryVariants("ашілфкі").ShouldContain("fiskars");
        SearchKeyboardLayout.FlipQueryVariants("ашылфкы").ShouldContain("fiskars");
        SearchKeyboardLayout.FlipQueryVariants("ашілфкі, 20").ShouldContain("fiskars, 20");
        SearchKeyboardLayout.FlipQueryVariants("hs[kbntkm").ShouldContain("рихлитель");
        SearchKeyboardLayout.FlipQueryVariants("жжжффф").ShouldBeEmpty();
    }

    [Fact]
    public void Fuzzy_matcher_allows_first_letter_typos_and_transpositions()
    {
        SearchFuzzyMatcher.Distance("ескатор", "секатор", 2).ShouldBe(1);
        SearchFuzzyMatcher.TryMatchPrefixOrWhole("ескатор", "секатор").ShouldBe(1);
        SearchFuzzyMatcher.TryMatchPrefixOrWhole("топата", "лопата").ShouldBe(1);
        SearchFuzzyMatcher.TryMatchPrefixOrWhole("олпата", "лопата").ShouldBe(1);
        SearchFuzzyMatcher.TryMatchPrefixOrWhole("ограволокно", "агроволокно").ShouldBe(2);
        SearchFuzzyMatcher.TryMatchPrefixOrWhole("секатр", "секатор").ShouldBe(1);
        SearchFuzzyMatcher.TryMatchPrefixOrWhole("жжжффф", "секатор").ShouldBeNull();
    }

    [Fact]
    public void Barcode_parser_handles_glued_scans_without_breaking_spaced_text_plus_code()
    {
        var glued = SearchQueryAnalyzer.Analyze("добриво4820012345678");
        glued.IsBarcodeOnlyIntent.ShouldBeTrue();
        glued.BarcodeCandidates.ShouldContain("4820012345678");

        var spaced = SearchQueryAnalyzer.Analyze("шланг 12345678");
        spaced.IsBarcodeOnlyIntent.ShouldBeFalse();
        spaced.RequiredTokens.Select(t => t.Stem).ShouldBe(["шланг", "12345678"]);
    }

    [Fact]
    public void Analytical_corpus_ranks_exact_codes_head_nouns_units_homoglyphs_mixed_layout_and_attributes()
    {
        var idHose = Guid.NewGuid();
        var idAdapter = Guid.NewGuid();
        var idPipe = Guid.NewGuid();
        var idPruner = Guid.NewGuid();

        var corpus = SearchCorpus<Guid>.Build(
        [
            new SearchDocumentInput<Guid>(
                idHose,
                "Шланг поливальний Cellfast 1/2\"",
                PrimaryCode: "CF-100",
                Slug: "shlanh-polyvalnyi-cellfast-1-2",
                Barcodes: ["0611698152850"],
                Fields:
                [
                    new(SearchFieldKind.DisplayName, "Шланг поливальний Cellfast 1/2\""),
                    new(SearchFieldKind.Brand, "Cellfast"),
                    new(SearchFieldKind.CategoryDirect, "Шланги"),
                    new(SearchFieldKind.CategoryAncestors, "Все для поливу"),
                    new(SearchFieldKind.Attributes, "Діаметр 1/2\" Довжина 20 м"),
                ]),
            new SearchDocumentInput<Guid>(
                idAdapter,
                "Перехідник для шланга 1/2 на 3/4",
                PrimaryCode: "MP-100090",
                Slug: "perekhidnyk-dlia-shlanha",
                Fields:
                [
                    new(SearchFieldKind.DisplayName, "Перехідник для шланга 1/2 на 3/4"),
                    new(SearchFieldKind.Brand, "GRÜNTEK"),
                    new(SearchFieldKind.CategoryDirect, "Фітинги"),
                    new(SearchFieldKind.CategoryAncestors, "Все для поливу"),
                ]),
            new SearchDocumentInput<Guid>(
                idPipe,
                "Труба магістральна 25 мм",
                PrimaryCode: "TR-25",
                Slug: "truba-mahistralna-25-mm",
                Fields:
                [
                    new(SearchFieldKind.DisplayName, "Труба магістральна 25 мм"),
                    new(SearchFieldKind.Description, "Поліетиленова труба для крапельного зрошення 25мм"),
                ]),
            new SearchDocumentInput<Guid>(
                idPruner,
                "Секатор площинний Fiskars",
                PrimaryCode: "FS-200",
                Slug: "sekator-ploshchynnyi-fiskars",
                Fields:
                [
                    new(SearchFieldKind.DisplayName, "Секатор площинний Fiskars"),
                    new(SearchFieldKind.Brand, "Fiskars"),
                    new(SearchFieldKind.CategoryDirect, "Секатори"),
                ]),
        ]);

        // Head-noun subject ranks above "для шланга"
        var hoseSearch = corpus.Search("шланг");
        hoseSearch.Hits[0].Key.ShouldBe(idHose);
        hoseSearch.Hits[0].IsAboutSubject.ShouldBeTrue();
        hoseSearch.Hits.Single(h => h.Key == idAdapter).IsAboutSubject.ShouldBeFalse();

        // Homoglyph SKU match ("МР 100090" Cyrillic -> "MP-100090" Latin)
        corpus.Search("МР 100090").Hits.ShouldHaveSingleItem().Key.ShouldBe(idAdapter);

        // Diacritic folding ("gruntek" -> "GRÜNTEK")
        corpus.Search("gruntek").Hits.ShouldHaveSingleItem().Key.ShouldBe(idAdapter);

        // Glued/Latin unit matching ("25mm" -> "25 мм")
        corpus.Search("труба 25mm").Hits.ShouldHaveSingleItem().Key.ShouldBe(idPipe);

        // Mixed-layout query ("ctrfnjh Fiskars" -> "секатор Fiskars")
        var mixed = corpus.Search("ctrfnjh Fiskars");
        mixed.Hits.ShouldHaveSingleItem().Key.ShouldBe(idPruner);
        mixed.Approximate.ShouldBeFalse();

        // First-letter transposition typo ("ескатор" -> "секатор")
        var typo = corpus.Search("ескатор");
        typo.Hits.ShouldHaveSingleItem().Key.ShouldBe(idPruner);
        typo.Approximate.ShouldBeTrue();

        // Cross-format barcode match (UPC-A 12 -> EAN-13 13)
        corpus.Search("611698152850").Hits.ShouldHaveSingleItem().Key.ShouldBe(idHose);
    }

    [Fact]
    public void Ukrainian_sort_orders_ukrainian_alphabet_and_numbers_naturally()
    {
        var words = new[] { "Ірис", "Гвоздика", "Єлизавета", "Їжачок", "Ехінацея", "Ґрунт" };
        var sorted = words.Order(UkrainianSort.NaturalIgnoreCase).ToArray();
        sorted.ShouldBe(["Гвоздика", "Ґрунт", "Ехінацея", "Єлизавета", "Ірис", "Їжачок"]);

        var packs = new[] { "10 г", "2 г", "0,5 г", "100 г" };
        packs.Order(UkrainianSort.NaturalIgnoreCase).ToArray().ShouldBe(["0,5 г", "2 г", "10 г", "100 г"]);
    }

    [Fact]
    public void Sql_like_and_sql_search_escape_wildcards_and_preserve_numeric_tokens_in_translit()
    {
        SqlLike.Contains("50%_\\test").ShouldBe("%50\\%\\_\\\\test%");
        SqlLike.StartsWith("100%").ShouldBe("100\\%%");

        var terms = SqlSearch.Build("добриво 20");
        terms.RequiredStems.ShouldBe(["добрив", "20"]);
        terms.TranslitStems.Length.ShouldBe(2);
        terms.TranslitStems[1].ShouldBe("20");
    }
}

file static class TokenTestExtensions
{
    public static string CanonicalOrStem(this AnalyzedToken token) =>
        token.IsNumericOrUnit ? token.Normalized : token.Stem;
}
