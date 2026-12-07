from datetime import date, timedelta
from decimal import Decimal as D
from io import BytesIO
import json
import unittest
from unittest.mock import patch

from analytics import invoices, markets as mk, offer_statistics, recommendation_results, winter
from analytics.customer_recommendations import OFFER_LOG, allocate_stock, rank_clients
from analytics.forecast import build_models
from analytics.product_contribution import profit_page
from analytics.register import kind_of, reconcile
from analytics.reports import documents, forecasts, report
from analytics.server import app, service
from analytics.settlements import address_fields, resolve
from analytics.stock_turnover import _evaluate_catalog, stock_page, supplier_stock_page
from analytics.supplier_prices import latest_purchase, supplier_budget


TODAY = date(2026, 11, 20)
YESTERDAY = date(2026, 11, 19)


def wsgi_call(path, qs="", method="GET"):
    status = []
    body = b"".join(
        app(
            {"REQUEST_METHOD": method, "PATH_INFO": path, "QUERY_STRING": qs, "wsgi.input": BytesIO()},
            lambda s, h: status.append(int(s.split()[0])),
        )
    )
    return status[0], json.loads(body)


def rich_snapshot():
    categories_rows = [
        {"id": "cat-root", "name": "Полив", "parent_id": None},
        {"id": "cat-sub", "name": "Клапани", "parent_id": "cat-root"},
        {"id": "cat-soil", "name": "Ґрунт", "parent_id": None},
    ]
    catalog = [
        {
            "id": "p-valve",
            "navkolo_id": "dntrade-code:1001",
            "sku": "PGV-100",
            "name": "Клапан Hunter 1\"",
            "catalog_name": "Електромагнітний клапан PGV-100G",
            "brand": "Hunter",
            "variant_group": "pgv",
            "variant_label": "1 дюйм",
            "category": "cat-sub",
            "category_name": "Клапани",
            "category_parent_id": "cat-root",
            "unit": "шт",
        },
        {
            "id": "p-soil",
            "navkolo_id": "dntrade-code:2002",
            "sku": "SOIL-50",
            "name": "Ґрунт універсальний 50 л",
            "catalog_name": "Субстрат торф'яний",
            "brand": "Klasmann",
            "variant_group": None,
            "variant_label": None,
            "category": "cat-soil",
            "category_name": "Ґрунт",
            "category_parent_id": None,
            "unit": "шт",
        },
        {
            "id": "p-zero",
            "navkolo_id": "dntrade-code:3003",
            "sku": "IRR-25",
            "name": "Ємність 25 мм",
            "catalog_name": "Труба Irritec 25мм",
            "brand": "Irritec",
            "variant_group": None,
            "variant_label": None,
            "category": "cat-sub",
            "category_name": "Клапани",
            "category_parent_id": "cat-root",
            "unit": "м",
        },
    ]
    refs = [
        {"id": "org-1", "account": "valko-dntrade", "kind": "organization", "ref": "o1", "title": "ФОП Полівалко"},
        {"id": "store-1", "account": "valko-dntrade", "kind": "store", "ref": "s1", "title": "Склад Буча"},
    ]
    docs = [
        {
            "id": "doc-1",
            "ref": "doc-1",
            "account": "valko-dntrade",
            "entity": "invoice",
            "code": "3",
            "day": YESTERDAY,
            "kind": None,
            "status": "active",
            "currency": "UAH",
            "total": D("1000"),
            "store_ids": ["s1"],
            "org": "o1",
            "number": "INV-001",
            "partner_title": "Агросервіс Київ",
            "ttn": "20400012345678",
            "products": [{"product": {"code": "1001"}, "quantity": "2", "total": "1000"}],
        },
        {
            "id": "doc-2",
            "ref": "doc-2",
            "account": "valko-dntrade",
            "entity": "invoice",
            "code": "3",
            "day": YESTERDAY,
            "kind": None,
            "status": "active",
            "currency": "UAH",
            "total": D("250"),
            "store_ids": ["s1"],
            "org": "o1",
            "number": "INV-002",
            "partner_title": "Садовий Центр",
            "ttn": "",
            "products": [{"product": {"code": "2002"}, "quantity": "1", "total": "250"}],
        },
    ]
    snap = reconcile(docs, [], catalog, refs, YESTERDAY, categories_rows=categories_rows)
    snap["stocks"] = [
        {"org": "org-1", "store": "store-1", "product": "p-zero", "quantity": D(10), "reserved": D(0)}
    ]
    snap["stockMeta"] = {p["id"]: p for p in catalog}
    snap["outages"] = []
    snap["version"] = "test"
    snap["models"] = build_models(snap)
    return snap


class BusinessAnalyticsPhase2Tests(unittest.TestCase):
    def test_report_full_field_search_recursive_category_today_window_and_sorting(self):
        snap = rich_snapshot()

        # from=today&to=today (when asOf=yesterday) returns empty 200 instead of 400
        today_rep = report(snap, {"from": str(TODAY), "to": str(TODAY)})
        self.assertEqual(today_rep["start"], str(TODAY))
        self.assertIsNone(today_rep["summary"]["net"])

        # Recursive parent category filtering includes child subcategories ("cat-root" -> includes "cat-sub")
        parent_filtered = report(snap, {"category": "CAT-ROOT"})
        self.assertEqual([r["id"] for r in parent_filtered["products"]["rows"]], ["p-valve"])

        # Full-field algorithmic search (layout + brand + code + raw catalog_name + no seam bug)
        for query, expected in (
            ("  hunter rkfgy  ", ["p-valve"]),
            ("pgv100", ["p-valve"]),
            ("1001", ["p-valve"]),
            ("PGV-100G", ["p-valve"]),
            ("Полив", ["p-valve"]),
            ("Klasmann", ["p-soil"]),
        ):
            with self.subTest(query=query):
                res = report(snap, {"search": query})
                self.assertEqual([r["id"] for r in res["products"]["rows"]], expected)

        # Ukrainian alphabetical collation + pageSize clamping
        sorted_rep = report(snap, {"sort": "name_asc", "pageSize": "1", "page": "99"})
        self.assertEqual(sorted_rep["products"]["page"], 2)
        self.assertEqual(sorted_rep["products"]["pageSize"], 1)
        self.assertEqual(sorted_rep["products"]["totalPages"], 2)
        self.assertEqual(sorted_rep["products"]["rows"][0]["id"], "p-valve")  # Ґрунт < Клапан

    def test_forecast_sku_brand_store_search_and_invalid_kind_rejection(self):
        snap = rich_snapshot()
        # SKU search works on both sold model and zero-sales stocked model!
        self.assertEqual([r["product"] for r in forecasts(snap, {"search": "pgv100"}, {}, TODAY)["rows"]], ["p-valve"])
        self.assertEqual([r["product"] for r in forecasts(snap, {"search": "IRR-25"}, {}, TODAY)["rows"]], ["p-zero"])
        self.assertEqual([r["product"] for r in forecasts(snap, {"search": "Іррітек 25мм"}, {}, TODAY)["rows"]], ["p-zero"])
        self.assertEqual(len(forecasts(snap, {"search": "Склад Буча"}, {}, TODAY)["rows"]), 3)
        # Parent category filter on forecast
        self.assertEqual(
            {r["product"] for r in forecasts(snap, {"category": "cat-root"}, {}, TODAY)["rows"]},
            {"p-valve", "p-zero"},
        )
        # Unknown kind raises ValueError
        with self.assertRaises(ValueError):
            forecasts(snap, {"kind": "Turnover"}, {}, TODAY)

    def test_documents_snapshot_search_and_sort(self):
        snap = rich_snapshot()
        self.assertEqual([d["id"] for d in documents(snap, {"search": "20400012345678"})["rows"]], ["doc-1"])
        self.assertEqual([d["id"] for d in documents(snap, {"search": "Агросервіс"})["rows"]], ["doc-1"])
        self.assertEqual([d["id"] for d in documents(snap, {"search": "SOIL-50"})["rows"]], ["doc-2"])
        ordered = documents(snap, {"sort": "amount_asc"})
        self.assertEqual([d["id"] for d in ordered["rows"]], ["doc-2", "doc-1"])

    def test_stock_turnover_and_supplier_stock_combined_search_null_sku_net_none_and_category(self):
        sales = dict(
            start="2026-10-20",
            through=str(YESTERDAY),
            days=30,
            current={"net": D("1000")},
            incompleteProducts=0,
            products=[
                dict(account="valko-dntrade", code="1", productRef="a", net=D("-50"), netQuantity=D(-1), profit=None, salesUnit="2009"),
            ],
        )
        catalog = [
            dict(
                id="p1", external="dntrade-code:1", sku=None, name="Клапан PGV-100", catalog_name="Valve 1",
                brand="Hunter", category="cat-sub", category_name="Клапани", category_parent_id="cat-root",
                on_hand=D(1), reserved=D(0), visible=True, unit="шт",
            ),
            dict(
                id="p2", external="manual:unknown", sku="SOIL-1", name="Ґрунт 50л", catalog_name="Торф",
                brand="Klasmann", category="cat-soil", category_name="Ґрунт", category_parent_id=None,
                on_hand=D(0), reserved=D(0), visible=True, unit="шт",
            ),
            dict(
                id="p3", external="dntrade-code:3", sku="TR-25", name="Труба 25мм", catalog_name="Pipe 25",
                brand="Irritec", category="cat-root", category_name="Полив", category_parent_id=None,
                on_hand=D(20), reserved=D(0), visible=True, unit="м",
            ),
        ]
        receipts = [
            dict(account="valko-dntrade", doc="r1", number="REC-99", day=date(2026, 11, 10), stamp=None,
                 org="o", store="s", ref="a", code="1", partner="sup-hunter", supplier="Hunter Україна",
                 unit="шт", qty=D(5), amount=D(500)),
            dict(account="valko-dntrade", doc="r2", number="REC-88", day=date(2026, 11, 10), stamp=None,
                 org="o", store="s", ref="p3", code="3", partner="sup-hunter", supplier="Hunter Україна",
                 unit="м", qty=D(10), amount=D(200)),
        ]
        result, all_rows = _evaluate_catalog(sales, catalog, receipt_prices=receipts, today=TODAY)
        with patch("analytics.stock_turnover.dashboard", return_value=sales), \
             patch.dict("analytics.stock_turnover._cache", {(30, 14): (sales, float("inf"), result)}, clear=True), \
             patch.dict("analytics.stock_turnover._catalog_cache", {(30, 14): all_rows}, clear=True):
            # None sku doesn't crash; receipt number search works; recursive parent category filter works
            by_receipt = stock_page(TODAY, 30, 1, "all", "REC-99")
            self.assertEqual([r["id"] for r in by_receipt["rows"]], ["p1"])
            by_parent = stock_page(TODAY, 30, 1, "all", "", category="cat-root")
            self.assertEqual([r["id"] for r in by_parent["rows"]], ["p1"])

            # Combined "supplier product" search ("Hunter Україна" + "клапан") matches ONLY p1!
            combined = supplier_stock_page(TODAY, 30, 1, supplier="VALKO-DNTRADE:SUP-HUNTER", search="Hunter клапан")
            self.assertEqual([r["id"] for r in combined["products"]], ["p1"])
            # Sidebar and summary counts stay consistent with search!
            self.assertEqual(combined["suppliers"][0]["productCount"], 1)
            self.assertEqual(combined["summary"]["totalProducts"], 1)
            self.assertEqual(combined["counts"]["all"], 1)

            # net=None (p2) MUST sort AFTER negative net (p1) under sort=stock (same available) and sort=turnover!
            by_id = {r["id"]: r for r in all_rows}
            p1_same_stock = dict(by_id["p1"], available=D(0))
            p2_same_stock = dict(by_id["p2"], available=D(0))
            tied_result = dict(result, rows=[p2_same_stock, p1_same_stock])
            with patch.dict("analytics.stock_turnover._cache", {(30, 14): (sales, float("inf"), tied_result)}, clear=True):
                ordered_stock = stock_page(TODAY, 30, 1, "all", "", sort="stock_asc")
                ordered_turnover = stock_page(TODAY, 30, 1, "all", "", sort="turnover")
            self.assertEqual([r["id"] for r in ordered_stock["rows"]], ["p1", "p2"])
            self.assertEqual([r["id"] for r in ordered_turnover["rows"]], ["p1", "p2"])

    def test_product_profit_search_case_insensitive_account_and_pagination(self):
        fake_report = dict(
            start="2026-01-01",
            through="2026-11-19",
            account="Valko-DNTrade",
            net=D("500"),
            profit=D("200"),
            lossCount=0,
            products=[
                dict(code="101", name="Клапан Hunter", sku="PGV-100", brand="Hunter", category="Полив",
                     cost=D("150"), net=D("300"), profit=D("150"), share=D("0.6"), margin=D("0.5")),
                dict(code="102", name="Ґрунт 50л", sku="SOIL-50", brand="Klasmann", category="Сад",
                     cost=D("150"), net=D("200"), profit=D("50"), share=D("0.4"), margin=D("0.25")),
            ],
        )
        with patch("analytics.product_contribution._cached", (TODAY, float("inf"), fake_report)):
            res = profit_page(TODAY, 99, "name_asc", "Хантер", account=" valko-dntrade ", code="101", page_size=10)
        self.assertEqual(res["page"], 1)
        self.assertEqual(res["pageSize"], 10)
        self.assertEqual([r["code"] for r in res["rows"]], ["101"])

    def test_markets_and_settlements_russian_aliases_search_privacy_and_sql(self):
        # Russian oblast/city aliases & dotless/RU prefixes
        self.assertEqual(mk.region_code("Киевская область", "Киев"), "30")
        self.assertEqual(mk.region_code("Одесская обл.", "г. Одесса"), "51")
        self.assertEqual(mk.region_code("Харьковская", "город Харьков"), "63")
        self.assertEqual(mk.region_code("Днепропетровская", "Днепр"), "12")
        self.assertEqual(mk.region_code("Ровенская", "Ровно"), "56")
        self.assertEqual(resolve("32", "м Буча", False)[1].name, "Буча")
        self.assertEqual(resolve("32", "с Буча", False)[1].name, "Буча")
        self.assertEqual(resolve("32", "г. Вишнёвое", False)[1].name, "Вишневе")

        # SQL hardening checks
        city_sql, region_sql = address_fields("addr")
        self.assertIn("ёЁ", city_sql)
        self.assertIn("[Сс][Мм][Тт]", city_sql)
        self.assertIn("[Гг]ород", city_sql)
        self.assertIn("customerreturn", mk.REFUND)
        self.assertIn("поверненнятовару", mk.REFUND)
        self.assertIn("lower(o.source_id)=lower(", mk.DOCUMENTS)
        self.assertIn("'Confirmed'", mk.WEB)

        # Partner search across phone/TTN/region/city without leaking private phone metadata!
        headers = [
            dict(
                account="a", entity_type="invoice", kind="out", status="active", currency="UAH",
                partner="p-1", name="ФОП Коваленко", partner_source_id="EXT-77",
                partner_phone="+380501234567", partner_edrpou="12345678",
                region="Одесская", city="Одесса", buyer_region="Одесская", buyer_city="Одесса",
                order_number="PV-555", waybill="20400099998888",
                count=2, amount=D("500"), invalid=0, last_day=date(2026, 5, 1),
            ),
            dict(
                account="a", entity_type="invoice", kind="out", status="active", currency="UAH",
                partner="p-2", name="Агро Львів", partner_source_id="EXT-88",
                partner_phone="+380679998877", partner_edrpou="87654321",
                region="Львовская", city="Львов", buyer_region="Львовская", buyer_city="Львов",
                order_number="PV-666", waybill="",
                count=1, amount=D("900"), invalid=0, last_day=date(2026, 5, 2),
            ),
        ]
        summary = mk.summarize(headers, [])
        with patch.dict("analytics.markets._cache", {2026: (float("inf"), TODAY, summary)}, clear=True):
            by_ttn = mk.markets(2026, TODAY, page=1, search="20400099998888")
            by_phone = mk.markets(2026, TODAY, page=1, search="0501234567")
            by_city = mk.markets(2026, TODAY, page=1, search="Одеса")
            by_region = mk.markets(2026, TODAY, page=1, region="UA51")
            by_name = mk.markets(2026, TODAY, page=99, sort="name_asc", page_size=1)
        self.assertEqual([p["id"] for p in by_ttn["partners"]], ["p-1"])
        self.assertEqual([p["id"] for p in by_phone["partners"]], ["p-1"])
        self.assertEqual([p["id"] for p in by_city["partners"]], ["p-1"])
        self.assertEqual([p["id"] for p in by_region["partners"]], ["p-1"])
        self.assertNotIn("_partnerMeta", by_ttn)
        self.assertNotIn("partner_phone", by_ttn["partners"][0])
        self.assertEqual((by_name["page"], by_name["pageSize"], by_name["totalPages"]), (2, 1, 2))
        self.assertEqual([p["id"] for p in by_name["partners"]], ["p-1"])

    def test_invoices_register_winter_offer_statistics_hardening(self):
        # Invoices SQL checks
        self.assertIn("продаж по чеку", invoices.INDEPENDENT_RECEIPT_ROWS)
        self.assertIn("видаткова накладна", invoices.INDEPENDENT_RECEIPT_ROWS)
        self.assertIn("{parent_document,external_id}", invoices.PARENT_REF)
        self.assertIn("i.details->>'status'", invoices.INDEPENDENT_RECEIPT_ROWS)

        # Register native receipt + duplicate navkolo_id deterministic ambiguity handling
        self.assertEqual(kind_of({"account": "polivalko-native", "status": "posted", "entity_type": "receipt", "kind": "cash"}), "receipt")
        dup_catalog = [
            {"id": "p1", "navkolo_id": "dntrade-code:dup", "sku": "S1", "name": "One", "category": "c1", "category_name": "Cat", "unit": "шт"},
            {"id": "p2", "navkolo_id": "dntrade-code:dup", "sku": "S2", "name": "Two", "category": "c1", "category_name": "Cat", "unit": "шт"},
        ]
        d = {
            "id": "d1", "ref": "d1", "account": "valko-dntrade", "entity": "invoice", "code": "3",
            "day": YESTERDAY, "kind": None, "status": "active", "currency": "UAH", "total": D("10"),
            "store_ids": [], "org": None, "number": "1",
            "products": [{"product": {"code": "dup"}, "quantity": "1", "total": "10"}],
        }
        rec = reconcile([d], [], dup_catalog, [], YESTERDAY)
        # Ambiguous navkolo_id does not silently pick p1 or p2
        self.assertEqual(rec["facts"][0]["product"], "valko-dntrade/product/dup")

        # Recursive category SQL in winter & offer_statistics
        self.assertIn("WITH RECURSIVE cat_tree", winter.SALES)
        self.assertIn("WITH RECURSIVE cat_tree", offer_statistics.CATALOG)

    def test_customer_recommendations_post_allocation_slice_and_duplicate_offer_guard(self):
        self.assertIn("AT TIME ZONE 'Europe/Kyiv'", OFFER_LOG)
        # Customer "low" has 4 products: P1, P2, P3 (all taken by higher-priority buyer "top"), plus P4 (available!).
        catalog = [
            dict(id=f"P{i}", navkolo_id=f"dntrade-code:p{i}", sku=f"P{i}", name=f"Product {i}",
                 unit="шт", available=D(1), price=D(100 - i * 10), is_archived=False)
            for i in range(1, 5)
        ]
        rows = []
        # "top" has due/repeat signal on P1, P2, P3
        for i in (1, 2, 3):
            rows.append(dict(client="top", name="Top", id=("top", i, 1), day=TODAY - timedelta(days=20),
                             code=f"p{i}", ref="", account="valko-dntrade", entity_type="invoice", kind="out",
                             status="active", currency="UAH", unit="2009", sale_signs=True, qty=D(1)))
            rows.append(dict(client="top", name="Top", id=("top", i, 2), day=TODAY - timedelta(days=10),
                             code=f"p{i}", ref="", account="valko-dntrade", entity_type="invoice", kind="out",
                             status="active", currency="UAH", unit="2009", sale_signs=True, qty=D(1)))
        # "low" bought P1..P4 once (single signal)
        for i in (1, 2, 3, 4):
            rows.append(dict(client="low", name="Low", id=("low", i), day=TODAY - timedelta(days=2),
                             code=f"p{i}", ref="", account="valko-dntrade", entity_type="invoice", kind="out",
                             status="active", currency="UAH", unit="2009", sale_signs=True, qty=D(1)))
        ranked = rank_clients(rows, catalog, TODAY)
        # Before allocation, "low" still retains all 4 candidate items!
        low_ranked = next(c for c in ranked if c["id"] == "low")
        self.assertEqual(len(low_ranked["items"]), 4)
        allocated = allocate_stock(ranked)
        low_alloc = next(c for c in allocated if c["id"] == "low")
        # Truncated to 3 AFTER allocation, with allocated P4 ranked first!
        self.assertEqual(len(low_alloc["items"]), 3)
        self.assertEqual((low_alloc["items"][0]["id"], low_alloc["items"][0]["quantity"]), ("P4", D(1)))

    def test_recommendation_results_excludes_future_sold_day_and_supplier_prices_leap_day(self):
        # Leap day Feb 29, 2028 -> year_ago = "2027-02-28" (no invalid "2027-02-29")
        rec = dict(doc="d1", day=date(2027, 2, 27), stamp=None, number="1", account="valko-dntrade",
                   org="o", store="s", ref="ext", code="a", supplier="Постачальник", partner="p1",
                   qty=D(1), amount=D(10), unit="2009")
        lp = latest_purchase([(rec, True)], "шт", D(2))
        row_a = dict(id="a", sku="A", name="Яблуко", unit="шт", buyQuantity=D(2), lastPurchase=lp)
        row_b = dict(id="b", sku="B", name="Абрикос", unit="шт", buyQuantity=D(2), lastPurchase=lp)
        budget = supplier_budget([row_a, row_b], date(2028, 2, 29))
        self.assertEqual(budget["historicalCount"], 2)
        self.assertEqual([i["id"] for i in budget["suppliers"][0]["items"]], ["b", "a"])

        # Recommendation results excludes sold_day > today
        future_row = dict(
            offered_day=TODAY, decision="fulfilled", invoice_id="fut-inv", number="F1",
            day=TODAY + timedelta(days=2), sold_day=TODAY + timedelta(days=2),
            total=D("100"), product="p1", unit="шт", client="c1", client_name="Клієнт",
            product_name="Товар", sku="S1", org="o", store="s", external="dntrade-code:1",
            external_org="eo", external_store="es",
            lines=[dict(product=dict(id="p1"), quantity="1", total="100", cogs_total="50")],
        )
        with patch("analytics.recommendation_results.production") as prod:
            prod.return_value.__enter__.return_value.execute.return_value.fetchall.return_value = [future_row]
            res = recommendation_results.recommendation_results(TODAY)
        self.assertEqual(res["invoices"], [])

    def test_server_strict_validation_no_fallthrough_and_refresh_handling(self):
        snap = rich_snapshot()
        with patch.object(service, "snapshot", snap), patch("analytics.server.hosted", return_value=False):
            # Unknown analysis MUST return 400 (never fall through to documents snapshot!)
            self.assertEqual(wsgi_call("/documents", "analysis=unknown-tab")[0], 400)
            # analysis=years with extra param MUST return 400 (never fall through!)
            self.assertEqual(wsgi_call("/documents", "analysis=years&bogus=1")[0], 400)
            # Unknown forecast kind MUST return 400 (never 200 empty!)
            self.assertEqual(wsgi_call("/forecast", "kind=unknown")[0], 400)
            self.assertEqual(wsgi_call("/forecast", "kind=Turnover")[0], 400)
            # Strict positive int rejects underscores, plus signs, non-ASCII digits
            self.assertEqual(wsgi_call("/documents", "analysis=dashboard&days=3_0")[0], 400)
            self.assertEqual(wsgi_call("/documents", "analysis=dashboard&days=+30")[0], 400)
            self.assertEqual(wsgi_call("/report", "page=٣")[0], 400)
            # Blank optional params treated cleanly as unset
            code, body = wsgi_call("/report", "search=&sort=&page=&pageSize=")
            self.assertEqual(code, 200)
            self.assertEqual(body["products"]["page"], 1)
            # pageSize clamped to 200
            code, body = wsgi_call("/report", "pageSize=500&sort=name_asc")
            self.assertEqual(code, 200)
            self.assertEqual(body["products"]["pageSize"], 200)
            # analysis=years accepts refresh=1 and refresh=false cleanly
            with patch("analytics.server.report_years", return_value={"invoices": [2026], "markets": [2026]}):
                self.assertEqual(wsgi_call("/documents", "analysis=years&refresh=1")[0], 200)
                self.assertEqual(wsgi_call("/documents", "analysis=years&refresh=false")[0], 200)
                self.assertEqual(wsgi_call("/documents", "analysis=years&refresh=invalid")[0], 400)
            # Verify Console UI column sorts work across markets (lastPurchase_desc, amount_asc) and report (sold_desc, profit_desc)
            from analytics.server import now as server_now
            with patch.dict("analytics.markets._cache", {2026: (float("inf"), server_now().date(), mk.summarize([], []))}, clear=True):
                self.assertEqual(wsgi_call("/documents", "analysis=markets&year=2026&sort=lastPurchase_desc")[0], 200)
                self.assertEqual(wsgi_call("/documents", "analysis=markets&year=2026&sort=amount_asc")[0], 200)
            self.assertEqual(wsgi_call("/report", "sort=sold_desc")[0], 200)
            self.assertEqual(wsgi_call("/report", "sort=profit_desc")[0], 200)
            self.assertEqual(wsgi_call("/documents", "sort=sold_desc")[0], 200)
            self.assertEqual(wsgi_call("/documents", "sort=bogus_sort")[0], 400)
            # Aligned seasonal default = False on BOTH stock-turnover and supplier-stock
            with patch("analytics.server.stock_page", return_value={"ok": True}) as mock_st, \
                 patch("analytics.server.supplier_stock_page", return_value={"ok": True}) as mock_sup:
                self.assertEqual(wsgi_call("/documents", "analysis=stock-turnover&days=30")[0], 200)
                self.assertEqual(wsgi_call("/documents", "analysis=supplier-stock&days=30")[0], 200)
                self.assertIs(mock_st.call_args.args[7], False)
                self.assertIs(mock_sup.call_args.args[8], False)


if __name__ == "__main__":
    unittest.main()
