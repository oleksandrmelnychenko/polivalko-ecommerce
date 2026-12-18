"""Analytics regressions that run without a live database."""
import os
import sqlite3
import unittest
from datetime import date, timedelta
from decimal import Decimal as D
from time import monotonic
from unittest.mock import MagicMock, patch

from analytics import dashboard, invoices, markets, offer_statistics, purchase_cost, recommendation_results, server, source, turnover
from analytics.suppliers import MATCHING_LINES, SupplierProducts, line_params


DAY = date(2026, 12, 8)


class QueryTests(unittest.TestCase):
    def test_archive_keeps_page_boundaries_and_times_only_fetches(self):
        for query, params in ((source.ARCHIVE, (DAY,)), (invoices.ARCHIVE_LINES, (DAY, DAY))):
            with self.subTest(params=params):
                conn = MagicMock()
                row = dict(id="a", day=DAY, entity="invoice", payload={
                    "partner": {"title": "Покупець"}, "delivery": {"delivery_ttn": "parcel"},
                    "products": [{"total": D("10.123456789123456789"), "product": {"code": "1"}}],
                })
                conn.execute.return_value.fetchall.side_effect = [[row], []]
                with (patch.object(source, "monotonic", side_effect=[0, 0.75, 12, 12.5]),
                      self.assertLogs("gunicorn.error", level="INFO") as logs):
                    result, = source.archived_rows(conn, query, params, limit=1)
                self.assertEqual(result["partner_title"], "Покупець")
                self.assertEqual(result["ttn"], "parcel")
                self.assertEqual(result["products"][0]["total"], D("10.123456789123456789"))
                self.assertEqual(logs.records[0].getMessage(), "Slow archive archive_fetch_ms=1250")
                sql, args = conn.execute.call_args.args
                self.assertEqual(args, (*params, DAY, "a", 1))
                self.assertIn("r.details #> '{}' AS details", sql)
                self.assertLess(sql.index("(r.day, r.id) >"), sql.index("ORDER BY r.day, r.id LIMIT %s"))
                self.assertTrue(sql.endswith(") r ORDER BY r.day, r.id"))
                self.assertEqual(sql.count("%s"), len(args))

    def test_market_projection_keeps_supplier_scope_and_previous_sales(self):
        products = SupplierProducts(frozenset({"product"}), frozenset({"archive"}))
        with (patch.object(markets, "production") as db,
              patch.object(markets, "log_coverage"),
              patch.object(markets, "summarize", return_value={}),
              patch.object(markets, "monotonic", side_effect=[0, 1, 1.25, 1.25, 1.5, 1.5]),
              self.assertLogs("gunicorn.error", level="INFO") as logs):
            conn = db.return_value.__enter__.return_value
            conn.execute.side_effect = [[], []]
            markets._compute_markets(DAY.year, DAY, False, products)
        sql, args = conn.execute.call_args_list[0].args
        self.assertIn("details #> '{}' AS details", sql)
        self.assertIn("SELECT p.* FROM accounting.documents p", sql)
        self.assertIn("supplied.amount AS total,d.day,d.earlier", sql)
        self.assertEqual(sql.count(MATCHING_LINES), 1)
        self.assertNotIn(MATCHING_LINES, markets.DOCUMENTS)
        self.assertEqual(args[7:], line_params(products))
        self.assertEqual(sql.count("%s"), len(args))
        self.assertEqual(logs.records[0].getMessage(),
                         "Slow markets sales_ms=1000 shipments_ms=250 carrier_ms=0 summarize_ms=250")

    def test_parameterized_queries_do_not_contain_literal_percent_wildcards(self):
        for sql in (purchase_cost.PURCHASES, purchase_cost.PURCHASES_PROJECTED, recommendation_results.RECEIPTS_PROJECTED):
            with self.subTest(query=sql[:60]):
                self.assertEqual(sql.count("%s"), 1)
                self.assertNotIn("%", sql.replace("%s", ""))

    def test_pool_checkout_rechecks_read_only_and_projection_after_rollback(self):
        with (patch.dict(os.environ, {"ANALYTICS_PRODUCTION_PROJECT": "app", "PGDATABASE": "shop"}, clear=True),
              patch("analytics.source.target", return_value={}), patch("analytics.neon.connect") as connect):
            conn = connect.return_value.__enter__.return_value
            conn._session_verified_db = "shop"
            conn._has_purchase_lines = False
            conn.execute.return_value.fetchone.side_effect = [
                dict(db="shop", ro="on", has_pl=True), dict(db="shop", ro="off", has_pl=True),
            ]
            with source.production() as active:
                self.assertTrue(source.has_purchase_lines(active))
            self.assertFalse(source.has_purchase_lines(conn))
            with self.assertRaises(RuntimeError), source.production():
                self.fail("should not use an unverified transaction")
            statements = [c.args[0] for c in conn.execute.call_args_list]
            self.assertEqual(len(statements), 4)
            for sql in statements[::2]:
                self.assertIn("REPEATABLE READ, READ ONLY", sql)
            for sql in statements[1::2]:
                self.assertIn("statement_timeout", sql)
                self.assertIn("transaction_read_only", sql)

    def test_monthly_native_return_keeps_entity_type_even_when_kind_is_missing(self):
        self.assertIn("entity_type", turnover.HEADER_MONTHS.split("FROM accounting.documents")[0])
        row = dict(account="polivalko-native", entity_type="customerReturn", status="posted", kind=None,
                   month=DAY.replace(day=1), last_day=DAY, currency="UAH", amount=D("100.51"), invalid=0)
        with patch("analytics.turnover.production") as db:
            db.return_value.__enter__.return_value.execute.side_effect = [[row], []]
            totals, latest = turnover.read_history(DAY)
        self.assertEqual((totals[row["month"]], latest), (D("-100.51"), DAY))

    def test_grouped_dashboard_matches_detail_with_overlap_invalid_and_large_totals(self):
        previous = DAY - timedelta(days=1)
        base = dict(account="a", entity_type="invoice", kind="out", status="active", currency="UAH", day=DAY)
        cases = [
            (base, [D("900000000000000"), D("-800000000000000"), None, D("1e16")]),
            (dict(base, entity_type="customerReturn", kind="back"), [D("-5.25"), D("1.20")]),
            (dict(base, entity_type="receipt"), [D("3.11"), D(0)]),
            (dict(base, currency="EUR"), [D(12), None]),
            (dict(base, day=previous), [D(15), D(30)]),
            (dict(base, status="draft"), [D(99)]),
        ]
        raw = []
        grouped = []
        for doc, amounts in cases:
            raw.extend(dict(doc, total=n) for n in amounts)
            valid = [abs(n) for n in amounts if n is not None and abs(n) <= D("1e15")]
            grouped.append(dict(doc, total=sum(valid) if valid else None, document_count=len(valid),
                                invalid_count=len(amounts) - len(valid)))
        args = (DAY, DAY, previous, DAY)
        expected = dashboard.summarize_range(raw, *args, include_products=False)
        actual = dashboard.summarize_range(iter(grouped), *args, include_products=False)
        self.assertEqual(actual, expected)
        self.assertEqual(actual["excluded"], 4)
        self.assertEqual(actual["current"]["purchases"], 4)
        self.assertEqual(actual["previous"]["purchases"], 6)
        self.assertEqual(actual["current"]["net"], D("1699999999999996.66"))
        self.assertEqual(dashboard.DOCS_SUMMARY_RANGE.count("GROUP BY"), 2)

    def test_warm_summary_never_returns_or_mutates_full_products(self):
        full = dict(products=[{"name": "A"}], incompleteProducts=1, incompleteProductRefs=[{"code": "a"}])
        key = ("range", DAY, DAY, DAY - timedelta(days=1), DAY - timedelta(days=1), "previous", False, True)
        with patch.dict(dashboard._cache, {key: (monotonic() + 60, full)}, clear=True):
            summary = dashboard.dashboard_range(DAY, DAY, include_products=False)
        with patch("analytics.server.cached_dashboard", return_value=full), patch.dict(os.environ, {}, clear=True):
            status, warm = server.dispatch(dict(REQUEST_METHOD="GET", PATH_INFO="/documents",
                                                QUERY_STRING="analysis=dashboard&includeProducts=0"))
        self.assertEqual(status, 200)
        self.assertEqual(warm, summary)
        self.assertEqual(summary, dict(products=[], incompleteProducts=0, incompleteProductRefs=[]))
        self.assertEqual(len(full["products"]), 1)
        self.assertEqual(full["incompleteProducts"], 1)


    def test_accepted_return_kinds_always_subtract_from_baskets(self):
        conn = sqlite3.connect(":memory:")
        self.addCleanup(conn.close)
        conn.create_function("btrim", 1, lambda s: s.strip() if s else s)
        statement = f"SELECT {offer_statistics._SIGN} FROM (SELECT ? AS entity_type, ? AS kind) d"
        for kind in (" back ", "7", "RETURN", "customerReturn", "поверненнятовару", "повернення товару"):
            self.assertEqual(conn.execute(statement, ("invoice", kind)).fetchone(), (-1,))
        self.assertEqual(conn.execute(statement, ("customerReturn", None)).fetchone(), (-1,))
        self.assertEqual(conn.execute(statement, ("invoice", "out")).fetchone(), (1,))
        for query in (offer_statistics.PERSONAL_HISTORY, offer_statistics.SEASONAL_HISTORY, offer_statistics.HISTORY):
            self.assertIn(offer_statistics._SIGN, query)

    def test_model_completion_does_not_overwrite_newer_register(self):
        service = server.Service()
        def fit(cur):
            if cur["revision"] == 1:
                service.current(force=True)
            return [cur["revision"]]
        with (patch.object(server, "hosted", return_value=True),
              patch.object(server, "read_register", side_effect=lambda day: {"asOf": str(day), "revision": 2 if service.snapshot else 1}),
              patch.object(server, "build_models", side_effect=fit)):
            latest = service.current(models=True, force=True)
        self.assertIs(latest, service.snapshot)
        self.assertEqual((latest["revision"], latest["models"]), (2, [2]))
