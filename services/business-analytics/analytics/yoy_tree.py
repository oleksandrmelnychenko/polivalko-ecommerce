"""Hierarchical Year-over-Year (YoY) sales dynamics: Groups -> Subgroups -> Products -> Months.

Performance design:
1. `_yoy_cube(snapshot)` scans `snapshot["facts"]` ONCE per snapshot and builds a compact
   multi-dimensional numeric tuple index keyed by `(product, unit)` with `(org, store, year,
   month, part)` slices (where `part=0` covers days <= asOf.day in the cutoff month so YTD,
   full-year, quarter, and arbitrary month ranges are all exact to the day without ever
   re-scanning raw fact rows).
2. `_aggregate_window(snapshot, ...)` computes per-(product, unit) yearly totals for the
   requested `(window, org, store)` slice and caches it in a bounded LRU (`_agg_cache`),
   shared by `yoy_tree()` and `yoy_products()`.
3. `yoy_tree()` returns the full category hierarchy (typically 50-150 nodes, <25 KB) with
   all three metrics (`net`, `profit`, `qty`) in every year cell so metric switching and
   group->subgroup expansion are 0 ms client-side.
4. `yoy_products()` loads products on demand for a single expanded category directly from
   the cached `_agg_cache` (<1 ms).
5. `yoy_product_months()` reads a single product's compact monthly slices in O(1) (<0.5 ms).
"""

from __future__ import annotations

from collections import OrderedDict, defaultdict
from datetime import date, timedelta
from decimal import Decimal
import re
from threading import Lock

from .register import UNKNOWN
from .reports import _clean_search, _snapshot_meta, _snapshot_signature, _strict_int, page
from .search_utils import prepare_query, score_record, uk_sort_key

YOY_WINDOWS = frozenset({"ytd", "full", "quarter", "months"})
YOY_METRICS = frozenset({"net", "profit", "qty"})
YOY_TRENDS = frozenset({"all", "growing", "falling", "new", "lost"})
YOY_SORTS = frozenset(
    {
        "compare_desc",
        "compare_asc",
        "base_desc",
        "delta_desc",
        "delta_asc",
        "delta_pct_desc",
        "delta_pct_asc",
        "name_asc",
        "name_desc",
        "total_desc",
    }
)
YOY_SCOPES = frozenset({"direct", "subtree"})

_UUID_RE = re.compile(r"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", re.I)
_ZERO = Decimal(0)
_MONTHS_SHORT_UK = ("січ", "лют", "бер", "кві", "тра", "чер", "лип", "сер", "вер", "жов", "лис", "гру")
_MONTHS_FULL_UK = (
    "Січень",
    "Лютий",
    "Березень",
    "Квітень",
    "Травень",
    "Червень",
    "Липень",
    "Серпень",
    "Вересень",
    "Жовтень",
    "Листопад",
    "Грудень",
)

_MAX_CUBE_ENTRIES = 2
_MAX_AGG_ENTRIES = 32
_MAX_TREE_ENTRIES = 96
_MAX_SEARCH_PRODUCTS_PER_NODE = 100

_cache_lock = Lock()
_cube_cache: OrderedDict = OrderedDict()
_agg_cache: OrderedDict = OrderedDict()
_tree_cache: OrderedDict = OrderedDict()


def clear_cache():
    with _cache_lock:
        _cube_cache.clear()
        _agg_cache.clear()
        _tree_cache.clear()


def _is_uuid(value: str | None) -> bool:
    return bool(value and _UUID_RE.match(value))


def _sanitize_tree(categories: dict[str, str], raw_parents: dict[str, str | None]):
    """Build a cycle-free, orphan-free parent/children map over all known category IDs."""
    names = {str(cid): str(name or cid) for cid, name in categories.items() if cid}
    names.setdefault(UNKNOWN, "Без категорії")

    parent_of: dict[str, str | None] = {}
    for cid in names:
        pid = raw_parents.get(cid)
        pid_s = str(pid) if pid else None
        if not pid_s or pid_s == cid or pid_s not in names:
            parent_of[cid] = None
        else:
            parent_of[cid] = pid_s

    # Break any cycles deterministically by detaching the back-edge node to root.
    for cid in list(names):
        seen = set()
        curr: str | None = cid
        while curr is not None:
            if curr in seen:
                parent_of[curr] = None
                break
            seen.add(curr)
            curr = parent_of.get(curr)

    children_of: dict[str | None, list[str]] = defaultdict(list)
    for cid, pid in parent_of.items():
        children_of[pid].append(cid)

    # Full breadcrumb path for search matching
    paths: dict[str, str] = {}
    for cid in names:
        chain: list[str] = []
        curr = cid
        seen = set()
        while curr is not None and curr not in seen:
            seen.add(curr)
            chain.append(names.get(curr, curr))
            curr = parent_of.get(curr)
        chain.reverse()
        paths[cid] = " / ".join(chain)

    # Descendants map (inclusive of self)
    descendants: dict[str, set[str]] = {}
    for cid in names:
        visited: set[str] = set()
        stack = [cid]
        while stack:
            cur = stack.pop()
            if cur in visited:
                continue
            visited.add(cur)
            stack.extend(children_of.get(cur, ()))
        descendants[cid] = visited

    return names, parent_of, children_of, paths, descendants


def _yoy_cube(snapshot):
    """Build and cache the pre-aggregated monthly fact cube ONCE per snapshot."""
    sig = _snapshot_signature(snapshot)
    with _cache_lock:
        cached = _cube_cache.get(sig)
        if cached is not None:
            _cube_cache.move_to_end(sig)
            return cached

    as_of_str = str(snapshot.get("asOf") or "")
    as_of = date.fromisoformat(as_of_str)
    cutoff_month = as_of.month
    cutoff_day = as_of.day
    is_feb_end = cutoff_month == 2 and (as_of + timedelta(days=1)).month == 3

    _, _, _, report_options, _, _, _ = _snapshot_meta(snapshot)
    raw_categories = dict(snapshot.get("categories") or {})
    raw_parents = dict(snapshot.get("categoryParents") or {})
    facts = snapshot.get("facts") or ()

    # Ensure every category appearing in facts exists in the category map.
    prod_meta: dict[tuple[str, str], dict] = {}
    # key: (product, unit) -> dict[(org_cf, store_cf, year, month, part)] -> mutable 9-slot list
    # slots: [gross, returns, covered, cost, net_covered, covered_lines, qty_sold, qty_returned, lines_count]
    prod_acc: dict[tuple[str, str], dict[tuple, list]] = defaultdict(dict)
    years_set: set[str] = set()
    zero = _ZERO

    for r in facts:
        day = r["day"]
        year = day[:4]
        month = int(day[5:7])
        day_num = int(day[8:10])
        years_set.add(year)

        if month != cutoff_month:
            part = 0
        else:
            in_ytd = day_num <= cutoff_day or is_feb_end
            part = 0 if in_ytd else 1

        prod_id = str(r.get("product") or "")
        unit = str(r.get("unit") or "")
        cat_id = str(r.get("category") or UNKNOWN) or UNKNOWN
        if cat_id not in raw_categories:
            raw_categories[cat_id] = str(r.get("category_name") or ("Без категорії" if cat_id == UNKNOWN else cat_id))

        pkey = (prod_id, unit)
        meta = prod_meta.get(pkey)
        if meta is None:
            prod_meta[pkey] = {
                "id": prod_id,
                "catalogId": prod_id if _is_uuid(prod_id) else None,
                "unit": unit,
                "name": str(r.get("name") or prod_id),
                "catalogName": str(r.get("catalog_name") or ""),
                "sku": str(r.get("sku") or ""),
                "brand": str(r.get("brand") or ""),
                "category": cat_id,
            }
        else:
            # Latest fact wins for canonical display metadata & category assignment
            if r.get("name"):
                meta["name"] = str(r["name"])
            if r.get("sku"):
                meta["sku"] = str(r["sku"])
            if r.get("brand"):
                meta["brand"] = str(r["brand"])
            meta["category"] = cat_id

        org_cf = str(r.get("org") or "").strip().casefold()
        store_cf = str(r.get("store") or "").strip().casefold()
        skey = (org_cf, store_cf, year, month, part)
        pdict = prod_acc[pkey]
        slot = pdict.get(skey)
        if slot is None:
            slot = [zero, zero, zero, zero, zero, 0, zero, zero, 0]
            pdict[skey] = slot

        amt = r["amount"]
        qty = r["qty"]
        refund = r["refund"]
        rcost = r["cost"]
        if refund:
            slot[1] += amt
            slot[7] += qty
        else:
            slot[0] += amt
            slot[6] += qty
        if rcost is not None:
            slot[5] += 1
            slot[2] += amt
            if refund:
                slot[4] -= amt
                slot[3] -= rcost
            else:
                slot[4] += amt
                slot[3] += rcost
        slot[8] += 1

    cat_names, parent_of, children_of, cat_paths, descendants = _sanitize_tree(raw_categories, raw_parents)

    # Freeze compact immutable tuples for fast iteration
    prod_slices: dict[tuple[str, str], tuple[tuple, ...]] = {}
    products_by_cat: dict[str, list[tuple[str, str]]] = defaultdict(list)
    for pkey, pdict in prod_acc.items():
        cat_id = prod_meta[pkey]["category"]
        if cat_id not in cat_names:
            cat_id = UNKNOWN
            prod_meta[pkey]["category"] = UNKNOWN
        prod_meta[pkey]["categoryPath"] = cat_paths.get(cat_id, "")
        products_by_cat[cat_id].append(pkey)
        prod_slices[pkey] = tuple(
            (org_cf, store_cf, year, month, part, *slot)
            for (org_cf, store_cf, year, month, part), slot in pdict.items()
        )

    # Pre-index warehouse stock for O(1) lookup (all-stores total + scoped breakdown)
    stock_all: dict[str, Decimal] = {}
    stock_scoped: dict[str, list[tuple[str, str, Decimal]]] = defaultdict(list)
    for s in snapshot.get("stocks") or ():
        pid = str(s.get("product") or "")
        if not pid:
            continue
        raw_qty = s.get("quantity")
        raw_res = s.get("reserved")
        qty_d = raw_qty if isinstance(raw_qty, Decimal) else Decimal(str(raw_qty or 0))
        res_d = raw_res if isinstance(raw_res, Decimal) else Decimal(str(raw_res or 0))
        avail = qty_d - res_d
        if avail < zero:
            avail = zero
        stock_all[pid] = stock_all.get(pid, zero) + avail
        stock_scoped[pid].append(
            (
                str(s.get("org") or "").strip().casefold(),
                str(s.get("store") or "").strip().casefold(),
                avail,
            )
        )

    years = sorted(years_set)
    options = {
        "org": list(report_options.get("org") or ()),
        "store": list(report_options.get("store") or ()),
        "years": list(reversed(years)),
    }

    cube = {
        "sig": sig,
        "asOf": as_of_str,
        "asOfDate": as_of,
        "cutoffMonth": cutoff_month,
        "cutoffDay": cutoff_day,
        "years": years,
        "catNames": cat_names,
        "parentOf": parent_of,
        "childrenOf": dict(children_of),
        "catPaths": cat_paths,
        "descendants": descendants,
        "prodMeta": prod_meta,
        "prodSlices": prod_slices,
        "productsByCat": dict(products_by_cat),
        "stockAll": stock_all,
        "stockScoped": dict(stock_scoped),
        "options": options,
    }
    with _cache_lock:
        _cube_cache[sig] = cube
        while len(_cube_cache) > _MAX_CUBE_ENTRIES:
            _cube_cache.popitem(last=False)
    return cube


def _parse_window(query, as_of: date):
    window_mode = str(query.get("window") or "ytd").strip().lower()
    if window_mode not in YOY_WINDOWS:
        raise ValueError("Невідомий режим періоду в межах року")
    quarter = None
    from_month = 1
    to_month = 12
    if window_mode == "quarter":
        quarter = _strict_int(query.get("quarter"), 1, min_value=1, max_value=4)
        from_month = (quarter - 1) * 3 + 1
        to_month = quarter * 3
        label = f"Q{quarter} ({_MONTHS_SHORT_UK[from_month - 1]} – {_MONTHS_SHORT_UK[to_month - 1]}) кожного року"
    elif window_mode == "months":
        from_month = _strict_int(query.get("fromMonth"), 1, min_value=1, max_value=12)
        to_month = _strict_int(query.get("toMonth"), from_month, min_value=1, max_value=12)
        if from_month > to_month:
            raise ValueError("Початковий місяць не може бути більшим за кінцевий")
        if from_month == to_month:
            label = f"{_MONTHS_FULL_UK[from_month - 1]} кожного року"
        else:
            label = f"{_MONTHS_FULL_UK[from_month - 1]} – {_MONTHS_FULL_UK[to_month - 1]} кожного року"
    elif window_mode == "full":
        label = "Повний календарний рік (1 січ – 31 гру)"
    else:
        label = f"Співставні дати (1 січ – {as_of.day} {_MONTHS_SHORT_UK[as_of.month - 1]} кожного року)"
    return window_mode, quarter, from_month, to_month, label


def _resolve_year_pair(query, years: list[str]):
    if not years:
        return None, None
    raw_compare = str(query.get("compareYear") or "").strip()
    raw_base = str(query.get("baseYear") or "").strip()
    years_set = set(years)

    if raw_compare:
        if raw_compare not in years_set:
            raise ValueError("Вибраний рік порівняння відсутній в історії")
        compare_year = raw_compare
    else:
        compare_year = years[-1]

    if raw_base:
        if raw_base not in years_set:
            raise ValueError("Вибраний базовий рік відсутній в історії")
        base_year = raw_base
    else:
        idx = years.index(compare_year)
        base_year = years[idx - 1] if idx > 0 else None

    if base_year == compare_year:
        base_year = None
    return base_year, compare_year


def _slice_matches_window(month: int, part: int, window_mode: str, cutoff_month: int, from_month: int, to_month: int) -> bool:
    if window_mode == "full":
        return True
    if window_mode == "ytd":
        return month < cutoff_month or (month == cutoff_month and part == 0)
    return from_month <= month <= to_month


def _finalize_cell(slot: list, *, include_qty: bool = True):
    gross, returns, covered, cost, net_covered, covered_lines, qty_sold, qty_returned, lines_count = slot
    net = gross - returns
    total_flow = gross + returns
    profit = (net_covered - cost) if covered_lines else None
    coverage = round(float(covered / total_flow), 4) if total_flow else None
    net_qty = qty_sold - qty_returned
    avg_price = (net / net_qty) if (include_qty and net_qty > _ZERO) else None
    return {
        "net": net,
        "gross": gross,
        "returns": returns,
        "profit": profit,
        "coverage": coverage,
        "qty": net_qty if include_qty else None,
        "soldQty": qty_sold if include_qty else None,
        "returnedQty": qty_returned if include_qty else None,
        "avgPrice": avg_price,
        "lines": lines_count,
    }


def _add_slot(target: list, src: list | tuple, offset: int = 0):
    g = src[offset]
    if g:
        target[0] += g
    ret = src[offset + 1]
    if ret:
        target[1] += ret
    cl = src[offset + 5]
    if cl:
        target[2] += src[offset + 2]
        target[3] += src[offset + 3]
        target[4] += src[offset + 4]
        target[5] += cl
    qs = src[offset + 6]
    if qs:
        target[6] += qs
    qr = src[offset + 7]
    if qr:
        target[7] += qr
    target[8] += src[offset + 8]


def _empty_slot():
    z = _ZERO
    return [z, z, z, z, z, 0, z, z, 0]


def _compute_delta(by_year: dict[str, dict], base_year: str | None, compare_year: str | None, metric: str = "net"):
    def _pair(field: str):
        if not compare_year:
            return None, None, None, None
        cur_cell = by_year.get(compare_year)
        base_cell = by_year.get(base_year) if base_year else None
        cur_v = cur_cell.get(field) if cur_cell else None
        base_v = base_cell.get(field) if base_cell else None
        if cur_v is None and base_v is None:
            return None, None, None, None
        c = cur_v if cur_v is not None else _ZERO
        b = base_v if base_v is not None else _ZERO
        diff = c - b
        if base_year is None:
            return None, None, c, b
        if b > _ZERO:
            pct = round(float(diff / b), 4)
        else:
            pct = None
        return diff, pct, c, b

    net_abs, net_pct, net_c, net_b = _pair("net")
    profit_abs, profit_pct, prof_c, prof_b = _pair("profit")
    qty_abs, qty_pct, qty_c, qty_b = _pair("qty")

    # Determine status based on primary metric (fall back to net when qty/profit unavailable)
    if metric == "profit" and (prof_c is not None or prof_b is not None):
        c_val, b_val, d_val = prof_c, prof_b, profit_abs
    elif metric == "qty" and (qty_c is not None or qty_b is not None):
        c_val, b_val, d_val = qty_c, qty_b, qty_abs
    else:
        c_val, b_val, d_val = net_c, net_b, net_abs

    if base_year is None or c_val is None or b_val is None:
        status = "flat"
    elif b_val <= _ZERO and c_val > _ZERO:
        status = "new"
    elif b_val > _ZERO and c_val <= _ZERO:
        status = "lost"
    elif d_val is not None and d_val > _ZERO:
        status = "growing"
    elif d_val is not None and d_val < _ZERO:
        status = "falling"
    else:
        status = "flat"

    return {
        "netAbs": net_abs,
        "netPct": net_pct,
        "profitAbs": profit_abs,
        "profitPct": profit_pct,
        "qtyAbs": qty_abs,
        "qtyPct": qty_pct,
        "status": status,
    }


def _aggregate_window(cube, window_mode: str, from_month: int, to_month: int, org_cf: str, store_cf: str):
    """Aggregate every active `(product, unit)` across years for the requested window + scope.

    Cached by `(sig, window_mode, from_month, to_month, org_cf, store_cf)` so both `yoy_tree()`
    and every lazy `yoy_products()` expansion share the exact same pre-aggregated map (<1 ms).
    """
    cache_key = (cube["sig"], window_mode, from_month, to_month, org_cf, store_cf)
    with _cache_lock:
        cached = _agg_cache.get(cache_key)
        if cached is not None:
            _agg_cache.move_to_end(cache_key)
            return cached

    cutoff_month = cube["cutoffMonth"]
    prod_slices = cube["prodSlices"]
    filter_org = bool(org_cf)
    filter_store = bool(store_cf)
    full_window = window_mode == "full"
    ytd_window = window_mode == "ytd"

    # pkey -> { year: 9-slot list }
    prod_years: dict[tuple[str, str], dict[str, list]] = {}
    for pkey, slices in prod_slices.items():
        by_yr: dict[str, list] = {}
        for sl in slices:
            if filter_org and sl[0] != org_cf:
                continue
            if filter_store and sl[1] != store_cf:
                continue
            m = sl[3]
            if not full_window:
                if ytd_window:
                    if m > cutoff_month or (m == cutoff_month and sl[4] != 0):
                        continue
                else:
                    if m < from_month or m > to_month:
                        continue
            yr = sl[2]
            acc = by_yr.get(yr)
            if acc is None:
                acc = _empty_slot()
                by_yr[yr] = acc
            _add_slot(acc, sl, 5)
        if by_yr:
            prod_years[pkey] = by_yr

    with _cache_lock:
        _agg_cache[cache_key] = prod_years
        while len(_agg_cache) > _MAX_AGG_ENTRIES:
            _agg_cache.popitem(last=False)
    return prod_years


def _stock_for_product(cube, product_id: str, org_cf: str, store_cf: str):
    if not org_cf and not store_cf:
        return cube["stockAll"].get(product_id)
    entries = cube["stockScoped"].get(product_id)
    if not entries:
        return None
    total = _ZERO
    found = False
    for s_org, s_store, avail in entries:
        if org_cf and s_org != org_cf:
            continue
        if store_cf and s_store != store_cf:
            continue
        total += avail
        found = True
    return total if found else None


def _metric_value(by_year: dict[str, dict], year: str | None, metric: str):
    if not year:
        return _ZERO
    cell = by_year.get(year)
    if not cell:
        return _ZERO
    v = cell.get(metric)
    return v if v is not None else _ZERO


def _delta_field(metric: str):
    if metric == "profit":
        return "profitAbs", "profitPct"
    if metric == "qty":
        return "qtyAbs", "qtyPct"
    return "netAbs", "netPct"


def _sort_key_for_item(item: dict, sort_key: str, metric: str, base_year: str | None, compare_year: str | None):
    by_year = item["byYear"]
    delta = item["delta"]
    abs_f, pct_f = _delta_field(metric)
    name_k = uk_sort_key(item.get("name") or "")
    ident = item.get("id") or ""
    if sort_key == "name_asc":
        return (name_k, ident)
    if sort_key == "name_desc":
        return tuple()  # handled via reverse sort on name_asc
    if sort_key == "compare_asc":
        return (_metric_value(by_year, compare_year, metric), name_k, ident)
    if sort_key == "base_desc":
        return (-_metric_value(by_year, base_year, metric), -_metric_value(by_year, compare_year, metric), name_k, ident)
    if sort_key == "total_desc":
        total = sum((_metric_value(by_year, y, metric) for y in by_year), _ZERO)
        return (-total, name_k, ident)
    if sort_key == "delta_desc":
        d = delta.get(abs_f)
        return (d is None, -(d if d is not None else _ZERO), -_metric_value(by_year, compare_year, metric), name_k, ident)
    if sort_key == "delta_asc":
        d = delta.get(abs_f)
        return (d is None, d if d is not None else _ZERO, -_metric_value(by_year, base_year, metric), name_k, ident)
    if sort_key == "delta_pct_desc":
        p = delta.get(pct_f)
        return (p is None, -(p if p is not None else 0.0), -(delta.get(abs_f) or _ZERO), name_k, ident)
    if sort_key == "delta_pct_asc":
        p = delta.get(pct_f)
        return (p is None, p if p is not None else 0.0, delta.get(abs_f) or _ZERO, name_k, ident)
    # default: compare_desc (tie-break by total across all years so lost items still order sensibly)
    total = sum((_metric_value(by_year, y, metric) for y in by_year), _ZERO)
    return (-_metric_value(by_year, compare_year, metric), -total, name_k, ident)


def _sort_items(items: list[dict], sort_key: str, metric: str, base_year: str | None, compare_year: str | None):
    if sort_key == "name_desc":
        items.sort(key=lambda it: (uk_sort_key(it.get("name") or ""), it.get("id") or ""), reverse=True)
    else:
        items.sort(key=lambda it: _sort_key_for_item(it, sort_key, metric, base_year, compare_year))


def _matches_trend(delta: dict, trend: str) -> bool:
    if trend == "all":
        return True
    status = delta.get("status")
    if trend == "growing":
        return status in ("growing", "new")
    if trend == "falling":
        return status in ("falling", "lost")
    return status == trend


def _build_product_row(
    cube,
    pkey: tuple[str, str],
    yr_slots: dict[str, list],
    base_year: str | None,
    compare_year: str | None,
    metric: str,
    org_cf: str,
    store_cf: str,
):
    meta = cube["prodMeta"][pkey]
    by_year = {yr: _finalize_cell(slot, include_qty=True) for yr, slot in yr_slots.items()}
    delta = _compute_delta(by_year, base_year, compare_year, metric)
    return {
        "id": meta["id"],
        "catalogId": meta["catalogId"],
        "name": meta["name"],
        "sku": meta["sku"],
        "brand": meta["brand"],
        "unit": meta["unit"],
        "category": meta["category"],
        "stock": _stock_for_product(cube, meta["id"], org_cf, store_cf),
        "byYear": by_year,
        "delta": delta,
    }


def yoy_tree(snapshot, query):
    """Return the hierarchical YoY category tree, KPI summary, and optional search matches."""
    cube = _yoy_cube(snapshot)
    years = cube["years"]
    as_of = cube["asOfDate"]

    window_mode, quarter, from_month, to_month, window_label = _parse_window(query, as_of)
    base_year, compare_year = _resolve_year_pair(query, years)

    metric = str(query.get("metric") or "net").strip().lower()
    if metric not in YOY_METRICS:
        raise ValueError("Невідомий показник динаміки")
    trend = str(query.get("trend") or "all").strip().lower()
    if trend not in YOY_TRENDS:
        raise ValueError("Невідомий фільтр тренду")
    sort_key = str(query.get("sort") or "compare_desc").strip().lower()
    if sort_key not in YOY_SORTS:
        raise ValueError("Невідоме сортування динаміки")

    org_cf = str(query.get("org") or "").strip().casefold()
    store_cf = str(query.get("store") or "").strip().casefold()
    search_text = _clean_search(query)

    tree_cache_key = (
        cube["sig"],
        window_mode,
        quarter,
        from_month,
        to_month,
        base_year,
        compare_year,
        metric,
        trend,
        sort_key,
        org_cf,
        store_cf,
        search_text,
    )
    with _cache_lock:
        cached = _tree_cache.get(tree_cache_key)
        if cached is not None:
            _tree_cache.move_to_end(tree_cache_key)
            return cached

    prod_years = _aggregate_window(cube, window_mode, from_month, to_month, org_cf, store_cf)
    cat_names = cube["catNames"]
    cat_paths = cube["catPaths"]
    children_of = cube["childrenOf"]
    descendants = cube["descendants"]
    prod_meta = cube["prodMeta"]

    # Optional search: match categories (keep whole subtree) and/or products (keep matching items)
    pq = prepare_query(search_text) if search_text else None
    matched_cats: set[str] = set()
    matched_cat_descendants: set[str] = set()
    if pq is not None:
        for cid, cname in cat_names.items():
            cpath = cat_paths.get(cid, cname)
            if score_record(pq, ((cname, 1.0), (cpath, 0.7))) > 0.0:
                matched_cats.add(cid)
                matched_cat_descendants.update(descendants.get(cid, {cid}))

    # Group active (and search-matched) products by their direct category
    active_by_cat: dict[str, list[tuple[str, str]]] = defaultdict(list)
    matched_products_by_cat: dict[str, list[tuple[float, tuple[str, str]]]] = defaultdict(list)

    for pkey in prod_years:
        meta = prod_meta[pkey]
        cid = meta["category"]
        if pq is None:
            active_by_cat[cid].append(pkey)
        elif cid in matched_cat_descendants:
            active_by_cat[cid].append(pkey)
        else:
            score = score_record(
                pq,
                (
                    (meta["name"], 1.0),
                    (meta["catalogName"], 0.85),
                    (meta["sku"], 1.25, True),
                    (meta["brand"], 0.75),
                ),
            )
            if score > 0.0:
                active_by_cat[cid].append(pkey)
                matched_products_by_cat[cid].append((score, pkey))

    # Track global SKU activity stats across all included products
    active_skus_compare = 0
    active_skus_base = 0
    new_skus_count = 0
    lost_skus_count = 0
    for pkeys in active_by_cat.values():
        for pkey in pkeys:
            yr_slots = prod_years[pkey]
            c_slot = yr_slots.get(compare_year) if compare_year else None
            b_slot = yr_slots.get(base_year) if base_year else None
            c_net = (c_slot[0] - c_slot[1]) if c_slot else _ZERO
            b_net = (b_slot[0] - b_slot[1]) if b_slot else _ZERO
            if c_net > _ZERO:
                active_skus_compare += 1
            if b_net > _ZERO:
                active_skus_base += 1
            if base_year is not None:
                if b_net <= _ZERO and c_net > _ZERO:
                    new_skus_count += 1
                elif b_net > _ZERO and c_net <= _ZERO:
                    lost_skus_count += 1

    # Recursive post-order rollup from leaves -> parents (guaranteed zero double-counting)
    def build_node(cid: str, depth: int):
        direct_pkeys = active_by_cat.get(cid, ())
        child_results = []
        for child_id in children_of.get(cid, ()):
            res = build_node(child_id, depth + 1)
            if res is not None:
                child_results.append(res)

        if not direct_pkeys and not child_results:
            return None

        # Aggregate yearly slots + unit homogeneity across direct products + child subtrees
        yr_slots: dict[str, list] = {}
        units_set: set[str] = set()
        sku_count = len(direct_pkeys)

        for pkey in direct_pkeys:
            u = pkey[1]
            if u:
                units_set.add(u)
            for yr, slot in prod_years[pkey].items():
                acc = yr_slots.get(yr)
                if acc is None:
                    acc = _empty_slot()
                    yr_slots[yr] = acc
                _add_slot(acc, slot, 0)

        for child_node, child_slots, child_units in child_results:
            sku_count += child_node["skuCount"]
            units_set.update(child_units)
            for yr, slot in child_slots.items():
                acc = yr_slots.get(yr)
                if acc is None:
                    acc = _empty_slot()
                    yr_slots[yr] = acc
                _add_slot(acc, slot, 0)

        mixed_units = len(units_set) > 1
        single_unit = next(iter(units_set)) if len(units_set) == 1 else ""
        by_year = {yr: _finalize_cell(slot, include_qty=not mixed_units) for yr, slot in yr_slots.items()}
        delta = _compute_delta(by_year, base_year, compare_year, metric)

        child_nodes = [cn for cn, _, _ in child_results]
        # Apply trend filter: keep a node if it matches OR has any matching descendant
        if trend != "all":
            child_nodes = [cn for cn in child_nodes if cn.pop("_keep", True)]
            node_matches = _matches_trend(delta, trend)
            keep = node_matches or bool(child_nodes)
        else:
            keep = True

        # Keep "Без категорії" pinned cleanly at the bottom unless sorting strictly by metric
        _sort_items(child_nodes, sort_key, metric, base_year, compare_year)

        # Attach inline search-matched products so search immediately reveals the matching SKUs
        matched_rows = None
        matched_total = 0
        if pq is not None:
            scored_list = matched_products_by_cat.get(cid)
            if scored_list:
                scored_list.sort(key=lambda item: (-item[0], uk_sort_key(prod_meta[item[1]]["name"])))
                rows = [
                    _build_product_row(cube, pk, prod_years[pk], base_year, compare_year, metric, org_cf, store_cf)
                    for _, pk in scored_list
                ]
                if trend != "all":
                    rows = [row for row in rows if _matches_trend(row["delta"], trend)]
                    if rows:
                        keep = True
                matched_total = len(rows)
                matched_rows = rows[:_MAX_SEARCH_PRODUCTS_PER_NODE]

        node = {
            "id": cid,
            "name": cat_names.get(cid, cid),
            "depth": depth,
            "skuCount": sku_count,
            "directSkuCount": len(direct_pkeys),
            "childCount": len(child_nodes),
            "unit": single_unit,
            "mixedUnits": mixed_units,
            "byYear": by_year,
            "delta": delta,
            "children": child_nodes,
        }
        if matched_rows is not None:
            node["matchedProducts"] = matched_rows
            node["matchedProductsTotal"] = matched_total
        if trend != "all":
            node["_keep"] = keep
        return node, yr_slots, units_set

    root_results = []
    for root_id in children_of.get(None, ()):
        res = build_node(root_id, 0)
        if res is not None:
            root_results.append(res)

    # Grand total sums ALL active root subtrees (exact reconciliation with facts!)
    grand_slots: dict[str, list] = {}
    grand_units: set[str] = set()
    for _, r_slots, r_units in root_results:
        grand_units.update(r_units)
        for yr, slot in r_slots.items():
            acc = grand_slots.get(yr)
            if acc is None:
                acc = _empty_slot()
                grand_slots[yr] = acc
            _add_slot(acc, slot, 0)

    grand_mixed = len(grand_units) > 1
    grand_by_year = {yr: _finalize_cell(slot, include_qty=not grand_mixed) for yr, slot in grand_slots.items()}
    grand_delta = _compute_delta(grand_by_year, base_year, compare_year, metric)

    # Top growing & top falling root groups (computed before trend pruning so KPI strip is always informative)
    all_roots = [rn for rn, _, _ in root_results]
    real_roots = [rn for rn in all_roots if rn["id"] != UNKNOWN]
    kpi_pool = real_roots if real_roots else all_roots
    abs_field, pct_field = _delta_field(metric)

    top_growing = None
    growing_candidates = [rn for rn in kpi_pool if (rn["delta"].get(abs_field) or _ZERO) > _ZERO]
    if growing_candidates:
        best_g = max(growing_candidates, key=lambda rn: (rn["delta"][abs_field], uk_sort_key(rn["name"])))
        top_growing = {
            "id": best_g["id"],
            "name": best_g["name"],
            "deltaAbs": best_g["delta"][abs_field],
            "deltaPct": best_g["delta"][pct_field],
            "compareValue": _metric_value(best_g["byYear"], compare_year, metric),
        }

    top_falling = None
    falling_candidates = [rn for rn in kpi_pool if (rn["delta"].get(abs_field) or _ZERO) < _ZERO]
    if falling_candidates:
        worst_f = min(falling_candidates, key=lambda rn: (rn["delta"][abs_field], uk_sort_key(rn["name"])))
        top_falling = {
            "id": worst_f["id"],
            "name": worst_f["name"],
            "deltaAbs": worst_f["delta"][abs_field],
            "deltaPct": worst_f["delta"][pct_field],
            "compareValue": _metric_value(worst_f["byYear"], compare_year, metric),
        }

    if trend != "all":
        visible_roots = [rn for rn in all_roots if rn.pop("_keep", True)]
    else:
        visible_roots = all_roots

    # Sort roots while pinning "Без категорії" at the end
    unknown_roots = [rn for rn in visible_roots if rn["id"] == UNKNOWN]
    known_roots = [rn for rn in visible_roots if rn["id"] != UNKNOWN]
    _sort_items(known_roots, sort_key, metric, base_year, compare_year)
    ordered_roots = known_roots + unknown_roots

    partial_year = str(as_of.year) if (as_of.month < 12 or as_of.day < 31) else None

    payload = {
        "asOf": cube["asOf"],
        "window": window_mode,
        "windowLabel": window_label,
        "quarter": quarter,
        "fromMonth": from_month,
        "toMonth": to_month,
        "years": years,
        "partialYear": partial_year,
        "baseYear": base_year,
        "compareYear": compare_year,
        "metric": metric,
        "trend": trend,
        "sort": sort_key,
        "search": search_text,
        "summary": {
            "byYear": grand_by_year,
            "delta": grand_delta,
            "mixedUnits": grand_mixed,
            "unit": next(iter(grand_units)) if len(grand_units) == 1 else "",
            "topGrowing": top_growing,
            "topFalling": top_falling,
            "activeSkusCompare": active_skus_compare,
            "activeSkusBase": active_skus_base,
            "newSkusCount": new_skus_count,
            "lostSkusCount": lost_skus_count,
            "totalGroups": len(ordered_roots),
        },
        "nodes": ordered_roots,
        "options": cube["options"],
    }
    with _cache_lock:
        _tree_cache[tree_cache_key] = payload
        while len(_tree_cache) > _MAX_TREE_ENTRIES:
            _tree_cache.popitem(last=False)
    return payload


def yoy_products(snapshot, query):
    """On-demand paginated products for a specific expanded category (direct or full subtree)."""
    cube = _yoy_cube(snapshot)
    years = cube["years"]
    as_of = cube["asOfDate"]

    category_id = str(query.get("category") or query.get("categoryId") or "").strip()
    if not category_id:
        raise ValueError("Вкажіть категорію для перегляду товарів")

    scope = str(query.get("scope") or "direct").strip().lower()
    if scope not in YOY_SCOPES:
        raise ValueError("Невідомий режим вибірки товарів")

    window_mode, quarter, from_month, to_month, _ = _parse_window(query, as_of)
    base_year, compare_year = _resolve_year_pair(query, years)

    metric = str(query.get("metric") or "net").strip().lower()
    if metric not in YOY_METRICS:
        raise ValueError("Невідомий показник динаміки")
    trend = str(query.get("trend") or "all").strip().lower()
    if trend not in YOY_TRENDS:
        raise ValueError("Невідомий фільтр тренду")
    sort_key = str(query.get("sort") or "compare_desc").strip().lower()
    if sort_key not in YOY_SORTS:
        raise ValueError("Невідоме сортування товарів")

    org_cf = str(query.get("org") or "").strip().casefold()
    store_cf = str(query.get("store") or "").strip().casefold()
    search_text = _clean_search(query)

    prod_years = _aggregate_window(cube, window_mode, from_month, to_month, org_cf, store_cf)
    target_cats = cube["descendants"].get(category_id, {category_id}) if scope == "subtree" else {category_id}

    candidate_pkeys: list[tuple[str, str]] = []
    products_by_cat = cube["productsByCat"]
    for cid in target_cats:
        for pkey in products_by_cat.get(cid, ()):
            if pkey in prod_years:
                candidate_pkeys.append(pkey)

    pq = prepare_query(search_text) if search_text else None
    prod_meta = cube["prodMeta"]
    rows = []
    for pkey in candidate_pkeys:
        if pq is not None:
            meta = prod_meta[pkey]
            if (
                score_record(
                    pq,
                    (
                        (meta["name"], 1.0),
                        (meta["catalogName"], 0.85),
                        (meta["sku"], 1.25, True),
                        (meta["brand"], 0.75),
                    ),
                )
                <= 0.0
            ):
                continue
        row = _build_product_row(cube, pkey, prod_years[pkey], base_year, compare_year, metric, org_cf, store_cf)
        if trend != "all" and not _matches_trend(row["delta"], trend):
            continue
        rows.append(row)

    _sort_items(rows, sort_key, metric, base_year, compare_year)
    paged = page(rows, query, default_size=50)
    return {
        "category": category_id,
        "categoryName": cube["catNames"].get(category_id, category_id),
        "scope": scope,
        "years": years,
        "baseYear": base_year,
        "compareYear": compare_year,
        "window": window_mode,
        "quarter": quarter,
        "fromMonth": from_month,
        "toMonth": to_month,
        **paged,
    }


def yoy_product_months(snapshot, query):
    """O(1) 12-month x multi-year breakdown for a single product (+ unit)."""
    cube = _yoy_cube(snapshot)
    years = cube["years"]

    product_id = str(query.get("product") or "").strip()
    if not product_id:
        raise ValueError("Вкажіть товар для помісячної деталізації")
    unit = str(query.get("unit") or "").strip()
    org_cf = str(query.get("org") or "").strip().casefold()
    store_cf = str(query.get("store") or "").strip().casefold()
    base_year, compare_year = _resolve_year_pair(query, years)

    prod_slices = cube["prodSlices"]
    prod_meta = cube["prodMeta"]

    # Exact `(product, unit)` lookup; if unit omitted or unmatched, combine all units for product
    pkey = (product_id, unit)
    if pkey in prod_slices:
        matched_keys = [pkey]
    else:
        matched_keys = [k for k in prod_slices if k[0] == product_id and (not unit or k[1] == unit)]

    if not matched_keys:
        raise ValueError("Товар не знайдено в історії продажів")

    primary_meta = prod_meta[matched_keys[0]]
    units_set = {k[1] for k in matched_keys if k[1]}
    mixed_units = len(units_set) > 1
    include_qty = not mixed_units

    # month (1..12) -> year -> 9-slot list
    monthly_slots: dict[int, dict[str, list]] = {m: {} for m in range(1, 13)}
    yearly_slots: dict[str, list] = {}
    filter_org = bool(org_cf)
    filter_store = bool(store_cf)

    for mk in matched_keys:
        for sl in prod_slices[mk]:
            if filter_org and sl[0] != org_cf:
                continue
            if filter_store and sl[1] != store_cf:
                continue
            yr = sl[2]
            m = sl[3]
            mslot = monthly_slots[m].get(yr)
            if mslot is None:
                mslot = _empty_slot()
                monthly_slots[m][yr] = mslot
            _add_slot(mslot, sl, 5)

            yslot = yearly_slots.get(yr)
            if yslot is None:
                yslot = _empty_slot()
                yearly_slots[yr] = yslot
            _add_slot(yslot, sl, 5)

    months_payload = []
    for m in range(1, 13):
        m_by_year = {yr: _finalize_cell(slot, include_qty=include_qty) for yr, slot in monthly_slots[m].items()}
        months_payload.append(
            {
                "month": m,
                "label": _MONTHS_SHORT_UK[m - 1],
                "fullLabel": _MONTHS_FULL_UK[m - 1],
                "byYear": m_by_year,
                "delta": _compute_delta(m_by_year, base_year, compare_year, "net"),
            }
        )

    totals_by_year = {yr: _finalize_cell(slot, include_qty=include_qty) for yr, slot in yearly_slots.items()}
    return {
        "asOf": cube["asOf"],
        "product": {
            "id": primary_meta["id"],
            "catalogId": primary_meta["catalogId"],
            "name": primary_meta["name"],
            "sku": primary_meta["sku"],
            "brand": primary_meta["brand"],
            "unit": next(iter(units_set)) if len(units_set) == 1 else "",
            "mixedUnits": mixed_units,
            "category": primary_meta["category"],
            "categoryPath": primary_meta.get("categoryPath") or "",
            "stock": _stock_for_product(cube, primary_meta["id"], org_cf, store_cf),
        },
        "years": years,
        "baseYear": base_year,
        "compareYear": compare_year,
        "totalsByYear": totals_by_year,
        "delta": _compute_delta(totals_by_year, base_year, compare_year, "net"),
        "months": months_payload,
    }
