"""Compare complete checkout baskets in the November–February season."""
from collections import defaultdict
from datetime import date, timedelta
from decimal import Decimal
from threading import Lock
from time import monotonic

from .invoices import BODY_ACTIVE, BODY_IN_HRYVNIA, INDEPENDENT_RECEIPTS
from .product_contribution import GROSS_REPORT, parse_profit
from .purchase_cost import ORG, STORE, UNIT, direct_cost, enrich_costs
from .register import number
from .source import production
from .weekly_offers import add_weekly_offers

SALES = f"""
WITH RECURSIVE cat_tree AS (
    SELECT id, name, parent_id, ARRAY[id::text] AS ancestor_ids, ARRAY[name::text] AS ancestors
    FROM catalog.categories WHERE parent_id IS NULL
    UNION ALL
    SELECT c.id, c.name, c.parent_id, ct.ancestor_ids || c.id::text, ct.ancestors || c.name::text
    FROM catalog.categories c JOIN cat_tree ct ON c.parent_id = ct.id
    WHERE NOT (c.id::text = ANY(ct.ancestor_ids))
), cat_by_id AS (
    SELECT lower(p.id::text) AS pid, c.name, ct.ancestors
    FROM catalog.products p JOIN catalog.categories c ON c.id=p.category_id
    LEFT JOIN cat_tree ct ON ct.id=c.id
), cat_by_navkolo AS (
    SELECT DISTINCT ON (lower(p.navkolo_id))
           lower(p.navkolo_id) AS ext_key, p.id, c.name, ct.ancestors
    FROM catalog.products p JOIN catalog.categories c ON c.id=p.category_id
    LEFT JOIN cat_tree ct ON ct.id=c.id
    WHERE p.navkolo_id IS NOT NULL
    ORDER BY lower(p.navkolo_id), p.id
), sales AS (
    SELECT d.id, d.day, d.source_account, d.entity_type, d.kind, d.status, d.currency, d.details, d.total, {ORG} AS org, d.native_store_id
    FROM accounting.documents d
""" + INDEPENDENT_RECEIPTS + f"""
    UNION ALL
    SELECT d.id, d.day, d.source_account, d.entity_type, d.kind, d.status, d.currency, d.details, d.total, {ORG} AS org, d.native_store_id
    FROM accounting.documents d
    WHERE d.entity_type='invoice' AND lower(btrim(d.kind)) IN ('out','3','sale','salesinvoice','outgoinginvoice','видаткова накладна','видаткованакладна')
      AND lower(btrim(d.status)) IN ('active','активна','активний','posted')
      AND lower(btrim(d.currency)) IN ('980','uah') AND {BODY_ACTIVE} AND {BODY_IN_HRYVNIA}
      AND coalesce(nullif(lower(btrim(d.details->>'type')),''),'out') IN ('out','3','sale','salesinvoice','outgoinginvoice','видаткова накладна','видаткованакладна')
      AND d.day >= %s AND d.day < %s
), lines AS (
    SELECT d.id, d.day, d.source_account, d.entity_type, d.kind, d.status, d.currency,
           d.details->>'type' AS raw_kind, d.details->>'status' AS raw_status, d.details->>'currency_iso' AS raw_currency,
           d.total, d.org, d.details->>'date' AS stamp,
           {STORE} AS store, {UNIT} AS unit,
           l#>>'{{product,id}}' AS product_id, l#>>'{{product,code}}' AS code,
           l->>'quantity' AS quantity, l->>'total' AS amount, l->>'cogs_total' AS cost,
           coalesce(
               nullif(l#>>'{{product,category,title}}',''),
               cat_native.name,
               CASE WHEN cat_dn_id.id IS NOT NULL AND (cat_dn_code.id IS NULL OR cat_dn_id.id <= cat_dn_code.id)
                    THEN cat_dn_id.name ELSE cat_dn_code.name END
           ) AS category,
           coalesce(
               cat_native.ancestors,
               CASE WHEN cat_dn_id.id IS NOT NULL AND (cat_dn_code.id IS NULL OR cat_dn_id.id <= cat_dn_code.id)
                    THEN cat_dn_id.ancestors ELSE cat_dn_code.ancestors END,
               ARRAY[nullif(l#>>'{{product,category,title}}','')]
           ) AS category_ancestors
    FROM sales d CROSS JOIN LATERAL jsonb_array_elements(
        CASE WHEN jsonb_typeof(d.details->'products')='array' THEN d.details->'products' ELSE '[]'::jsonb END
    ) l
    LEFT JOIN cat_by_id cat_native
      ON d.source_account='polivalko-native' AND cat_native.pid=lower(l#>>'{{product,id}}')
    LEFT JOIN cat_by_navkolo cat_dn_id
      ON d.source_account='valko-dntrade' AND cat_dn_id.ext_key=lower(l#>>'{{product,id}}')
    LEFT JOIN cat_by_navkolo cat_dn_code
      ON d.source_account='valko-dntrade' AND nullif(l#>>'{{product,code}}','') IS NOT NULL
     AND cat_dn_code.ext_key='dntrade-code:'||lower(l#>>'{{product,code}}')
), marked AS (
    SELECT l.*,
           bool_or(l.category='Грунти та добавки' OR 'Грунти та добавки' = ANY(l.category_ancestors))
               OVER (PARTITION BY l.id) AS has_soil
    FROM lines l
)
SELECT l.id::text, l.day, l.source_account AS account, l.entity_type, l.kind, l.status, l.currency,
       l.raw_kind, l.raw_status, l.raw_currency, l.total, l.category, l.category_ancestors,
       l.org, l.stamp, l.store, l.unit,
       l.product_id, l.code, l.quantity, l.amount, l.cost
FROM marked l WHERE l.has_soil ORDER BY l.day,l.id
"""

def season_bounds(year, today):
    start = date(year, 11, 1)
    if year < 2000 or start > today:
        raise ValueError("Невідомий сезон")
    return start, min(date(year + 1, 3, 1) - timedelta(days=1), today)


def enrich_native_costs(conn, rows, start):
    by_doc = defaultdict(list)
    for row in rows:
        if row.get("account") in ("polivalko-native", "valko-dntrade") and direct_cost({"cogs_total": row.get("cost")}) is None:
            by_doc[row["id"]].append(row)
    if not by_doc:
        return
    docs = []
    pairs = []
    for doc_rows in by_doc.values():
        first = doc_rows[0]
        native = first["account"] == "polivalko-native"
        lines = []
        for row in doc_rows:
            line = {
                "quantity": row.get("quantity"),
                "total": row.get("amount"),
                "cogs_total": row.get("cost"),
                "store": row.get("store"),
                "unit": row.get("unit") or ("catalog-base" if native else None),
                "product": {"id": row.get("product_id"), "code": row.get("code")},
            }
            lines.append(line)
            pairs.append((row, line))
        docs.append({
            "id": first["id"],
            "account": first["account"],
            "entity_type": first.get("entity_type") or "invoice",
            "kind": first.get("kind") or "out",
            "status": first.get("status") or ("posted" if native else "active"),
            "currency": first.get("currency") or "UAH",
            "raw_kind": first.get("raw_kind"),
            "raw_status": first.get("raw_status"),
            "raw_currency": first.get("raw_currency"),
            "day": first["day"],
            "org": first.get("org"),
            "stamp": first.get("stamp"),
            "lines": lines,
        })
    enrich_costs(conn, docs, start)
    for row, line in pairs:
        if line.get("derived_cost") is not None:
            row["cost"] = line["derived_cost"]


def summarize(rows, start, end, margins, margin_account, products=None):
    baskets = defaultdict(list)
    for row in rows:
        if products is None or products.matches(row["account"], row.get("product_id"), row.get("code")):
            baskets[row["id"]].append(row)

    def empty():
        return dict(count=0, sales=0, known=0, profit=0, estimated=0, estimatedProfit=0)

    weeks = {}
    day = start
    while day <= end:
        last = min(day + timedelta(days=6-day.weekday()), end)
        weeks[day - timedelta(days=day.weekday())] = dict(start=str(day), end=str(last), kit=empty(), soil=empty())
        day = last + timedelta(days=1)
    for lines in baskets.values():
        first = lines[0]
        total = number(first["total"])
        if products is not None:
            amounts = [number(row["amount"]) for row in lines]
            if None in amounts or not any(
                "Грунти та добавки" in (row.get("category"), *(row.get("category_ancestors") or ())) for row in lines
            ):
                continue
            total = sum(amounts)
        if total is None or total < 0:
            continue
        kit = any(
            row["category"] in ("Горщики", "Насіння")
            or bool({"Горщики", "Насіння"} & set(row.get("category_ancestors") or ()))
            for row in lines
        )
        group = weeks[first["day"] - timedelta(days=first["day"].weekday())]["kit" if kit else "soil"]
        group["count"] += 1
        group["sales"] += total
        amounts = [number(row["amount"]) for row in lines]
        if None in amounts or min(amounts) < 0 or sum(amounts) != total:
            continue
        raw_costs = [number(row["cost"]) for row in lines]
        costs = [c if c is not None and (c > 0 or (c == 0 and amt == 0)) else None for c, amt in zip(raw_costs, amounts)]
        if None not in costs and min(costs) >= 0:
            profit = total - sum(costs)
            group["known"] += 1
            group["profit"] += profit
        else:
            gains = [amount-cost if cost is not None and cost >= 0 else
                     amount*margins[row["code"]] if row["account"] == margin_account and row["code"] in margins else None
                     for row, amount, cost in zip(lines, amounts, costs)]
            if None in gains:
                continue
            profit = sum(gains)
        group["estimated"] += 1
        group["estimatedProfit"] += profit
    for week in weeks.values():
        for group in (week["kit"], week["soil"]):
            for numerator, denominator, key in (("sales","count","ticket"), ("profit","known","actual"),
                                                 ("estimatedProfit","estimated","estimate")):
                total = group.pop(numerator)
                group[key] = round(Decimal(total) / group[denominator], 2) if group[denominator] else None
    return list(reversed(weeks.values()))


_winter_lock = Lock()
_winter_cache: dict[tuple, tuple] = {}
_winter_key_locks: dict[tuple, Lock] = {}


def clear_cache():
    with _winter_lock:
        _winter_cache.clear()


def winter(year, today, refresh=False, products=None):
    start, end = season_bounds(year, today)
    cache_key = (year, today, products) if products is not None else (year, today)
    now_mono = monotonic()
    with _winter_lock:
        saved = None if refresh else _winter_cache.get(cache_key)
        if saved and saved[0] > now_mono:
            return saved[1]
        if cache_key not in _winter_key_locks and len(_winter_key_locks) >= 16:
            for stale_key in list(_winter_key_locks):
                if stale_key not in _winter_cache:
                    _winter_key_locks.pop(stale_key, None)
        key_lock = _winter_key_locks.setdefault(cache_key, Lock())
    with key_lock:
        if not refresh:
            with _winter_lock:
                saved = _winter_cache.get(cache_key)
                if saved and saved[0] > monotonic():
                    return saved[1]
        with production() as conn:
            raw = conn.execute(GROSS_REPORT, (today, str(today))).fetchone()
            try:
                reference = parse_profit(raw) if raw else {}
            except (ValueError, KeyError, TypeError):
                # The report only feeds the profit estimate. One that fails its control totals leaves
                # the estimate empty; it must not replace the whole season with an error.
                reference = {}
            margins = {p["code"]: p["margin"] for p in reference.get("products", []) if p["margin"] is not None}
            bounds = (start, end + timedelta(days=1))
            rows = list(conn.execute(SALES, (*bounds, *bounds)))
            enrich_native_costs(conn, rows, start)
            weeks = summarize(rows, start, end, margins, reference.get("account"), products)
            if products is None:
                add_weekly_offers(conn, weeks, start, end, today)
        result = dict(weeks=weeks, through=str(end), marginThrough=reference.get("through"))
        ttl = 1800 if end < today else 300
        with _winter_lock:
            if len(_winter_cache) >= 8 and cache_key not in _winter_cache:
                _winter_cache.pop(next(iter(_winter_cache)))
            _winter_cache[cache_key] = (monotonic() + ttl, result)
        return result
