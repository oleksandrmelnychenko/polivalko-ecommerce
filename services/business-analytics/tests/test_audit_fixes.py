"""Regression tests for audit findings across Python business-analytics modules."""
from datetime import date, datetime, timedelta, timezone
from decimal import Decimal as D
from io import BytesIO
import json
from time import monotonic
import unittest
from unittest.mock import MagicMock, patch

from analytics import (
    customer_recommendations as cr,
    invoices,
    markets as mk,
    product_contribution as pc,
    recommendation_results as rr,
    reports,
    server,
    turnover,
    winter,
)
from analytics.purchase_cost import (
    PARENTS,
    PURCHASES,
    PURCHASES_PROJECTED,
    PurchaseBook,
    enrich_costs,
    original_sale,
)
from analytics.register import _KyivTzFallback
from analytics.stock_turnover import _evaluate_catalog, exposure
from analytics.supplier_orders import schedule
from analytics.weekly_offers import invoice_result


TODAY = date(2026, 11, 22)


def wsgi_call(path, qs="", method="GET"):
    status = []
    body = b"".join(
        server.app(
            {"REQUEST_METHOD": method, "PATH_INFO": path, "QUERY_STRING": qs, "wsgi.input": BytesIO()},
            lambda s, h: status.append(int(s.split()[0])),
        )
    )
    return status[0], json.loads(body)


class AuditFixesTests(unittest.TestCase):
    # --- P1 #11: POS return parent_kind='invoice' <-> parent kind='out' ---
    def test_pos_return_with_invoice_parent_kind_derives_cost_and_rejects_receipt(self):
        day = date(2026, 12, 5)
        parent_sale = dict(
            account="polivalko-native",
            ref="sale-1",
            entity_type="invoice",
            kind="out",
            status="posted",
            currency="UAH",
            total=D(200),
            org="org-1",
            day=day - timedelta(days=2),
            stamp=None,
            lines=[
                dict(
                    product={"id": "prod-1", "code": None},
                    store="store-1",
                    unit="catalog-base",
                    quantity=2,
                    total=200,
                )
            ],
        )
        parent_receipt = dict(parent_sale, ref="rcpt-1", entity_type="receipt", kind="cash")
        pos_return = dict(
            account="polivalko-native",
            entity_type="customerReturn",
            kind="customerReturn",
            status="posted",
            currency="UAH",
            total=D(100),
            org="org-1",
            day=day,
            stamp=None,
            parent="sale-1",
            parent_kind="invoice",
            lines=[
                dict(
                    product={"id": "prod-1", "code": None},
                    store="store-1",
                    unit="catalog-base",
                    quantity=1,
                    total=100,
                )
            ],
        )
        wrong_parent_return = dict(
            pos_return,
            parent="rcpt-1",
            parent_kind="invoice",
            lines=[dict(pos_return["lines"][0])],
        )
        purchase_row = dict(
            a="polivalko-native",
            o="org-1",
            s="store-1",
            p="id:prod-1",
            u="catalog-base",
            src_a="polivalko-native",
            src_u="catalog-base",
            catalog_unit="шт",
            day=day - timedelta(days=5),
            stamp=None,
            id="in-1",
            number="ПН-1",
            qty=D(10),
            amount=D(600),
        )

        class FakeConn:
            def execute(self, sql, params):
                if sql == PARENTS:
                    return [parent_sale, parent_receipt]
                if sql == PURCHASES:
                    return [purchase_row]
                raise AssertionError(sql)

        enrich_costs(FakeConn(), [pos_return, wrong_parent_return], day - timedelta(days=7))
        self.assertEqual(pos_return["lines"][0].get("derived_cost"), D(60))
        self.assertIsNone(wrong_parent_return["lines"][0].get("derived_cost"))

    # --- P1 #12: transfer_priced deduplication & invalid latest source preservation ---
    def test_transfer_priced_uses_single_newest_source_day_and_preserves_invalid_latest(self):
        for sql in (PURCHASES, PURCHASES_PROJECTED):
            self.assertIn("src.src_day,src.src_qty,src.src_amount", sql)
            self.assertIn(") src ON true", sql)
            self.assertNotIn(") src ON src.src_qty>0", sql)

        t_day = date(2026, 11, 5)
        old_dntrade = dict(
            a="polivalko-native",
            o="org-1",
            s="store-2",
            p="id:prod-1",
            u="catalog-base",
            src_a="valko-dntrade",
            src_u="2009",
            catalog_unit="шт",
            day=t_day,
            stamp=None,
            id="tr-1",
            number="ПМ-1",
            qty=D(5),
            amount=D(500),
            src_day=date(2025, 2, 1),
            src_qty=D(10),
            src_amount=D(1000),
        )
        new_native = dict(
            old_dntrade,
            src_a="polivalko-native",
            src_u="catalog-base",
            amount=D(1000),
            src_day=date(2026, 10, 1),
            src_qty=D(10),
            src_amount=D(2000),
        )
        sale = dict(account="polivalko-native", org="org-1", day=date(2026, 11, 10), stamp=None)
        line = dict(product={"id": "prod-1"}, store="store-2", unit="catalog-base")

        # Newer native source wins over stale 2025 DNTrade source (200/unit, single source ref).
        cost, refs = PurchaseBook([old_dntrade, new_native]).cost(sale, line, D(1))
        self.assertEqual(cost, D(200))
        self.assertEqual(refs, (("tr-1", "ПМ-1", "2026-11-05"),))

        # Invalid stale 2025 DNTrade source does not wipe out valid newer 2026 native source.
        cost2, _ = PurchaseBook([dict(old_dntrade, amount=None), new_native]).cost(sale, line, D(1))
        self.assertEqual(cost2, D(200))

        # Invalid newer 2026 native source DOES invalidate cost (never silently falls back to 2025).
        self.assertEqual(
            PurchaseBook([old_dntrade, dict(new_native, amount=None)]).cost(sale, line, D(1)),
            (None, ()),
        )

        # Two equivalent raw units on the SAME newest source day compute exact source-qty-weighted cost.
        same_day_a = dict(old_dntrade, src_day=date(2026, 10, 1), src_u="2009", src_qty=D(1), src_amount=D(100), amount=D(500))
        same_day_b = dict(old_dntrade, src_day=date(2026, 10, 1), src_u="шт", src_qty=D(3), src_amount=D(600), amount=D(1000))
        cost_weighted, refs_w = PurchaseBook([same_day_a, same_day_b]).cost(sale, line, D(1))
        self.assertEqual(cost_weighted, D(175))
        self.assertEqual(len(refs_w), 1)

    # --- P1 #13: original_sale spaced Ukrainian receipt kind & native receipts ---
    def test_original_sale_accepts_spaced_receipt_kinds_and_native_receipts(self):
        self.assertTrue(
            original_sale(
                dict(account="valko-dntrade", entity_type="receipt", kind="Продаж по чеку", status="active", currency="UAH")
            )
        )
        self.assertTrue(
            original_sale(
                dict(account="valko-dntrade", entity_type="receipt", kind="Продажа по чеку", status="active", currency="980")
            )
        )
        self.assertTrue(
            original_sale(
                dict(account="polivalko-native", entity_type="receipt", kind="out", status="posted", currency="UAH")
            )
        )
        self.assertTrue(
            original_sale(
                dict(account="polivalko-native", entity_type="receipt", kind="", status="posted", currency="UAH")
            )
        )
        self.assertFalse(
            original_sale(
                dict(account="polivalko-native", entity_type="receipt", kind="out", status="draft", currency="UAH")
            )
        )

    # --- P1 #14: weekly_offers ignores cogs_total=0 when line total > 0 ---
    def test_weekly_offers_invoice_result_treats_zero_cogs_as_uncosted(self):
        base = dict(id="d1", number="N1", day=TODAY, total=D(100))
        with_derived = dict(
            base,
            lines=[dict(product={"id": "p1"}, quantity=1, total=100, cogs_total=0, derived_cost=D(70))],
        )
        res = invoice_result(with_derived)
        self.assertEqual((res["profit"], res["estimated"]), (D("30.00"), True))

        without_derived = dict(
            base,
            lines=[dict(product={"id": "p1"}, quantity=1, total=100, cogs_total=0)],
        )
        res_missing = invoice_result(without_derived)
        self.assertEqual((res_missing["profit"], res_missing["estimated"]), (None, False))

        free_item = dict(
            id="d2",
            number="N2",
            day=TODAY,
            total=D(0),
            lines=[dict(product={"id": "p1"}, quantity=1, total=0, cogs_total=0)],
        )
        res_free = invoice_result(free_item)
        self.assertEqual((res_free["profit"], res_free["estimated"]), (D("0.00"), False))

    # --- P1 #15: stock_turnover resolves unit before supplier_orders.schedule ---
    def test_stock_turnover_passes_inferred_sales_unit_to_supplier_schedule(self):
        sale = dict(
            account="valko-dntrade",
            code="42",
            productRef="p-ext",
            net=D(300),
            profit=D(90),
            netQuantity=D(30),
            salesUnit="2009",
        )
        rep = dict(days=30, start="2026-10-23", through="2026-11-21", products=[sale], current={"net": D(300)}, incompleteProducts=0)
        sku = dict(id="p", external="dntrade-code:42", sku="42", name="Товар", unit=None, visible=True, on_hand=0, reserved=0)
        order = dict(
            kind="order",
            id="o1",
            ref="o1",
            number="123",
            day=date(2026, 11, 21),
            stage="Підтверджено",
            eta="2026-11-21",
            org="o",
            org_name="Орг",
            partner="v",
            dispatched="0",
            lines=[dict(code="42", ref="p-ext", qty=D(5), store="s", unit="2009")],
            parent=None,
        )
        row = exposure(rep, [sku], cover_days=14, supplier_docs=[order], today=date(2026, 11, 21))["rows"][0]
        self.assertEqual(row["unit"], "шт")
        self.assertEqual(row["unitSource"], "sales")
        self.assertEqual(row["supply"]["orders"][0]["timing"], "within")
        self.assertEqual(row["supply"]["within"], D(5))
        self.assertEqual(row["purchaseStatus"], "buy")
        self.assertEqual(row["buyQuantity"], D(9))

        # Direct schedule() call without unit still rejects empty product unit.
        supply_empty, _, _ = schedule(
            [dict(id="o1", number="123", day="2026-11-21", unit="", ordered=D(5), received=D(0), remaining=D(5), state="confirmed", eta="2026-11-21", org="o", store="s")],
            dict(unit=None),
            date(2026, 11, 21),
            14,
        )
        self.assertEqual(supply_empty["orders"][0]["timing"], "units")

    # --- P1 #16: stock_turnover includes season-review products with available > 3 ---
    def test_stock_turnover_includes_season_review_above_threshold(self):
        rep = dict(days=7, start="2026-11-15", through="2026-11-21", products=[], current={"net": D(100)}, incompleteProducts=0)
        sku = dict(id="soil", external="dntrade-code:99", sku="99", name="Грунт", unit="шт", visible=True, on_hand=5, reserved=0, category="c1")
        result, all_rows = _evaluate_catalog(
            rep,
            [sku],
            cover_days=14,
            season_profiles=lambda a, b: {("upcoming", "soil", "шт"): {"years": 2, "rate": D(3)}},
            today=TODAY,
        )
        self.assertEqual(len(result["rows"]), 1)
        self.assertEqual(result["seasonalReview"], 1)
        self.assertEqual(result["rows"][0]["purchaseStatus"], "season-review")
        self.assertEqual(result["rows"][0]["historicalDemand"], D(42))
        self.assertEqual(all_rows[0]["purchaseStatus"], "season-review")

    # --- P1 #17: customer_recommendations reclaims stock dropped by [:3] slice ---
    def test_allocate_stock_reclaims_inventory_from_items_evicted_by_top3_cap(self):
        catalog = [
            dict(id=f"P{i}", navkolo_id=f"dntrade-code:p{i}", sku=f"P{i}", name=f"P{i}", unit="шт", available=D(1), price=D(100 - i * 10), is_archived=False)
            for i in range(1, 5)
        ]
        rows = []
        for i in range(1, 5):
            rows.append(dict(client="A", name="A", id=("A", i, 1), day=TODAY - timedelta(days=20), code=f"p{i}", ref="", account="valko-dntrade", entity_type="invoice", kind="out", status="active", currency="UAH", unit="2009", sale_signs=True, qty=D(1)))
            rows.append(dict(client="A", name="A", id=("A", i, 2), day=TODAY - timedelta(days=10), code=f"p{i}", ref="", account="valko-dntrade", entity_type="invoice", kind="out", status="active", currency="UAH", unit="2009", sale_signs=True, qty=D(1)))
        rows.append(dict(client="B", name="B", id=("B", 4, 1), day=TODAY - timedelta(days=2), code="p4", ref="", account="valko-dntrade", entity_type="invoice", kind="out", status="active", currency="UAH", unit="2009", sale_signs=True, qty=D(1)))

        ranked = cr.rank_clients(rows, catalog, TODAY)
        allocated = cr.allocate_stock(ranked)
        self.assertEqual(allocated, cr.allocate_stock(cr.rank_clients(list(reversed(rows)), list(reversed(catalog)), TODAY)))
        by_client = {c["id"]: c["items"] for c in allocated}
        self.assertEqual([(i["id"], i["quantity"]) for i in by_client["A"]], [("P1", D(1)), ("P2", D(1)), ("P3", D(1))])
        self.assertEqual([(i["id"], i["quantity"], i["rank"], i["buyers"]) for i in by_client["B"]], [("P4", D(1), 1, 1)])
        # Cached ranked items are not mutated
        self.assertEqual(len(next(c for c in ranked if c["id"] == "A")["items"]), 4)

    # --- P1 #18 & P2 #13: server.py refresh=1, force bypass retry_after, non-destructive refresh ---
    def test_server_snapshot_endpoints_honor_refresh_and_force_bypasses_retry_after(self):
        with (
            patch("analytics.server.hosted", return_value=True),
            patch("analytics.server.clear_reports_cache") as clear_rep,
            patch.object(server.service, "current", return_value=None) as cur,
        ):
            for path in ("/report", "/documents", "/forecast"):
                cur.reset_mock()
                clear_rep.reset_mock()
                code, _ = wsgi_call(path, "refresh=1")
                self.assertEqual(code, 503)
                clear_rep.assert_called_once()
                cur.assert_called_once_with(models=(path == "/forecast"), force=True)

        # Non-hosted refresh=1 queues background refresh and clears derived report caches.
        with (
            patch("analytics.server.hosted", return_value=False),
            patch("analytics.server.clear_reports_cache") as clear_rep,
            patch.object(server.service, "refresh") as bg_refresh,
            patch.object(server.service, "current", return_value=None),
        ):
            wsgi_call("/report", "refresh=1")
            clear_rep.assert_called_once()
            bg_refresh.assert_called_once()

        # Service.current(force=True) bypasses retry_after and clears it on success.
        svc = server.Service()
        svc.retry_after = monotonic() + 600
        svc.status = {"state": "error", "updated": None, "error": "err", "version": "v"}
        fake_snap = {"asOf": str(TODAY - timedelta(days=1)), "facts": [], "audits": [], "categories": {}, "locations": {}}
        with (
            patch("analytics.server.hosted", return_value=True),
            patch("analytics.server.now", return_value=datetime(2026, 11, 22, 12, 0)),
            patch("analytics.server.read_register", return_value=dict(fake_snap)) as rr_mock,
        ):
            snap = svc.current(force=True)
        rr_mock.assert_called_once()
        self.assertIsNotNone(snap)
        self.assertEqual(svc.retry_after, 0)
        self.assertEqual(svc.status["state"], "ready")

    def test_refresh_does_not_wipe_warm_caches_when_db_fails(self):
        # 1. customer-recommendations preserves _history_cache on failed refresh=1
        warm_entry = (TODAY, monotonic() + 300, [], ([], []))
        with (
            patch("analytics.server.now", return_value=datetime(2026, 11, 22, 12, 0)),
            patch("analytics.customer_recommendations._history_cache", warm_entry),
            patch("analytics.customer_recommendations.production", side_effect=RuntimeError("db down")),
        ):
            code, _ = wsgi_call("/documents", "analysis=customer-recommendations&refresh=1")
            self.assertEqual(code, 503)
            self.assertIs(cr._history_cache, warm_entry)

        # 2. years preserves _years on failed refresh=1
        warm_years = (TODAY, monotonic() + 300, {"invoices": [2026], "markets": [2026]})
        with (
            patch("analytics.server.now", return_value=datetime(2026, 11, 22, 12, 0)),
            patch("analytics.invoices._years", warm_years),
            patch("analytics.invoices.read_years", side_effect=RuntimeError("db down")),
        ):
            code, _ = wsgi_call("/documents", "analysis=years&refresh=1")
            self.assertEqual(code, 503)
            self.assertIs(invoices._years, warm_years)
            self.assertEqual(invoices.report_years(TODAY), {"invoices": [2026], "markets": [2026]})

        # 3. product-profit preserves _cached on failed refresh=1
        warm_profit = (TODAY, monotonic() + 300, None)
        with (
            patch("analytics.server.now", return_value=datetime(2026, 11, 22, 12, 0)),
            patch("analytics.product_contribution._cached", warm_profit),
            patch("analytics.product_contribution.production", side_effect=RuntimeError("db down")),
        ):
            code, _ = wsgi_call("/documents", "analysis=product-profit&refresh=1")
            self.assertEqual(code, 503)
            self.assertIs(pc._cached, warm_profit)

        # 4. turnover preserves _cached on failed refresh=1
        warm_turn = (TODAY, monotonic() + 300, ({}, None))
        with (
            patch("analytics.server.now", return_value=datetime(2026, 11, 22, 12, 0)),
            patch("analytics.turnover._cached", warm_turn),
            patch("analytics.turnover.read_history", side_effect=RuntimeError("db down")),
        ):
            code, _ = wsgi_call("/forecast", "kind=turnover&refresh=1")
            self.assertEqual(code, 503)
            self.assertIs(turnover._cached, warm_turn)

    # --- P2 #9 & #10: winter.py SQL cycle guard, empty type, DNTrade cost enrichment ---
    def test_winter_sql_hardening_and_dntrade_cost_enrichment(self):
        self.assertIn("ARRAY[id::text] AS ancestor_ids", winter.SALES)
        self.assertIn("WHERE NOT (c.id::text = ANY(ct.ancestor_ids))", winter.SALES)
        self.assertNotIn("c.name::text = ANY(ct.ancestors)", winter.SALES)
        self.assertIn("coalesce(nullif(lower(btrim(d.details->>'type')),''),'out')", winter.SALES)

        stored = MagicMock()
        stored.fetchone.return_value = None
        dntrade_row = dict(
            id="dn-1",
            day=date(2025, 11, 2),
            account="valko-dntrade",
            entity_type="receipt",
            kind="cash",
            status="active",
            currency="980",
            raw_kind="6",
            raw_status="active",
            raw_currency="980",
            total=D(100),
            category="Грунти та добавки",
            category_ancestors=["Грунти та добавки"],
            org="org-1",
            stamp="2025-11-02T10:00:00Z",
            store="store-1",
            unit="2009",
            product_id="p-ext",
            code="101",
            quantity="2",
            amount="100",
            cost=None,
        )

        seen_docs = []

        def fake_enrich(conn, docs, start):
            seen_docs.extend(docs)
            docs[0]["lines"][0]["derived_cost"] = D(55)

        winter.clear_cache()
        self.addCleanup(winter.clear_cache)
        with (
            patch("analytics.winter.production") as prod,
            patch("analytics.winter.enrich_costs", side_effect=fake_enrich),
            patch("analytics.winter.add_weekly_offers"),
        ):
            prod.return_value.__enter__.return_value.execute.side_effect = [stored, [dntrade_row]]
            season = winter.winter(2025, date(2025, 11, 3))
        self.assertEqual(len(seen_docs), 1)
        self.assertEqual((seen_docs[0]["account"], seen_docs[0]["entity_type"], seen_docs[0]["kind"]), ("valko-dntrade", "receipt", "cash"))
        first = season["weeks"][-1]
        self.assertEqual((first["soil"]["known"], first["soil"]["actual"]), (1, D(45)))

    # --- P2 #11: recommendation_results excludes future sold_day from cohort sold ---
    def test_recommendation_results_excludes_future_sold_day_from_cohort_sold(self):
        future_row = dict(
            offered_day=TODAY,
            decision="fulfilled",
            invoice_id="fut-inv",
            number="F1",
            day=TODAY + timedelta(days=2),
            sold_day=TODAY + timedelta(days=2),
            total=D("100"),
            product="p1",
            unit="шт",
            client="c1",
            client_name="Клієнт",
            product_name="Товар",
            sku="S1",
            org="o",
            store="s",
            external="dntrade-code:1",
            external_org="eo",
            external_store="es",
            lines=[dict(product=dict(id="p1"), quantity="1", total="100", cogs_total="50")],
        )
        with patch("analytics.recommendation_results.production") as prod:
            prod.return_value.__enter__.return_value.execute.return_value.fetchall.return_value = [future_row]
            res = rr.recommendation_results(TODAY)
        self.assertEqual(res["invoices"], [])
        for period in res["periods"]:
            self.assertEqual((period["offered"], period["sold"], period["invoices"], period["conversionRate"]), (1, 0, 0, D(0)))
            self.assertEqual(period["customers"][0]["sold"], 0)
            self.assertEqual(period["products"][0]["sold"], 0)

    # --- P2 #12: invoices.py NATIVE_LINES entity_type & native receipts ---
    def test_invoices_sql_filters_entity_type_and_supports_native_receipt_kinds(self):
        self.assertIn("entity_type", invoices.HEADERS)
        self.assertIn("entity_type", invoices.NATIVE_LINES)
        self.assertIn("entity_type IN ('invoice','customerReturn')", invoices.NATIVE_LINES)
        self.assertIn("d.source_account='polivalko-native'", invoices.INDEPENDENT_RECEIPT_ROWS)
        self.assertIn("IN ('','out','sale')", invoices.INDEPENDENT_RECEIPT_ROWS)

    # --- P2 #14: _KyivTzFallback exact DST transitions & fold handling ---
    def test_kyiv_tz_fallback_dst_transitions_and_fold_roundtrip(self):
        tz = _KyivTzFallback()
        cases = [
            # Spring forward: 2026-03-29 01:00 UTC -> 04:00+03:00
            (datetime(2026, 3, 29, 0, 59, tzinfo=timezone.utc), "2026-03-29T02:59:00+02:00", 0),
            (datetime(2026, 3, 29, 1, 0, tzinfo=timezone.utc), "2026-03-29T04:00:00+03:00", 0),
            # Fall back: 2026-10-25 01:00 UTC -> 03:00+02:00 (fold=1)
            (datetime(2026, 10, 25, 0, 30, tzinfo=timezone.utc), "2026-10-25T03:30:00+03:00", 0),
            (datetime(2026, 10, 25, 1, 0, tzinfo=timezone.utc), "2026-10-25T03:00:00+02:00", 1),
            (datetime(2026, 10, 25, 1, 30, tzinfo=timezone.utc), "2026-10-25T03:30:00+02:00", 1),
            (datetime(2026, 10, 25, 2, 0, tzinfo=timezone.utc), "2026-10-25T04:00:00+02:00", 0),
        ]
        for utc_dt, expected_iso, expected_fold in cases:
            local = utc_dt.astimezone(tz)
            self.assertEqual(local.isoformat(), expected_iso)
            self.assertEqual(local.fold, expected_fold)
            self.assertEqual(local.astimezone(timezone.utc), utc_dt)

    # --- P2 #15: markets.py earlier CTE filter & separate carrier/non-carrier locks ---
    def test_markets_ignores_deleted_or_purchase_earlier_docs_and_separates_locks(self):
        self.assertIn("lower(btrim(coalesce(p.status,''))) IN ('active','активна','активний','posted')", mk.DOCUMENTS)
        self.assertIsNot(mk._year_locks, mk._carrier_year_locks)
        self.assertIsNot(mk._year_refreshing, mk._carrier_year_refreshing)

        base = dict(
            account="a",
            entity_type="invoice",
            kind="out",
            status="active",
            currency="UAH",
            partner="p",
            name="A",
            region=None,
            city=None,
            buyer_region="Львівська",
            buyer_city="м. Львів",
            link="sale-2025",
            count=1,
            amount=D(900),
            invalid=0,
            last_day=date(2025, 12, 20),
        )
        valid_earlier = dict(base, earlier=True, region="Київська", city="м. Буча")
        deleted_earlier = dict(base, earlier=True, status="deleted", region="Одеська", city="м. Одеса")
        purchase_earlier = dict(base, earlier=True, kind="in", region="Харківська", city="м. Харків")
        refund = dict(base, entity_type="customerReturn", kind="back", last_day=date(2026, 1, 5))

        result = mk.summarize([deleted_earlier, purchase_earlier, valid_earlier, refund], [])
        kyiv = next(r for r in result["documents"]["regions"] if r["code"] == "UA32")
        self.assertEqual((kyiv["returns"], kyiv["amount"]), (1, D(-900)))
        self.assertEqual(result["documents"]["unknown"]["amount"], 0)


if __name__ == "__main__":
    unittest.main()
