"""Regression tests verifying exact semantics of SQL, round-trip, CPU, and cache optimizations."""
from datetime import date, timedelta
from decimal import Decimal as D
import unittest
from unittest.mock import patch

from analytics import (
    customer_recommendations,
    dashboard,
    forecast,
    invoices,
    markets,
    offer_statistics,
    purchase_cost,
    purchase_season,
    register,
    reports,
    search_utils,
    shipments,
    source,
    stock_turnover,
    supplier_orders,
    supplier_prices,
    turnover,
    winter,
)

TODAY = date(2026, 4, 15)
YESTERDAY = TODAY - timedelta(days=1)


class SqlAndRoundTripOptimizationTests(unittest.TestCase):
    def test_dashboard_merges_headers_and_receipts_into_single_query_and_caches_catalog_links(self):
        self.addCleanup(dashboard.clear_cache)
        dashboard.clear_cache()

        executed = []

        class FakeConn:
            def execute(self, sql, params=()):
                executed.append((sql, params))
                if "FROM catalog.products" in sql:
                    return [dict(id="p1", external="dntrade-code:1", sku="S1", name="Клапан")]
                return []

            def __enter__(self):
                return self

            def __exit__(self, *args):
                return False

        with patch("analytics.dashboard.production", side_effect=lambda: FakeConn()), \
             patch("analytics.dashboard.enrich_costs"):
            # 1st miss: 1 merged DOCS query + 1 CATALOG_LINKS query = 2 round-trips (down from 3)
            dashboard.dashboard(TODAY, 30)
            self.assertEqual(len(executed), 2)
            self.assertIn("UNION ALL", executed[0][0])
            self.assertEqual(len(executed[0][1]), 6)
            self.assertEqual(executed[0][0].count("%s"), 6)

            # 2nd miss (different range): 1 merged DOCS_RANGE query + 0 CATALOG_LINKS (cached!) = 1 round-trip
            executed.clear()
            dashboard.dashboard_range(TODAY - timedelta(days=10), TODAY, compare="yoy", include_products=True)
            self.assertEqual(len(executed), 1)
            self.assertIn("UNION ALL", executed[0][0])
            self.assertEqual(len(executed[0][1]), 18)
            self.assertEqual(executed[0][0].count("%s"), 18)

            # Summary-only range: 1 merged DOCS_SUMMARY_RANGE query (8 params)
            executed.clear()
            dashboard.dashboard_range(TODAY - timedelta(days=15), TODAY, compare="previous", include_products=False)
            self.assertEqual(len(executed), 1)
            self.assertEqual(len(executed[0][1]), 8)
            self.assertEqual(executed[0][0].count("%s"), 8)

            # refresh=True bypasses CATALOG_LINKS cache
            executed.clear()
            dashboard.dashboard(TODAY, 30, refresh=True)
            self.assertEqual(len(executed), 2)
            self.assertIn("FROM catalog.products", executed[1][0])

    def test_prime_catalog_links_populates_dashboard_cache_without_extra_query(self):
        self.addCleanup(dashboard.clear_cache)
        dashboard.clear_cache()
        dashboard.prime_catalog_links([dict(id="p1", external="DNTRADE-CODE:9", sku="SKU-9", name="Насос")])

        executed = []

        class FakeConn:
            def execute(self, sql, params=()):
                executed.append(sql)
                return []

            def __enter__(self):
                return self

            def __exit__(self, *args):
                return False

        with patch("analytics.dashboard.production", side_effect=lambda: FakeConn()), \
             patch("analytics.dashboard.enrich_costs"):
            dashboard.dashboard(TODAY, 7)
        # Only 1 query (DOCS); CATALOG_LINKS was served from primed cache
        self.assertEqual(len(executed), 1)
        self.assertNotIn("FROM catalog.products", executed[0])

    def test_non_sale_invoice_filter_present_and_safe_across_readers(self):
        for name, sql in (
            ("dashboard.HEADERS", dashboard.HEADERS),
            ("dashboard.DOCS", dashboard.DOCS),
            ("invoices.HEADERS", invoices.HEADERS),
            ("source.ARCHIVE", source.ARCHIVE),
        ):
            with self.subTest(name):
                self.assertIn("inventarization", sql)
                self.assertIn("details->'raw' IS NULL", sql)
                self.assertIn("'видаткова накладна'", sql)
        # Ensure slim payload projection keeps envelope branch and excludes order products
        self.assertIn("WHEN r.details ? 'raw' THEN r.details", source.ARCHIVE)
        self.assertIn("r.entity_type<>'order'", source.ARCHIVE)

    def test_winter_and_supplier_prices_use_hash_joinable_ctes_instead_of_correlated_scans(self):
        self.assertIn("cat_by_id AS (", winter.SALES)
        self.assertIn("cat_by_navkolo AS (", winter.SALES)
        self.assertNotIn("LEFT JOIN LATERAL", winter.SALES)
        for name, sql in (
            ("RECEIPT_PRICES", supplier_prices.RECEIPT_PRICES),
            ("RECEIPT_PRICES_PROJECTED", supplier_prices.RECEIPT_PRICES_PROJECTED),
        ):
            with self.subTest(name):
                self.assertIn("partner_names AS (", sql)
                self.assertNotIn("LIMIT 1),", sql)

    def test_wave2_sql_optimizations_keep_sargable_indexes_and_short_circuits(self):
        # Covering index on inventory_lines (lower(code), report_id) INCLUDE (unit)
        self.assertIn("GROUP BY lower(l.code)", source.INVENTORY_UNITS)
        self.assertIn("u.navkolo_id=lower(p.navkolo_id)", source.INVENTORY_UNITS)

        # Sargable posted_at ranges on order_shipments & order_returns + purchase_lines projection
        for name, sql in (("COST_EVENTS", source.COST_EVENTS), ("COST_EVENTS_PROJECTED", source.COST_EVENTS_PROJECTED)):
            with self.subTest(name):
                self.assertEqual(sql.count("%s"), 3)
                self.assertNotIn("(posted_at AT TIME ZONE 'Europe/Kyiv')::date<=", sql)
                self.assertIn("posted_at < ((%s::date + 1)::timestamp AT TIME ZONE 'Europe/Kyiv')", sql)
        self.assertIn("accounting.purchase_lines pl", source.COST_EVENTS_PROJECTED)

        # Short-circuit parent invoice NOT EXISTS when receipt has no parent reference
        for name, sql in (
            ("invoices.INDEPENDENT_RECEIPT_ROWS", invoices.INDEPENDENT_RECEIPT_ROWS),
            ("offer_statistics.SALES", offer_statistics.SALES),
        ):
            with self.subTest(name):
                self.assertIn("NOT (d.details ? 'parent_document')", sql)

        # Non-sale & inactive header filters applied across long-horizon readers
        for name, sql in (
            ("turnover.HEADER_MONTHS", turnover.HEADER_MONTHS),
            ("markets.DOCUMENTS", markets.DOCUMENTS),
            ("purchase_season._DOCS", purchase_season._DOCS),
            ("customer_recommendations._SALES", customer_recommendations._SALES),
            ("dashboard.HEADERS", dashboard.HEADERS),
            ("invoices.HEADERS", invoices.HEADERS),
        ):
            with self.subTest(name):
                self.assertIn("inventarization", sql)
                self.assertIn("'чернетка'", sql)

        # Supplier orders short-circuits kind='in' via order_refs and keeps exact param count
        self.assertEqual(supplier_orders.DOCUMENTS.count("%s"), 2)
        self.assertIn("order_refs AS MATERIALIZED", supplier_orders.DOCUMENTS)
        self.assertIn("EXISTS (SELECT 1 FROM order_refs)", supplier_orders.DOCUMENTS)
        self.assertIn("lower(d.parent_ref) IN (SELECT ref FROM order_refs)", supplier_orders.DOCUMENTS)

        # UUID indexable joins in purchase_cost and customer_recommendations.CATALOG
        for name, sql in (("PURCHASES", purchase_cost.PURCHASES), ("PURCHASES_PROJECTED", purchase_cost.PURCHASES_PROJECTED)):
            with self.subTest(name):
                self.assertIn("ON prod.id=n.prod_uuid", sql)
                self.assertIn("AND d.native_org_id=n.org_uuid AND d.native_target_store_id=n.store_uuid", sql)
                self.assertNotIn("lower(prod.id::text)", sql)
        self.assertEqual(customer_recommendations.CATALOG.count("%s"), 2)
        self.assertIn("unnest(%s::text[])", customer_recommendations.CATALOG)
        self.assertIn("lower(p.navkolo_id) = ANY(%s::text[])", customer_recommendations.CATALOG)
        self.assertNotIn("p.id::text = ANY", customer_recommendations.CATALOG)

    def test_wave3_python_sql_and_cache_optimizations(self):
        # customer_recommendations.HISTORY skips document_register lateral view and drives from recent clients
        self.assertEqual(customer_recommendations.HISTORY.count("%s"), 6)
        self.assertNotIn("accounting.document_register", customer_recommendations.HISTORY)
        self.assertIn("recent_ext AS MATERIALIZED", customer_recommendations.HISTORY)
        self.assertIn("LEFT JOIN LATERAL", customer_recommendations.CATALOG)

        # offer_statistics splits indexed personal query and cached seasonal counts
        self.assertNotIn("accounting.document_register", offer_statistics.PERSONAL_HISTORY)
        self.assertIn("partner_refs AS MATERIALIZED", offer_statistics.PERSONAL_HISTORY)
        self.assertEqual(offer_statistics.PERSONAL_HISTORY.count("%s"), 7)
        self.assertEqual(offer_statistics.SEASONAL_HISTORY.count("%s"), 4)

        # purchase_cost avoids quadratic transfer expansion and full-table inventory_lines / ext_owner scans
        for sql in (purchase_cost.PURCHASES, purchase_cost.PURCHASES_PROJECTED):
            self.assertIn("transfer_targets AS (", sql)
            self.assertIn("HAVING count(*)>0", sql)

        # winter.SALES drops JSONB item blob & soil_baskets self-join
        self.assertNotIn("soil_baskets", winter.SALES)
        self.assertIn("bool_or(", winter.SALES)

        # supplier_prices scopes partner_names to needed_partners and uses first_value ordering
        self.assertIn("needed_partners AS (", supplier_prices.RECEIPT_PRICES_PROJECTED)
        self.assertIn("first_value(pl.day)", supplier_prices.RECEIPT_PRICES_PROJECTED)

        # source.py drops unused ORDER BY on COST_EVENTS and filters posted native docs
        self.assertNotIn("ORDER BY org,store,product,day", source.COST_EVENTS)
        self.assertNotIn("ORDER BY org,store,product,day", source.COST_EVENTS_PROJECTED)
        self.assertIn("AND status='posted'", source.NATIVE)
        self.assertIn("WHEN r.entity_type='order' THEN jsonb_build_object(", source.ARCHIVE)


class CpuAndCacheEquivalenceTests(unittest.TestCase):
    def test_register_fast_paths_preserve_edge_case_semantics(self):
        # number() edge cases
        for bad in (None, "", True, False, "abc", D("NaN"), D("Infinity"), D("-Infinity"), 10**15 + 1, -(10**15 + 1), float("nan")):
            with self.subTest(bad=bad):
                self.assertIsNone(register.number(bad))
        self.assertEqual(register.number(0), D(0))
        self.assertEqual(register.number("0"), D(0))
        self.assertEqual(register.number(10**15), D(10**15))
        self.assertEqual(register.number(D("-12.50")), D("-12.50"))
        self.assertEqual(register.number(" 42.25 "), D("42.25"))

        # identifier() edge cases
        self.assertEqual(register.identifier(None), "")
        self.assertEqual(register.identifier(0), "")
        self.assertEqual(register.identifier("0"), "")
        self.assertEqual(register.identifier("00000000-0000-0000-0000-000000000000"), "")
        self.assertEqual(register.identifier({"external_id": "  EXT-1 ", "id": "fallback"}), "ext-1")
        self.assertEqual(register.identifier({"external_id": "", "id": 0}), "")

        # kind_of ignore_code matches dict copy with code=None
        row = {
            "account": "valko-dntrade",
            "entity_type": "invoice",
            "code": "10042",  # product code masquerading as doc code
            "kind": "out",
            "raw_kind": "3",
            "status": "active",
            "raw_status": "active",
        }
        self.assertIsNone(register.kind_of(row))
        self.assertEqual(register.kind_of(row, ignore_code=True), "sale")
        self.assertEqual(register.kind_of(row, ignore_code=True), register.kind_of({**row, "code": None}))

    def test_search_utils_optimized_normalization_stemming_and_fuzzy_bitmask(self):
        # Normalization edge cases: fractions, units, м² / м.п. preservation, ASCII fast-path
        self.assertEqual(search_utils.normalize_text("Труба 1½\" 25 мм 1,5 кг"), 'труба 1 1/2" 25mm 1.5kg')
        self.assertEqual(search_utils.normalize_text("Плівка 10 м² 5 м.п. 20 × 30 × 40"), "плівка 10 м2 5 м.п. 20x30x40")
        self.assertEqual(search_utils.normalize_text("  Hunter `PGV-100`  "), "hunter 'pgv-100'")

        # Stemmer O(1) length-slice equivalence against all suffix lengths
        self.assertEqual(search_utils.stem_token("клапанами"), "клапан")  # 3-char suffix
        self.assertEqual(search_utils.stem_token("клапанів"), "клапан")   # 2-char suffix
        self.assertEqual(search_utils.stem_token("клапани"), "клапан")    # 1-char suffix
        self.assertEqual(search_utils.stem_token("труб"), "труб")         # min root 3 preserved
        self.assertEqual(search_utils.stem_token("valves"), "valv")

        # Fuzzy matching (layout + typo + prefix fuzzy) still matches with bitmask pruning enabled
        pq_layout_typo = search_utils.prepare_query("rkfgy")  # QWERTY for "клапн" -> fuzzy "клапан"
        self.assertGreater(search_utils.score_record(pq_layout_typo, [("Клапан електромагнітний Hunter", 2.2)]), 0.0)
        pq_prefix_fuzzy = search_utils.prepare_query("дощувч")  # prefix fuzzy for "дощувач"
        self.assertGreater(search_utils.score_record(pq_prefix_fuzzy, [("Дощувач роторний PGP", 2.2)]), 0.0)
        # Disjoint scripts / unrelated words reject cleanly without false positives
        self.assertEqual(search_utils.score_record(pq_prefix_fuzzy, [("Hunter PGV-100", 2.2)]), 0.0)

        # Repeated scoring on shared cores via PreparedQuery._score_cache produces identical scores
        pq = search_utils.prepare_query("hunter клапан")
        s1 = search_utils.score_record(pq, [("PGV-100", 3.0, True), ("Клапан Hunter", 2.2), ("Hunter", 1.6)])
        s2 = search_utils.score_record(pq, [("PGV-101", 3.0, True), ("Клапан Hunter", 2.2), ("Hunter", 1.6)])
        self.assertEqual(s1, s2)
        self.assertGreater(s1, 0.0)

    def test_reports_bisect_and_preaggregated_index_match_unsorted_fallback(self):
        self.addCleanup(reports.clear_cache)
        reports.clear_cache()

        def fact(day, doc_id, prod, amt, org="org-1", store="store-1", cat="c1", refund=False, cost=None):
            return {
                "day": day, "doc": doc_id, "number": doc_id, "origin": "accounting",
                "product": prod, "name": f"Товар {prod}", "catalog_name": "", "sku": prod,
                "code": prod, "navkolo_id": "", "brand": "", "variant_group": "", "variant_label": "",
                "category": cat, "category_name": f"Кат {cat}", "partner": "Клієнт", "ttn": "",
                "org": org, "store": store, "unit": "шт", "qty": D(1), "amount": D(amt),
                "cost": D(cost) if cost is not None else None, "refund": refund,
            }

        # Build 2 complete years + current year for seasonal heatmap & coverage
        facts_sorted = []
        audits = []
        for yr in (2024, 2025):
            for m in range(1, 13):
                d_str = f"{yr}-{m:02d}-10"
                doc_id = f"d-{yr}-{m}"
                facts_sorted.append(fact(d_str, doc_id, "p1", 100 + m * 10, org="org-1", cost=50))
                audits.append({"doc": doc_id, "invalid": 1 if m == 1 and yr == 2025 else 0, "difference": D(0)})
        facts_sorted.append(fact("2026-03-10", "d-2026-3a", "p1", 300, org="org-1", cost=120))
        facts_sorted.append(fact("2026-03-12", "d-2026-3b", "p2", 200, org="org-2", cat="c2", cost=80))
        facts_sorted.append(fact("2026-03-15", "d-2026-3c", "p1", 50, org="org-1", refund=True, cost=20))

        base = {
            "asOf": "2026-04-14",
            "audits": audits,
            "diagnostics": {},
            "categories": {"c1": "Кат c1", "c2": "Кат c2"},
            "categoryParents": {},
            "categoryPaths": {},
            "locations": {"org-1": "Орг 1", "org-2": "Орг 2", "store-1": "Склад 1"},
            "models": [],
        }
        snap_sorted = dict(base, facts=list(facts_sorted))
        snap_unsorted = dict(base, facts=list(reversed(facts_sorted)))

        for query in (
            {"from": "2026-03-01", "to": "2026-03-31"},
            {"from": "2026-03-01", "to": "2026-03-31", "org": "org-1"},
            {"from": "2026-03-01", "to": "2026-03-31", "category": "c2"},
        ):
            with self.subTest(query=query):
                r_sorted = reports.report(snap_sorted, query)
                r_unsorted = reports.report(snap_unsorted, query)
                self.assertEqual(r_sorted, r_unsorted)
                d_sorted = reports.documents(snap_sorted, query)
                d_unsorted = reports.documents(snap_unsorted, query)
                self.assertEqual(d_sorted, d_unsorted)

    def test_purchase_book_prior_day_cache_and_same_day_timestamps(self):
        purchases = [
            dict(a="valko-dntrade", o="o1", s="s1", p="id:p1", u="2009", src_a="valko-dntrade", src_u="2009",
                 catalog_unit=None, day=date(2026, 4, 1), stamp="2026-04-01T08:00:00+00:00",
                 id="pin-1", number="ПН-1", qty=D(10), amount=D(500)),
            dict(a="valko-dntrade", o="o1", s="s1", p="id:p1", u="2009", src_a="valko-dntrade", src_u="2009",
                 catalog_unit=None, day=date(2026, 4, 10), stamp="2026-04-10T10:00:00+00:00",
                 id="pin-2", number="ПН-2", qty=D(10), amount=D(800)),
        ]
        book = purchase_cost.PurchaseBook(purchases)
        line = {"product": {"id": "p1"}, "store": "s1", "unit": "2009"}
        # Sale on Apr 10 BEFORE 10:00 -> uses prior day Apr 1 (unit cost 50)
        c1, refs1 = book.cost({"account": "valko-dntrade", "org": "o1", "day": date(2026, 4, 10), "stamp": "2026-04-10T09:00:00+00:00"}, line, D(2))
        self.assertEqual((c1, refs1), (D(100), (("pin-1", "ПН-1", "2026-04-01"),)))
        # Sale on Apr 10 AFTER 10:00 -> uses same-day Apr 10 (unit cost 80)
        c2, refs2 = book.cost({"account": "valko-dntrade", "org": "o1", "day": date(2026, 4, 10), "stamp": "2026-04-10T12:00:00+00:00"}, line, D(2))
        self.assertEqual((c2, refs2), (D(160), (("pin-2", "ПН-2", "2026-04-10"),)))
        # Subsequent sale on Apr 12 -> uses cached prior day Apr 10 (unit cost 80)
        c3, refs3 = book.cost({"account": "valko-dntrade", "org": "o1", "day": date(2026, 4, 12), "stamp": "2026-04-12T12:00:00+00:00"}, line, D(3))
        self.assertEqual((c3, refs3), (D(240), (("pin-2", "ПН-2", "2026-04-10"),)))

    def test_stock_turnover_derived_caches_reject_stale_list_and_reused_id(self):
        self.addCleanup(stock_turnover.clear_cache)
        stock_turnover.clear_cache()

        def make_row(pid, cat_id, cat_name, sup_id, sup_name, available):
            return {
                "id": pid,
                "name": f"Товар {pid}",
                "sku": pid,
                "external": "",
                "catalogName": "",
                "brand": "",
                "variantGroup": "",
                "variantLabel": "",
                "category": cat_id,
                "categoryName": cat_name,
                "categoryPath": f"Корінь / {cat_name}",
                "categoryAncestors": ["root", cat_id],
                "onHand": D(available),
                "reserved": D(0),
                "available": D(available),
                "net": D(100),
                "soldQty": D(2),
                "share": D("0.1"),
                "supply": {"confirmed": D(0), "inTransit": D(0), "within": D(0), "orders": []},
                "season": None,
                "lastPurchase": {"supplierId": sup_id, "supplier": sup_name, "day": str(YESTERDAY), "amount": D(50)},
                "purchaseStatus": "buy",
                "priorityProfit": D(20),
                "buyQuantity": D(1),
                "unit": "шт",
            }

        sales_stub = {
            "start": str(YESTERDAY - timedelta(days=29)),
            "through": str(YESTERDAY),
            "asOf": str(TODAY),
            "days": 30,
            "current": {"net": D(1000)},
            "incompleteProducts": 0,
            "products": [],
        }

        def stub_result(rows):
            return {
                "start": sales_stub["start"],
                "through": sales_stub["through"],
                "asOf": str(TODAY),
                "seasonal": False,
                "periodNet": D(1000),
                "incompleteSales": 0,
                "supplierBudget": {"subtotal": D(0), "suppliers": []},
                "rows": rows,
            }

        # First snapshot: supplier A, category cat-a, available=1
        rows_v1 = [make_row("p1", "cat-a", "Категорія A", "sup-a", "Постачальник A", 1)]
        res_v1 = stub_result(rows_v1)
        with patch("analytics.stock_turnover.dashboard", return_value=sales_stub), \
             patch.dict("analytics.stock_turnover._cache", {(30, 14): (sales_stub, float("inf"), res_v1)}, clear=True), \
             patch.dict("analytics.stock_turnover._catalog_cache", {(30, 14): rows_v1}, clear=True):
            page1 = stock_turnover.supplier_stock_page(TODAY, 30, 1, category="cat-a")
            self.assertEqual([s["id"] for s in page1["suppliers"]], ["sup-a"])
            self.assertEqual(page1["products"][0]["available"], D(1))

        # Simulate ABA id() collision: pre-populate derived caches with stale v1 value under rows_v2's id
        rows_v2 = [make_row("p1", "cat-b", "Категорія B", "sup-b", "Постачальник B", 9)]
        res_v2 = stub_result(rows_v2)
        stale_marker = [make_row("p1", "cat-a", "Категорія A", "sup-a", "Постачальник A", 1)]
        with stock_turnover._lock:
            stock_turnover._supplier_group_cache[id(rows_v2)] = (
                stale_marker,
                len(rows_v2),
                ({"sup-a": stale_marker}, {"sup-a": "Постачальник A"}),
            )
            stock_turnover._cat_tree_cache[id(rows_v2)] = (
                stale_marker,
                len(rows_v2),
                ({"cat-a": "Категорія A"}, {"cat-a": {"cat-a"}}, {"cat-a": "Категорія A"}),
            )

        with patch("analytics.stock_turnover.dashboard", return_value=sales_stub), \
             patch.dict("analytics.stock_turnover._cache", {(30, 14): (sales_stub, float("inf"), res_v2)}, clear=True), \
             patch.dict("analytics.stock_turnover._catalog_cache", {(30, 14): rows_v2}, clear=True):
            page2 = stock_turnover.supplier_stock_page(TODAY, 30, 1, category="cat-b")
            self.assertEqual([s["id"] for s in page2["suppliers"]], ["sup-b"])
            self.assertEqual(page2["products"][0]["available"], D(9))

        # Empty category list caches None cleanly without crashing or rebuilding
        no_cat_rows = [{"id": "x", "category": None, "categoryAncestors": []}]
        with patch("analytics.stock_turnover.build_category_tree") as build_mock:
            self.assertIsNone(stock_turnover._row_category_tree(no_cat_rows))
            self.assertIsNone(stock_turnover._row_category_tree(no_cat_rows))
            build_mock.assert_not_called()


if __name__ == "__main__":
    unittest.main()
