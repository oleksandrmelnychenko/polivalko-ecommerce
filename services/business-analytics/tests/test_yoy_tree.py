"""Comprehensive unit tests for hierarchical Year-over-Year (YoY) analytics."""

from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal as D
import time
import unittest
from unittest.mock import patch

from analytics import server, yoy_tree


def _fact(
    day,
    product,
    name,
    category,
    amount,
    qty="1",
    *,
    unit="шт",
    sku="",
    brand="",
    org="org1",
    store="store1",
    origin="accounting",
    cost=None,
    refund=False,
    doc="d1",
):
    return {
        "day": day,
        "doc": doc,
        "number": doc,
        "origin": origin,
        "product": product,
        "name": name,
        "catalog_name": name,
        "sku": sku,
        "code": "",
        "navkolo_id": "",
        "brand": brand,
        "variant_group": "",
        "variant_label": "",
        "category": category,
        "category_name": category,
        "partner": "",
        "ttn": "",
        "org": org,
        "store": store,
        "unit": unit,
        "qty": D(str(qty)),
        "amount": D(str(amount)),
        "cost": D(str(cost)) if cost is not None else None,
        "refund": refund,
    }


def _make_snapshot(as_of="2026-04-15"):
    p_rot = "11111111-1111-1111-1111-111111111111"
    p_pipe = "22222222-2222-2222-2222-222222222222"
    p_dir = "33333333-3333-3333-3333-333333333333"
    p_new = "44444444-4444-4444-4444-444444444444"
    p_lost = "55555555-5555-5555-5555-555555555555"
    p_legacy = "valko-dntrade/product/old-99"

    return {
        "asOf": as_of,
        "updated": "2026-04-16T02:00:00+03:00",
        "categories": {
            "c_irr": "Автополив",
            "c_spr": "Дощувачі",
            "c_rot": "Роторні",
            "c_drip": "Крапельний полив",
            "c_fert": "Добрива",
            "unknown": "Без категорії",
        },
        "categoryParents": {
            "c_irr": None,
            "c_spr": "c_irr",
            "c_rot": "c_spr",
            "c_drip": "c_irr",
            "c_fert": None,
            "unknown": None,
        },
        "locations": {
            "org1": "ФОП Валко",
            "org2": "ТОВ Полі",
            "store1": "Головний Буча",
            "store2": "Склад Ірпінь",
        },
        "stocks": [
            {"org": "org1", "store": "store1", "product": p_rot, "quantity": D("15"), "reserved": D("3")},
            {"org": "org1", "store": "store2", "product": p_rot, "quantity": D("5"), "reserved": D("0")},
            {"org": "org1", "store": "store1", "product": p_lost, "quantity": D("0"), "reserved": D("0")},
        ],
        "facts": [
            # 2024 YTD (before 04-15) & post-YTD (after 04-15)
            _fact("2024-02-29", p_rot, "Hunter PGP-ADJ", "c_rot", "1000", "10", sku="H-100", brand="Hunter", cost="600", doc="d24-1"),
            _fact("2024-04-10", p_pipe, "Труба крапельна 16мм", "c_drip", "500", "50", unit="м", sku="DR-16", brand="Irritec", cost="300", doc="d24-2"),
            _fact("2024-06-20", p_rot, "Hunter PGP-ADJ", "c_rot", "2000", "20", sku="H-100", brand="Hunter", cost="1200", doc="d24-3"),
            # 2025 YTD & post-YTD
            _fact("2025-03-10", p_rot, "Hunter PGP-ADJ", "c_rot", "1500", "15", sku="H-100", brand="Hunter", cost="900", doc="d25-1"),
            _fact("2025-03-15", p_rot, "Hunter PGP-ADJ", "c_rot", "300", "3", sku="H-100", brand="Hunter", cost="180", refund=True, doc="d25-r1"),
            _fact("2025-04-05", p_pipe, "Труба крапельна 16мм", "c_drip", "800", "80", unit="м", sku="DR-16", brand="Irritec", cost="480", doc="d25-2"),
            _fact("2025-04-02", p_dir, "Конектор прямий", "c_irr", "200", "4", sku="CN-1", doc="d25-3"),
            _fact("2025-02-12", p_lost, "Добриво старе", "c_fert", "900", "9", sku="FR-OLD", brand="Agrecol", cost="500", doc="d25-4"),
            _fact("2025-07-01", p_lost, "Добриво старе", "c_fert", "1100", "11", sku="FR-OLD", brand="Agrecol", cost="600", doc="d25-5"),
            _fact("2025-03-20", p_legacy, "Архівна позиція", "unknown", "100", "1", sku="OLD-99", org="org2", store="store2", origin="web", doc="d25-6"),
            # 2026 YTD (up to 04-15)
            _fact("2026-03-05", p_rot, "Hunter PGP-ADJ", "c_rot", "2400", "24", sku="H-100", brand="Hunter", cost="1400", origin="web", doc="d26-1"),
            _fact("2026-04-15", p_pipe, "Труба крапельна 16мм", "c_drip", "600", "60", unit="м", sku="DR-16", brand="Irritec", cost="360", doc="d26-2"),
            _fact("2026-04-01", p_new, "Agrecol для газону 5 кг", "c_fert", "450", "3", sku="AG-5", brand="Agrecol", cost="250", doc="d26-3"),
        ],
        "audits": [],
        "models": [],
    }


class YoyTreeTests(unittest.TestCase):
    def setUp(self):
        yoy_tree.clear_cache()
        self.addCleanup(yoy_tree.clear_cache)

    def test_multilevel_rollup_and_exact_grand_total_reconciliation(self):
        snap = _make_snapshot()
        res = yoy_tree.yoy_tree(snap, {"window": "ytd"})

        self.assertEqual(res["years"], ["2024", "2025", "2026"])
        self.assertEqual(res["baseYear"], "2025")
        self.assertEqual(res["compareYear"], "2026")
        # YTD is fair same-day comparison -> partialYear must be None!
        self.assertIsNone(res["partialYear"])
        self.assertIsNone(res["unstartedYear"])

        # Sum of root nodes must equal summary grandTotal for every year (zero double counting!)
        for yr in res["years"]:
            root_net = sum((n["byYear"].get(yr, {}).get("net", D(0)) for n in res["nodes"]), D(0))
            self.assertEqual(root_net, res["summary"]["byYear"][yr]["net"], f"mismatch in year {yr}")

        self.assertEqual(res["summary"]["byYear"]["2026"]["net"], D("3450"))
        self.assertEqual(res["summary"]["byYear"]["2025"]["net"], D("3200"))
        self.assertEqual(res["summary"]["byYear"]["2024"]["net"], D("1500"))

        # Unknown category pinned last
        self.assertEqual(res["nodes"][-1]["id"], "unknown")

        # Multi-level Автополив -> Дощувачі -> Роторні AND direct product subtotal in Автополив
        irr = next(n for n in res["nodes"] if n["id"] == "c_irr")
        self.assertEqual(irr["directSkuCount"], 1)
        self.assertEqual(irr["skuCount"], 3)
        self.assertIn("directByYear", irr)
        self.assertEqual(irr["directByYear"]["2025"]["net"], D("200"))
        self.assertTrue(irr["mixedUnits"])
        self.assertIsNone(irr["byYear"]["2026"]["qty"])

        # Homogeneous subgroup Дощувачі -> Роторні has exact qty, avgPrice (quantized), margin & price/volume delta
        spr = next(c for c in irr["children"] if c["id"] == "c_spr")
        self.assertFalse(spr["mixedUnits"])
        self.assertEqual(spr["unit"], "шт")
        self.assertEqual(spr["byYear"]["2025"]["qty"], D("12"))
        self.assertEqual(spr["byYear"]["2026"]["qty"], D("24"))
        self.assertEqual(spr["byYear"]["2025"]["avgPrice"], D("100.00"))
        self.assertEqual(spr["byYear"]["2026"]["avgPrice"], D("100.00"))
        self.assertEqual(spr["delta"]["avgPricePct"], 0.0)
        self.assertEqual(spr["delta"]["qtyPct"], 1.0)
        self.assertIsNotNone(spr["byYear"]["2026"]["margin"])

        # Per-pair SKU stats populated for client-side year switching
        self.assertIn("2025|2026", res["summary"]["skuPairStats"])
        self.assertIn("2024|2025", res["summary"]["skuPairStats"])
        self.assertEqual(res["summary"]["stockoutFallingCount"], 1)  # p_lost has stock=0 and lost in 2026

    def test_full_year_quarter_and_month_range_windows_and_future_quarter_default(self):
        snap = _make_snapshot(as_of="2026-04-15")

        full = yoy_tree.yoy_tree(snap, {"window": "full"})
        self.assertEqual(full["partialYear"], "2026")
        self.assertEqual(full["summary"]["byYear"]["2024"]["net"], D("3500"))
        self.assertEqual(full["summary"]["byYear"]["2025"]["net"], D("4300"))

        # Finished Q1 on Apr 15 -> NOT partial!
        q1 = yoy_tree.yoy_tree(snap, {"window": "quarter", "quarter": "1"})
        self.assertIsNone(q1["partialYear"])
        self.assertEqual(q1["compareYear"], "2026")

        # In-progress Q2 on Apr 15 -> partialYear = 2026
        q2 = yoy_tree.yoy_tree(snap, {"window": "quarter", "quarter": "2"})
        self.assertEqual(q2["partialYear"], "2026")
        self.assertEqual(q2["summary"]["byYear"]["2024"]["net"], D("2500"))
        self.assertEqual(q2["summary"]["byYear"]["2025"]["net"], D("1000"))
        self.assertEqual(q2["summary"]["byYear"]["2026"]["net"], D("1050"))

        # Future Q3 on Apr 15 -> defaults compareYear to 2025 (not unstarted 2026!)
        q3 = yoy_tree.yoy_tree(snap, {"window": "quarter", "quarter": "3"})
        self.assertEqual(q3["compareYear"], "2025")
        self.assertEqual(q3["baseYear"], "2024")
        self.assertIsNone(q3["partialYear"])
        self.assertEqual(q3["unstartedYear"], "2026")

        mar_only = yoy_tree.yoy_tree(snap, {"window": "months", "fromMonth": "3", "toMonth": "3"})
        self.assertIsNone(mar_only["partialYear"])
        self.assertEqual(mar_only["summary"]["byYear"]["2025"]["net"], D("1300"))
        self.assertEqual(mar_only["summary"]["byYear"]["2026"]["net"], D("2400"))

    def test_feb_29_leap_year_included_when_as_of_is_feb_28(self):
        snap = _make_snapshot(as_of="2026-02-28")
        res = yoy_tree.yoy_tree(snap, {"window": "ytd"})
        self.assertEqual(res["summary"]["byYear"]["2024"]["net"], D("1000"))

    def test_missing_cogs_blank_unit_normalization_and_profit_turnaround(self):
        snap = {
            "asOf": "2026-04-15",
            "updated": "2026-04-16T02:00:00+03:00",
            "categories": {"c1": "Група 1", "c2": "Група 2", "c3": "Група 3"},
            "categoryParents": {"c1": None, "c2": None, "c3": None},
            "locations": {"org1": "ФОП", "store1": "Склад"},
            "stocks": [
                {"org": "org1", "store": "store1", "product": "p_multi", "quantity": D("50"), "reserved": D("0")},
            ],
            "facts": [
                # Missing COGS in 2025, known COGS in 2026 -> profitAbs MUST be None (not +300 / not 'new'!)
                _fact("2025-02-01", "p_nocogs", "Без собівартості", "c1", "1000", "10", unit="2009", cost=None, doc="a1"),
                _fact("2026-02-01", "p_nocogs", "Без собівартості", "c1", "1200", "12", unit="шт.", cost="800", doc="a2"),
                # Blank unit mixed with "шт" in c2 -> mixedUnits MUST be True!
                _fact("2025-02-01", "p_blank", "Без одиниці", "c2", "500", "500", unit="", cost="300", doc="b1"),
                _fact("2026-02-01", "p_sht", "З одиницею", "c2", "100", "10", unit="шт", cost="50", doc="b2"),
                # Profit turnaround from negative (-200) to positive (+300) -> status MUST be 'growing', NOT 'new'!
                _fact("2025-02-01", "p_turn", "Розворот прибутку", "c3", "1000", "10", unit="шт", cost="1200", doc="c1"),
                _fact("2026-02-01", "p_turn", "Розворот прибутку", "c3", "1000", "10", unit="шт", cost="700", doc="c2"),
                # Multi-unit SKU -> stock must be None (no double counting!)
                _fact("2026-02-01", "p_multi", "Мультиодиниця", "c3", "100", "1", unit="шт", cost="50", doc="m1"),
                _fact("2026-02-02", "p_multi", "Мультиодиниця", "c3", "200", "2", unit="м", cost="100", doc="m2"),
            ],
            "audits": [],
            "models": [],
        }

        res = yoy_tree.yoy_tree(snap, {"window": "ytd", "metric": "profit"})
        by_id = {n["id"]: n for n in res["nodes"]}

        # c1: unit code "2009" and "шт." both normalized to "шт", single unit!
        self.assertFalse(by_id["c1"]["mixedUnits"])
        self.assertEqual(by_id["c1"]["unit"], "шт")
        # Unknown 2025 COGS -> profitAbs is None, status is 'flat' (NOT 'new'!)
        self.assertIsNone(by_id["c1"]["delta"]["profitAbs"])
        self.assertIsNone(by_id["c1"]["delta"]["profitPct"])
        self.assertEqual(by_id["c1"]["delta"]["status"], "flat")

        # c2: blank unit + "шт" -> mixedUnits=True, qty=None!
        self.assertTrue(by_id["c2"]["mixedUnits"])
        self.assertIsNone(by_id["c2"]["byYear"]["2026"]["qty"])

        # c3 products: p_turn is 'growing' (not 'new'), p_multi has stock=None & skuCount deduplicated (2 unique SKUs!)
        self.assertEqual(by_id["c3"]["skuCount"], 2)
        prods_c3 = yoy_tree.yoy_products(snap, {"category": "c3", "window": "ytd", "metric": "profit"})
        p_turn = next(r for r in prods_c3["rows"] if r["id"] == "p_turn")
        self.assertEqual(p_turn["delta"]["status"], "growing")
        self.assertEqual(p_turn["delta"]["profitAbs"], D("500"))
        p_multis = [r for r in prods_c3["rows"] if r["id"] == "p_multi"]
        self.assertEqual(len(p_multis), 2)
        self.assertTrue(all(r["stock"] is None for r in p_multis))

    def test_brand_origin_stockout_filters_and_search_consistency(self):
        snap = _make_snapshot()

        # Brand filter
        hunter = yoy_tree.yoy_tree(snap, {"window": "ytd", "brand": "Hunter"})
        self.assertEqual(hunter["summary"]["byYear"]["2026"]["net"], D("2400"))
        self.assertEqual(len(hunter["nodes"]), 1)

        # Origin filter (web only: 2025 legacy=100, 2026 p_rot=2400)
        web = yoy_tree.yoy_tree(snap, {"window": "ytd", "origin": "web"})
        self.assertEqual(web["summary"]["byYear"]["2025"]["net"], D("100"))
        self.assertEqual(web["summary"]["byYear"]["2026"]["net"], D("2400"))

        # Stockout filter (only p_lost: stock=0 and lost in 2026!)
        so = yoy_tree.yoy_tree(snap, {"window": "ytd", "stockout": "1"})
        self.assertEqual(len(so["nodes"]), 1)
        self.assertEqual(so["nodes"][0]["id"], "c_fert")
        self.assertEqual(so["nodes"][0]["skuCount"], 1)

        # yoy_products search matching category name returns all products in category (consistent with yoy_tree)
        prods = yoy_tree.yoy_products(snap, {"category": "c_fert", "window": "ytd", "search": "Добрива"})
        self.assertEqual(prods["total"], 2)

        # Direct products of c_fert + stock checks
        fert_prods = yoy_tree.yoy_products(snap, {"category": "c_fert", "window": "ytd"})
        by_sku = {r["sku"]: r for r in fert_prods["rows"]}
        self.assertEqual(by_sku["AG-5"]["delta"]["status"], "new")
        self.assertEqual(by_sku["FR-OLD"]["delta"]["status"], "lost")
        self.assertEqual(by_sku["FR-OLD"]["stock"], D("0"))

        rot_all = yoy_tree.yoy_products(snap, {"category": "c_rot", "window": "ytd"})
        self.assertEqual(rot_all["rows"][0]["stock"], D("17"))
        rot_s1 = yoy_tree.yoy_products(snap, {"category": "c_rot", "window": "ytd", "store": "store1"})
        self.assertEqual(rot_s1["rows"][0]["stock"], D("12"))

    def test_snapshot_models_copy_preserves_cube_cache_signature(self):
        snap = _make_snapshot()
        cube1 = yoy_tree._yoy_cube(snap)
        snap_with_models = dict(snap, models=[{"kind": "sku"}], modelsReady=True)
        cube2 = yoy_tree._yoy_cube(snap_with_models)
        self.assertIs(cube1, cube2)

    def test_product_months_category_months_and_server_dispatch_security(self):
        snap = _make_snapshot()
        p_rot = "11111111-1111-1111-1111-111111111111"

        months_res = yoy_tree.yoy_product_months(snap, {"product": p_rot, "unit": "2009"})  # normalized to шт!
        self.assertEqual(len(months_res["months"]), 12)
        self.assertEqual(months_res["months"][1]["byYear"]["2024"]["net"], D("1000"))
        self.assertEqual(months_res["months"][2]["byYear"]["2025"]["net"], D("1200"))
        self.assertEqual(months_res["months"][2]["byYear"]["2026"]["net"], D("2400"))
        self.assertEqual(months_res["totalsByYear"]["2024"]["net"], D("3000"))

        # Category monthly breakdown (subtree of c_irr includes c_rot + c_drip + direct c_irr)
        cat_months = yoy_tree.yoy_category_months(snap, {"category": "c_irr", "scope": "subtree"})
        self.assertEqual(len(cat_months["months"]), 12)
        self.assertTrue(cat_months["category"]["mixedUnits"])
        self.assertEqual(cat_months["totalsByYear"]["2026"]["net"], D("3000"))  # 2400 + 600
        self.assertEqual(cat_months["totalsByYear"]["2025"]["net"], D("2200"))  # 1200 + 800 + 200

        # Missing product / category raise YoyNotFoundError -> HTTP 404
        with self.assertRaises(yoy_tree.YoyNotFoundError):
            yoy_tree.yoy_product_months(snap, {"product": "nonexistent"})
        with self.assertRaises(yoy_tree.YoyNotFoundError):
            yoy_tree.yoy_category_months(snap, {"category": "nonexistent"})

        with patch.object(server.service, "current", return_value=snap) as current_mock:
            st_ok, body_ok = server.dispatch({"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy", "QUERY_STRING": "window=ytd"})
            self.assertEqual(st_ok, 200)
            self.assertEqual(body_ok["summary"]["byYear"]["2026"]["net"], D("3450"))

            st_cm, body_cm = server.dispatch(
                {"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy-category-months", "QUERY_STRING": "category=c_irr"}
            )
            self.assertEqual(st_cm, 200)
            self.assertEqual(body_cm["totalsByYear"]["2026"]["net"], D("3000"))

            # GET /yoy?refresh=1 MUST be rejected BEFORE calling service.current!
            current_mock.reset_mock()
            with self.assertRaises(ValueError):
                server.dispatch({"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy", "QUERY_STRING": "window=ytd&refresh=1"})
            current_mock.assert_not_called()

            # Invalid quarter / months MUST be rejected BEFORE calling service.current!
            with self.assertRaises(ValueError):
                server.dispatch({"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy", "QUERY_STRING": "window=quarter&quarter=9"})
            current_mock.assert_not_called()

            # app() returns 404 for unknown product / category
            captured = {}

            def start_resp(status, headers):
                captured["status"] = status

            server.app(
                {"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy-product-months", "QUERY_STRING": "product=missing"},
                start_resp,
            )
            self.assertTrue(captured["status"].startswith("404 "))

            server.app(
                {"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy-category-months", "QUERY_STRING": "category=missing"},
                start_resp,
            )
            self.assertTrue(captured["status"].startswith("404 "))

    def test_single_flight_cube_build_empty_snapshot_filtered_sku_count_and_metric_stockout(self):
        # 1. Single-flight lock: 4 concurrent threads build the cold cube strictly ONCE!
        snap = _make_snapshot()
        orig_build = yoy_tree._build_cube_uncached
        calls = 0

        def slow_build(s, sig):
            nonlocal calls
            calls += 1
            time.sleep(0.05)
            return orig_build(s, sig)

        with patch.object(yoy_tree, "_build_cube_uncached", side_effect=slow_build):
            with ThreadPoolExecutor(max_workers=4) as pool:
                cubes = list(pool.map(lambda _: yoy_tree._yoy_cube(snap), range(4)))
        self.assertEqual(calls, 1)
        self.assertTrue(all(c is cubes[0] for c in cubes))

        # 2. Filtered yoy_category_months reflects actual active skuCount under origin filter
        cm_web = yoy_tree.yoy_category_months(snap, {"category": "c_irr", "origin": "web"})
        self.assertEqual(cm_web["category"]["skuCount"], 1)  # Only p_rot had web sales in c_irr!

        # 3. Metric-aligned stockout=1: net grows (+100 via price hike) while qty falls (-2), stock=0
        snap_mix = {
            "asOf": "2026-04-15",
            "updated": "2026-04-16T02:00:00",
            "categories": {"c1": "Тест"},
            "categoryParents": {"c1": None},
            "locations": {"org1": "ФОП", "store1": "Склад"},
            "stocks": [{"org": "org1", "store": "store1", "product": "p1", "quantity": D("0"), "reserved": D("0")}],
            "facts": [
                _fact("2025-03-01", "p1", "Позиція", "c1", "1000", "10", cost="500", doc="x1"),
                _fact("2026-03-01", "p1", "Позиція", "c1", "1100", "8", cost="500", doc="x2"),
            ],
        }
        tree_net = yoy_tree.yoy_tree(snap_mix, {"window": "ytd", "metric": "net", "stockout": "1"})
        prods_net = yoy_tree.yoy_products(snap_mix, {"category": "c1", "window": "ytd", "metric": "net", "stockout": "1"})
        self.assertEqual(len(tree_net["nodes"]), 0)
        self.assertEqual(prods_net["total"], 0)

        tree_qty = yoy_tree.yoy_tree(snap_mix, {"window": "ytd", "metric": "qty", "stockout": "1"})
        prods_qty = yoy_tree.yoy_products(snap_mix, {"category": "c1", "window": "ytd", "metric": "qty", "stockout": "1"})
        self.assertEqual(len(tree_qty["nodes"]), 1)
        self.assertEqual(prods_qty["total"], 1)

        # 4. Empty snapshot (facts=[], no asOf) degrades gracefully without crash
        empty = yoy_tree.yoy_tree({"facts": [], "categories": {}, "locations": {}}, {"window": "ytd"})
        self.assertEqual(empty["years"], [])
        self.assertEqual(empty["nodes"], [])
        self.assertIsNone(empty["compareYear"])

    def test_brand_grouping_and_price_up_qty_down_filter(self):
        snap = _make_snapshot()
        # Brand grouping: Hunter, Irritec, Agrecol, Без бренду (pinned last!)
        by_brand = yoy_tree.yoy_tree(snap, {"window": "ytd", "groupBy": "brand"})
        self.assertEqual(by_brand["groupBy"], "brand")
        self.assertEqual(by_brand["nodes"][-1]["id"], "brand:__none__")
        self.assertEqual(by_brand["nodes"][-1]["name"], "Без бренду")

        # Sum of brand roots equals grand total for every year!
        for yr in by_brand["years"]:
            root_net = sum((n["byYear"].get(yr, {}).get("net", D(0)) for n in by_brand["nodes"]), D(0))
            self.assertEqual(root_net, by_brand["summary"]["byYear"][yr]["net"])

        hunter_node = next(n for n in by_brand["nodes"] if n["id"] == "brand:hunter")
        self.assertEqual(hunter_node["name"], "Hunter")
        self.assertEqual(len(hunter_node["children"]), 1)
        self.assertEqual(hunter_node["children"][0]["id"], "brand:hunter::cat:c_rot")

        # yoy_products & yoy_category_months work seamlessly on brand nodes!
        b_prods = yoy_tree.yoy_products(snap, {"category": "brand:hunter::cat:c_rot", "window": "ytd"})
        self.assertEqual(b_prods["total"], 1)
        self.assertEqual(b_prods["rows"][0]["sku"], "H-100")

        b_months = yoy_tree.yoy_category_months(snap, {"category": "brand:hunter"})
        self.assertEqual(b_months["category"]["name"], "Hunter")
        self.assertEqual(b_months["totalsByYear"]["2026"]["net"], D("2400"))

        with self.assertRaises(yoy_tree.YoyNotFoundError):
            yoy_tree.yoy_category_months(snap, {"category": "brand:nonexistent"})

        # priceUpQtyDown=1: price rose >1% while net qty dropped
        snap_puqd = {
            "asOf": "2026-04-15",
            "updated": "2026-04-16T02:00:00",
            "categories": {"c1": "Тест"},
            "categoryParents": {"c1": None},
            "locations": {"org1": "ФОП", "store1": "Склад"},
            "stocks": [],
            "facts": [
                # p_infl: price 100 -> 130 (+30%), qty 10 -> 8 (-20%) -> MATCHES!
                _fact("2025-03-01", "p_infl", "Інфляційна", "c1", "1000", "10", cost="600", doc="i1"),
                _fact("2026-03-01", "p_infl", "Інфляційна", "c1", "1040", "8", cost="500", doc="i2"),
                # p_real: price 100 -> 105 (+5%), qty 10 -> 15 (+50%) -> does NOT match
                _fact("2025-03-01", "p_real", "Реальний ріст", "c1", "1000", "10", cost="600", doc="r1"),
                _fact("2026-03-01", "p_real", "Реальний ріст", "c1", "1575", "15", cost="900", doc="r2"),
            ],
        }
        full_t = yoy_tree.yoy_tree(snap_puqd, {"window": "ytd"})
        self.assertEqual(full_t["summary"]["priceUpQtyDownCount"], 1)

        filtered_t = yoy_tree.yoy_tree(snap_puqd, {"window": "ytd", "priceUpQtyDown": "1"})
        self.assertEqual(filtered_t["summary"]["byYear"]["2026"]["net"], D("1040"))
        filtered_p = yoy_tree.yoy_products(snap_puqd, {"category": "c1", "window": "ytd", "priceUpQtyDown": "1"})
        self.assertEqual(filtered_p["total"], 1)
        self.assertEqual(filtered_p["rows"][0]["id"], "p_infl")


if __name__ == "__main__":
    unittest.main()
