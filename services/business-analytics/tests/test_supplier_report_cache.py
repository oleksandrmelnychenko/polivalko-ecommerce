from concurrent.futures import ThreadPoolExecutor
from datetime import date, timedelta
from threading import Event
from unittest import TestCase
from unittest.mock import patch

from analytics import invoices, markets, reports, turnover
from analytics.suppliers import SupplierProducts


DAY = date(2026, 12, 17)
PRODUCTS = SupplierProducts(frozenset({"a"}), frozenset({"archive-a"}))
OTHER = SupplierProducts(frozenset({"a"}), frozenset({"archive-b"}))


class SupplierReportCacheTests(TestCase):
    def setUp(self):
        for module in (invoices, markets, turnover):
            module.clear_cache()
            self.addCleanup(module.clear_cache)

    def test_market_pages_and_sorting_share_only_the_scoped_input(self):
        source = dict(partners=[dict(id=str(i), name=str(i), amount=i, count=1) for i in range(3)],
                      _partnerMeta={"1": {"region_codes": {"UA32"}}})
        with patch.object(markets, "_compute_markets", return_value=source) as build:
            def page(**kwargs):
                return markets.markets(2026, DAY, products=PRODUCTS, page_size=1, **kwargs)

            self.assertEqual(page()["partners"][0]["id"], "2")
            self.assertEqual(page(page=2)["partners"][0]["id"], "1")
            self.assertEqual(page(sort="net_asc")["partners"][0]["id"], "0")
            self.assertNotIn("_partnerMeta", page(search="missing"))
            build.assert_called_once_with(2026, DAY, False, PRODUCTS)
            page(include_carrier=True)
            markets.markets(2026, DAY, products=OTHER)
            markets.markets(2025, DAY, products=PRODUCTS)
            markets.markets(2026, DAY + timedelta(days=1), products=PRODUCTS)
            page(refresh=True)
            page()
            self.assertEqual(build.call_count, 6)
            markets.clear_cache()
            page()
            self.assertEqual(build.call_count, 7)

    def test_history_and_reconciliation_respect_membership_day_expiry_and_refresh(self):
        for module, reader, query in (
            (invoices, "read_year", lambda day, **kw: invoices.report_year(2026, day, **kw)),
            (turnover, "read_history", lambda day, **kw: turnover.history_for(day, **kw)),
        ):
            with (self.subTest(reader=reader), patch.object(module, reader, side_effect=range(20)),
                  patch.object(reports, "monotonic", return_value=100) as clock):
                self.assertEqual(query(DAY, products=PRODUCTS), 0)
                self.assertEqual(query(DAY, products=PRODUCTS), 0)
                self.assertEqual(query(DAY, products=OTHER), 1)
                self.assertEqual(query(DAY + timedelta(days=1), products=PRODUCTS), 2)
                self.assertEqual(query(DAY), 3)
                self.assertEqual(query(DAY, products=PRODUCTS, refresh=True), 4)
                self.assertEqual(query(DAY, products=PRODUCTS), 4)
                clock.return_value += 60
                self.assertEqual(query(DAY, products=PRODUCTS), 5)
                module.clear_cache()
                self.assertEqual(query(DAY, products=PRODUCTS), 6)

    def test_refresh_during_an_older_build_cannot_restore_the_old_result(self):
        started, finish = Event(), Event()
        cache = reports.ReportCache(2, ttl=60)

        def slow():
            started.set()
            self.assertTrue(finish.wait(5))
            return "old"

        with ThreadPoolExecutor(max_workers=1) as executor:
            old = executor.submit(cache.get_or_build, PRODUCTS, slow)
            try:
                self.assertTrue(started.wait(5))
                self.assertEqual(cache.get_or_build(PRODUCTS, lambda: "new", refresh=True), "new")
            finally:
                finish.set()
            self.assertEqual(old.result(5), "old")
            self.assertEqual(cache.get_or_build(PRODUCTS, self.fail), "new")

    def test_eviction_and_errors_are_scoped(self):
        cache = reports.ReportCache(2, ttl=60)
        for key in range(3):
            cache.get_or_build(key, lambda: key)
        self.assertEqual(list(cache.entries), [1, 2])
        with self.assertRaises(ZeroDivisionError):
            cache.get_or_build(1, lambda: 1 / 0, refresh=True)
        self.assertEqual(cache.get_or_build(1, lambda: 9), 9)
        self.assertEqual(cache.get_or_build(2, self.fail), 2)
