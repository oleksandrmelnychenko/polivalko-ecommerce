import unittest
from datetime import date
from decimal import Decimal as D
from io import BytesIO
from xml.etree import ElementTree
from zipfile import ZipFile

from analytics.supplier_costs import match_costs
from analytics.supplier_delta import Figures, summarize
from analytics.supplier_history import (
    DISPUTED, MISSING, MATCH, REBUILT, historical_closings, movement_history, reconstruct,
)
from analytics.supplier_workbook import workbook, displayed_values


PERIODS = [(date(y, 1, 1), date(y, 11, 30)) for y in (2026, 2025)]


def event(kind, qty, day="2026-11-30", store="a", dest=None, count=None, unit="2009", owner="org"):
    delta = count - qty if count is not None else None
    return [day, day + "T13:00:00.000Z", kind, store, dest, unit, qty, count, delta, owner]


def stock(events, cutoff="2026-11-30", openings=None):
    return reconstruct(movement_history(events), cutoff, openings or {}, "шт")


class StockHistoryTests(unittest.TestCase):
    def setUp(self):
        self.anchor = event("inventarization", 8, "2026-11-01", count=10)

    def test_uses_physical_stock_and_inclusive_movements_then_checks_following_opening(self):
        docs = [event("cash", 15, "2026-10-28"), self.anchor, event("in", 5), event("cash", 4),
                event("back", 1), event("out", 2), event("comming", 3), event("back_from_provider", 1),
                event("writeoff", 2), event("cash", 3, "2026-12-01")]
        self.assertEqual(stock(docs), (10, REBUILT))
        self.assertEqual(stock(docs[::-1], openings={"a": ("2026-12-06", D(7))}), (10, MATCH))
        self.assertEqual(stock(docs, openings={"a": ("2026-12-06", D(8))}), (None, DISPUTED))
        self.assertEqual(stock(docs, openings={"a": ("2026-12-01", D(8))}), (10, REBUILT))

    def test_future_inventory_checks_but_does_not_create_or_change_earlier_quantity(self):
        count = event("inventarization", 10, "2026-12-01", count=13)
        self.assertEqual(stock([count]), (None, MISSING))
        self.assertEqual(stock([self.anchor, count]), (10, MATCH))
        self.assertEqual(stock([self.anchor, count], "2026-12-01"), (13, REBUILT))
        self.assertEqual(stock([self.anchor, event("cash", 10)]), (0, REBUILT))
        self.assertEqual(stock([self.anchor, event("cash", 11)]), (None, DISPUTED))

    def test_warehouse_transfers_balance_both_sides_or_withhold_total(self):
        transfer = event("move", 4, dest="b")
        self.assertEqual(stock([self.anchor, transfer]), (None, MISSING))
        other = event("inventarization", 0, "2026-11-02", "b", count=3)
        self.assertEqual(stock([self.anchor, other, transfer, event("cash", 1, store="b")]), (12, REBUILT))
        self.assertEqual(stock([self.anchor, event("move", 1)]), (None, MISSING))

    def test_rejects_unusable_lines_units_and_conflicting_counts(self):
        for invalid in (event("cash", None), event("cash", 1, unit="301"), event("correct", 1),
                        event("out", 2, "2026-11-01")):
            self.assertEqual(stock([self.anchor, invalid]), (None, MISSING))
        corrupt = event("inventarization", 1, count=3)
        corrupt[8] = 7
        self.assertEqual(stock([self.anchor, corrupt]), (None, MISSING))

    def test_different_organization_needs_a_matching_physical_count(self):
        self.assertEqual(stock([self.anchor, event("inventarization", 10, "2026-12-02", count=3, owner="b")]),
                         (None, DISPUTED))
        self.assertEqual(stock([self.anchor, event("inventarization", 0, "2026-12-02", count=10, owner="b")]),
                         (10, MATCH))

    def test_preserve_native_and_do_not_backfill_an_unbalanced_ledger(self):
        rows = [dict(id="a", first_day=date(2024, 1, 1), current_qty=4, prior_qty=0, verified=True),
                dict(id="b", first_day=date(2026, 12, 1), current_qty=1, prior_qty=None, verified=False)]
        catalog = {k: dict(navkolo_id="dntrade-code:" + k) for k in ("a", "b")}
        result = historical_closings(None, catalog, rows, PERIODS, "2026-12-01")
        self.assertEqual(result[0]["current_qty"], 4)
        self.assertEqual(result[0]["prior_qty"], 0)
        self.assertIsNone(result[1]["current_qty"])
        self.assertEqual(result[1]["prior_qty_status"], DISPUTED)


def sale(amount, cost=None, estimate=None, refund=False):
    return dict(amount=D(amount), cost=cost, estimate=estimate, qty=D(1), refund=refund)


class EstimatedMarginTests(unittest.TestCase):
    def test_covered_only_and_weighted_subtotals(self):
        a, b = Figures(), Figures()
        a.add(sale(100, estimate=D(40)))
        a.add(sale(50))
        b.add(sale(300, cost=D(120)))
        b.add(sale(100, cost=D(80), refund=True))
        self.assertEqual(a.estimate(), (D(".6"), D(100)/150, "Частково"))
        self.assertIsNone(a.metrics(10)[3])
        total = summarize([a, b], False)
        self.assertEqual(total.sales, 350)
        self.assertEqual(total.estimate(), (1-D(80)/300, D(500)/550, "Частково"))
        self.assertIsNone(total.stock)
        self.assertIsNone(total.metrics(10)[3])

    def test_zero_margin_is_numeric_and_zero_sales_are_undefined(self):
        a = Figures()
        a.add(sale(150, estimate=D(150)))
        self.assertEqual(a.estimate(), (0, 1, "Розрахунок"))
        a.add(sale(150, estimate=D(150), refund=True))
        self.assertIsNone(a.estimate()[0])
        self.assertIsNone(Figures().estimate()[1])

    def test_costs_match_exact_document_and_location_without_mutating_snapshot(self):
        line = dict(store="w", product={"code": "001"}, unit="2009", quantity=1, total=20, derived_cost=D(12))
        doc = dict(id="d", account="valko-dntrade", org="o", day=date(2026, 1, 1), kind="cash",
                   status="active", lines=[line])
        f = dict(sale(20), doc="d", origin="accounting", day="2026-01-01", code="001", product="p",
                 org="org", store="valko-dntrade/store/w", unit="шт")
        refs = {("valko-dntrade", "organization", "o"): "org"}
        result = match_costs([f, dict(f, store="other"), dict(f, org="other"), dict(f, cost=8)], [doc], refs)
        self.assertEqual([x["estimate"] for x in result], [12, None, None, None])
        self.assertIsNone(f["estimate"])
        doc["lines"].append(dict(line, derived_cost=D(10)))
        self.assertIsNone(match_costs([f], [doc], refs)[0]["estimate"])

    def test_export_numbers_quality_periods_and_no_colored_fills(self):
        a = Figures(stock=D(0), stock_status=MATCH)
        b = Figures(stock=D(2), stock_status=REBUILT)
        a.add(sale(100, estimate=D(60)))
        b.add(sale(100, estimate=D(80)))
        cells = displayed_values((a, b), (334, 334))
        self.assertEqual(cells[6:11], [D(".4"), D(".2"), 20, 1, 1])
        self.assertEqual(cells[13:18], [0, 2, -1, MATCH, REBUILT])
        content = workbook({"A": [("Тест", "001", "007", "шт", a, b)]}, PERIODS, summarize)
        with ZipFile(BytesIO(content)) as z:
            ns = "{http://schemas.openxmlformats.org/spreadsheetml/2006/main}"
            styles = ElementTree.fromstring(z.read("xl/styles.xml"))
            self.assertEqual(styles.findall(f".//{ns}patternFill[@patternType='solid']"), [])
            xml = ElementTree.fromstring(z.read("xl/worksheets/sheet1.xml"))
            for address, value in (("K6", ".4"), ("M7", "20"), ("R8", "0"), ("T8", "-1")):
                self.assertEqual(D(xml.find(f".//{ns}c[@r='{address}']/{ns}v").text), D(value))
