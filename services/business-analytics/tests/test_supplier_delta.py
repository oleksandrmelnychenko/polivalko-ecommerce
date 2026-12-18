import unittest
from datetime import date
from decimal import Decimal as D
from io import BytesIO
from xml.etree import ElementTree
from zipfile import ZipFile

from analytics.supplier_delta import comparison, export, summarize
from analytics.supplier_workbook import values, workbook


PERIODS = [(date(y, 1, 1), date(y, 11, 30)) for y in (2026, 2025)]


def fact(year, total, qty, refund=False, product="a", unit="шт"):
    return dict(day=f"{year}-11-30", product=product, unit=unit, amount=D(total), qty=D(qty),
                cost=D(total) / 2, refund=refund, name=product)


def receipt(year, price):
    return dict(day=date(year, 1, 1), account="polivalko-native", ref="a", doc=str(year),
                partner=str(year), supplier=f"Фірма {year}", number="N", unit="шт", qty=D(1), amount=D(price))


def example():
    catalog = {"a": dict(id="a", code="001", sku="001", article="0012", name="=1+2", unit="шт")}
    sales = [fact(2026, 150, 3), fact(2026, 50, 1, refund=True), fact(2025, 80, 2), fact(2024, 999, 2),
             fact(2025, 200, 1, product="b", unit="кг")]
    return comparison(sales, PERIODS, catalog, [dict(id="a", current_qty=D(4), prior_qty=D(3))],
                      [[receipt(2026, 10)], [receipt(2025, 8)]], [])


class SupplierDeltaTests(unittest.TestCase):
    def test_selected_supplier_both_years_but_historical_cost_at_each_date(self):
        groups = example()
        self.assertEqual(set(groups), {"Фірма 2026", "Без постачальника"})
        row = groups["Фірма 2026"][0]
        self.assertEqual(row[:4], ("=1+2", "001", "0012", "шт"))
        cells = values(row[4:], (334, 334))
        self.assertEqual(cells[:12], [100, 80, D(".25"), 2, 2, 0, 50, 40, D(".25"), D(".5"), D(".5"), 0])
        self.assertEqual(cells[15:17], [40, 24])
        self.assertEqual(groups["Без постачальника"][0][5].sales, 200)

    def test_manual_link_zero_base_and_unknown_cost(self):
        catalog = {"a": dict(id="a", name="Товар")}
        sale = dict(fact(2026, 30, 1), cost=None)
        link = dict(product="a", supplier="Тест", supplier_key="s", day=date(2026, 2, 1))
        groups = comparison([sale], PERIODS, catalog, [], [[], []], [link])
        row = groups["Тест"][0]
        cells = values(row[4:], (334, 334))
        self.assertEqual(cells[:3], [30, 0, None])
        self.assertIsNone(cells[9])
        self.assertIsNone(cells[12])

    def test_mixed_units_do_not_add_and_excel_rows_are_collapsed(self):
        groups = example()
        mixed = summarize([r[5] for rows in groups.values() for r in rows], False)
        self.assertEqual(mixed.sales, 280)
        self.assertIsNone(mixed.qty)
        with ZipFile(BytesIO(workbook(groups, PERIODS, summarize))) as z:
            xml = ElementTree.fromstring(z.read("xl/worksheets/sheet1.xml"))
            ns = "{http://schemas.openxmlformats.org/spreadsheetml/2006/main}"
            self.assertEqual(xml.find(f"{ns}sheetPr/{ns}outlinePr").get("summaryBelow"), "0")
            rows = xml.findall(f"{ns}sheetData/{ns}row")
            self.assertEqual(sum(r.get("collapsed") == "1" for r in rows), 2)
            self.assertEqual(sum(r.get("hidden") == "1" and r.get("outlineLevel") == "1" for r in rows), 2)
            self.assertEqual(xml.findall(f".//{ns}f"), [])
            self.assertEqual(xml.find(f".//{ns}c[@r='F6']/{ns}v").text, "280")

    def test_dates_are_not_silently_shortened(self):
        with self.assertRaisesRegex(ValueError, "до 30.11.2026"):
            export({"asOf": "2026-11-30"}, {"analysis": "supplier-delta", "from": "2026-01-01", "to": "2026-12-01"})
