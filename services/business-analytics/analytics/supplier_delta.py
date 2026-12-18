"""Supplier / article comparison, using the same sales register and closing supplier as the dashboard."""
import base64
from collections import defaultdict
from dataclasses import dataclass
from datetime import date
from decimal import Decimal

from .register import identifier, unit_label
from .reports import prev_year, window
from .source import INVENTORY_UNITS, STOCK_MOVEMENTS, has_purchase_lines, production
from .supplier_costs import estimated_facts
from .supplier_history import LEDGER, MATCH, MISSING, DISPUTED, REBUILT, historical_closings
from .supplier_links import read_links
from .supplier_prices import RECEIPT_PRICES, RECEIPT_PRICES_PROJECTED, index_receipts, latest_purchase
from .suppliers import UNASSIGNED, build_index
from .supplier_workbook import workbook

CATALOG = """
SELECT p.id::text, p.navkolo_id, p.sku, coalesce(nullif(p.display_name,''),p.name) AS name, u.unit,
       CASE WHEN left(lower(p.navkolo_id),13)='dntrade-code:' THEN substr(p.navkolo_id,14)
            ELSE p.source_code END AS code,
       a.article
FROM catalog.products p
LEFT JOIN LATERAL (
    SELECT trim(value) AS article FROM catalog.product_attributes
    WHERE product_id=p.id AND lower(trim(name))='артикул dntrade' AND trim(value)<>''
    ORDER BY sort_order, id LIMIT 1
) a ON true
""" + INVENTORY_UNITS

# A missing opening balance or a mismatch at any location makes a historical total unreliable.
CLOSINGS = STOCK_MOVEMENTS + """, balances AS (
    SELECT org,store,product,sum(change) AS total,min(day) AS first_day,
           sum(change) FILTER (WHERE day<=%s) AS current_qty,
           sum(change) FILTER (WHERE day<=%s) AS prior_qty
    FROM movements GROUP BY org,store,product
)
SELECT coalesce(b.product,w.product_id)::text AS id, min(b.first_day) AS first_day,
       bool_and(b.total IS NOT DISTINCT FROM w.quantity) AS verified,
       sum(current_qty) AS current_qty, sum(prior_qty) AS prior_qty
FROM balances b FULL JOIN accounting.warehouse_stock w
  ON (w.org_id,w.store_id,w.product_id)=(b.org,b.store,b.product)
GROUP BY coalesce(b.product,w.product_id)
"""


@dataclass
class Figures:
    sales: Decimal = Decimal(0)
    qty: Decimal | None = Decimal(0)
    cost: Decimal | None = Decimal(0)
    stock: Decimal | None = None
    value: Decimal | None = None
    priced_sales: Decimal = Decimal(0)
    priced_cost: Decimal = Decimal(0)
    activity: Decimal = Decimal(0)
    covered: Decimal = Decimal(0)
    missing: int = 0
    estimated: int = 0
    stock_status: str = MISSING

    def add(self, fact):
        sign = -1 if fact["refund"] else 1
        self.sales += sign * fact["amount"]
        self.qty = None if self.qty is None or fact["qty"] is None else self.qty + sign * fact["qty"]
        self.cost = None if self.cost is None or fact["cost"] is None else self.cost + sign * fact["cost"]
        self.activity += abs(fact["amount"])
        cost = fact["cost"] if fact["cost"] is not None else fact.get("estimate")
        if cost is None:
            self.missing += 1
        else:
            self.estimated += int(fact["cost"] is None)
            self.priced_sales += sign * fact["amount"]
            self.priced_cost += sign * cost
            self.covered += abs(fact["amount"])

    def estimate(self):
        coverage = self.covered / self.activity if self.activity else None
        if not self.activity:
            return None, coverage, "Немає продажів"
        if self.priced_sales <= 0 or self.sales <= 0:
            return None, coverage, "Немає ціни" if not self.covered else "Немає бази"
        margin = 1 - self.priced_cost / self.priced_sales
        quality = "Частково" if self.missing else "Розрахунок" if self.estimated else LEDGER
        return margin, coverage, quality

    def metrics(self, days):
        price = self.sales / self.qty if self.qty and self.qty > 0 else None
        margin = 1 - self.cost / self.sales if self.sales > 0 and self.cost is not None else None
        months = (self.stock * days / self.qty / Decimal("30.4375")
                  if self.stock is not None and self.stock >= 0 and self.qty and self.qty > 0 else None)
        return self.sales, self.qty, price, margin, self.stock, self.value, months


def summarize(rows, same_unit):
    def total(field):
        values = [getattr(row, field) for row in rows]
        return sum(values) if None not in values else None

    statuses = {r.stock_status for r in rows}
    stock = total("stock") if same_unit else None
    if not same_unit:
        status = "Різні одиниці"
    elif stock is None:
        status = DISPUTED if DISPUTED in statuses else MISSING
    elif REBUILT in statuses:
        status = REBUILT
    else:
        status = MATCH if MATCH in statuses else LEDGER
    return Figures(total("sales"), total("qty") if same_unit else None, total("cost"),
                   stock, total("value"), priced_sales=total("priced_sales"), priced_cost=total("priced_cost"),
                   activity=total("activity"), covered=total("covered"), missing=total("missing"),
                   estimated=total("estimated"), stock_status=status)


def owner_index(options, groups):
    names = {item["value"]: item["label"] for item in options}
    by_id, archived = {}, {}
    for key, products in groups.items():
        if key != UNASSIGNED:
            by_id.update(dict.fromkeys(products.ids, key))
            archived.update(dict.fromkeys(products.archive, key))

    def owner(pid):
        account, sep, ref = pid.partition("/product/")
        key = archived.get(identifier(ref)) if sep and account == "valko-dntrade" else by_id.get(pid)
        return names[key or UNASSIGNED]

    return owner


def comparison(facts, periods, catalog, closings, receipts, links):
    owner = owner_index(*build_index(catalog.values(), receipts[0], links))
    external = defaultdict(set)
    for pid, item in catalog.items():
        if ref := identifier(item.get("navkolo_id")):
            external[ref].add(pid)
    prices = [index_receipts(lines, catalog, external) for lines in receipts]
    dates = [(str(start), str(end)) for start, end in periods]
    items, units = {}, defaultdict(set)
    for fact in facts:
        indices = [i for i, (start, end) in enumerate(dates) if start <= fact["day"] <= end]
        if not indices:
            continue
        pid = fact["product"]
        if pid not in catalog:
            catalog[pid] = fact
        unit = unit_label(fact.get("unit") or catalog[pid].get("unit"))
        units[pid].add(unit)
        pair = items.setdefault((pid, unit), (Figures(), Figures()))
        for i in indices:
            pair[i].add(fact)

    for row in closings:
        pid = row["id"]
        if pid not in catalog or (pid not in units and not (row["current_qty"] or row["prior_qty"])):
            continue
        unit = unit_label(catalog[pid].get("unit"))
        if not unit and len(units[pid]) == 1:
            unit = next(iter(units[pid]))
        if not unit and len(units[pid]) > 1:
            continue
        pair = items.setdefault((pid, unit), (Figures(), Figures()))
        for result, history, field in zip(pair, prices, ("current_qty", "prior_qty")):
            result.stock = row[field]
            result.stock_status = row.get(field + "_status", LEDGER if result.stock is not None else MISSING)
            if result.stock == 0:
                result.value = Decimal(0)
            elif result.stock is not None and unit:
                purchase = latest_purchase(history[pid], unit, result.stock)
                if purchase and not purchase["issue"]:
                    result.value = purchase["amount"]

    grouped = defaultdict(list)
    for (pid, unit), pair in items.items():
        item = catalog[pid]
        code = str(item.get("code") or "").strip()
        article = str(item.get("sku") or "").strip()
        if not article or article == code:
            article = item.get("article") or ""
        grouped[owner(pid)].append((item["name"], code, article if article != code else "", unit, *pair))
    return grouped


def export(snapshot, query):
    if set(query) != {"analysis", "from", "to"} or not query["from"] or not query["to"]:
        raise ValueError("Виберіть початок і кінець періоду")
    start, end = window(snapshot, query)
    if end != date.fromisoformat(query["to"]) or str(end) > snapshot["asOf"]:
        raise ValueError("Дані доступні до " + date.fromisoformat(snapshot["asOf"]).strftime("%d.%m.%Y"))
    periods = [(start, end), (prev_year(start), prev_year(end, closing=True))]
    with production() as conn:
        catalog = {row["id"]: row for row in conn.execute(CATALOG)}
        closings = conn.execute(CLOSINGS, (end, periods[1][1])).fetchall()
        closings = historical_closings(conn, catalog, closings, periods, snapshot["asOf"])
        facts = estimated_facts(conn, snapshot["facts"], periods)
        sql = RECEIPT_PRICES_PROJECTED if has_purchase_lines(conn) else RECEIPT_PRICES
        # The SQL projection returns only the latest receipts as of each cutoff.
        receipts = [conn.execute(sql, (cutoff,)).fetchall() for _, cutoff in periods]
        links = read_links(conn, end)
    groups = comparison(facts, periods, catalog, closings, receipts, links)
    if not groups:
        raise ValueError("За обидва періоди немає даних для експорту")
    content = workbook(groups, periods, summarize)
    if len(content) > 3_200_000:
        raise ValueError("Файл завеликий. Виберіть коротший період")
    return {"xlsx": base64.b64encode(content).decode("ascii")}
