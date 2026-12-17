"""Daily sales KPIs from posted accounting documents in the production register."""
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from datetime import date, timedelta
from decimal import Decimal
import logging
from threading import Lock
from time import monotonic

from .invoices import (
    INDEPENDENT_RECEIPT_ROWS,
    PARENT_REF,
    body_in_hryvnia,
    currency_valid,
    header_not_inactive_filter,
)
from .product_contribution import turnover_ranking
from .purchase_cost import LINES, ORG, direct_cost, enrich_costs
from .register import identifier, kind_of, number, sale_line, unit_label
from .source import non_sale_invoice_filter, production

logger = logging.getLogger(__name__)
FRESH_TTL = 300
STALE_TTL = 1800
MAX_RANGE_DAYS = 366
MAX_CACHE_ENTRIES = 64


FIELDS = f"""
SELECT d.day, d.entity_type, d.source_account AS account, d.kind, d.status, d.currency, d.total,
       {ORG} AS org, d.details->>'date' AS stamp, {PARENT_REF} AS parent,d.parent_kind,
       d.details->>'type' AS raw_kind, d.details->>'status' AS raw_status, d.details->>'currency_iso' AS raw_currency,
       CASE WHEN d.day >= %s THEN {LINES} END AS lines
FROM accounting.documents d
"""
_NON_SALE_INVOICE = non_sale_invoice_filter("d")
_HEADER_NOT_INACTIVE = header_not_inactive_filter("d")
HEADERS = FIELDS + f"WHERE d.entity_type IN ('invoice','customerReturn') AND {_NON_SALE_INVOICE} AND {_HEADER_NOT_INACTIVE} AND d.day >= %s AND d.day < %s"
RECEIPTS = FIELDS + INDEPENDENT_RECEIPT_ROWS
DOCS = HEADERS + "\nUNION ALL\n" + RECEIPTS

FIELDS_RANGE = f"""
SELECT d.day, d.entity_type, d.source_account AS account, d.kind, d.status, d.currency, d.total,
       {ORG} AS org, d.details->>'date' AS stamp, {PARENT_REF} AS parent,d.parent_kind,
       d.details->>'type' AS raw_kind, d.details->>'status' AS raw_status, d.details->>'currency_iso' AS raw_currency,
       CASE WHEN (d.day >= %s AND d.day < %s) OR (%s AND d.day >= %s AND d.day < %s) THEN {LINES} END AS lines
FROM accounting.documents d
"""
HEADERS_RANGE = FIELDS_RANGE + (
    f"WHERE d.entity_type IN ('invoice','customerReturn') AND {_NON_SALE_INVOICE} AND {_HEADER_NOT_INACTIVE} "
    "AND ((d.day >= %s AND d.day < %s) OR (d.day >= %s AND d.day < %s))"
)
RECEIPTS_RANGE = FIELDS_RANGE + INDEPENDENT_RECEIPT_ROWS.replace(
    "d.day >= %s AND d.day < %s",
    "((d.day >= %s AND d.day < %s) OR (d.day >= %s AND d.day < %s))",
)
DOCS_RANGE = HEADERS_RANGE + "\nUNION ALL\n" + RECEIPTS_RANGE

# Group only documents that the Python classifier treats identically. Validate the
# per-document limit before summing so a large daily total is still valid.
FIELDS_SUMMARY_RANGE = """
SELECT d.day, d.entity_type, d.source_account AS account, d.kind, d.status, d.currency,
       d.details->>'type' AS raw_kind, d.details->>'status' AS raw_status, d.details->>'currency_iso' AS raw_currency,
       sum(abs(d.total)) FILTER (WHERE abs(d.total) <= 1e15) AS total,
       count(*) FILTER (WHERE abs(d.total) <= 1e15) AS document_count,
       count(*) FILTER (WHERE d.total IS NULL OR abs(d.total) > 1e15) AS invalid_count
FROM accounting.documents d
"""
_SUMMARY_GROUP = "\nGROUP BY 1,2,3,4,5,6,7,8,9"
HEADERS_SUMMARY_RANGE = FIELDS_SUMMARY_RANGE + (
    f"WHERE d.entity_type IN ('invoice','customerReturn') AND {_NON_SALE_INVOICE} AND {_HEADER_NOT_INACTIVE} "
    "AND ((d.day >= %s AND d.day < %s) OR (d.day >= %s AND d.day < %s))"
) + _SUMMARY_GROUP
RECEIPTS_SUMMARY_RANGE = FIELDS_SUMMARY_RANGE + INDEPENDENT_RECEIPT_ROWS.replace(
    "d.day >= %s AND d.day < %s",
    "((d.day >= %s AND d.day < %s) OR (d.day >= %s AND d.day < %s))",
) + _SUMMARY_GROUP
DOCS_SUMMARY_RANGE = HEADERS_SUMMARY_RANGE + "\nUNION ALL\n" + RECEIPTS_SUMMARY_RANGE

CATALOG_LINKS = """
SELECT id::text AS id, lower(navkolo_id) AS external, sku, coalesce(nullif(display_name,''), name) AS name
FROM catalog.products
"""


def totals():
    return dict(invoices=0, receipts=0, refunds=0, gross=Decimal(0), returned=Decimal(0))


def shift_year(day: date, years: int) -> date:
    try:
        return day.replace(year=day.year + years)
    except ValueError:
        return day.replace(year=day.year + years, day=28)


def resolve_compare_bounds(start: date, through: date, compare="previous", compare_start=None, compare_through=None):
    if through < start:
        raise ValueError("Кінцева дата має бути не раніше початкової")
    days = (through - start).days + 1
    if days < 1 or days > MAX_RANGE_DAYS:
        raise ValueError(f"Період має містити від 1 до {MAX_RANGE_DAYS} днів")
    mode = (compare or "previous").strip().lower()
    if mode not in ("previous", "yoy", "custom"):
        raise ValueError("Невідомий режим порівняння")
    if mode == "yoy":
        return shift_year(start, -1), shift_year(through, -1), "yoy"
    if mode == "custom":
        if compare_start is None or compare_through is None:
            raise ValueError("Вкажіть дати періоду порівняння")
        if compare_through < compare_start:
            raise ValueError("Кінцева дата порівняння має бути не раніше початкової")
        if (compare_through - compare_start).days + 1 > MAX_RANGE_DAYS:
            raise ValueError(f"Період порівняння має містити до {MAX_RANGE_DAYS} днів")
        return compare_start, compare_through, "custom"
    prev_through = start - timedelta(days=1)
    prev_start = prev_through - timedelta(days=days - 1)
    return prev_start, prev_through, "previous"


def _merge_unit(current, conflict, incoming):
    if conflict:
        return None, True
    if incoming == "catalog-base":
        return (current if current is not None else "catalog-base"), False
    if current == "catalog-base":
        return incoming, incoming is None
    if current == incoming:
        return current, False
    return None, True


def summarize(rows, through, days, catalog=None):
    start = through - timedelta(days=days - 1)
    prev_through = start - timedelta(days=1)
    prev_start = prev_through - timedelta(days=days - 1)
    return summarize_range(
        rows,
        start,
        through,
        prev_start,
        prev_through,
        catalog=catalog,
        compare_mode="previous",
        include_compare_products=False,
    )


def summarize_range(
    rows,
    start,
    through,
    compare_start,
    compare_through,
    catalog=None,
    compare_mode="previous",
    include_compare_products=False,
    include_products=True,
):
    days = (through - start).days + 1
    compare_days = (compare_through - compare_start).days + 1
    current, previous = totals(), totals()
    by_day = {start + timedelta(days=i): dict(net=Decimal(0), purchases=0) for i in range(days)}
    compare_by_day = {
        compare_start + timedelta(days=i): dict(net=Decimal(0), purchases=0)
        for i in range(compare_days)
    }
    if include_products and catalog:
        if isinstance(catalog, tuple) and len(catalog) == 2 and isinstance(catalog[0], dict):
            by_id, by_external = catalog
        else:
            by_id, by_external = _index_catalog_links(catalog)
    else:
        by_id, by_external = {}, {}
    by_external_get = by_external.get
    kind_bucket = {"sale": "invoices", "receipt": "receipts", "return": "refunds"}

    def canonical_product(account, code, pid):
        if account == "polivalko-native":
            return pid if pid in by_id else None
        if account == "valko-dntrade":
            c1 = by_external_get("dntrade-code:" + code) if code else None
            c2 = by_external_get(pid) if pid else None
            if c1 is None:
                if c2 is not None and len(c2) == 1:
                    return next(iter(c2))
            elif c2 is None:
                if len(c1) == 1:
                    return next(iter(c1))
            else:
                merged = c1 | c2
                if len(merged) == 1:
                    return next(iter(merged))
        return None

    products = {}
    compare_products = defaultdict(lambda: dict(net=Decimal(0), quantity=Decimal(0)))
    incomplete_refs = set()
    excluded = incomplete_products = 0
    latest_current = latest_previous = None
    empty_meta = {}
    for row in rows:
        day = row["day"]
        in_current = start <= day <= through
        in_compare = compare_start <= day <= compare_through
        if not in_current and not in_compare:
            continue
        entity_type = row["entity_type"]
        kind = "receipt" if entity_type == "receipt" else kind_of(row)
        if kind not in ("sale", "receipt", "return", "invalid") or (kind == "receipt" and entity_type != "receipt"):
            continue
        if not include_products and "document_count" in row:
            count = row["document_count"]
            amount = row["total"]
            if in_current:
                excluded += row["invalid_count"]
        else:
            count = 1
            amount = number(row["total"])
        if kind == "invalid" or amount is None or not (body_in_hryvnia if kind == "receipt" else currency_valid)(row):
            if in_current:
                excluded += count
            continue
        amount = amount.copy_abs()
        refund = kind == "return"
        sign = -1 if refund else 1
        bucket_key = kind_bucket[kind]
        row_lines = (row["lines"] or ()) if include_products else ()
        account = row["account"]
        parsed_shared = None

        if in_compare:
            if compare_mode == "previous" and day <= through:
                if latest_previous is None or day > latest_previous:
                    latest_previous = day
            previous[bucket_key] += count
            previous["returned" if refund else "gross"] += amount
            c_daily = compare_by_day[day]
            c_daily["net"] += -amount if refund else amount
            if not refund:
                c_daily["purchases"] += count
            if include_products and include_compare_products:
                parsed_cmp = [sale_line(line, refund) for line in row_lines]
                parsed_shared = parsed_cmp
                if parsed_cmp and all(parsed_cmp) and sum(line[-1] for line in parsed_cmp) == amount:
                    for _product, code, pid, sku, quantity, value in parsed_cmp:
                        identity = pid or code or sku
                        cid = canonical_product(account, code, pid)
                        key = ("catalog", cid) if cid else (account, "id" if pid else "code" if code else "sku", identity)
                        bucket = compare_products[key]
                        bucket["net"] += -value if refund else value
                        bucket["quantity"] += -quantity if refund else quantity

        if not in_current:
            continue

        if latest_current is None or day > latest_current:
            latest_current = day

        current[bucket_key] += count
        current["returned" if refund else "gross"] += amount
        daily = by_day[day]
        daily["net"] += -amount if refund else amount
        if not refund:
            daily["purchases"] += count
        if not include_products:
            continue
        parsed = parsed_shared if parsed_shared is not None else [sale_line(line, refund) for line in row_lines]
        if not parsed or not all(parsed) or sum(line[-1] for line in parsed) != amount:
            incomplete_products += 1
            for raw_line in row_lines:
                if not isinstance(raw_line, dict) or not isinstance(raw_line.get("product"), dict):
                    continue
                p = raw_line["product"]
                code = identifier(p.get("code"))
                pid = identifier(p.get("id"))
                cid = canonical_product(account, code, pid)
                if cid or pid or code:
                    incomplete_refs.add((account, cid or "", pid, code))
            continue
        for line, (product, code, pid, sku, quantity, value) in zip(row_lines, parsed):
            identity = pid or code or sku
            cid = canonical_product(account, code, pid)
            key = ("catalog", cid) if cid else (account, "id" if pid else "code" if code else "sku", identity)
            raw_unit = line.get("unit")
            line_unit = unit_label(raw_unit) or None if raw_unit is not None else None
            item = products.get(key)
            if item is None:
                meta = by_id.get(cid, empty_meta) if cid else empty_meta
                item = products[key] = dict(name=str(meta.get("name") or product.get("title") or identity),
                                            sku=str(meta.get("sku") or product.get("sku") or ""),
                                            code=code, productRef=pid, catalogId=cid, account=account,
                                            net=Decimal(0), profit=Decimal(0), netQuantity=Decimal(0),
                                            salesUnit=line_unit, _unitConflict=False, _key=key,
                                            lines=0, costedLines=0, coveredNet=Decimal(0), coveredCost=Decimal(0),
                                            purchaseSources={})
            else:
                if code:
                    if item["code"] and item["code"] != code:
                        item["code"] = None
                    elif item["code"] == "":
                        item["code"] = code
                elif not cid and item["code"] != code:
                    item["code"] = None
                if cid and account == "valko-dntrade":
                    item["account"] = "valko-dntrade"
                    if pid and not item["productRef"]:
                        item["productRef"] = pid
                item["salesUnit"], item["_unitConflict"] = _merge_unit(item["salesUnit"], item["_unitConflict"], line_unit)
            signed_qty = -quantity if refund else quantity
            signed_val = -value if refund else value
            item["netQuantity"] += signed_qty
            item["net"] += signed_val
            item["lines"] += 1
            cost = direct_cost(line)
            if cost is None:
                cost = line.get("derived_cost")
                if cost is not None:
                    for ref, label, source_day in line.get("purchase_sources", ()):
                        item["purchaseSources"][ref] = dict(id=ref, number=label, day=source_day)
            if cost is None or (cost <= 0 and not refund):
                item["profit"] = None
            else:
                abs_cost = cost.copy_abs()
                item["costedLines"] += 1
                item["coveredNet"] += signed_val
                item["coveredCost"] += -abs_cost if refund else abs_cost
                if item["profit"] is not None:
                    item["profit"] += sign * (value - abs_cost)
    latest = latest_current or latest_previous
    for period in (current, previous):
        period["purchases"] = period["receipts"] + period["invoices"]
        period["net"] = period["gross"] - period["returned"]
    ranking = turnover_ranking(products.values(), current["net"]) if include_products else []
    for item in ranking:
        item_key = item.pop("_key", None)
        item.pop("_unitConflict", None)
        item["cost"] = item["net"] - item["profit"] if item["profit"] is not None else None
        item["purchaseSources"] = sorted(item["purchaseSources"].values(), key=lambda s: (s["day"], s["id"]))
        if include_compare_products and item_key is not None:
            prev_item = compare_products.get(item_key)
            item["previousNet"] = prev_item["net"] if prev_item else Decimal(0)
            item["previousQuantity"] = prev_item["quantity"] if prev_item else Decimal(0)
    return dict(
        days=days,
        start=str(start),
        through=str(through),
        compareStart=str(compare_start),
        compareThrough=str(compare_through),
        compareMode=compare_mode,
        latest=str(latest) if latest else None,
        current=current,
        previous=previous,
        byDay=[dict(day=str(d), **v) for d, v in by_day.items()],
        compareByDay=[dict(day=str(d), **v) for d, v in compare_by_day.items()],
        products=ranking,
        excluded=excluded,
        incompleteProducts=incomplete_products,
        incompleteProductRefs=[
            dict(account=acc, catalogId=cid or None, productRef=pid or None, code=code or None)
            for acc, cid, pid, code in sorted(incomplete_refs)
        ],
    )


_lock = Lock()
_cache = {}
_stale_until = {}
_key_locks = {}
_refreshing = set()
_catalog_links_lock = Lock()
_catalog_links_cache = None


def clear_cache():
    global _catalog_links_cache
    with _lock:
        _cache.clear()
        _stale_until.clear()
        _refreshing.clear()
    with _catalog_links_lock:
        _catalog_links_cache = None


def _index_catalog_links(rows):
    by_id = {}
    by_external = defaultdict(set)
    for p in rows:
        pid = identifier(p.get("id"))
        if pid:
            by_id[pid] = p
            ext = identifier(p.get("external") or p.get("navkolo_id"))
            if ext:
                by_external[ext].add(pid)
    return by_id, dict(by_external)


def prime_catalog_links(rows):
    """Populate the shared short-TTL catalog-links cache from an existing catalog query (e.g. stock_turnover)."""
    global _catalog_links_cache
    if not rows:
        return
    slim = [
        {
            "id": p.get("id"),
            "external": (p.get("external") or p.get("navkolo_id") or "").lower() or None,
            "sku": p.get("sku"),
            "name": p.get("name"),
        }
        for p in rows
    ]
    indexed = _index_catalog_links(slim)
    with _catalog_links_lock:
        _catalog_links_cache = (monotonic() + FRESH_TTL, indexed)


def _load_catalog_links(active_conn, *, use_cache=True):
    global _catalog_links_cache
    if use_cache:
        now_mono = monotonic()
        with _catalog_links_lock:
            if _catalog_links_cache is not None and _catalog_links_cache[0] > now_mono:
                return _catalog_links_cache[1]
    with _catalog_links_lock:
        if use_cache and _catalog_links_cache is not None and _catalog_links_cache[0] > monotonic():
            return _catalog_links_cache[1]
        indexed = _index_catalog_links(active_conn.execute(CATALOG_LINKS))
        if use_cache:
            _catalog_links_cache = (monotonic() + FRESH_TTL, indexed)
        return indexed


def summary_only(report):
    """Match a cold summary response without modifying the full cached report."""
    return dict(report, products=[], incompleteProducts=0, incompleteProductRefs=[])


def cached_dashboard(through, days):
    with _lock:
        saved = _cache.get((days, through))
        if saved and saved[0] > monotonic():
            return saved[1]
    return None


def _prune_cache(now_mono, through):
    for stale in [key for key in _cache if isinstance(key[0], int) and key[1] < through - timedelta(days=1)]:
        del _cache[stale]
        _stale_until.pop(stale, None)
        if stale not in _refreshing:
            _key_locks.pop(stale, None)
    for expired in [key for key, until in list(_stale_until.items()) if until < now_mono]:
        _cache.pop(expired, None)
        _stale_until.pop(expired, None)
        if expired not in _refreshing:
            _key_locks.pop(expired, None)
    if len(_cache) > MAX_CACHE_ENTRIES:
        oldest = sorted(_cache.items(), key=lambda entry: entry[1][0])[: len(_cache) - MAX_CACHE_ENTRIES]
        for key, _ in oldest:
            _cache.pop(key, None)
            _stale_until.pop(key, None)
            if key not in _refreshing:
                _key_locks.pop(key, None)


def _compute(through, days, conn=None, catalog=None, refresh=False):
    start = through - timedelta(days=days - 1)
    bounds = start, start - timedelta(days=days), through + timedelta(days=1)

    def run(active_conn):
        rows = list(active_conn.execute(DOCS, bounds + bounds))
        enrich_costs(active_conn, rows, start)
        links = catalog if catalog is not None else _load_catalog_links(active_conn, use_cache=(conn is None and not refresh))
        return summarize(rows, through, days, links)

    if conn is not None:
        result = run(conn)
    else:
        with production() as owned:
            result = run(owned)
    now_mono = monotonic()
    with _lock:
        _prune_cache(now_mono, through)
        _cache[days, through] = now_mono + FRESH_TTL, result
        _stale_until[days, through] = now_mono + STALE_TTL
    return result


def _compute_range(
    start,
    through,
    compare_start,
    compare_through,
    compare_mode="previous",
    include_compare_products=False,
    include_products=True,
    conn=None,
    catalog=None,
    refresh=False,
    products=None,
):
    end_excl = through + timedelta(days=1)
    cmp_end_excl = compare_through + timedelta(days=1)

    def run(active_conn):
        if include_products or products is not None:
            bounds = (
                start,
                end_excl,
                bool(include_compare_products or products is not None),
                compare_start,
                cmp_end_excl,
                start,
                end_excl,
                compare_start,
                cmp_end_excl,
            )
            rows = active_conn.execute(DOCS_RANGE, bounds + bounds)
            rows = list(products.documents(rows) if products is not None else rows)
            if include_products:
                enrich_costs(active_conn, [row for row in rows if start <= row["day"] <= through], start)
            links = catalog if catalog is not None else _load_catalog_links(active_conn, use_cache=(conn is None and not refresh))
        else:
            summary_bounds = (start, end_excl, compare_start, cmp_end_excl)
            rows = active_conn.execute(DOCS_SUMMARY_RANGE, summary_bounds + summary_bounds)
            links = None
        return summarize_range(
            rows,
            start,
            through,
            compare_start,
            compare_through,
            catalog=links,
            compare_mode=compare_mode,
            include_compare_products=bool(include_products and include_compare_products),
            include_products=include_products,
        )

    if conn is not None:
        result = run(conn)
    else:
        with production() as owned:
            result = run(owned)
    if products is not None:
        return result
    key = (
        "range",
        start,
        through,
        compare_start,
        compare_through,
        compare_mode,
        bool(include_products and include_compare_products),
        bool(include_products),
    )
    now_mono = monotonic()
    with _lock:
        _prune_cache(now_mono, through)
        _cache[key] = now_mono + FRESH_TTL, result
        _stale_until[key] = now_mono + STALE_TTL
    return result


_swr_executor = ThreadPoolExecutor(max_workers=2, thread_name_prefix="dashboard-swr")


def _background_refresh(through, days):
    key = (days, through)
    with _lock:
        key_lock = _key_locks.setdefault(key, Lock())
    try:
        with key_lock:
            _compute(through, days)
    except Exception as exc:  # noqa: BLE001 -- keep serving last good dashboard on background refresh error.
        logger.warning("Background dashboard refresh failed (%s)", type(exc).__name__)
    finally:
        with _lock:
            _refreshing.discard(key)


def dashboard(through, days, refresh=False, conn=None, catalog=None):
    if days not in (7, 30, 90):
        raise ValueError("Виберіть 7, 30 або 90 днів")
    key = (days, through)
    now_mono = monotonic()
    with _lock:
        saved = None if refresh else _cache.get(key)
        if saved:
            if saved[0] > now_mono:
                return saved[1]
            if _stale_until.get(key, 0) > now_mono:
                if key not in _refreshing:
                    _refreshing.add(key)
                    _swr_executor.submit(_background_refresh, through, days)
                return saved[1]
        key_lock = _key_locks.setdefault(key, Lock())
    with key_lock:
        if not refresh:
            with _lock:
                saved = _cache.get(key)
                if saved and saved[0] > monotonic():
                    return saved[1]
        return _compute(through, days, conn=conn, catalog=catalog, refresh=refresh)


def _background_refresh_range(start, through, c_start, c_through, mode, inc_cmp_prod, inc_prod):
    key = ("range", start, through, c_start, c_through, mode, inc_cmp_prod, inc_prod)
    with _lock:
        key_lock = _key_locks.setdefault(key, Lock())
    try:
        with key_lock:
            _compute_range(
                start,
                through,
                c_start,
                c_through,
                compare_mode=mode,
                include_compare_products=inc_cmp_prod,
                include_products=inc_prod,
            )
    except Exception as exc:  # noqa: BLE001 -- keep serving last good range dashboard on background refresh error.
        logger.warning("Background range dashboard refresh failed (%s)", type(exc).__name__)
    finally:
        with _lock:
            _refreshing.discard(key)


def dashboard_range(
    start: date,
    through: date,
    compare="previous",
    compare_start=None,
    compare_through=None,
    include_compare_products=False,
    include_products=True,
    refresh=False,
    conn=None,
    catalog=None,
    products=None,
):
    c_start, c_through, mode = resolve_compare_bounds(start, through, compare, compare_start, compare_through)
    inc_prod = bool(include_products)
    inc_cmp_prod = bool(inc_prod and include_compare_products)
    if products is not None:
        return _compute_range(start, through, c_start, c_through, mode, inc_cmp_prod, inc_prod,
                              conn=conn, catalog=catalog, refresh=refresh, products=products)
    key = ("range", start, through, c_start, c_through, mode, inc_cmp_prod, inc_prod)
    now_mono = monotonic()
    with _lock:
        saved = None if refresh else _cache.get(key)
        if saved:
            if saved[0] > now_mono:
                return saved[1]
            if _stale_until.get(key, 0) > now_mono:
                if key not in _refreshing:
                    _refreshing.add(key)
                    _swr_executor.submit(
                        _background_refresh_range,
                        start,
                        through,
                        c_start,
                        c_through,
                        mode,
                        inc_cmp_prod,
                        inc_prod,
                    )
                return saved[1]
        if not refresh and not inc_prod:
            # Reuse a warm full-product cache entry if already computed for the same bounds.
            for compare_products in (False, True):
                full = _cache.get(("range", start, through, c_start, c_through, mode, compare_products, True))
                if full and full[0] > now_mono:
                    return summary_only(full[1])
        key_lock = _key_locks.setdefault(key, Lock())
    with key_lock:
        if not refresh:
            with _lock:
                saved = _cache.get(key)
                if saved and saved[0] > monotonic():
                    return saved[1]
        return _compute_range(
            start,
            through,
            c_start,
            c_through,
            compare_mode=mode,
            include_compare_products=inc_cmp_prod,
            include_products=inc_prod,
            conn=conn,
            catalog=catalog,
            refresh=refresh,
        )
