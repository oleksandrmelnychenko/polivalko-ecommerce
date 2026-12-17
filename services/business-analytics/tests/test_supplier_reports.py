from datetime import date
from unittest import TestCase
from unittest.mock import patch
from urllib.parse import urlencode

from analytics import server, suppliers
from analytics.reports import report
from analytics.yoy_tree import supplier_cutoff
from test_analytics import DAY, PRODUCT, doc, snapshot
from test_supplier_prices import receipt


class SupplierReportsTests(TestCase):
    def test_last_unambiguous_supplier_for_each_product(self):
        catalog = [PRODUCT, dict(PRODUCT, id="q", navkolo_id="external")]
        rows = [
            receipt("old", ref="", code="9", partner="first", day=date(2026, 9, 1)),
            receipt("morning", ref="", code="9", partner="second"),
            receipt("evening", ref="", code="9", partner="third", stamp="2026-10-15T19:00:00Z"),
            receipt("other", partner="first"),
        ]
        options, groups = suppliers.build_index(catalog, rows)
        self.assertEqual({o["value"] for o in options}, {"__none__", "valko-dntrade:third", "valko-dntrade:first"})
        self.assertEqual(groups["valko-dntrade:third"].ids, {"p"})
        self.assertEqual(groups["valko-dntrade:first"].ids, {"q"})
        self.assertEqual(suppliers.build_index(catalog, [receipt(code="9")])[1]["__none__"].ids, {"p", "q"})

    def test_receipts_without_times_require_consensus_on_the_supplier(self):
        line = receipt(ref="", code="9", stamp=None)
        same = dict(line, doc="two")
        self.assertEqual(len(suppliers.build_index([PRODUCT], [line, same])[0]), 2)
        other = dict(same, partner="other")
        self.assertEqual(suppliers.build_index([PRODUCT], [line, other])[1]["__none__"].ids, {"p"})

    def test_confirmed_merge_resolves_old_urls_but_namesakes_are_separate(self):
        catalog = [PRODUCT, dict(PRODUCT, id="q", navkolo_id="external"),
                   dict(PRODUCT, id="x", navkolo_id="dntrade-code:8")]
        rows = [receipt("old", code="9", ref="", partner="previous", merged_key="valko-dntrade:main"),
                receipt("new", partner="main"), receipt("other", code="8", ref="", partner="another")]
        opts, groups = suppliers.build_index(catalog, rows)
        self.assertEqual(len({o["label"] for o in opts}), 3)
        self.assertEqual(groups["valko-dntrade:main"].ids, {"p", "q"})
        self.assertEqual(groups["valko-dntrade:another"].ids, {"x"})
        with patch.object(suppliers, "supplier_index", return_value=(opts, groups)):
            self.assertEqual(suppliers.selected_products("valko-dntrade:previous", DAY).ids, {"p", "q"})

    def test_unassigned_includes_unknown_lines_and_excludes_supplied_products(self):
        catalog = [PRODUCT, dict(PRODUCT, id="q", navkolo_id="external")]
        opts, groups = suppliers.build_index(catalog, [receipt(ref="", code="9")])
        self.assertEqual(opts[0]["label"], "Без постачальника")
        missing = groups["__none__"]
        self.assertEqual(missing.ids, {"q"})
        self.assertTrue(missing.matches("valko-dntrade", "external", None))
        self.assertTrue(missing.matches("valko-dntrade", "unmapped", "404"))
        self.assertFalse(missing.matches("valko-dntrade", None, "9"))
        self.assertTrue(missing.matches("polivalko-native", "q", None))
        self.assertFalse(missing.matches("polivalko-native", "p", None))
        facts = [{"day": "2026-11-01", "product": p} for p in ("p", "q", "valko-dntrade/product/404")]
        self.assertEqual(missing.snapshot(dict(facts=facts))["facts"], facts[1:])
        self.assertEqual(groups["valko-dntrade:partner"].snapshot(dict(facts=facts))["facts"], facts[:1])

    def test_changing_period_changes_membership_and_caches_do_not_cross_dates(self):
        suppliers.clear_cache()
        self.addCleanup(suppliers.clear_cache)
        early, late = date(2025, 12, 31), date(2026, 2, 28)
        old = receipt(ref="", code="9", partner="first", day=early)
        new = receipt(ref="", code="9", partner="next", day=late)
        with patch.object(suppliers, "production") as db:
            conn = db.return_value.__enter__.return_value
            def execute(sql, args=None):
                if args is None:
                    return conn
                return [row for row in (old, new) if row["day"] <= args[0]]
            conn.execute.side_effect = execute
            conn.fetchall.return_value = [PRODUCT]
            self.assertEqual(suppliers.selected_products("valko-dntrade:first", early).ids, {"p"})
            self.assertFalse(suppliers.selected_products("valko-dntrade:first", late).ids)
            self.assertEqual(suppliers.selected_products("valko-dntrade:next", late).ids, {"p"})
            self.assertEqual(suppliers.selected_products("valko-dntrade:first", early).ids, {"p"})
            self.assertEqual(db.call_count, 2)

    def test_mixed_documents_include_only_matching_lines_even_for_returns(self):
        scope = suppliers.SupplierProducts(frozenset({"p"}), frozenset({"dntrade-code:9"}))
        first = doc(amount="-15")["products"][0]
        other = dict(first, product={"code": "10"}, total="-50")
        row = dict(account="valko-dntrade", lines=[first, other], total=65)
        native = dict(account="polivalko-native", lines=[dict(first, product={"id": "p"})])
        result = list(scope.documents([row, native, dict(row, lines=[other])]))
        self.assertEqual([d["total"] for d in result], [15, 15])
        self.assertEqual(row["total"], 65)

    def test_report_uses_closing_date_and_does_not_reuse_unfiltered_totals(self):
        source = snapshot([doc(), doc("r", kind="7", amount="-25")])
        scope = suppliers.SupplierProducts(frozenset({"p"}), frozenset())
        self.assertEqual(report(source, {})["summary"]["net"], 75)
        with patch.object(server.service, "current", return_value=source), \
                patch.object(suppliers, "supplier_index", return_value=([], {"a": scope})) as lookup:
            for key, total in [("a", 75), ("unknown", None), ("a", 75)]:
                code, data = server.dispatch(dict(REQUEST_METHOD="GET", PATH_INFO="/report",
                    QUERY_STRING=urlencode({"supplier": key, "from": "2026-11-01", "to": DAY})))
                self.assertEqual(code, 200)
                self.assertEqual(data["summary"]["net"], total)
                self.assertEqual(data["options"]["years"], ["2026"])
                self.assertEqual(lookup.call_args.args[0], DAY)
        self.assertEqual(report(source, {})["summary"]["net"], 75)

    def test_yoy_cutoff_uses_comparison_year_and_last_valid_day(self):
        source = dict(asOf="2026-11-19", facts=[{"day": "2024-01-01"}, {"day": "2026-02-01"}])
        self.assertEqual(supplier_cutoff(source, dict(compareYear="2024", window="quarter", quarter="2")),
                         date(2024, 6, 30))
        self.assertEqual(supplier_cutoff(source, dict(compareYear="2024", window="months", toMonth="2")),
                         date(2024, 2, 29))
        self.assertEqual(supplier_cutoff(source, dict(window="full")), DAY)
