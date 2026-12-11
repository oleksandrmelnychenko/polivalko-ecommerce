"""Comprehensive unit tests for hierarchical Year-over-Year (YoY) analytics."""

from decimal import Decimal as D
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
    cost=None,
    refund=False,
    doc="d1",
):
    return {
        "day": day,
        "doc": doc,
        "number": doc,
        "origin": "accounting",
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
            _fact("2025-03-20", p_legacy, "Архівна позиція", "unknown", "100", "1", sku="OLD-99", org="org2", store="store2", doc="d25-6"),
            # 2026 YTD (up to 04-15)
            _fact("2026-03-05", p_rot, "Hunter PGP-ADJ", "c_rot", "2400", "24", sku="H-100", brand="Hunter", cost="1400", doc="d26-1"),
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
        self.assertEqual(res["partialYear"], "2026")

        # Sum of root nodes must equal summary grandTotal for every year (zero double counting!)
        for yr in res["years"]:
            root_net = sum((n["byYear"].get(yr, {}).get("net", D(0)) for n in res["nodes"]), D(0))
            self.assertEqual(root_net, res["summary"]["byYear"][yr]["net"], f"mismatch in year {yr}")

        # Verify 2026 YTD exact numbers: 2400 (rot) + 600 (drip) + 450 (fert) = 3450
        self.assertEqual(res["summary"]["byYear"]["2026"]["net"], D("3450"))
        # Verify 2025 YTD exact numbers: (1500-300) + 800 + 200 + 900 + 100 = 3200 (July 1100 excluded!)
        self.assertEqual(res["summary"]["byYear"]["2025"]["net"], D("3200"))
        # Verify 2024 YTD exact numbers: 1000 + 500 = 1500 (June 2000 excluded!)
        self.assertEqual(res["summary"]["byYear"]["2024"]["net"], D("1500"))

        # Unknown category pinned last
        self.assertEqual(res["nodes"][-1]["id"], "unknown")

        # Check multi-level Автополив -> Дощувачі -> Роторні AND direct product in Автополив
        irr = next(n for n in res["nodes"] if n["id"] == "c_irr")
        self.assertEqual(irr["directSkuCount"], 1)  # p_dir directly in c_irr
        self.assertEqual(irr["skuCount"], 3)  # p_rot + p_pipe + p_dir
        # Mixed units guard (шт + м -> mixedUnits=True, qty=None)
        self.assertTrue(irr["mixedUnits"])
        self.assertIsNone(irr["byYear"]["2026"]["qty"])

        # Homogeneous subgroup Дощувачі -> Роторні has exact qty in шт
        spr = next(c for c in irr["children"] if c["id"] == "c_spr")
        self.assertFalse(spr["mixedUnits"])
        self.assertEqual(spr["unit"], "шт")
        self.assertEqual(spr["byYear"]["2025"]["qty"], D("12"))  # 15 sold - 3 returned
        self.assertEqual(spr["byYear"]["2026"]["qty"], D("24"))

    def test_full_year_quarter_and_month_range_windows(self):
        snap = _make_snapshot()

        full = yoy_tree.yoy_tree(snap, {"window": "full"})
        # 2024 full includes June 2000 -> 1500 + 2000 = 3500
        self.assertEqual(full["summary"]["byYear"]["2024"]["net"], D("3500"))
        # 2025 full includes July 1100 -> 3200 + 1100 = 4300
        self.assertEqual(full["summary"]["byYear"]["2025"]["net"], D("4300"))

        q2 = yoy_tree.yoy_tree(snap, {"window": "quarter", "quarter": "2"})
        # Q2 = Apr-Jun: 2024 has Apr 500 + Jun 2000 = 2500; 2025 has Apr 800 + Apr 200 = 1000; 2026 has Apr 600 + Apr 450 = 1050
        self.assertEqual(q2["summary"]["byYear"]["2024"]["net"], D("2500"))
        self.assertEqual(q2["summary"]["byYear"]["2025"]["net"], D("1000"))
        self.assertEqual(q2["summary"]["byYear"]["2026"]["net"], D("1050"))

        mar_only = yoy_tree.yoy_tree(snap, {"window": "months", "fromMonth": "3", "toMonth": "3"})
        # March: 2025 has 1500-300+100=1300; 2026 has 2400
        self.assertEqual(mar_only["summary"]["byYear"]["2025"]["net"], D("1300"))
        self.assertEqual(mar_only["summary"]["byYear"]["2026"]["net"], D("2400"))

    def test_feb_29_leap_year_included_when_as_of_is_feb_28(self):
        snap = _make_snapshot(as_of="2026-02-28")
        res = yoy_tree.yoy_tree(snap, {"window": "ytd"})
        # 2024-02-29 must be included in YTD when 2026 ends on Feb 28!
        self.assertEqual(res["summary"]["byYear"]["2024"]["net"], D("1000"))

    def test_on_demand_products_stock_statuses_and_search(self):
        snap = _make_snapshot()

        # Direct products of c_fert: p_new (new!) and p_lost (lost, stock=0!)
        fert_prods = yoy_tree.yoy_products(snap, {"category": "c_fert", "window": "ytd"})
        self.assertEqual(fert_prods["total"], 2)
        by_sku = {r["sku"]: r for r in fert_prods["rows"]}
        self.assertEqual(by_sku["AG-5"]["delta"]["status"], "new")
        self.assertIsNone(by_sku["AG-5"]["delta"]["netPct"])
        self.assertEqual(by_sku["FR-OLD"]["delta"]["status"], "lost")
        self.assertEqual(by_sku["FR-OLD"]["delta"]["netPct"], -1.0)
        self.assertEqual(by_sku["FR-OLD"]["stock"], D("0"))

        # Stock aggregation across stores vs store-scoped
        rot_all = yoy_tree.yoy_products(snap, {"category": "c_rot", "window": "ytd"})
        self.assertEqual(rot_all["rows"][0]["stock"], D("17"))  # (15-3) + 5
        self.assertEqual(rot_all["rows"][0]["catalogId"], "11111111-1111-1111-1111-111111111111")

        rot_s1 = yoy_tree.yoy_products(snap, {"category": "c_rot", "window": "ytd", "store": "store1"})
        self.assertEqual(rot_s1["rows"][0]["stock"], D("12"))  # 15 - 3

        # Search by brand/SKU prunes tree and populates inline matchedProducts + exact subtotal!
        searched = yoy_tree.yoy_tree(snap, {"window": "ytd", "search": "Hunter"})
        self.assertEqual(len(searched["nodes"]), 1)
        self.assertEqual(searched["nodes"][0]["id"], "c_irr")
        self.assertEqual(searched["summary"]["byYear"]["2026"]["net"], D("2400"))
        rot_node = searched["nodes"][0]["children"][0]["children"][0]
        self.assertEqual(rot_node["id"], "c_rot")
        self.assertEqual(len(rot_node["matchedProducts"]), 1)
        self.assertEqual(rot_node["matchedProducts"][0]["sku"], "H-100")

    def test_product_months_breakdown_and_server_dispatch(self):
        snap = _make_snapshot()
        p_rot = "11111111-1111-1111-1111-111111111111"
        months_res = yoy_tree.yoy_product_months(snap, {"product": p_rot, "unit": "шт"})
        self.assertEqual(len(months_res["months"]), 12)
        feb = months_res["months"][1]
        mar = months_res["months"][2]
        jun = months_res["months"][5]
        self.assertEqual(feb["byYear"]["2024"]["net"], D("1000"))
        self.assertEqual(mar["byYear"]["2025"]["net"], D("1200"))  # 1500 - 300 return
        self.assertEqual(mar["byYear"]["2026"]["net"], D("2400"))
        self.assertEqual(jun["byYear"]["2024"]["net"], D("2000"))
        self.assertEqual(months_res["totalsByYear"]["2024"]["net"], D("3000"))

        # Verify HTTP server dispatch + strict validation
        with patch.object(server.service, "current", return_value=snap):
            st_ok, body_ok = server.dispatch({"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy", "QUERY_STRING": "window=ytd"})
            self.assertEqual(st_ok, 200)
            self.assertEqual(body_ok["summary"]["byYear"]["2026"]["net"], D("3450"))

            st_p, body_p = server.dispatch(
                {"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy-products", "QUERY_STRING": "category=c_rot&window=ytd"}
            )
            self.assertEqual(st_p, 200)
            self.assertEqual(body_p["total"], 1)

            st_m, body_m = server.dispatch(
                {
                    "REQUEST_METHOD": "GET",
                    "PATH_INFO": "/yoy-product-months",
                    "QUERY_STRING": f"product={p_rot}&unit=%D1%88%D1%82",
                }
            )
            self.assertEqual(st_m, 200)
            self.assertEqual(len(body_m["months"]), 12)

            with self.assertRaises(ValueError):
                server.dispatch({"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy", "QUERY_STRING": "window=bogus"})
            with self.assertRaises(ValueError):
                server.dispatch({"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy-products", "QUERY_STRING": "window=ytd"})
            with self.assertRaises(ValueError):
                server.dispatch({"REQUEST_METHOD": "GET", "PATH_INFO": "/yoy-product-months", "QUERY_STRING": ""})


if __name__ == "__main__":
    unittest.main()
