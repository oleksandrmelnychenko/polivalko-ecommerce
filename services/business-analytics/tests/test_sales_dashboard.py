"""The sales dashboard explains an empty period with the date of the newest document."""
from datetime import date, timedelta
from decimal import Decimal
from threading import Barrier, Event, Thread
from time import monotonic
from unittest import TestCase
from unittest.mock import MagicMock, patch

from analytics import dashboard as sales
from analytics import stock_turnover as stock
from analytics.dashboard import summarize


class LatestDocumentTests(TestCase):
    def test_latest_document_is_reported_when_it_is_older_than_the_period(self):
        end = date(2026, 11, 22)
        sale = dict(entity_type="invoice", account="archive", kind="out", status="active", currency="UAH",
                    total=Decimal(100), lines=[], day=end - timedelta(days=9))
        result = summarize([sale], end, 7)
        self.assertEqual((result["current"]["purchases"], result["previous"]["purchases"], result["latest"]),
                         (0, 1, "2026-11-13"))
        self.assertEqual(summarize([sale, dict(sale, day=end)], end, 7)["latest"], "2026-11-22")
        self.assertIsNone(summarize([], end, 7)["latest"])

    def test_different_dashboard_periods_run_concurrently_without_global_lock(self):
        self.addCleanup(sales.clear_cache)
        sales.clear_cache()
        end = date(2026, 11, 22)
        yesterday = end - timedelta(days=1)
        barrier = Barrier(2, timeout=2.0)

        class FakeConn:
            def execute(self, sql, params=()):
                if "FROM accounting.documents" in sql and "entity_type IN ('invoice','customerReturn')" in sql:
                    barrier.wait()
                return []

            def __enter__(self):
                return self

            def __exit__(self, *args):
                return False

        results = {}
        errors = []

        def run(label, day):
            try:
                results[label] = sales.dashboard(day, 30)
            except Exception as exc:  # pragma: no cover
                errors.append(exc)

        with patch("analytics.dashboard.production", side_effect=lambda: FakeConn()), patch("analytics.dashboard.enrich_costs"):
            t1 = Thread(target=run, args=("today", end))
            t2 = Thread(target=run, args=("yesterday", yesterday))
            t1.start()
            t2.start()
            t1.join(timeout=3.0)
            t2.join(timeout=3.0)

        self.assertEqual(errors, [])
        self.assertEqual(set(results), {"today", "yesterday"})

    def test_stale_dashboard_returns_immediately_and_refreshes_in_background(self):
        self.addCleanup(sales.clear_cache)
        sales.clear_cache()
        end = date(2026, 11, 22)
        stale_payload = {"stale": True}
        refreshed = Event()
        sales._cache[(30, end)] = (monotonic() - 10, stale_payload)
        sales._stale_until[(30, end)] = monotonic() + 300

        def fake_compute(through, days, conn=None, catalog=None):
            fresh = {"stale": False, "through": str(through)}
            sales._cache[(days, through)] = (monotonic() + 300, fresh)
            sales._stale_until[(days, through)] = monotonic() + 1800
            refreshed.set()
            return fresh

        with patch("analytics.dashboard._compute", side_effect=fake_compute):
            immediate = sales.dashboard(end, 30)
            self.assertIs(immediate, stale_payload)
            self.assertTrue(refreshed.wait(timeout=2.0))
            updated = sales.dashboard(end, 30)
            self.assertEqual(updated, {"stale": False, "through": str(end)})

    def test_stock_page_shares_one_db_connection_with_dashboard_on_cold_start(self):
        self.addCleanup(sales.clear_cache)
        self.addCleanup(stock.clear_cache)
        sales.clear_cache()
        stock.clear_cache()
        today = date(2026, 11, 22)
        conn = MagicMock()
        conn.execute.return_value = []
        conn.execute.return_value = MagicMock(__iter__=lambda self: iter([]), fetchone=lambda: None)
        ctx = MagicMock()
        ctx.__enter__.return_value = conn
        ctx.__exit__.return_value = False

        with patch("analytics.stock_turnover.production", return_value=ctx) as stock_prod, \
                patch("analytics.dashboard.production", side_effect=AssertionError("dashboard should reuse stock_turnover conn")), \
                patch("analytics.dashboard.enrich_costs"):
            page = stock.stock_page(today, 30, 1, "all", "")

        self.assertEqual(stock_prod.call_count, 1)
        self.assertEqual(page["asOf"], str(today))
