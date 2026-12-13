import unittest

from product_analytics.search_utils import (
    build_category_tree,
    compact_code,
    cyr_to_lat,
    damerau_levenshtein_bounded,
    expand_category_filter,
    filter_and_rank,
    flip_layout_to_cyr,
    flip_layout_to_lat,
    fold_homoglyphs,
    lat_to_cyr,
    normalize_text,
    score_record,
    uk_sort_key,
)


class SearchUtilsTests(unittest.TestCase):
    def test_product_separators_and_repeated_sku_digits(self):
        item = [("Шланг Classic 25 мм", 2), ("Gardena", 1), ("PV-105221", 3, True)]
        for query in ("шланг25мм", "25мм/Gardena", "Gardena/PV-105221", "Classic,Gardena"):
            self.assertGreater(score_record(query, item), 0, query)
        for query in ("PV-105222", "Gardena PV-105222", "Gardena/PV-105222"):
            self.assertEqual(score_record(query, item), 0, query)
        self.assertGreater(score_record("4л/год/Hunter", [("Hunter 4 l/h", 2)]), 0)
        self.assertEqual(score_record("4л/год", [("Hunter 4 л", 2)]), 0)
        self.assertGreater(score_record("1/2/Hunter", [("Hunter ½", 2)]), 0)
        self.assertEqual(score_record("1/2", [("12", 3, True)]), 0)

    def test_reordered_typos_and_exact_measurements_and_codes(self):
        def fields(size):
            return [(f"Шланг {size}", 2), ("Gardena", 1), ("PV-105222", 1, True)]

        for query in ("шлнаг,gardnea 25мм", "25 mm Gardena шлнаг", "шланг 2,5 см"):
            for size in ("25 мм", "2,5 см"):
                self.assertGreater(score_record(query, fields(size)), 0, (query, size))
            for size in ("125 мм", "26 мм", "25 м", "250 мм"):
                self.assertEqual(score_record(query, fields(size)), 0, (query, size))
        self.assertEqual(score_record("PV-105221", fields("25 мм")), 0)
        self.assertGreater(score_record("PV-105222", fields("25 мм")), 0)

    def test_normalize_text_handles_none_fractions_decimals_dims_and_units(self):
        self.assertEqual(normalize_text(None), "")
        self.assertEqual(normalize_text("  Труба   25 мм  "), "труба 25mm")
        self.assertEqual(normalize_text("25мм"), "25mm")
        self.assertEqual(normalize_text("1,5 кг"), "1.5kg")
        self.assertEqual(normalize_text("500 мл"), "500ml")
        self.assertEqual(normalize_text("0,5 л"), "0.5l")
        self.assertEqual(normalize_text("Муфта ½\" — ¾\" × 20х30*40"), 'муфта 1/2" - 3/4" × 20x30x40'.replace("×", "×"))
        self.assertEqual(normalize_text("20 × 30"), "20x30")
        self.assertEqual(normalize_text("20х30"), "20x30")
        self.assertEqual(normalize_text("20*30"), "20x30")
        self.assertEqual(normalize_text("¼"), "1/4")
        self.assertEqual(normalize_text("Ґрунт ёжик эхо сырой подъезд"), "грунт ежик ехо сирой подезд")
        self.assertEqual(normalize_text("Об’єм ʼ — – −"), "об'єм ' - - -")

    def test_homoglyph_translit_layout_and_compact_code(self):
        self.assertEqual(fold_homoglyphs("С-100"), fold_homoglyphs("C-100"))
        self.assertEqual(compact_code("PV-123"), compact_code("pv123"))
        self.assertEqual(compact_code("PGР-04"), compact_code("PGP-04"))  # Cyrillic Р vs Latin P
        self.assertIn("клапан", flip_layout_to_cyr("rkfgfy"))
        self.assertIn("труба", flip_layout_to_cyr("nhe,f"))
        self.assertEqual(flip_layout_to_lat("ргтеук"), "hunter")
        self.assertEqual(cyr_to_lat("клапан"), "klapan")
        self.assertEqual(lat_to_cyr("klapan"), "клапан")

    def test_multitoken_layout_fuzzy_translit_synonyms_and_units(self):
        valve = [("Клапан електромагнітний Hunter PGV-100 1\"", 2.2), ("PGV-100", 3.0, True), ("Hunter", 1.6)]
        pipe = [("Труба ПЕ 25 мм Irritec", 2.2), ("IRR-25", 3.0, True), ("Irritec", 1.6)]
        fert = [("Добриво комплексне 500 мл", 2.2), ("FRT-500", 3.0, True)]
        sprinkler = [("Дощувач Rain Bird 5004", 2.2), ("RB-5004", 3.0, True), ("Rain Bird", 1.6)]

        # Mixed English + QWERTY-layout Cyrillic with typo ("hunter rkfgy")
        self.assertGreater(score_record("hunter rkfgy", valve), 0)
        # Cyrillic brand translit/synonym
        self.assertGreater(score_record("Хантер клапан", valve), 0)
        # First-letter typo & first-letter transposition ("uhnter" = swap h<->u, dist 1)
        self.assertGreater(score_record("лапан hunter", valve), 0)
        self.assertGreater(score_record("uhnter клапан", valve), 0)
        # Compact code without dash & with homoglyph Cyrillic Р
        self.assertGreater(score_record("pgv100", valve), 0)
        self.assertGreater(score_record("РGV-100", valve), 0)
        # Glued/separated unit & bare numeric diameter
        self.assertGreater(score_record("труба 25", pipe), 0)
        self.assertGreater(score_record("nhe,f 25mm", pipe), 0)
        self.assertGreater(score_record("Іррітек труба 25мм", pipe), 0)
        # Metric equivalence 0,5 л <-> 500 мл + RU synonym удобрение <-> добриво
        self.assertGreater(score_record("удобрение 0,5л", fert), 0)
        # Multi-word brand synonym Rain Bird <-> Рейнберд + RU дождеватель <-> дощувач
        self.assertGreater(score_record("дождеватель рейнберд", sprinkler), 0)
        # Pure numbers must NOT fuzzy-match other numbers
        self.assertEqual(score_record("26", pipe), 0)

    def test_relevance_ranking_prefers_exact_code_over_fuzzy(self):
        records = [
            {"id": "fuzzy", "name": "Клапан поливу", "sku": "XYZ-1"},
            {"id": "prefix", "name": "Клапан PGV-1000", "sku": "PGV-1000"},
            {"id": "exact", "name": "Клапан PGV-100", "sku": "PGV-100"},
        ]
        ranked = filter_and_rank(
            records,
            "PGV-100",
            lambda r: [(r["sku"], 3.0, True), (r["name"], 2.2)],
        )
        self.assertEqual([r["id"] for r in ranked], ["exact", "prefix"])

    def test_ukrainian_collation_order_and_natural_numbers(self):
        letters = ["я", "ю", "ь", "ї", "і", "и", "є", "е", "ґ", "г", "в", "б", "а"]
        ordered = sorted(letters, key=uk_sort_key)
        self.assertEqual(ordered, ["а", "б", "в", "г", "ґ", "е", "є", "и", "і", "ї", "ь", "ю", "я"])
        words = ["Ємність", "Електроклапан", "Ґрунт", "Горщик", "Іррітек", "Ива", "Їжак", "Йогурт"]
        self.assertEqual(
            sorted(words, key=uk_sort_key),
            ["Горщик", "Ґрунт", "Електроклапан", "Ємність", "Ива", "Іррітек", "Їжак", "Йогурт"],
        )
        self.assertEqual(sorted(["Товар 10", "Товар 2", "Товар 1"], key=uk_sort_key), ["Товар 1", "Товар 2", "Товар 10"])
        self.assertEqual(uk_sort_key(None), uk_sort_key(""))

    def test_bounded_damerau_levenshtein(self):
        self.assertEqual(damerau_levenshtein_bounded("клапан", "клапан", 1), 0)
        self.assertEqual(damerau_levenshtein_bounded("лклапан", "клапан", 1), 1)
        self.assertEqual(damerau_levenshtein_bounded("uhnter", "hunter", 1), 1)
        self.assertEqual(damerau_levenshtein_bounded("uhtner", "hunter", 2), 2)
        self.assertIsNone(damerau_levenshtein_bounded("abcde", "zyxwv", 2))

    def test_recursive_category_tree_and_cycle_safety(self):
        rows = [
            {"id": "root", "name": "Полив", "parent_id": None},
            {"id": "mid", "name": "Крапельний полив", "parent_id": "root"},
            {"id": "leaf", "name": "Стрічки", "parent_id": "mid"},
            {"id": "cyc1", "name": "C1", "parent_id": "cyc2"},
            {"id": "cyc2", "name": "C2", "parent_id": "cyc1"},
        ]
        names, descendants, paths = build_category_tree(rows)
        self.assertEqual(descendants["root"], {"root", "mid", "leaf"})
        self.assertEqual(paths["leaf"], "Полив / Крапельний полив / Стрічки")
        self.assertEqual(expand_category_filter("ROOT", names, descendants, paths), {"root", "mid", "leaf"})
        self.assertEqual(expand_category_filter("Полив", names, descendants, paths), {"root", "mid", "leaf"})


if __name__ == "__main__":
    unittest.main()
