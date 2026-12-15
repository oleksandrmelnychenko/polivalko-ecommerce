using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.SharedKernel;

namespace PoliValko.UnitTests.Platform;

public sealed class SharedSearchEngineTests
{
    [Fact]
    public void Invalid_check_digits_and_mixed_prefixes_do_not_invent_a_barcode()
    {
        SearchBarcodeParser.ExpandBarcodeVariants("14821234567893").ShouldHaveSingleItem().ShouldBe("14821234567893");
        SearchBarcodeParser.Parse("abв4821234567895").RescuedGluedPrefix.ShouldBeFalse();
        SearchBarcodeParser.Parse("абв4821234567895").RescuedGluedPrefix.ShouldBeTrue();
    }

    [Fact]
    public void Long_numeric_part_of_an_article_is_partial_and_never_beats_an_exact_code()
    {
        var item = new SearchDocumentInput<Guid>(Guid.NewGuid(), "Томат", PrimaryCode: "У-0000001304",
            Fields: [new(SearchFieldKind.DisplayName, "Томат")]);
        var partial = SearchCorpus<Guid>.Build([item]).Search("0000001304").Hits.ShouldHaveSingleItem();
        partial.Key.ShouldBe(item.Key);
        partial.IsExactCode.ShouldBeFalse();
        var exact = item with { Key = Guid.NewGuid(), PrimaryCode = "0000001304" };
        SearchCorpus<Guid>.Build([item, exact]).Search("0000001304").Hits.ShouldHaveSingleItem().Key.ShouldBe(exact.Key);
    }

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

    [Theory]
    [InlineData(3)]
    [InlineData(135)]
    public void Reordered_typos_match_across_fields_even_when_typo_exists_elsewhere(int size)
    {
        var docs = Enumerable.Range(0, size).Select(i =>
        {
            var name = i switch { 0 => "Шланг", 1 => "Шлнаг", _ => "Кран" };
            var brand = i == 1 ? "Вікінг" : "Gardena";
            return new SearchDocumentInput<int>(i, name,
                Fields: [new(SearchFieldKind.Name, name), new(SearchFieldKind.Brand, brand)]);
        }).ToArray();
        var index = SearchCorpus<int>.Build(docs);
        foreach (var query in new[] { "Gardena шлнаг", "шлнаг gardnea", "шланг,Gardena" })
        {
            index.Search(query).Hits.ShouldHaveSingleItem().Key.ShouldBe(0);
        }

        index.Search("Gardena шлнаг", allowedKeys: new HashSet<int> { 0 }).Hits.ShouldHaveSingleItem().Key.ShouldBe(0);
        index.Search("шлнаг").Hits.ShouldHaveSingleItem().Key.ShouldBe(1);
    }

    [Fact]
    public void Repeated_brand_fields_preserve_weights_and_document_frequencies()
    {
        var corpus = SearchCorpus<int>.Build([
            new(1, "Kit", Fields: [new(SearchFieldKind.Brand, "Gardena", 120)]),
            new(2, "Kit", Fields: [new(SearchFieldKind.Brand, "Gardena", 300)]),
            new(3, "Kit", Fields: [new(SearchFieldKind.Brand, "Gardena", 120)]),
            new(4, "Kit", Fields: [new(SearchFieldKind.Brand, "Fiskars", 300)]),
        ]);

        var hits = corpus.Search("Gardena").Hits;
        hits.Select(hit => hit.Key).ShouldBe([2, 1, 3]);
        hits[0].Score.ShouldBeGreaterThan(hits[1].Score);
        hits[1].Score.ShouldBe(hits[2].Score);
        corpus.Search("Fiskars").Hits.ShouldHaveSingleItem().Key.ShouldBe(4);
    }

    [Fact]
    public void Product_separators_preserve_layout_skus_fractions_and_flow_units()
    {
        var corpus = SearchCorpus<int>.Build([
            new(1, "Шланг", "PV-105221", Fields: [new(SearchFieldKind.Name, "Шланг Classic 25 мм"), new(SearchFieldKind.Brand, "Gardena")]),
            new(2, "Шланг", "PV-105222", Fields: [new(SearchFieldKind.Name, "Шланг Comfort 125 мм"), new(SearchFieldKind.Brand, "Gardena")]),
            new(3, "Крапельниця", Fields: [new(SearchFieldKind.Name, "Hunter ½ 4 л/год")]),
            new(4, "Граблі", "12", Fields: [new(SearchFieldKind.Name, "Граблі Fiskars")]),
        ]);
        foreach (var q in new[] { "Classic,Gardena", "Gardena;Classic", "25мм/Gardena", "Gardena/PV-105221", "шланг25мм" })
        {
            var hits = corpus.Search(q);
            hits.Approximate.ShouldBeFalse();
            hits.Hits.ShouldHaveSingleItem().Key.ShouldBe(1);
        }

        corpus.Search("uhf,ks Fiskars").Hits.ShouldHaveSingleItem().Key.ShouldBe(4);
        corpus.Search("1/2").Hits.ShouldHaveSingleItem().Key.ShouldBe(3);
        corpus.Search("4л/год/Hunter").Hits.ShouldHaveSingleItem().Key.ShouldBe(3);
        corpus.Search("4 l/h").Hits.ShouldHaveSingleItem().Key.ShouldBe(3);
    }

    [Fact]
    public void Limited_hits_preserve_full_ranking_with_filters_and_typos()
    {
        var docs = Enumerable.Range(0, 300).Select(i => new SearchDocumentInput<int>(i, $"Шланг {i % 19}",
            Fields: [new(SearchFieldKind.Name, i % 3 == 0 ? "Шланг Gardena" : "Шланг"), new(SearchFieldKind.Brand, "Gardena")])).ToArray();
        var corpus = SearchCorpus<int>.Build(docs, cacheTitleOrder: true);
        var allowed = docs.Select(d => d.Key).Where(key => key % 4 != 0).ToHashSet();
        foreach (var q in new[] { "шланг", "gardnea шлнаг", "Gardena" })
        {
            var analyzed = SearchQueryAnalyzer.Analyze(q);
            var full = corpus.Search(q, allowedKeys: allowed).Hits;
            foreach (var limit in new[] { 1, 5, 7, 50, 300 })
            {
                var top = corpus.SearchAnalyzed(analyzed, allowedKeys: allowed, limit: limit);
                top.Hits.Select(h => h.Key).ShouldBe(full.Take(limit).Select(h => h.Key));
            }
        }
    }

    [Fact]
    public void Cached_ranking_keeps_natural_order_and_id_ties_for_every_page()
    {
        var docs = Enumerable.Range(0, 135).Reverse().Select(i =>
            new SearchDocumentInput<int>(i, $"Шланг {i % 20}", Fields: [new(SearchFieldKind.Name, "Шланг")])).ToArray();
        var cached = SearchCorpus<int>.Build(docs, cacheTitleOrder: true);
        var normal = SearchCorpus<int>.Build(docs);
        foreach (var query in new[] { "шланг", "шлнаг" })
        {
            var ordered = normal.Search(query).Hits.Select(h => h.Key).ToArray();
            cached.Search(query).Hits.Select(h => h.Key).ShouldBe(ordered);
            cached.Search(query, limit: 7).Hits.Select(h => h.Key).ShouldBe(ordered[..7]);
        }
    }

    [Fact]
    public void Corrected_queries_keep_measurements_and_do_not_confuse_units()
    {
        var names = new[] { "Шланг 25 мм", "Шланг 25 м", "Шланг 125 мм", "Шланг 2.5 см" };
        var index = SearchCorpus<int>.Build(names.Select((name, i) =>
            new SearchDocumentInput<int>(i, name, Fields: [new(SearchFieldKind.Name, name)])).ToArray());
        index.Search("шланг 25мм").Hits.Select(h => h.Key).ShouldBe([0, 3], ignoreOrder: true);
        index.Search("25 mm шлнаг").Hits.Select(h => h.Key).ShouldBe([0, 3], ignoreOrder: true);
        index.Search("шлнаг 99мм").Hits.ShouldBeEmpty();
    }

    [Fact]
    public void Bounded_prefix_match_handles_two_leading_insertions_and_exact_prefixes()
    {
        SearchFuzzyMatcher.TryMatchPrefixOrWhole("секатор", "абсекатор").ShouldBe(2);
        SearchFuzzyMatcher.TryMatchPrefixOrWhole("секатор", "секатори").ShouldBe(0);
        SearchFuzzyMatcher.Distance("abcdef", "badcfe", 2).ShouldBe(3);
        SearchFuzzyMatcher.Distance("abcdef", "badcfe").ShouldBe(3);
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

        SqlSearch.FuzzyNameWords(" Олена,Тестова ").ShouldBe(["тестова", "олена"]);
        SqlSearch.FuzzyNameWords("Олена 1234").ShouldBeEmpty();
        SqlSearch.FuzzyNameWords("PV-105221").ShouldBeEmpty();
        SqlSearch.FuzzyNameWords("0991234567").ShouldBeEmpty();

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
