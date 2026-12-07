import json
import unittest
from datetime import date, timedelta
from decimal import Decimal

from product_analytics.report import build_report
from test_app import empty_input, request
from test_report import INVENTORY, PRODUCT_ID, payload, sale

END = date(2026, 10, 31)
START = END - timedelta(days=29)
SECOND_ID = "22345678-aaaa-bbbb-cccc-123456789abc"
THIRD_ID = "32345678-aaaa-bbbb-cccc-123456789abc"


class ProductAnalyticsPhase2Tests(unittest.TestCase):
    def test_full_field_algorithmic_search_and_none_safety(self):
        rows = [
            sale(END, PRODUCT_ID, units=5, value=900),
            {
                "day": END.isoformat(),
                "productKey": SECOND_ID,
                "catalogProductId": SECOND_ID,
                "name": None,
                "sku": None,
                "soldUnits": 3,
                "returnedUnits": 0,
                "grossRevenue": 100,
                "returnValue": 0,
            },
        ]
        data = payload("web", START, END, rows, START, END, product=None)
        data["catalog"] = [
            {
                "id": PRODUCT_ID,
                "name": "Клапан електромагнітний",
                "rawName": "PGV-100G-B",
                "sku": "PGV-100",
                "navkoloId": "dntrade-code:777",
                "brand": "Hunter",
                "category": "Клапани",
                "categoryId": "cat-valves",
                "parentCategoryId": "cat-root",
                "categoryPath": "Автополив / Клапани",
                "variantLabel": "1 дюйм",
                "stock": 10,
            },
            {
                "id": SECOND_ID,
                "name": "Труба ПЕ 25 мм",
                "sku": None,
                "brand": "Irritec",
                "category": "Труби",
                "categoryId": "cat-pipes",
                "stock": 20,
            },
        ]

        # None sku does not crash; search with leading/trailing spaces works
        for term, expected_id in (
            ("  hunter rkfgy  ", PRODUCT_ID),
            ("pgv100", PRODUCT_ID),
            ("777", PRODUCT_ID),
            ("Автополив", PRODUCT_ID),
            ("1 дюйм", PRODUCT_ID),
            ("Іррітек 25мм", SECOND_ID),
            ("A", PRODUCT_ID),
        ):
            with self.subTest(term=term):
                res = build_report(dict(data, search=term))
                self.assertEqual([item["productKey"] for item in res["products"]["items"]], [expected_id])

    def test_selected_zero_sale_item_sorts_above_negative_revenue_and_uppercase_guid_matches(self):
        rows = [
            sale(END, SECOND_ID, units=0, value=0, returned=2, refunds=200),
            sale(END, THIRD_ID, units=5, value=500),
        ]
        data = payload("web", START, END, rows, START, END, product=PRODUCT_ID.upper())
        data["catalog"] = [
            {"id": PRODUCT_ID, "name": "Нульовий товар", "sku": "ZERO-1", "stock": 5},
            {"id": SECOND_ID, "name": "Повернений товар", "sku": "NEG-1", "stock": 2},
            {"id": THIRD_ID, "name": "Топ товар", "sku": "TOP-1", "stock": 8},
        ]
        res = build_report(data)
        self.assertIsNotNone(res["selectedProduct"])
        self.assertEqual(res["selectedProduct"]["productKey"], PRODUCT_ID)
        # Exact sorted order: TOP (500) -> ZERO (0) -> NEG (-200)
        self.assertEqual([r["productKey"] for r in res["products"]["items"]], [THIRD_ID, PRODUCT_ID, SECOND_ID])

    def test_nonexistent_product_does_not_leak_global_metrics_or_insights(self):
        rows = [sale(END, PRODUCT_ID, units=5, value=500)]
        data = payload("web", START, END, rows, START, END, product="99999999-aaaa-bbbb-cccc-123456789abc")
        res = build_report(data)
        self.assertIsNone(res["selectedProduct"])
        self.assertEqual(res["metrics"]["netRevenue"], Decimal(0))
        self.assertEqual(res["metrics"]["soldUnits"], Decimal(0))
        self.assertEqual(res["metrics"]["activeProducts"], 0)
        self.assertEqual(res["trend"], [])
        self.assertIsNone(res["forecast"])
        self.assertEqual(res["insights"], [])

    def test_sort_ukrainian_collation_category_and_page_size(self):
        rows = [
            sale(END, PRODUCT_ID, units=1, value=100),
            sale(END, SECOND_ID, units=10, value=50),
            sale(END, THIRD_ID, units=5, value=300),
        ]
        data = payload("web", START, END, rows, START, END, product=None)
        data["catalog"] = [
            {"id": PRODUCT_ID, "name": "Ємність", "sku": "SKU-3", "stock": 5, "category": "Баки", "categoryPath": "Полив / Баки"},
            {"id": SECOND_ID, "name": "Електроклапан", "sku": "SKU-1", "stock": 50, "category": "Клапани", "categoryPath": "Полив / Клапани"},
            {"id": THIRD_ID, "name": "Ґрунт", "sku": "SKU-2", "stock": 1, "category": "Субстрати", "categoryPath": "Сад / Субстрати"},
        ]

        # Ukrainian alphabetical collation: Ґ < Е < Є
        by_name = build_report(dict(data, sort="name_asc"))
        self.assertEqual([r["name"] for r in by_name["products"]["items"]], ["Ґрунт", "Електроклапан", "Ємність"])

        # Units descending
        by_units = build_report(dict(data, sort="units_desc"))
        self.assertEqual([r["productKey"] for r in by_units["products"]["items"]], [SECOND_ID, THIRD_ID, PRODUCT_ID])

        # Category parent segment filtering
        by_cat = build_report(dict(data, category="Полив"))
        self.assertEqual({r["productKey"] for r in by_cat["products"]["items"]}, {PRODUCT_ID, SECOND_ID})

        # Custom pageSize + totalPages
        paged = build_report(dict(data, page=2, pageSize=2, sort="net_desc"))
        self.assertEqual(paged["products"]["pageSize"], 2)
        self.assertEqual(paged["products"]["totalPages"], 2)
        self.assertEqual(paged["products"]["page"], 2)
        self.assertEqual(len(paged["products"]["items"]), 1)

    def test_app_validates_sort_page_size_and_category(self):
        ok_payload = empty_input() | {"sort": "name_asc", "pageSize": 50, "category": "Полив"}
        status, _, _ = request(body=json.dumps(ok_payload).encode())
        self.assertEqual(status, 200)

        for bad in ({"sort": "unknown_sort"}, {"pageSize": 0}, {"pageSize": 201}, {"pageSize": True}, {"category": "x" * 201}):
            with self.subTest(bad=bad):
                status, _, _ = request(body=json.dumps(empty_input() | bad).encode())
                self.assertEqual(status, 400)


if __name__ == "__main__":
    unittest.main()
