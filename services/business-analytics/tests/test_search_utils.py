import unittest

from analytics.search_utils import (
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


class BusinessSearchUtilsTests(unittest.TestCase):
    def test_normalize_text_comprehensive(self):
        self.assertEqual(normalize_text(None), "")
        self.assertEqual(normalize_text("  25 мм  "), "25mm")
        self.assertEqual(normalize_text("25мм"), "25mm")
        self.assertEqual(normalize_text("1,5 кг"), "1.5kg")
        self.assertEqual(normalize_text("0,5 л"), "0.5l")
        self.assertEqual(normalize_text("500мл"), "500ml")
        self.assertEqual(normalize_text("½"), "1/2")
        self.assertEqual(normalize_text("¾"), "3/4")
        self.assertEqual(normalize_text("¼"), "1/4")
        self.assertEqual(normalize_text("20 × 30"), "20x30")
        self.assertEqual(normalize_text("20х30"), "20x30")
        self.assertEqual(normalize_text("20*30"), "20x30")
        self.assertEqual(normalize_text("Ґрунт ёлка экран мыло объект"), "грунт елка екран мило обект")

    def test_homoglyphs_translit_layout_synonyms_and_fuzzy(self):
        self.assertEqual(fold_homoglyphs("С-100"), fold_homoglyphs("C-100"))
        self.assertEqual(compact_code("PV-123"), compact_code("pv123"))
        self.assertIn("клапан", flip_layout_to_cyr("rkfgfy"))
        self.assertIn("труба", flip_layout_to_cyr("nhe,f"))
        self.assertEqual(flip_layout_to_lat("ргтеук"), "hunter")
        self.assertEqual(cyr_to_lat("труба"), "truba")
        self.assertEqual(lat_to_cyr("truba"), "труба")

        valve = [("Клапан Hunter PGV-100", 2.2), ("PGV-100", 3.0, True), ("Hunter", 1.6)]
        self.assertGreater(score_record("hunter rkfgy", valve), 0)
        self.assertGreater(score_record("Хантер клапан", valve), 0)
        self.assertGreater(score_record("лапан", valve), 0)  # first-letter typo
        self.assertGreater(score_record("uhnter", valve), 0)  # first-letter swap (h<->u)

        fert = [("Добриво 500 мл", 2.2)]
        self.assertGreater(score_record("удобрение 0,5л", fert), 0)

        sprinkler = [("Дощувач Rain Bird 5004", 2.2)]
        self.assertGreater(score_record("дождеватель рейнберд", sprinkler), 0)

        tee = [("Трійник кульовий Unidelta 25мм", 2.2)]
        self.assertGreater(score_record("тройник шаровый 25 мм", tee), 0)

        self.assertEqual(damerau_levenshtein_bounded("клапан", "клапн", 1), 1)

    def test_uk_collation_and_category_tree(self):
        ordered = sorted(["я", "ю", "ь", "ї", "і", "и", "є", "е", "ґ", "г", "а"], key=uk_sort_key)
        self.assertEqual(ordered, ["а", "г", "ґ", "е", "є", "и", "і", "ї", "ь", "ю", "я"])
        self.assertEqual(sorted(["Товар 10", "Товар 2"], key=uk_sort_key), ["Товар 2", "Товар 10"])

        rows = [
            {"id": "c1", "name": "Полив", "parent_id": None},
            {"id": "c2", "name": "Крапельний", "parent_id": "c1"},
            {"id": "c3", "name": "Стрічки", "parent_id": "c2"},
        ]
        names, descendants, paths = build_category_tree(rows)
        self.assertEqual(expand_category_filter("c1", names, descendants, paths), {"c1", "c2", "c3"})
        self.assertEqual(paths["c3"], "Полив / Крапельний / Стрічки")

        ranked = filter_and_rank(
            [{"sku": "PGV-1000", "name": "Клапан"}, {"sku": "PGV-100", "name": "Клапан"}],
            "pgv100",
            lambda r: [(r["sku"], 3.0, True), (r["name"], 2.2)],
        )
        self.assertEqual([r["sku"] for r in ranked], ["PGV-100", "PGV-1000"])


if __name__ == "__main__":
    unittest.main()
