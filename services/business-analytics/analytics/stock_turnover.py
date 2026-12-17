"""Turnover of catalog products with little or no stock available to the shop."""
from collections import OrderedDict, defaultdict
from datetime import date, timedelta
from decimal import Decimal, ROUND_CEILING
import logging
from threading import Lock, Thread
from time import monotonic

from .dashboard import cached_dashboard, dashboard as _dashboard_impl, prime_catalog_links
from .purchase_season import history, profiles
from .register import identifier
from .search_utils import build_category_tree, expand_category_filter, prepare_query, score_record, uk_sort_key
from .source import INVENTORY_UNITS, has_purchase_lines, production
from .supplier_links import apply_links, read_links
from .supplier_orders import DOCUMENTS, REGISTER, incoming_by_product, register_entries, schedule, unit_label
from .supplier_prices import RECEIPT_PRICES, RECEIPT_PRICES_PROJECTED, index_receipts, latest_purchase, receipt_supplier, supplier_budget, supplier_labels

logger = logging.getLogger(__name__)
dashboard = _dashboard_impl
FRESH_TTL = 300
STALE_TTL = 1800


THRESHOLD = 3
PAGE_SIZE = 25
PURCHASE_PAGE_SIZE = 100
SUPPLIER_PAGE_SIZE = 50
MAX_PAGE_SIZE = 200
DEFAULT_COVER_DAYS = 14
COVER_OPTIONS = (7, DEFAULT_COVER_DAYS, 30)

STOCK_SORTS = frozenset(
    {
        "purchase",
        "turnover",
        "relevance",
        "name_asc",
        "name_desc",
        "sku_asc",
        "sku_desc",
        "stock_desc",
        "stock_asc",
        "net_desc",
        "net_asc",
    }
)
SUPPLIER_STOCK_SORTS = STOCK_SORTS | {"stock"}

_PURCHASE_PRIORITY = {
    "buy": 0,
    "supply-review": 1,
    "season-review": 1,
    "reserves": 1,
    "cost": 2,
    "price": 3,
    "units": 4,
    "sales": 4,
    "covered": 5,
    "incoming": 5,
    "no-demand": 6,
}

CATALOG = """
WITH RECURSIVE cat_tree AS (
    SELECT id, name, parent_id, name::text AS path, ARRAY[id::text] AS ancestors
    FROM catalog.categories WHERE parent_id IS NULL
    UNION ALL
    SELECT c.id, c.name, c.parent_id, ct.path || ' / ' || c.name, ct.ancestors || c.id::text
    FROM catalog.categories c JOIN cat_tree ct ON c.parent_id = ct.id
    WHERE NOT (c.id::text = ANY(ct.ancestors))
)
SELECT p.id::text, p.navkolo_id AS external, p.sku, coalesce(nullif(p.display_name,''),p.name) AS name,
       p.name AS catalog_name, p.brand, p.variant_group, p.variant_label,
       p.category_id::text AS category, c.name AS category_name, c.parent_id::text AS category_parent_id,
       coalesce(ct.path, c.name) AS category_path, ct.ancestors AS category_ancestors,
       p.is_visible AND NOT p.is_archived AS visible, s.quantity AS on_hand, s.reserved_quantity AS reserved, u.unit,
       (s.warehouse_org_id IS NOT NULL OR s.warehouse_store_id IS NOT NULL) AS bound,
       lower(org.source_id) AS org,lower(store.source_id) AS store,
       s.warehouse_org_id::text AS native_org,s.warehouse_store_id::text AS native_store
FROM catalog.products p LEFT JOIN catalog.product_stock s ON s.product_id=p.id
LEFT JOIN catalog.categories c ON c.id=p.category_id
LEFT JOIN cat_tree ct ON ct.id=p.category_id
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
                      today=None, links=()):
    catalog = list(catalog)
    by_id = {}
    by_external = defaultdict(set)
    ext_by_pid = {}
    need_cat_fallback = False
    for p in catalog:
        pid = p["id"]
        by_id[pid] = p
        external = identifier(p.get("external"))
        ext_by_pid[pid] = external
        if external:
            by_external[external].add(pid)
        if not need_cat_fallback and p.get("category") and (not p.get("category_path") or not p.get("category_ancestors")):
            need_cat_fallback = True

    # Build Python fallback category hierarchy only when SQL cat_tree is not populated (e.g. unit tests)
    cat_names = {}
    cat_paths = {}
    cat_parents = {}
    if need_cat_fallback:
        cat_entries = [
            {
                "id": p.get("category"),
                "name": p.get("category_name") or p.get("category"),
                "parent_id": p.get("category_parent_id"),
            }
            for p in catalog
            if p.get("category")
        ]
        cat_names, _, cat_paths = build_category_tree(cat_entries)
        for entry in cat_entries:
            cid = entry["id"]
            if cid and (cid not in cat_parents or entry["parent_id"] is not None):
                cat_parents[cid] = entry["parent_id"]

    # Schedules start today. Receipts close with the sales period.
    today = today or date.fromisoformat(report["through"])
    incoming, source = incoming_by_product(supplier_docs, register or {}, by_external)
    # Sales attribution is global and closes yesterday. Inventory, incoming orders
    # and purchase prices remain scoped to the stock owner and warehouse.
    cutoff = date.fromisoformat(report["through"])
    receipt_prices = [r for r in receipt_prices if r["day"] <= cutoff]
    receipts = index_receipts(receipt_prices, by_id, by_external)
    history = index_receipts(receipt_prices, by_id, by_external,
                             respect_binding=False)
    assigned = {pid: receipt_supplier(entries) for pid, entries in history.items()}
    manual = apply_links(assigned, history, links, by_id)
    labels = supplier_labels({key: name for key, name in assigned.values() if key})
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
        external = ext_by_pid[p["id"]]
        imported = external.startswith("dntrade-code:") and len(external) > len("dntrade-code:")
        identified = p["id"] in matched or (imported and len(by_external[external]) == 1)
        known = identified and p["id"] not in ambiguous and p["id"] not in incomplete_ids
        sales = matched.get(p["id"], [])
        net = sum((item["net"] for item in sales), Decimal(0)) if known else None
        sold_qty = sum((item["netQuantity"] for item in sales), Decimal(0)) if known else None
        unit, _ = resolve_unit(p["unit"], sales if known else ())
        supply, arrivals, possible = schedule(incoming.get(p["id"], ()), p, today, cover_days, unit=unit)
        season = (seasons.get(("product", p["id"], unit)) or seasons.get(("category", p.get("category"), unit))) if unit else None
        plan = purchase_plan(sales, known, p["unit"], available, report["days"], cover_days, arrivals.items(), possible.items(),
                             season["factor"] if season else 1)
        stock_days = plan["stockDays"]
        upcoming = seasons.get(("upcoming", p["id"], unit)) if unit else None
        if upcoming and plan["purchaseStatus"] == "no-demand":
            gap = uncovered_gap(upcoming["rate"], available, 1, cover_days, arrivals)
            if gap > 0:
                plan.update(purchaseStatus="season-review", historicalDemand=upcoming["rate"] * cover_days,
                            historicalSeasons=upcoming["years"])
        low_or_risk = (available <= THRESHOLD or (stock_days is not None and stock_days < cover_days)
                       or plan["purchaseStatus"] == "season-review")
        purchase = latest_purchase(receipts.get(p["id"]), plan["unit"], plan["buyQuantity"])
        key, _ = assigned.get(p["id"], (None, None))
        if key or purchase:
            if p["id"] in manual or not purchase or purchase.get("supplierId") != key:
                # Never budget one supplier's order using a different supplier's price.
                last = manual.get(p["id"]) or max(r["day"] for r, _ in history[p["id"]])
                purchase = dict(day=str(last), documentId=None, number=None, unit=None, unitPrice=None,
                                amount=None, issue="price")
            purchase.update(supplierId=key, supplier=labels.get(key))

        cat_id = p.get("category")
        cat_name = p.get("category_name") or (cat_names.get(cat_id) if cat_id else None)
        cat_path = p.get("category_path") or (cat_paths.get(cat_id) if cat_id else None) or cat_name
        raw_ancestors = p.get("category_ancestors")
        if raw_ancestors:
            ancestors = list(raw_ancestors)
        elif cat_id:
            ancestors = []
            seen_anc = set()
            curr = cat_id
            while curr and curr not in seen_anc:
                seen_anc.add(curr)
                ancestors.append(curr)
                curr = cat_parents.get(curr)
            ancestors.reverse()
        else:
            ancestors = []

        entry = dict(
            id=p["id"],
            name=p.get("name") or "",
            sku=p.get("sku") or "",
            external=p.get("external") or "",
            catalogName=p.get("catalog_name") or "",
            brand=p.get("brand") or "",
            variantGroup=p.get("variant_group") or "",
            variantLabel=p.get("variant_label") or "",
            category=cat_id,
            categoryName=cat_name,
            categoryPath=cat_path,
            categoryAncestors=ancestors,
            onHand=p["on_hand"],
            reserved=p["reserved"],
            available=available,
            net=net,
            share=net / period_net if net is not None and period_net > 0 else None,
            supply=supply,
            season=season,
            lastPurchase=purchase,
            **plan,
        )
        all_rows.append(dict(entry, soldQty=sold_qty))
        if low_or_risk:
            rows.append(entry)

    rows.sort(key=lambda r: (r["net"] is None, -(r["net"] or Decimal(0)), r["available"], uk_sort_key(r["name"]), r["id"]))
    all_rows.sort(key=lambda r: (r["net"] is None, -(r["net"] or Decimal(0)), r["available"], uk_sort_key(r["name"]), r["id"]))
    known = [r["net"] for r in rows if r["net"] is not None]
    subtotal = sum(known, Decimal(0)) if known or not rows else None
    out = sum(r["available"] <= 0 for r in rows)
    low = sum(0 < r["available"] <= THRESHOLD for r in rows)
    result = dict(start=report["start"], through=report["through"], asOf=str(today), periodNet=period_net, threshold=THRESHOLD,
                  coverDays=cover_days, buyCount=sum(r["purchaseStatus"] == "buy" for r in rows),
                  incompleteSales=report["incompleteProducts"],
                  supplyReview=sum(r["purchaseStatus"] == "supply-review" for r in rows),
                  seasonal=season_profiles is not None, seasonalReview=sum(r["purchaseStatus"] == "season-review" for r in rows),
                  supplierSource=source, supplierBudget=supplier_budget(rows, today),
                  withOrders=sum(bool(r["supply"]["orders"]) for r in rows),
                  withDatedSupply=sum(r["supply"]["within"] > 0 for r in rows),
                  total=len(rows), outCount=out, lowCount=low, unknownCount=len(rows)-len(known),
                  net=subtotal, share=subtotal/period_net if subtotal is not None and period_net>0 else None, rows=rows)
    return result, all_rows


def exposure(report, catalog, cover_days=DEFAULT_COVER_DAYS, supplier_docs=(), register=None, receipt_prices=(), season_profiles=None,
             today=None):
    result, _ = _evaluate_catalog(report, catalog, cover_days, supplier_docs, register, receipt_prices, season_profiles, today)
    return result


_lock = Lock()
_base_compute_lock = Lock()
_cache = {}
_catalog_cache = {}
_base_cache = {}
_profiles = {}
_stale_until = {}
_key_locks = {}
_refreshing = set()
_cat_tree_cache: OrderedDict = OrderedDict()
_supplier_group_cache: OrderedDict = OrderedDict()


def clear_cache():
    with _lock:
        _cache.clear()
        _catalog_cache.clear()
        _base_cache.clear()
        _profiles.clear()
        _stale_until.clear()
        _refreshing.clear()
        _cat_tree_cache.clear()
        _supplier_group_cache.clear()


def _load_base_datasets(conn, through, refresh):
    now_mono = monotonic()
    if not refresh:
        with _lock:
            saved = _base_cache.get(through)
            if saved is not None and saved[0] > now_mono:
                return saved[1]
    with _base_compute_lock:
        if not refresh:
            with _lock:
                saved = _base_cache.get(through)
                if saved is not None and saved[0] > monotonic():
                    return saved[1]
        catalog_rows = list(conn.execute(CATALOG))
        prime_catalog_links(catalog_rows)
        supplier_docs = list(conn.execute(DOCUMENTS, (through, through)))
        receipt_sql = RECEIPT_PRICES_PROJECTED if has_purchase_lines(conn) else RECEIPT_PRICES
        prices = list(conn.execute(receipt_sql, (through - timedelta(days=1),)))
        bundle = (catalog_rows, supplier_docs, prices)
        with _lock:
            for old_day in [d for d in _base_cache if d != through]:
                _base_cache.pop(old_day, None)
            _base_cache[through] = (monotonic() + FRESH_TTL, bundle)
        return bundle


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

        catalog_rows, supplier_docs, prices = _load_base_datasets(conn, through, refresh)
        links = read_links(conn, sold_through)
        if report is None:
            warm = None if refresh else cached_dashboard(sold_through, days)
            report = warm if warm is not None else dashboard(sold_through, days, refresh=refresh, conn=conn, catalog=catalog_rows)
        result, all_rows = _evaluate_catalog(report, catalog_rows, cover_days, supplier_docs,
                                             {}, prices,
                                             load_seasons if seasonal else None, today=through, links=links)
    now_mono = monotonic()
    with _lock:
        old_entry = _cache.get(cache_key)
        if old_entry is not None:
            old_rows = old_entry[2].get("rows") if isinstance(old_entry[2], dict) else None
            if old_rows is not None:
                _cat_tree_cache.pop(id(old_rows), None)
        old_all = _catalog_cache.get(cache_key)
        if old_all is not None:
            _cat_tree_cache.pop(id(old_all), None)
            _supplier_group_cache.pop(id(old_all), None)
        _cache[cache_key] = report, now_mono + FRESH_TTL, result, links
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
    links = None
    with _lock:
        check_links = not refresh and cache_key in _cache
    if check_links:
        with production() as conn:
            links = read_links(conn, sold_through)
    now_mono = monotonic()
    with _lock:
        cached = None if refresh else _cache.get(cache_key)
        if cached is not None and cached[2].get("asOf") == str(through) and cached[3] == links:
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
                if cached is not None and cached[2].get("asOf") == str(through) and cached[3] == links and cached[1] > monotonic():
                    return cached[2], _catalog_cache.get(cache_key, cached[2]["rows"])
        return _compute_stock(through, days, cover_days, seasonal, refresh)


def _row_search_fields(row, extra_fields=()):
    purchase = row.get("lastPurchase")
    supply = row.get("supply")
    orders = supply.get("orders") if supply else None
    order_numbers = " ".join(str(o.get("number") or "") for o in orders if o.get("number")) if orders else ""
    fields = [
        (row.get("sku"), 3.0, True),
        (row.get("external"), 2.8, True),
        (row.get("id"), 2.4, True),
        (row.get("name"), 2.2),
        (row.get("catalogName"), 2.0),
        (row.get("brand"), 1.6),
        (row.get("variantLabel"), 1.4),
        (row.get("variantGroup"), 1.3),
        (row.get("categoryName"), 1.4),
        (row.get("categoryPath"), 1.3),
        (purchase.get("supplier") if purchase else None, 1.6),
        (purchase.get("number") if purchase else None, 2.0, True),
        (order_numbers, 2.0, True),
    ]
    if extra_fields:
        fields.extend(extra_fields)
    return fields


def _matches_category_row(row, category_filter, expanded_ids, target_cf=None):
    if not category_filter:
        return True
    target = target_cf if target_cf is not None else category_filter.strip().casefold()
    if not target:
        return True
    cat_id = str(row.get("category") or "").strip().casefold()
    raw_ancestors = row.get("categoryAncestors")
    if expanded_ids:
        if cat_id in expanded_ids:
            return True
        if raw_ancestors:
            for a in raw_ancestors:
                if a and str(a).strip().casefold() in expanded_ids:
                    return True
    cat_name = str(row.get("categoryName") or "").strip().casefold()
    cat_path = str(row.get("categoryPath") or "").strip().casefold()
    if cat_id == target or cat_name == target or cat_path == target:
        return True
    if raw_ancestors:
        for a in raw_ancestors:
            if a and str(a).strip().casefold() == target:
                return True
    if cat_path and "/" in cat_path and target in [seg.strip() for seg in cat_path.split("/") if seg.strip()]:
        return True
    return False


def _row_category_tree(rows):
    row_id = id(rows)
    row_len = len(rows)
    with _lock:
        entry = _cat_tree_cache.get(row_id)
        if entry is not None and entry[0] is rows and entry[1] == row_len:
            _cat_tree_cache.move_to_end(row_id)
            return entry[2]
    cat_names = {}
    parents = {}
    for r in rows:
        anc = r.get("categoryAncestors")
        cid = r.get("category")
        if cid:
            cat_names.setdefault(str(cid), str(r.get("categoryName") or cid))
        if anc:
            cpath = r.get("categoryPath")
            path_parts = [p.strip() for p in str(cpath).split("/")] if cpath else []
            for idx, aid in enumerate(anc):
                s_aid = str(aid)
                if idx < len(path_parts) and path_parts[idx]:
                    cat_names.setdefault(s_aid, path_parts[idx])
                else:
                    cat_names.setdefault(s_aid, s_aid)
                parents.setdefault(s_aid, str(anc[idx - 1]) if idx > 0 else None)
    tree = build_category_tree(cat_names, parents) if cat_names else None
    with _lock:
        _cat_tree_cache[row_id] = (rows, row_len, tree)
        _cat_tree_cache.move_to_end(row_id)
        while len(_cat_tree_cache) > 8:
            _cat_tree_cache.popitem(last=False)
    return tree


def _expand_row_categories(rows, category_filter):
    if not category_filter or not category_filter.strip():
        return None
    tree = _row_category_tree(rows)
    if tree is None:
        return None
    names, descendants, paths = tree
    return expand_category_filter(category_filter, names, descendants, paths)


def _sort_stock_rows(rows, sort_key, scores):
    if sort_key == "relevance":
        rows.sort(
            key=lambda r: (
                -scores.get(r["id"], 0.0),
                r["net"] is None,
                -(r["net"] or Decimal(0)),
                r["available"],
                uk_sort_key(r.get("name")),
                r["id"],
            )
        )
    elif sort_key == "purchase":
        rows.sort(
            key=lambda r: (
                _PURCHASE_PRIORITY[r["purchaseStatus"]],
                -(r["priorityProfit"] or Decimal(0)),
                r["net"] is None,
                -(r["net"] or Decimal(0)),
                r["available"],
                uk_sort_key(r.get("name")),
                r["id"],
            )
        )
    elif sort_key in ("stock", "stock_asc"):
        rows.sort(
            key=lambda r: (
                r["available"],
                r["net"] is None,
                -(r["net"] or Decimal(0)),
                uk_sort_key(r.get("name")),
                r["id"],
            )
        )
    elif sort_key == "stock_desc":
        rows.sort(
            key=lambda r: (
                -r["available"],
                r["net"] is None,
                -(r["net"] or Decimal(0)),
                uk_sort_key(r.get("name")),
                r["id"],
            )
        )
    elif sort_key == "name_asc":
        rows.sort(key=lambda r: (uk_sort_key(r.get("name")), uk_sort_key(r.get("sku")), r["id"]))
    elif sort_key == "name_desc":
        rows.sort(key=lambda r: (uk_sort_key(r.get("sku")), r["id"]))
        rows.sort(key=lambda r: uk_sort_key(r.get("name")), reverse=True)
    elif sort_key == "sku_asc":
        rows.sort(key=lambda r: (uk_sort_key(r.get("sku")), uk_sort_key(r.get("name")), r["id"]))
    elif sort_key == "sku_desc":
        rows.sort(key=lambda r: (uk_sort_key(r.get("name")), r["id"]))
        rows.sort(key=lambda r: uk_sort_key(r.get("sku")), reverse=True)
    elif sort_key == "net_asc":
        rows.sort(
            key=lambda r: (
                r["net"] is None,
                r["net"] or Decimal(0),
                r["available"],
                uk_sort_key(r.get("name")),
                r["id"],
            )
        )
    else:  # "turnover" or "net_desc"
        rows.sort(
            key=lambda r: (
                r["net"] is None,
                -(r["net"] or Decimal(0)),
                r["available"],
                uk_sort_key(r.get("name")),
                r["id"],
            )
        )


def _matches_stock_filter(row, stock):
    if stock == "all":
        return True
    if stock in ("buy", "season-review", "supply-review"):
        return row["purchaseStatus"] == stock
    if stock == "ordered":
        return bool(row["supply"]["orders"])
    if stock == "out":
        return row["available"] <= 0
    if stock == "low":
        return 0 < row["available"] <= THRESHOLD
    if stock == "in-stock":
        return row["available"] > THRESHOLD
    return True


def stock_page(through, days, page, stock, search, cover_days=DEFAULT_COVER_DAYS, sort="turnover", seasonal=False,
               refresh=False, category="", page_size=None, supplier=None):
    # Today's sales are not finished. Counted as a whole day they would lower a 7-day rate, and the
    # purchase need with it, by up to a seventh until closing time.
    result, all_rows = _cached_stock(through, days, cover_days, seasonal, refresh)
    if supplier:
        from .suppliers import selected_products
        selected = selected_products(supplier, through - timedelta(days=1), refresh).ids
        items = [r for r in result["rows"] if r["id"] in selected]
        sales = [r for r in all_rows if r["id"] in selected]
        period_net = sum((r["net"] for r in sales if r["net"] is not None), Decimal(0))
        items = [dict(r, share=r["net"] / period_net if period_net > 0 and r["net"] is not None else None)
                 for r in items]
        total = sum((r["net"] for r in items if r["net"] is not None), Decimal(0))
        result = dict(result, rows=items, total=len(items), net=total, periodNet=period_net,
                      share=total / period_net if period_net > 0 else None,
                      supplierBudget=supplier_budget(items, through),
                      incompleteSales=sum(r["net"] is None for r in sales),
                      outCount=sum(r["available"] <= 0 for r in items),
                      lowCount=sum(0 < r["available"] <= THRESHOLD for r in items),
                      unknownCount=sum(r["net"] is None for r in items),
                      withOrders=sum(bool(r["supply"]["orders"]) for r in items),
                      withDatedSupply=sum(r["supply"]["within"] > 0 for r in items),
                      buyCount=sum(r["purchaseStatus"] == "buy" for r in items),
                      supplyReview=sum(r["purchaseStatus"] == "supply-review" for r in items),
                      seasonalReview=sum(r["purchaseStatus"] == "season-review" for r in items))
    pq = prepare_query(search, max_len=160)
    category_clean = (category or "").strip()
    category_cf = category_clean.casefold() if category_clean else None
    expanded_cats = _expand_row_categories(result["rows"], category_clean) if category_clean else None

    searched = []
    scores = {}
    for r in result["rows"]:
        if category_clean and not _matches_category_row(r, category_clean, expanded_cats, category_cf):
            continue
        if pq is not None:
            s = score_record(pq, _row_search_fields(r))
            if s <= 0.0:
                continue
            scores[r["id"]] = s
        searched.append(r)

    # The filter labels count what the search leaves; the turnover header above them keeps every product.
    counts = dict(
        all=len(searched),
        buy=sum(r["purchaseStatus"] == "buy" for r in searched),
        supplyReview=sum(r["purchaseStatus"] == "supply-review" for r in searched),
        seasonReview=sum(r["purchaseStatus"] == "season-review" for r in searched),
        ordered=sum(bool(r["supply"]["orders"]) for r in searched),
        out=sum(r["available"] <= 0 for r in searched),
        low=sum(0 < r["available"] <= THRESHOLD for r in searched),
    )
    filtered = [r for r in searched if _matches_stock_filter(r, stock)]
    effective_sort = (sort or "").strip().lower() or ("relevance" if pq is not None else "turnover")
    if effective_sort not in STOCK_SORTS:
        raise ValueError("Невідоме сортування залишків")
    _sort_stock_rows(filtered, effective_sort, scores)

    default_size = PURCHASE_PAGE_SIZE if stock == "buy" else PAGE_SIZE
    effective_size = default_size if page_size is None else max(1, min(MAX_PAGE_SIZE, int(page_size)))
    total_pages = max(1, (len(filtered) + effective_size - 1) // effective_size)
    safe_page = min(max(1, int(page or 1)), total_pages)
    return dict(
        result,
        counts=counts,
        matches=len(filtered),
        page=safe_page,
        pageSize=effective_size,
        totalPages=total_pages,
        rows=filtered[(safe_page - 1) * effective_size : safe_page * effective_size],
    )


def _supplier_key(row):
    purchase = row.get("lastPurchase") or {}
    if purchase.get("supplier") and purchase.get("supplierId"):
        return purchase["supplierId"], purchase["supplier"]
    if purchase.get("supplier"):
        return "name:" + purchase["supplier"].casefold(), purchase["supplier"]
    return "__none__", None


def _summarize_supplier_group(sid, sname, rows):
    group = dict(
        id=sid,
        name=sname,
        productCount=0,
        inStockCount=0,
        lowCount=0,
        outCount=0,
        buyCount=0,
        seasonReviewCount=0,
        buyAmount=Decimal(0),
        unpriced=0,
        periodNet=Decimal(0),
        periodUnits=Decimal(0),
        lastReceiptDay=None,
    )
    for row in rows:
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
        if row.get("soldQty") is not None and row["soldQty"] > 0:
            group["periodUnits"] += row["soldQty"]
        day = (row.get("lastPurchase") or {}).get("day")
        if day and (group["lastReceiptDay"] is None or day > group["lastReceiptDay"]):
            group["lastReceiptDay"] = day
    return group


def supplier_stock_page(through, days, page=1, supplier="", stock="all", search="", cover_days=DEFAULT_COVER_DAYS,
                        sort="purchase", seasonal=False, refresh=False, category="", page_size=None):
    result, all_rows = _cached_stock(through, days, cover_days, seasonal, refresh)
    pq = prepare_query(search, max_len=160)
    category_clean = (category or "").strip()
    category_cf = category_clean.casefold() if category_clean else None
    expanded_cats = _expand_row_categories(all_rows, category_clean) if category_clean else None

    all_id = id(all_rows)
    all_len = len(all_rows)
    cached_groups = None
    with _lock:
        entry = _supplier_group_cache.get(all_id)
        if entry is not None and entry[0] is all_rows and entry[1] == all_len:
            _supplier_group_cache.move_to_end(all_id)
            cached_groups = entry[2]
    if cached_groups is None:
        grouped_rows = defaultdict(list)
        supplier_names = {}
        for row in all_rows:
            sid, sname = _supplier_key(row)
            supplier_names[sid] = sname
            grouped_rows[sid].append(row)
        cached_groups = (dict(grouped_rows), supplier_names)
        with _lock:
            _supplier_group_cache[all_id] = (all_rows, all_len, cached_groups)
            _supplier_group_cache.move_to_end(all_id)
            while len(_supplier_group_cache) > 8:
                _supplier_group_cache.popitem(last=False)
    grouped_rows, supplier_names = cached_groups

    suppliers_list = []
    scores = {}
    for sid, raw_rows in grouped_rows.items():
        sname = supplier_names[sid]
        extra_supplier_fields = (
            (sname or "Без постачальника", 2.2),
            (sid if sid != "__none__" else "", 1.8, True),
        )
        matching_rows = []
        best_group_score = 0.0
        for r in raw_rows:
            if category_clean and not _matches_category_row(r, category_clean, expanded_cats, category_cf):
                continue
            if pq is not None:
                # Unified scoring across BOTH supplier fields and product fields so combined
                # multi-token queries like "Hunter клапан" match supplier+product seamlessly!
                s = score_record(pq, _row_search_fields(r, extra_supplier_fields))
                if s <= 0.0:
                    continue
                scores[r["id"]] = s
                if s > best_group_score:
                    best_group_score = s
            matching_rows.append(r)
        if (pq is not None or category_clean) and not matching_rows:
            continue
        summary_group = _summarize_supplier_group(sid, sname, matching_rows)
        suppliers_list.append((summary_group, matching_rows, best_group_score))

    suppliers_list.sort(
        key=lambda item: (
            item[0]["id"] == "__none__",
            -item[2] if pq is not None else 0.0,
            -item[0]["buyAmount"],
            -item[0]["buyCount"],
            -item[0]["periodNet"],
            -item[0]["productCount"],
            uk_sort_key(item[0]["name"]),
            item[0]["id"],
        )
    )

    selected_id = (supplier or "").strip()
    selected_rows = []
    if selected_id:
        selected_cf = selected_id.casefold()
        found = False
        for g, mrows, _ in suppliers_list:
            if g["id"].casefold() == selected_cf:
                selected_id = g["id"]
                selected_rows = mrows
                found = True
                break
        # If an active search/category eliminated the previously selected supplier, switch cleanly to the first hit.
        if not found and (pq is not None or category_clean) and suppliers_list:
            selected_id = suppliers_list[0][0]["id"]
            selected_rows = suppliers_list[0][1]
    elif suppliers_list:
        selected_id = suppliers_list[0][0]["id"]
        selected_rows = suppliers_list[0][1]

    counts = dict(
        all=len(selected_rows),
        buy=sum(r["purchaseStatus"] == "buy" for r in selected_rows),
        seasonReview=sum(r["purchaseStatus"] == "season-review" for r in selected_rows),
        supplyReview=sum(r["purchaseStatus"] == "supply-review" for r in selected_rows),
        ordered=sum(bool(r["supply"]["orders"]) for r in selected_rows),
        out=sum(r["available"] <= 0 for r in selected_rows),
        low=sum(0 < r["available"] <= THRESHOLD for r in selected_rows),
        inStock=sum(r["available"] > THRESHOLD for r in selected_rows),
    )

    filtered = [r for r in selected_rows if _matches_stock_filter(r, stock)]
    effective_sort = (sort or "").strip().lower() or ("relevance" if pq is not None else "purchase")
    if effective_sort not in SUPPLIER_STOCK_SORTS:
        raise ValueError("Невідоме сортування товарів постачальника")
    _sort_stock_rows(filtered, effective_sort, scores)

    effective_size = SUPPLIER_PAGE_SIZE if page_size is None else max(1, min(MAX_PAGE_SIZE, int(page_size)))
    total_pages = max(1, (len(filtered) + effective_size - 1) // effective_size)
    safe_page = min(max(1, int(page or 1)), total_pages)
    page_rows = filtered[(safe_page - 1) * effective_size : safe_page * effective_size]
    supplier_summaries = [g for g, _, _ in suppliers_list]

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
            supplierCount=sum(1 for g in supplier_summaries if g["id"] != "__none__"),
            totalProducts=sum(g["productCount"] for g in supplier_summaries),
            buyCount=sum(g["buyCount"] for g in supplier_summaries),
            seasonReviewCount=sum(g["seasonReviewCount"] for g in supplier_summaries),
            buyAmount=sum((g["buyAmount"] for g in supplier_summaries), Decimal(0)),
            outCount=sum(g["outCount"] for g in supplier_summaries),
            lowCount=sum(g["lowCount"] for g in supplier_summaries),
            inStockCount=sum(g["inStockCount"] for g in supplier_summaries),
        ),
        suppliers=supplier_summaries,
        selectedSupplier=selected_id or None,
        counts=counts,
        matches=len(filtered),
        page=safe_page,
        pageSize=effective_size,
        totalPages=total_pages,
        products=page_rows,
    )
