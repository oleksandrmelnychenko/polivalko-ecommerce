"""Exercise real report builders with deterministic overlapping requests and no database."""
from concurrent.futures import Future, ThreadPoolExecutor
from datetime import date
from decimal import Decimal
from threading import Barrier, Event
import unittest
from unittest.mock import patch

from analytics import reports, server
from analytics.forecast import build_models


def snapshot():
    facts = [
        dict(day="2026-02-02", org="org", store="s", category="cat", amount=Decimal(i),
             qty=Decimal(1), product=f"p{i}", unit="шт", doc=f"d{i}", name=f"Item {i}",
             refund=False, cost=Decimal(1), origin="accounting")
        for i in range(1, 5)
    ]
    snap = dict(asOf="2026-02-03", updated="v1", facts=facts, stocks=[], outages=[], audits=[],
                diagnostics={}, categories={"cat": "Category"}, locations={}, version="1")
    snap["models"] = build_models(snap)
    return snap


class ReportConcurrencyTests(unittest.TestCase):
    def setUp(self):
        reports.clear_cache()
        self.addCleanup(reports.clear_cache)
        self.snap = snapshot()

    def test_four_pages_share_one_build_but_keep_their_own_rows(self):
        for builder, query in (
            ("_build_report", lambda q: reports.report(self.snap, q)["products"]),
            ("_build_documents", lambda q: reports.documents(self.snap, q)),
            ("_build_forecasts", lambda q: reports.forecasts(self.snap, q, {}, date(2026, 2, 4))),
        ):
            with self.subTest(builder=builder):
                expected = query({"pageSize": "4"})["rows"]
                self.assertEqual(len(expected), 4)
                reports.clear_cache()
                joined = Barrier(4)
                original = getattr(reports, builder)

                class WaitingFuture(Future):
                    def result(self, timeout=None):
                        joined.wait(5)
                        return super().result(5)

                def build(*args):
                    joined.wait(5)
                    return original(*args)

                with (patch.object(reports, "Future", WaitingFuture),
                      patch.object(reports, builder, side_effect=build) as counted,
                      ThreadPoolExecutor(max_workers=4) as pool):
                    calls = [pool.submit(query, {"page": str(n), "pageSize": "1"}) for n in range(1, 5)]
                    pages = [call.result(10) for call in calls]
                self.assertEqual(counted.call_count, 1)
                self.assertEqual([page["page"] for page in pages], [1, 2, 3, 4])
                self.assertEqual([page["rows"][0] for page in pages], expected)

    def test_report_and_documents_share_metadata(self):
        joined = Event()
        original = reports._build_snapshot_meta

        class WaitingFuture(Future):
            def result(self, timeout=None):
                joined.set()
                return super().result(5)

        def build(snap):
            self.assertTrue(joined.wait(5))
            return original(snap)

        with (patch.object(reports, "Future", WaitingFuture),
              patch.object(reports, "_build_snapshot_meta", side_effect=build) as counted,
              ThreadPoolExecutor(max_workers=2) as pool):
            first = pool.submit(reports.report, self.snap, {})
            second = pool.submit(reports.documents, self.snap, {})
            self.assertEqual(first.result(10)["summary"]["net"], 10)
            self.assertEqual(second.result(10)["total"], 4)
            self.assertEqual(counted.call_count, 1)

    def test_distinct_filters_can_build_in_parallel(self):
        ready = Barrier(2)
        original = reports._build_report

        def build(*args):
            ready.wait(5)
            return original(*args)

        with (patch.object(reports, "_build_report", side_effect=build),
              ThreadPoolExecutor(max_workers=2) as pool):
            calls = [pool.submit(reports.report, self.snap, {"product": p}) for p in ("p1", "p2")]
            self.assertEqual([c.result(10)["summary"]["net"] for c in calls], [1, 2])

    def test_failed_owner_wakes_waiters_and_allows_retry(self):
        joined = Event()

        class WaitingFuture(Future):
            def result(self, timeout=None):
                joined.set()
                return super().result(5)

        def fail(*args):
            self.assertTrue(joined.wait(5))
            raise RuntimeError("failed build")

        with (patch.object(reports, "Future", WaitingFuture),
              patch.object(reports, "_build_report", side_effect=fail) as counted,
              ThreadPoolExecutor(max_workers=2) as pool):
            calls = [pool.submit(reports.report, self.snap, {}) for _ in range(2)]
            for call in calls:
                with self.assertRaisesRegex(RuntimeError, "failed build"):
                    call.result(10)
            self.assertEqual(counted.call_count, 1)
        self.assertEqual(reports.report(self.snap, {})["summary"]["net"], 10)

    def test_clear_during_build_does_not_republish_old_value(self):
        started, release = Event(), Event()
        cache = reports._report_cache

        def old():
            started.set()
            self.assertTrue(release.wait(5))
            return "old"

        with ThreadPoolExecutor(max_workers=1) as pool:
            stale = pool.submit(cache.get_or_build, "key", old)
            try:
                self.assertTrue(started.wait(5))
                reports.clear_cache()
                self.assertEqual(cache.get_or_build("key", lambda: "new"), "new")
            finally:
                release.set()
            self.assertEqual(stale.result(5), "old")
        self.assertEqual(cache.get_or_build("key", self.fail), "new")

    def test_search_is_not_retained_and_revisions_are_isolated(self):
        with patch.object(reports, "_build_report", wraps=reports._build_report) as built:
            for _ in range(2):
                reports.report(self.snap, {"search": "Item"})
            reports.report(self.snap, {})
            reports.report(self.snap, {})
            self.snap["updated"] = "v2"
            reports.report(self.snap, {})
        self.assertEqual(built.call_count, 4)
        self.assertFalse(reports._report_cache.pending)
        self.assertEqual(len(reports._report_cache.entries), 2)

    def test_startup_prepares_default_report_without_waiting_for_other_dashboards(self):
        svc = server.Service()
        ready, release = Event(), Event()
        original = reports.report

        def precompute(snap, q):
            result = original(snap, q)
            ready.set()
            return result

        with (patch.object(svc, "current", return_value=self.snap),
              patch.object(server, "report", side_effect=precompute),
              patch.object(server, "dashboard", side_effect=lambda *a: release.wait(10)),
              patch.object(server, "dashboard_range", side_effect=lambda *a, **kw: release.wait(10)),
              patch.object(server, "stock_page") as stock,
              ThreadPoolExecutor(max_workers=1) as pool):
            warmup = pool.submit(svc._prewarm_hosted)
            try:
                self.assertTrue(ready.wait(5))
                with patch.object(reports, "_build_report", side_effect=AssertionError("cache miss")):
                    self.assertEqual(reports.report(self.snap, {})["summary"]["net"], 10)
            finally:
                release.set()
            warmup.result(10)
            stock.assert_called_once()

    def test_slow_timing_logs_do_not_include_query_values(self):
        with (patch.object(server.service, "current", return_value=self.snap),
              patch.object(server, "_check_internal_auth", return_value=None),
              patch.object(server, "monotonic", side_effect=[0, 2, 2.1, 2.5]),
              self.assertLogs("gunicorn.error", "INFO") as logs):
            status, _ = server.dispatch(dict(REQUEST_METHOD="GET", PATH_INFO="/report",
                                             QUERY_STRING="search=private-value"))
        self.assertEqual(status, 200)
        self.assertIn("route=/report snapshot_ms=2000 supplier_ms=100 report_ms=400", logs.output[0])
        self.assertNotIn("private-value", str(logs.output))
