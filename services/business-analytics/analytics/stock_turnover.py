"""Turnover of catalog products with little or no stock available to the shop."""
from collections import defaultdict
from datetime import date, timedelta
from decimal import Decimal, ROUND_CEILING
import logging
from threading import Lock, Thread
from time import monotonic

from .dashboard import cached_dashboard, dashboard as _dashboard_impl
from .purchase_season import history, profiles
from .register import identifier
from .source import INVENTORY_UNITS, production
from .supplier_orders import DOCUMENTS, REGISTER, incoming_by_product, register_entries, schedule, unit_label
from .supplier_prices import RECEIPT_PRICES, index_receipts, latest_purchase, supplier_budget

logger = logging.getLogger(__name__)
dashboard = _dashboard_impl
FRESH_TTL = 300
STALE_TTL = 1800


THRESHOLD = 3
PAGE_SIZE = 25
PURCHASE_PAGE_SIZE = 100
SUPPLIER_PAGE_SIZE = 50
DEFAULT_COVER_DAYS = 14
COVER_OPTIONS = (7, DEFAULT_COVER_DAYS, 30)
CATALOG = """
SELECT p.id::text, p.navkolo_id AS external, p.sku, coalesce(nullif(p.display_name,''),p.name) AS name,
       p.category_id::text AS category,
       p.is_visible AND NOT p.is_archived AS visible, s.quantity AS on_hand, s.reserved_quantity AS reserved, u.unit,
       (s.warehouse_org_id IS NOT NULL OR s.warehouse_store_id IS NOT NULL) AS bound,
       lower(org.source_id) AS org,lower(store.source_id) AS store,
       s.warehouse_org_id::text AS native_org,s.warehouse_store_id::text AS native_store
FROM catalog.products p LEFT JOIN catalog.product_stock s ON s.product_id=p.id
LEFT JOIN accounting.references org ON org.id=s.warehouse_org_id AND org.source_account='valko-dntrade' AND org.kind='organization'
LEFT JOIN accounting.references store ON store.id=s.warehouse_store_id AND store.source_account='valko-dntrade' AND store.kind='store'
""" + INVENTORY_UNITS


def uncovered_gap(demand, available, days, cover_days, arrivals):
    balance, gap = available, Decimal(0)
    for offset, arriving in sorted(arrivals.items()):
        # Supply arrives before that day's demand, and cannot cover earlier shortages.
        if offset > 0:
            gap = max(gap, demand * offset - balance * days)
        balance += arriving
    return max(gap, demand * cover_days - balance * days)


def resolve_unit(stock_unit, sales):
    unit = unit_label(stock_unit)
    if unit:
        return unit, None
    if sales:
        units = {unit_label(p["salesUnit"]) for p in sales}
        named = units - {"catalog-base", ""}
        if len(named) == 1:
            # The stock report carries no unit for this product, and every sale names the same one.
            # The demand forecast already treats a product with one sales unit as stocked in it.
            return next(iter(named)), "sales"
    return "", None


def purchase_plan(sales, known, stock_unit, available, days, cover_days, arrivals=(), possible=(), factor=1):
    net = sum((p["net"] for p in sales), Decimal(0))
    priced = known and net > 0 and all(p["profit"] is not None for p in sales)
    profit = sum(p["profit"] for p in sales) if priced else None
    unit = unit_label(stock_unit)
    plan = dict(unit=unit or None, unitSource=None, dailyRate=None, stockDays=None, needBeforeIncoming=None, need=None, minimumNeed=None,
                buyQuantity=None, priorityProfit=None, margin=profit / net if priced else None, purchaseStatus="sales")
    if not known:
        return plan
    if sales:
        units = {unit_label(p["salesUnit"]) for p in sales}
        inferred, source = resolve_unit(stock_unit, sales)
        if not unit and inferred:
            unit = inferred
            plan["unitSource"] = source
        if "catalog-base" in units:
            units.remove("catalog-base")
            units.add(unit or "од")
        if units != {unit or "од"}:
            return dict(plan, purchaseStatus="units")
        unit = units.pop()
        if not unit:
            return dict(plan, purchaseStatus="units")
    quantity = sum((p["netQuantity"] for p in sales), Decimal(0))
    observed = max(0, quantity)
    demand = observed * factor
    plan.update(unit=unit or None, dailyRate=observed / Decimal(days))
    if demand > 0:
        plan["stockDays"] = max(0, available) * days / demand
    # Compare in unit-days before division to keep exact integer boundaries when rounding up.
    gross_gap = max(Decimal(0), demand * cover_days - available * days)
    scheduled = dict(arrivals)
    gap = uncovered_gap(demand, available, days, cover_days, scheduled)
    # "од" stands for a unit that neither the stock report nor a sale names: order it in whole units.
    step = Decimal(1) if unit in ("шт", "од") else Decimal(".001")
    need = (gap / (days * step)).to_integral_value(rounding=ROUND_CEILING) * step
    plan["needBeforeIncoming"] = (gross_gap / (days * step)).to_integral_value(rounding=ROUND_CEILING) * step
    plan["need"] = need
    # An unconvertible quantity could cover all demand from its possible arrival day.
    for offset, qty in possible:
        scheduled[offset] = scheduled.get(offset, 0) + (qty if qty is not None else plan["needBeforeIncoming"])
    certain_gap = uncovered_gap(demand, available, days, cover_days, scheduled) if possible else gap
    minimum = (certain_gap / (days * step)).to_integral_value(rounding=ROUND_CEILING) * step
    plan["minimumNeed"] = minimum
    if not demand:
        return dict(plan, purchaseStatus="reserves" if need > 0 else "no-demand")
    if not need:
        return dict(plan, purchaseStatus="incoming" if gross_gap > 0 else "covered")
    if not minimum:
        return dict(plan, purchaseStatus="supply-review")
    if net <= 0 or (priced and profit <= 0):
        return dict(plan, purchaseStatus="price")
    if not priced:
        return dict(plan, purchaseStatus="cost")
    # At the observed turnover share and margin, value only the demand the stock cannot cover.
    uncovered = min(certain_gap, demand * cover_days)
    return dict(plan, purchaseStatus="buy", buyQuantity=minimum, priorityProfit=profit * uncovered / (days * observed))


def _evaluate_catalog(report, catalog, cover_days=DEFAULT_COVER_DAYS, supplier_docs=(), register=None, receipt_prices=(), season_profiles=None,
                      today=None):
    catalog = list(catalog)
    by_id = {p["id"]: p for p in catalog}
    by_external = defaultdict(set)
    for p in catalog:
        external = identifier(p["external"])
        if external:
            by_external[external].add(p["id"])
    # The sales period ends before the day of the plan; deliveries and prices are judged on that day.
    today = today or date.fromisoformat(report["through"])
    incoming, source = incoming_by_product(supplier_docs, register or {}, by_external)
    receipts = index_receipts(receipt_prices, by_id, by_external)
    seasons = season_profiles(by_id, by_external) if season_profiles else {}

    matched = defaultdict(list)
    ambiguous = set()
    for product in report["products"]:
        cid = identifier(product.get("catalogId"))
        if cid and cid in by_id:
            matched[cid].append(product)
            continue
        ref, code = identifier(product.get("productRef")), identifier(product.get("code"))
        if product["account"] == "polivalko-native":
            if ref in by_id:
                matched[ref].append(product)
        elif product["account"] == "valko-dntrade":
            code_ids = by_external.get("dntrade-code:" + code, set()) if code else set()
            candidates = code_ids | by_external.get(ref, set())
            if len(candidates) == 1:
                matched[next(iter(candidates))].append(product)
            elif candidates:
                ambiguous.update(candidates)

    incomplete_ids = set()
    for item_ref in report.get("incompleteProductRefs") or ():
        cid = identifier(item_ref.get("catalogId"))
        if cid and cid in by_id:
            incomplete_ids.add(cid)
            continue
        ref, code = identifier(item_ref.get("productRef")), identifier(item_ref.get("code"))
        if item_ref.get("account") == "polivalko-native":
            if ref in by_id:
                incomplete_ids.add(ref)
        elif item_ref.get("account") == "valko-dntrade":
            code_ids = by_external.get("dntrade-code:" + code, set()) if code else set()
            incomplete_ids.update(code_ids | by_external.get(ref, set()))

    period_net = report["current"]["net"]
    rows = []
    all_rows = []
    for p in catalog:
        if not p["visible"] or p["on_hand"] is None or p["reserved"] is None:
            continue
        available = p["on_hand"] - p["reserved"]
        external = identifier(p["external"])
        imported = external.startswith("dntrade-code:") and len(external) > len("dntrade-code:")
        identified = p["id"] in matched or (imported and len(by_external[external]) == 1)
        known = identified and p["id"] not in ambiguous and p["id"] not in incomplete_ids
        sales = matched.get(p["id"], [])
        net = sum((item["net"] for item in sales), Decimal(0)) if known else None
        sold_qty = sum((item["netQuantity"] for item in sales), Decimal(0)) if known else None
        supply, arrivals, possible = schedule(incoming.get(p["id"], ()), p, today, cover_days)
        unit, _ = resolve_unit(p["unit"], sales if known else ())
        season = (seasons.get(("product", p["id"], unit)) or seasons.get(("category", p.get("category"), unit))) if unit else None
        plan = purchase_plan(sales, known, p["unit"], available, report["days"], cover_days, arrivals.items(), possible.items(),
                             season["factor"] if season else 1)
        stock_days = plan["stockDays"]
        low_or_risk = available <= THRESHOLD or (stock_days is not None and stock_days < cover_days)
        upcoming = seasons.get(("upcoming", p["id"], unit)) if unit else None
        if upcoming and plan["purchaseStatus"] == "no-demand":
            gap = uncovered_gap(upcoming["rate"], available, 1, cover_days, arrivals)
            if gap > 0:
                plan.update(purchaseStatus="season-review", historicalDemand=upcoming["rate"] * cover_days,
                            historicalSeasons=upcoming["years"])
        purchase = latest_purchase(receipts.get(p["id"]), plan["unit"], plan["buyQuantity"])
        entry = dict(id=p["id"], name=p["name"], sku=p["sku"], onHand=p["on_hand"], reserved=p["reserved"],
                     available=available, net=net, share=net/period_net if net is not None and period_net>0 else None,
                     supply=supply, season=season, lastPurchase=purchase, **plan)
        all_rows.append(dict(entry, soldQty=sold_qty))
        if low_or_risk:
            rows.append(entry)
    rows.sort(key=lambda r: (r["net"] is None, -(r["net"] or 0), r["available"], r["name"], r["id"]))
    all_rows.sort(key=lambda r: (r["net"] is None, -(r["net"] or 0), r["available"], r["name"], r["id"]))
    known = [r["net"] for r in rows if r["net"] is not None]
    subtotal = sum(known, Decimal(0)) if known or not rows else None
    out = sum(r["available"] <= 0 for r in rows)
    result = dict(start=report["start"], through=report["through"], asOf=str(today), periodNet=period_net, threshold=THRESHOLD,
                  coverDays=cover_days, buyCount=sum(r["purchaseStatus"] == "buy" for r in rows),
                  incompleteSales=report["incompleteProducts"],
                  supplyReview=sum(r["purchaseStatus"] == "supply-review" for r in rows),
                  seasonal=season_profiles is not None, seasonalReview=sum(r["purchaseStatus"] == "season-review" for r in rows),
                  supplierSource=source, supplierBudget=supplier_budget(rows, today),
                  withOrders=sum(bool(r["supply"]["orders"]) for r in rows),
                  withDatedSupply=sum(r["supply"]["within"] > 0 for r in rows),
                  total=len(rows), outCount=out, lowCount=len(rows)-out, unknownCount=len(rows)-len(known),
                  net=subtotal, share=subtotal/period_net if subtotal is not None and period_net>0 else None, rows=rows)
    return result, all_rows


def exposure(report, catalog, cover_days=DEFAULT_COVER_DAYS, supplier_docs=(), register=None, receipt_prices=(), season_profiles=None,
             today=None):
    result, _ = _evaluate_catalog(report, catalog, cover_days, supplier_docs, register, receipt_prices, season_profiles, today)
    return result


_lock = Lock()
_cache = {}
_catalog_cache = {}
_profiles = {}
_stale_until = {}
_key_locks = {}
_refreshing = set()


def clear_cache():
    with _lock:
        _cache.clear()
        _catalog_cache.clear()
        _profiles.clear()
        _stale_until.clear()
        _refreshing.clear()


def _compute_stock(through, days, cover_days, seasonal, refresh, report=None):
    sold_through = through - timedelta(days=1)
    cache_key = (days, cover_days, "seasonal") if seasonal else (days, cover_days)
    with production() as conn:
        def load_seasons(by_id, by_external):
            with _lock:
                saved = None if refresh else _profiles.get((days, cover_days))
            if saved and saved[0] == sold_through and saved[1] > monotonic():
                return saved[2]
            season_data = profiles(history(conn, sold_through, days, cover_days), by_id, by_external, days, cover_days)
            with _lock:
                _profiles[days, cover_days] = sold_through, monotonic() + 1800, season_data
            return season_data

        catalog_rows = list(conn.execute(CATALOG))
        if report is None:
            warm = None if refresh else cached_dashboard(sold_through, days)
            report = warm if warm is not None else dashboard(sold_through, days, refresh=refresh, conn=conn, catalog=catalog_rows)
        supplier_docs = list(conn.execute(DOCUMENTS, (through, through)))
        register = conn.execute(REGISTER, (through,)).fetchone()
        prices = conn.execute(RECEIPT_PRICES, (through,))
        result, all_rows = _evaluate_catalog(report, catalog_rows, cover_days, supplier_docs,
                                             register_entries(register["tables"]) if register else {}, prices,
                                             load_seasons if seasonal else None, today=through)
    now_mono = monotonic()
    with _lock:
        _cache[cache_key] = report, now_mono + FRESH_TTL, result
        _catalog_cache[cache_key] = all_rows
        _stale_until[cache_key] = now_mono + STALE_TTL
    return result, all_rows


def _background_refresh(through, days, cover_days, seasonal):
    cache_key = (days, cover_days, "seasonal") if seasonal else (days, cover_days)
    with _lock:
        key_lock = _key_locks.setdefault(cache_key, Lock())
    try:
        with key_lock:
            _compute_stock(through, days, cover_days, seasonal, refresh=True)
    except Exception as exc:  # noqa: BLE001 -- keep serving last good stock turnover on background refresh error.
        logger.warning("Background stock turnover refresh failed (%s)", type(exc).__name__)
    finally:
        with _lock:
            _refreshing.discard(cache_key)


def _cached_stock(through, days, cover_days, seasonal, refresh):
    sold_through = through - timedelta(days=1)
    cache_key = (days, cover_days, "seasonal") if seasonal else (days, cover_days)
    if dashboard is not _dashboard_impl:
        report = dashboard(sold_through, days, refresh=True) if refresh else dashboard(sold_through, days)
        with _lock:
            cached = None if refresh else _cache.get(cache_key)
            if cached is not None and cached[0] is report and cached[1] > monotonic():
                return cached[2], _catalog_cache.get(cache_key, cached[2]["rows"])
        with _lock:
            key_lock = _key_locks.setdefault(cache_key, Lock())
        with key_lock:
            with _lock:
                cached = None if refresh else _cache.get(cache_key)
            if cached is not None and cached[0] is report and cached[1] > monotonic():
                return cached[2], _catalog_cache.get(cache_key, cached[2]["rows"])
            return _compute_stock(through, days, cover_days, seasonal, refresh, report=report)
    now_mono = monotonic()
    with _lock:
        cached = None if refresh else _cache.get(cache_key)
        if cached is not None and cached[2].get("asOf") == str(through):
            if cached[1] > now_mono:
                return cached[2], _catalog_cache.get(cache_key, cached[2]["rows"])
            if _stale_until.get(cache_key, 0) > now_mono:
                if cache_key not in _refreshing:
                    _refreshing.add(cache_key)
                    Thread(target=_background_refresh, args=(through, days, cover_days, seasonal),
                           daemon=True, name="stock-turnover-swr").start()
                return cached[2], _catalog_cache.get(cache_key, cached[2]["rows"])
        key_lock = _key_locks.setdefault(cache_key, Lock())
    with key_lock:
        if not refresh:
            with _lock:
                cached = _cache.get(cache_key)
                if cached is not None and cached[2].get("asOf") == str(through) and cached[1] > monotonic():
                    return cached[2], _catalog_cache.get(cache_key, cached[2]["rows"])
        return _compute_stock(through, days, cover_days, seasonal, refresh)


def stock_page(through, days, page, stock, search, cover_days=DEFAULT_COVER_DAYS, sort="turnover", seasonal=False, refresh=False):
    # Today's sales are not finished. Counted as a whole day they would lower a 7-day rate, and the
    # purchase need with it, by up to a seventh until closing time.
    result, _ = _cached_stock(through, days, cover_days, seasonal, refresh)
    term = search.casefold().strip()
    searched = [r for r in result["rows"] if term in r["name"].casefold() or term in r["sku"].casefold()]
    # The filter labels count what the search leaves; the turnover header above them keeps every product.
    counts = dict(all=len(searched), buy=sum(r["purchaseStatus"] == "buy" for r in searched),
                  supplyReview=sum(r["purchaseStatus"] == "supply-review" for r in searched),
                  seasonReview=sum(r["purchaseStatus"] == "season-review" for r in searched),
                  ordered=sum(bool(r["supply"]["orders"]) for r in searched),
                  out=sum(r["available"] <= 0 for r in searched), low=sum(r["available"] > 0 for r in searched))
    filtered = [r for r in searched
                if stock == "all" or (stock in ("buy", "season-review", "supply-review") and r["purchaseStatus"] == stock)
                or (stock == "ordered" and r["supply"]["orders"])
                or (stock == "low" and r["available"] > 0) or (stock == "out" and r["available"] <= 0)]
    if sort == "purchase":
        priority = {"buy": 0, "supply-review": 1, "season-review": 1, "reserves": 1, "cost": 2, "price": 3,
                    "units": 4, "sales": 4, "covered": 5, "incoming": 5, "no-demand": 6}
        # The existing turnover order breaks ties and orders positions requiring review.
        filtered.sort(key=lambda r: (priority[r["purchaseStatus"]], -(r["priorityProfit"] or 0)))
    page_size = PURCHASE_PAGE_SIZE if stock == "buy" else PAGE_SIZE
    page = min(page, max(1, (len(filtered) + page_size - 1) // page_size))
    return dict(result, counts=counts, matches=len(filtered), page=page, pageSize=page_size,
                rows=filtered[(page-1)*page_size:page*page_size])


def _supplier_key(row):
    purchase = row.get("lastPurchase") or {}
    if purchase.get("supplier") and purchase.get("supplierId"):
        return purchase["supplierId"], purchase["supplier"]
    if purchase.get("supplier"):
        return "name:" + purchase["supplier"].casefold(), purchase["supplier"]
    return "__none__", None


def _matches_stock_filter(row, stock):
    if stock == "all":
        return True
    if stock in ("buy", "season-review", "supply-review"):
        return row["purchaseStatus"] == stock
    if stock == "out":
        return row["available"] <= 0
    if stock == "low":
        return 0 < row["available"] <= THRESHOLD
    if stock == "in-stock":
        return row["available"] > THRESHOLD
    return True


def supplier_stock_page(through, days, page=1, supplier="", stock="all", search="", cover_days=DEFAULT_COVER_DAYS,
                        sort="purchase", seasonal=True, refresh=False):
    result, all_rows = _cached_stock(through, days, cover_days, seasonal, refresh)
    term = search.casefold().strip()
    groups = {}
    for row in all_rows:
        sid, sname = _supplier_key(row)
        group = groups.setdefault(sid, dict(
            id=sid, name=sname, productCount=0, inStockCount=0, lowCount=0, outCount=0,
            buyCount=0, seasonReviewCount=0, buyAmount=Decimal(0), unpriced=0,
            periodNet=Decimal(0), periodUnits=Decimal(0), lastReceiptDay=None, _rows=[],
        ))
        group["_rows"].append(row)
        group["productCount"] += 1
        if row["available"] <= 0:
            group["outCount"] += 1
        elif row["available"] <= THRESHOLD:
            group["lowCount"] += 1
        else:
            group["inStockCount"] += 1
        if row["purchaseStatus"] == "buy":
            group["buyCount"] += 1
            amount = (row.get("lastPurchase") or {}).get("amount")
            if amount is None:
                group["unpriced"] += 1
            else:
                group["buyAmount"] += amount
        elif row["purchaseStatus"] == "season-review":
            group["seasonReviewCount"] += 1
        if row["net"] is not None:
            group["periodNet"] += row["net"]
        if row["soldQty"] is not None and row["soldQty"] > 0:
            group["periodUnits"] += row["soldQty"]
        day = (row.get("lastPurchase") or {}).get("day")
        if day and (group["lastReceiptDay"] is None or day > group["lastReceiptDay"]):
            group["lastReceiptDay"] = day

    suppliers_list = []
    for g in groups.values():
        supplier_match = not term or (g["name"] and term in g["name"].casefold())
        matching_rows = g["_rows"] if supplier_match else [
            r for r in g["_rows"] if term in r["name"].casefold() or term in (r["sku"] or "").casefold()
        ]
        if term and not matching_rows:
            continue
        suppliers_list.append((g, matching_rows))

    suppliers_list.sort(key=lambda pair: (
        pair[0]["id"] == "__none__",
        -pair[0]["buyAmount"],
        -pair[0]["buyCount"],
        -pair[0]["periodNet"],
        -pair[0]["productCount"],
        pair[0]["name"] or "",
    ))

    selected_id = supplier.strip()
    selected_rows = []
    if selected_id:
        for g, mrows in suppliers_list:
            if g["id"] == selected_id:
                selected_rows = mrows
                break
    elif suppliers_list:
        selected_id = suppliers_list[0][0]["id"]
        selected_rows = suppliers_list[0][1]

    counts = dict(
        all=len(selected_rows),
        buy=sum(r["purchaseStatus"] == "buy" for r in selected_rows),
        seasonReview=sum(r["purchaseStatus"] == "season-review" for r in selected_rows),
        supplyReview=sum(r["purchaseStatus"] == "supply-review" for r in selected_rows),
        out=sum(r["available"] <= 0 for r in selected_rows),
        low=sum(0 < r["available"] <= THRESHOLD for r in selected_rows),
        inStock=sum(r["available"] > THRESHOLD for r in selected_rows),
    )

    filtered = [r for r in selected_rows if _matches_stock_filter(r, stock)]
    if sort == "purchase":
        priority = {"buy": 0, "supply-review": 1, "season-review": 1, "reserves": 1, "cost": 2, "price": 3,
                    "units": 4, "sales": 4, "covered": 5, "incoming": 5, "no-demand": 6}
        filtered.sort(key=lambda r: (priority[r["purchaseStatus"]], -(r["priorityProfit"] or 0), -(r["net"] or 0), r["name"]))
    elif sort == "stock":
        filtered.sort(key=lambda r: (r["available"], -(r["net"] or 0), r["name"]))
    else:
        filtered.sort(key=lambda r: (r["net"] is None, -(r["net"] or 0), r["available"], r["name"]))

    page = min(page, max(1, (len(filtered) + SUPPLIER_PAGE_SIZE - 1) // SUPPLIER_PAGE_SIZE))
    page_rows = filtered[(page - 1) * SUPPLIER_PAGE_SIZE : page * SUPPLIER_PAGE_SIZE]
    supplier_summaries = [{k: v for k, v in g.items() if k != "_rows"} for g, _ in suppliers_list]

    return dict(
        start=result["start"],
        through=result["through"],
        asOf=result["asOf"],
        days=days,
        coverDays=cover_days,
        seasonal=result["seasonal"],
        periodNet=result["periodNet"],
        threshold=THRESHOLD,
        incompleteSales=result["incompleteSales"],
        supplierBudget=result["supplierBudget"],
        summary=dict(
            supplierCount=sum(1 for g in groups.values() if g["id"] != "__none__"),
            totalProducts=len(all_rows),
            buyCount=sum(g["buyCount"] for g in groups.values()),
            seasonReviewCount=sum(g["seasonReviewCount"] for g in groups.values()),
            buyAmount=sum((g["buyAmount"] for g in groups.values()), Decimal(0)),
            outCount=sum(g["outCount"] for g in groups.values()),
            lowCount=sum(g["lowCount"] for g in groups.values()),
            inStockCount=sum(g["inStockCount"] for g in groups.values()),
        ),
        suppliers=supplier_summaries,
        selectedSupplier=selected_id or None,
        counts=counts,
        matches=len(filtered),
        page=page,
        pageSize=SUPPLIER_PAGE_SIZE,
        products=page_rows,
    )
