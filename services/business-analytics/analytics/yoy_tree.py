"""Hierarchical Year-over-Year (YoY) sales dynamics: Groups -> Subgroups -> Products -> Months.

Performance & safety design:
1. `_yoy_cube(snapshot)` scans `snapshot["facts"]` ONCE per snapshot (no secondary full scans)
   under a per-snapshot single-flight lock and builds a compact multi-dimensional numeric tuple
   index keyed by `(product, unit)` with `(org, store, origin, year, month, part)` slices
   (where `part=0` covers days <= asOf.day in the cutoff month so YTD, full-year, quarter, and
   arbitrary month ranges are exact to the day without ever re-scanning raw facts).
2. Snapshot cache signature is keyed on `(id(facts), id(stocks), asOf, updated, len(facts),
   len(cats))` so lazy `/forecast` model building never invalidates or duplicates the YoY cube.
3. `_aggregate_window(...)` computes per-(product, unit) yearly totals for the requested
   `(window, org, store, brand, origin)` slice with single-flight locking, bounded LRU cache,
   and O(1) short-circuiting for unknown dimension values (preventing cache-eviction DoS).
4. `yoy_tree()` returns the full category hierarchy with all three metrics (`net`, `profit`,
   `qty`), Price/Volume mix (`avgPrice`, `margin`), per-pair SKU statistics, and direct-bucket
   subtotals so metric switching, year-pair switching, and group expansion are 0 ms client-side.
5. `yoy_products()`, `yoy_product_months()`, and `yoy_category_months()` serve lazy on-demand
   product pages and 12-month x multi-year detail breakdowns in O(1) / <5 ms.
"""

from __future__ import annotations

from collections import OrderedDict, defaultdict
import calendar
from datetime import date, timedelta
from decimal import Decimal, ROUND_HALF_UP
import re
from threading import Lock

from .register import UNKNOWN, unit_label
from .reports import _clean_search, _strict_int, page
from .search_utils import prepare_query, score_record, uk_sort_key

YOY_WINDOWS = frozenset({"ytd", "full", "quarter", "months"})
YOY_METRICS = frozenset({"net", "profit", "qty"})
YOY_TRENDS = frozenset({"all", "growing", "falling", "new", "lost"})
YOY_ORIGINS = frozenset({"accounting", "web"})
YOY_GROUP_BY = frozenset({"category", "brand"})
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
_YEAR_RE = re.compile(r"^\d{4}$")
_ZERO = Decimal(0)
_CENT = Decimal("0.01")
_PRICE_UP_THRESHOLD = Decimal("1.01")
_MAX_PARAM_LEN = 160
_BRAND_PREFIX = "brand:"
_BRAND_CAT_SEP = "::cat:"
_NO_BRAND_KEY = "__none__"

_MONTHS_SHORT_UK = ("Січ", "Лют", "Бер", "Кві", "Тра", "Чер", "Лип", "Сер", "Вер", "Жов", "Лис", "Гру")
_MONTHS_GENITIVE_UK = (
    "січня",
    "лютого",
    "березня",
    "квітня",
    "травня",
    "червня",
    "липня",
    "серпня",
    "вересня",
    "жовтня",
    "листопада",
    "грудня",
)
_QUARTERS_UK = ("I", "II", "III", "IV")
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
_ORIGIN_LABELS = {
    "accounting": "Магазин / Каса",
    "web": "Сайт",
}

_MAX_CUBE_ENTRIES = 1
_MAX_AGG_ENTRIES = 16
_MAX_TREE_ENTRIES = 32
_MAX_PRODUCTS_ENTRIES = 64
_MAX_SEARCH_PRODUCTS_PER_NODE = 60
_MAX_SEARCH_PRODUCTS_TOTAL = 200
_MAX_PAIR_STATS_YEARS = 6

_cache_lock = Lock()
_cube_cache: OrderedDict = OrderedDict()
_agg_cache: OrderedDict = OrderedDict()
_tree_cache: OrderedDict = OrderedDict()
_products_cache: OrderedDict = OrderedDict()
_cube_inflight: dict[tuple, Lock] = {}
_agg_inflight: dict[tuple, Lock] = {}


class YoyNotFoundError(LookupError):
    """Raised when a requested YoY product or category does not exist in history."""


def clear_cache():
    with _cache_lock:
        _cube_cache.clear()
        _agg_cache.clear()
        _tree_cache.clear()
        _products_cache.clear()


def _is_uuid(value: str | None) -> bool:
    return bool(value and _UUID_RE.match(value))


def _yoy_snapshot_signature(snapshot) -> tuple:
    """Stable YoY signature unaffected by shallow snapshot copies (e.g. lazy `/forecast` models)."""
    facts = snapshot.get("facts") or ()
    stocks = snapshot.get("stocks") or ()
    cats = snapshot.get("categories") or {}
    return (
        snapshot.get("supplierProducts", id(facts)),
        id(stocks) if "supplierProducts" not in snapshot else None,
        snapshot.get("asOf"),
        snapshot.get("updated"),
        len(facts),
        len(cats),
    )


def _clean_dim_param(raw, label: str = "параметр") -> str:
    if raw is None:
        return ""
    val = str(raw).strip()
    if len(val) > _MAX_PARAM_LEN:
        raise ValueError(f"Занадто довге значення: {label}")
    return val


def _parse_origin(query) -> str:
    raw = _clean_dim_param(query.get("origin"), "фільтр каналу").lower()
    if raw and raw not in YOY_ORIGINS:
        raise ValueError("Невідомий канал продажів")
    return raw


def _parse_stockout(query) -> bool:
    raw = _clean_dim_param(query.get("stockout"), "фільтр дефіциту").lower()
    if raw in ("", "0", "false"):
        return False
    if raw in ("1", "true"):
        return True
    raise ValueError("Некоректний параметр фільтра дефіциту")


def _parse_price_up_qty_down(query) -> bool:
    raw = _clean_dim_param(query.get("priceUpQtyDown"), "фільтр ціни й кількості").lower()
    if raw in ("", "0", "false"):
        return False
    if raw in ("1", "true"):
        return True
    raise ValueError("Некоректний параметр фільтра ціни й кількості")


def _parse_group_by(query) -> str:
    raw = _clean_dim_param(query.get("groupBy"), "режим групування").lower() or "category"
    if raw not in YOY_GROUP_BY:
        raise ValueError("Невідомий режим групування")
    return raw


def _parse_brand_node_id(raw_cat: str) -> tuple[str | None, str | None]:
    """Parse synthetic brand tree IDs (`brand:<cf>` or `brand:<cf>::cat:<cid>`)."""
    if not raw_cat.startswith(_BRAND_PREFIX):
        return None, None
    rest = raw_cat[len(_BRAND_PREFIX) :]
    if _BRAND_CAT_SEP in rest:
        b_part, c_part = rest.split(_BRAND_CAT_SEP, 1)
        b_cf = "" if b_part == _NO_BRAND_KEY else b_part.casefold()
        return b_cf, c_part
    b_cf = "" if rest == _NO_BRAND_KEY else rest.casefold()
    return b_cf, None


def validate_yoy_query(route: str, query) -> None:
    """Validate all static YoY query parameters before touching snapshot loading or caches."""
    for key in ("org", "store", "brand", "category", "categoryId", "product", "unit", "search"):
        if key in query and len(str(query[key])) > _MAX_PARAM_LEN:
            raise ValueError("Занадто довгий параметр запиту")

    _parse_origin(query)

    for ykey in ("baseYear", "compareYear"):
        raw_y = str(query.get(ykey) or "").strip()
        if raw_y and not _YEAR_RE.match(raw_y):
            raise ValueError("Некоректний формат року")

    if route in ("/yoy", "/yoy-products"):
        _parse_stockout(query)
        _parse_price_up_qty_down(query)
        _parse_group_by(query)
        window_mode = str(query.get("window") or "ytd").strip().lower()
        if window_mode not in YOY_WINDOWS:
            raise ValueError("Невідомий режим періоду")
        if window_mode == "quarter":
            _strict_int(query.get("quarter"), 1, min_value=1, max_value=4)
        elif window_mode == "months":
            fm = _strict_int(query.get("fromMonth"), 1, min_value=1, max_value=12)
            tm = _strict_int(query.get("toMonth"), fm, min_value=1, max_value=12)
            if fm > tm:
                raise ValueError("Початковий місяць не може бути більшим за кінцевий")
        if "metric" in query and str(query["metric"]).strip().lower() not in YOY_METRICS:
            raise ValueError("Невідомий показник динаміки")
        if "trend" in query and str(query["trend"]).strip().lower() not in YOY_TRENDS:
            raise ValueError("Невідомий фільтр динаміки")
        if "sort" in query and str(query["sort"]).strip().lower() not in YOY_SORTS:
            raise ValueError("Невідоме сортування динаміки")
        if "scope" in query and str(query["scope"]).strip().lower() not in YOY_SCOPES:
            raise ValueError("Невідомий режим вибірки товарів")
        if route == "/yoy-products" and not (str(query.get("category") or "").strip() or str(query.get("categoryId") or "").strip()):
            raise ValueError("Вкажіть категорію")
    elif route == "/yoy-product-months":
        if not str(query.get("product") or "").strip():
            raise ValueError("Вкажіть товар")
    elif route == "/yoy-category-months":
        if not (str(query.get("category") or "").strip() or str(query.get("categoryId") or "").strip()):
            raise ValueError("Вкажіть категорію")
        if "scope" in query and str(query["scope"]).strip().lower() not in YOY_SCOPES:
            raise ValueError("Невідомий режим вибірки категорії")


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


def _build_cube_uncached(snapshot, sig: tuple):
    as_of_str = str(snapshot.get("asOf") or "").strip()
    as_of = date.fromisoformat(as_of_str) if as_of_str else date.today()
    if not as_of_str:
        as_of_str = str(as_of)
    cutoff_month = as_of.month
    cutoff_day = as_of.day
    is_feb_end = cutoff_month == 2 and (as_of + timedelta(days=1)).month == 3

    locations = snapshot.get("locations") or {}
    raw_categories = dict(snapshot.get("categories") or {})
    raw_parents = dict(snapshot.get("categoryParents") or {})
    facts = snapshot.get("facts") or ()

    prod_meta: dict[tuple[str, str], dict] = {}
    # key: (product, unit) -> dict[(org_cf, store_cf, origin_cf, year, month, part)] -> 9-slot mutable list
    # slots: [gross, returns, covered, cost, net_covered, covered_lines, qty_sold, qty_returned, lines_count]
    prod_acc: dict[tuple[str, str], dict[tuple, list]] = defaultdict(dict)
    years_set: set[str] = set()
    orgs_raw: dict[str, str] = {}
    stores_raw: dict[str, str] = {}
    brands_raw: dict[str, str] = {}
    origins_seen: set[str] = set()
    units_by_prod_id: dict[str, set[str]] = defaultdict(set)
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
        unit = unit_label(r.get("unit") or "")
        cat_id = str(r.get("category") or UNKNOWN) or UNKNOWN
        if cat_id not in raw_categories:
            raw_categories[cat_id] = str(r.get("category_name") or ("Без категорії" if cat_id == UNKNOWN else cat_id))

        raw_brand = str(r.get("brand") or "").strip()
        brand_cf = raw_brand.casefold()
        if brand_cf and brand_cf not in brands_raw:
            brands_raw[brand_cf] = raw_brand

        pkey = (prod_id, unit)
        units_by_prod_id[prod_id].add(unit)
        meta = prod_meta.get(pkey)
        if meta is None:
            prod_meta[pkey] = {
                "id": prod_id,
                "catalogId": prod_id if _is_uuid(prod_id) else None,
                "unit": unit,
                "name": str(r.get("name") or prod_id),
                "catalogName": str(r.get("catalog_name") or ""),
                "sku": str(r.get("sku") or ""),
                "brand": raw_brand,
                "brandCf": brand_cf,
                "category": cat_id,
                "lastDay": day,
            }
        else:
            newer = day >= meta["lastDay"]
            if newer:
                meta["lastDay"] = day
                if r.get("name"):
                    meta["name"] = str(r["name"])
                if r.get("catalog_name"):
                    meta["catalogName"] = str(r["catalog_name"])
                if r.get("sku"):
                    meta["sku"] = str(r["sku"])
                if raw_brand:
                    meta["brand"] = raw_brand
                    meta["brandCf"] = brand_cf
                if cat_id != UNKNOWN or meta["category"] == UNKNOWN:
                    meta["category"] = cat_id
            else:
                if not meta["catalogName"] and r.get("catalog_name"):
                    meta["catalogName"] = str(r["catalog_name"])
                if not meta["sku"] and r.get("sku"):
                    meta["sku"] = str(r["sku"])
                if not meta["brand"] and raw_brand:
                    meta["brand"] = raw_brand
                    meta["brandCf"] = brand_cf
                if meta["category"] == UNKNOWN and cat_id != UNKNOWN:
                    meta["category"] = cat_id

        org_val = str(r.get("org") or "").strip()
        org_cf = org_val.casefold()
        if org_val and org_cf not in orgs_raw:
            orgs_raw[org_cf] = org_val

        store_val = str(r.get("store") or "").strip()
        store_cf = store_val.casefold()
        if store_val and store_cf not in stores_raw:
            stores_raw[store_cf] = store_val

        origin_cf = str(r.get("origin") or "accounting").strip().lower() or "accounting"
        origins_seen.add(origin_cf)

        skey = (org_cf, store_cf, origin_cf, year, month, part)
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
    cat_id_by_cf = {cid.casefold(): cid for cid in cat_names}

    prod_slices: dict[tuple[str, str], tuple[tuple, ...]] = {}
    products_by_cat: dict[str, list[tuple[str, str]]] = defaultdict(list)
    keys_by_prod_id: dict[str, list[tuple[str, str]]] = defaultdict(list)
    keys_by_prod_cf: dict[str, list[tuple[str, str]]] = defaultdict(list)

    for pkey, pdict in prod_acc.items():
        meta = prod_meta[pkey]
        cat_id = meta["category"]
        if cat_id not in cat_names:
            cat_id = UNKNOWN
            meta["category"] = UNKNOWN
        meta["categoryPath"] = cat_paths.get(cat_id, "")
        products_by_cat[cat_id].append(pkey)
        keys_by_prod_id[pkey[0]].append(pkey)
        keys_by_prod_cf[pkey[0].casefold()].append(pkey)
        prod_slices[pkey] = tuple(
            (org_cf, store_cf, origin_cf, year, month, part, *slot)
            for (org_cf, store_cf, origin_cf, year, month, part), slot in pdict.items()
        )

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

    years = sorted(snapshot.get("sourceYears", years_set))
    org_options = sorted(
        (
            {"value": oid, "label": "Без організації" if oid == UNKNOWN else locations.get(oid) or oid}
            for oid in orgs_raw.values()
        ),
        key=lambda item: (uk_sort_key(item["label"]), item["value"]),
    )
    store_options = sorted(
        (
            {"value": sid, "label": "Без складу" if sid == UNKNOWN else locations.get(sid) or sid}
            for sid in stores_raw.values()
        ),
        key=lambda item: (uk_sort_key(item["label"]), item["value"]),
    )
    brand_options = sorted(
        ({"value": b, "label": b} for b in brands_raw.values()),
        key=lambda item: uk_sort_key(item["label"]),
    )
    origin_options = [
        {"value": code, "label": _ORIGIN_LABELS[code]}
        for code in ("accounting", "web")
        if code in origins_seen
    ]

    return {
        "sig": sig,
        "asOf": as_of_str,
        "asOfDate": as_of,
        "cutoffMonth": cutoff_month,
        "cutoffDay": cutoff_day,
        "years": years,
        "catNames": cat_names,
        "catIdByCf": cat_id_by_cf,
        "parentOf": parent_of,
        "childrenOf": dict(children_of),
        "catPaths": cat_paths,
        "descendants": descendants,
        "prodMeta": prod_meta,
        "prodSlices": prod_slices,
        "productsByCat": dict(products_by_cat),
        "keysByProductId": dict(keys_by_prod_id),
        "keysByProductCf": dict(keys_by_prod_cf),
        "unitsByProductId": dict(units_by_prod_id),
        "stockAll": stock_all,
        "stockScoped": dict(stock_scoped),
        "validOrgs": frozenset(orgs_raw.keys()),
        "validStores": frozenset(stores_raw.keys()),
        "validBrands": frozenset(brands_raw.keys()),
        "brandLabels": brands_raw,
        "validOrigins": frozenset(origins_seen),
        "options": {
            "org": org_options,
            "store": store_options,
            "brand": brand_options,
            "origin": origin_options,
            "years": list(reversed(years)),
        },
    }


def _yoy_cube(snapshot):
    """Build and cache the pre-aggregated monthly fact cube ONCE per snapshot (single-flight)."""
    sig = _yoy_snapshot_signature(snapshot)
    with _cache_lock:
        cached = _cube_cache.get(sig)
        if cached is not None:
            _cube_cache.move_to_end(sig)
            return cached
        flight_lock = _cube_inflight.get(sig)
        if flight_lock is None:
            flight_lock = Lock()
            _cube_inflight[sig] = flight_lock

    with flight_lock:
        with _cache_lock:
            cached = _cube_cache.get(sig)
            if cached is not None:
                _cube_cache.move_to_end(sig)
                return cached
        try:
            cube = _build_cube_uncached(snapshot, sig)
            with _cache_lock:
                _cube_cache[sig] = cube
                while len(_cube_cache) > _MAX_CUBE_ENTRIES:
                    _cube_cache.popitem(last=False)
            return cube
        finally:
            with _cache_lock:
                if _cube_inflight.get(sig) is flight_lock:
                    del _cube_inflight[sig]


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
        label = f"{_QUARTERS_UK[quarter - 1]} кв. ({_MONTHS_SHORT_UK[from_month - 1]}–{_MONTHS_SHORT_UK[to_month - 1]}) кожного року"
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
        label = "Повний календарний рік (1 січня – 31 грудня)"
    else:
        label = f"Зіставні дати (1 січня – {as_of.day} {_MONTHS_GENITIVE_UK[as_of.month - 1]} кожного року)"
    return window_mode, quarter, from_month, to_month, label


def supplier_cutoff(snapshot, query):
    """Use the comparison year and the exact closing month even in monthly drilldowns."""
    as_of = date.fromisoformat(snapshot["asOf"])
    mode, _, start, end, _ = _parse_window(query, as_of)
    years = sorted({row["day"][:4] for row in snapshot["facts"]})
    _, year = _resolve_year_pair(query, years, as_of, mode, start)
    if not year:
        return as_of
    year = int(year)
    if mode == "ytd":
        end = as_of.month
    last = calendar.monthrange(year, end)[1]
    return min(as_of, date(year, end, min(as_of.day, last) if mode == "ytd" else last))


def _compute_partial_and_unstarted(as_of: date, years: list[str], window_mode: str, from_month: int, to_month: int):
    as_of_yr = str(as_of.year)
    if as_of_yr not in years:
        return None, None
    if window_mode == "ytd":
        return None, None
    if window_mode == "full":
        is_partial = as_of.month < 12 or as_of.day < 31
        return (as_of_yr if is_partial else None), None
    # quarter / months
    if from_month > as_of.month:
        return None, as_of_yr
    if to_month < as_of.month:
        return None, None
    # Window overlaps as_of.month: finished only if as_of is the last day of to_month
    is_month_end = (as_of + timedelta(days=1)).month != as_of.month
    if as_of.month == to_month and is_month_end:
        return None, None
    return as_of_yr, None


def _resolve_year_pair(query, years: list[str], as_of: date | None = None, window_mode: str = "ytd", from_month: int = 1):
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
        # If the selected quarter/months haven't started in the current year yet, default to the last started year.
        if (
            as_of is not None
            and window_mode in ("quarter", "months")
            and from_month > as_of.month
            and compare_year == str(as_of.year)
            and len(years) >= 2
        ):
            compare_year = years[-2]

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


def _finalize_cell(slot: list, *, include_qty: bool = True):
    gross, returns, covered, cost, net_covered, covered_lines, qty_sold, qty_returned, lines_count = slot
    net = gross - returns
    total_flow = gross + returns
    profit = (net_covered - cost) if covered_lines else None
    coverage = round(float(covered / total_flow), 4) if total_flow else None
    margin = round(float(profit / net), 4) if (profit is not None and net > _ZERO) else None
    net_qty = qty_sold - qty_returned
    avg_price = (gross / qty_sold).quantize(_CENT, rounding=ROUND_HALF_UP) if (include_qty and qty_sold > _ZERO) else None
    return {
        "net": net,
        "gross": gross,
        "returns": returns,
        "profit": profit,
        "coverage": coverage,
        "margin": margin,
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


def _cell_has_activity(cell: dict | None) -> bool:
    return cell is not None and (cell.get("gross", _ZERO) > _ZERO or cell.get("lines", 0) > 0)


def _compute_delta(by_year: dict[str, dict], base_year: str | None, compare_year: str | None, metric: str = "net"):
    cur_cell = by_year.get(compare_year) if compare_year else None
    base_cell = by_year.get(base_year) if base_year else None

    def _pair(field: str):
        if not compare_year:
            return None, None, None, None
        # Distinguish "no sales cell" (0) from "sales exist, metric unknown (e.g. missing COGS / mixed units)" (None)
        if cur_cell is not None and cur_cell.get(field) is None:
            return None, None, None, None
        if base_cell is not None and base_cell.get(field) is None:
            cur_v = cur_cell.get(field) if cur_cell is not None else None
            return None, None, cur_v, None
        cur_v = cur_cell.get(field) if cur_cell is not None else None
        base_v = base_cell.get(field) if base_cell is not None else None
        if cur_v is None and base_v is None:
            return None, None, None, None
        c = cur_v if cur_v is not None else _ZERO
        b = base_v if base_v is not None else _ZERO
        if base_year is None:
            return None, None, c, b
        diff = c - b
        if b > _ZERO:
            pct = round(float(diff / b), 4)
        else:
            pct = None
        return diff, pct, c, b

    net_abs, net_pct, _, _ = _pair("net")
    profit_abs, profit_pct, _, _ = _pair("profit")
    qty_abs, qty_pct, _, _ = _pair("qty")

    # Price vs Volume mix: avgPrice & margin changes require valid values in both years
    cur_price = cur_cell.get("avgPrice") if cur_cell is not None else None
    base_price = base_cell.get("avgPrice") if base_cell is not None else None
    if base_year and cur_price is not None and base_price is not None and base_price > _ZERO:
        avg_price_abs = (cur_price - base_price).quantize(_CENT, rounding=ROUND_HALF_UP)
        avg_price_pct = round(float(avg_price_abs / base_price), 4)
    else:
        avg_price_abs = None
        avg_price_pct = None

    cur_margin = cur_cell.get("margin") if cur_cell is not None else None
    base_margin = base_cell.get("margin") if base_cell is not None else None
    margin_diff = round(cur_margin - base_margin, 4) if (base_year and cur_margin is not None and base_margin is not None) else None

    if metric == "profit":
        d_val = profit_abs
    elif metric == "qty":
        d_val = qty_abs
    else:
        d_val = net_abs

    has_base = _cell_has_activity(base_cell)
    has_cur = _cell_has_activity(cur_cell)

    if base_year is None or (not has_base and not has_cur):
        status = "flat"
    elif not has_base and has_cur:
        status = "new"
    elif has_base and not has_cur:
        status = "lost"
    elif d_val is None:
        status = "flat"
    elif d_val > _ZERO:
        status = "growing"
    elif d_val < _ZERO:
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
        "avgPriceAbs": avg_price_abs,
        "avgPricePct": avg_price_pct,
        "marginDiff": margin_diff,
        "status": status,
    }


def _aggregate_window(
    cube,
    window_mode: str,
    from_month: int,
    to_month: int,
    org_cf: str,
    store_cf: str,
    brand_cf: str,
    origin_cf: str,
):
    """Aggregate every active `(product, unit)` across years for the requested window + scope."""
    # O(1) short-circuit for unknown dimensions without polluting _agg_cache
    if org_cf and org_cf not in cube["validOrgs"]:
        return {}
    if store_cf and store_cf not in cube["validStores"]:
        return {}
    if brand_cf and brand_cf not in cube["validBrands"]:
        return {}
    if origin_cf and origin_cf not in cube["validOrigins"]:
        return {}

    cache_key = (cube["sig"], window_mode, from_month, to_month, org_cf, store_cf, brand_cf, origin_cf)
    with _cache_lock:
        cached = _agg_cache.get(cache_key)
        if cached is not None:
            _agg_cache.move_to_end(cache_key)
            return cached
        flight_lock = _agg_inflight.get(cache_key)
        if flight_lock is None:
            flight_lock = Lock()
            _agg_inflight[cache_key] = flight_lock

    with flight_lock:
        with _cache_lock:
            cached = _agg_cache.get(cache_key)
            if cached is not None:
                _agg_cache.move_to_end(cache_key)
                return cached
        try:
            cutoff_month = cube["cutoffMonth"]
            prod_slices = cube["prodSlices"]
            prod_meta = cube["prodMeta"]
            filter_org = bool(org_cf)
            filter_store = bool(store_cf)
            filter_brand = bool(brand_cf)
            filter_origin = bool(origin_cf)
            full_window = window_mode == "full"
            ytd_window = window_mode == "ytd"

            prod_years: dict[tuple[str, str], dict[str, list]] = {}
            for pkey, slices in prod_slices.items():
                if filter_brand and prod_meta[pkey]["brandCf"] != brand_cf:
                    continue
                by_yr: dict[str, list] = {}
                for sl in slices:
                    if filter_org and sl[0] != org_cf:
                        continue
                    if filter_store and sl[1] != store_cf:
                        continue
                    if filter_origin and sl[2] != origin_cf:
                        continue
                    m = sl[4]
                    if not full_window:
                        if ytd_window:
                            if m > cutoff_month or (m == cutoff_month and sl[5] != 0):
                                continue
                        else:
                            if m < from_month or m > to_month:
                                continue
                    yr = sl[3]
                    acc = by_yr.get(yr)
                    if acc is None:
                        acc = _empty_slot()
                        by_yr[yr] = acc
                    _add_slot(acc, sl, 6)
                if by_yr:
                    prod_years[pkey] = by_yr

            with _cache_lock:
                _agg_cache[cache_key] = prod_years
                while len(_agg_cache) > _MAX_AGG_ENTRIES:
                    _agg_cache.popitem(last=False)
            return prod_years
        finally:
            with _cache_lock:
                if _agg_inflight.get(cache_key) is flight_lock:
                    del _agg_inflight[cache_key]


def _stock_for_product(cube, product_id: str, org_cf: str, store_cf: str):
    # Multi-unit SKUs cannot reliably map a single warehouse quantity across different units.
    if len(cube["unitsByProductId"].get(product_id, ())) > 1:
        return None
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
    unit_k = item.get("unit") or ""
    if sort_key == "name_asc":
        return (name_k, ident, unit_k)
    if sort_key == "name_desc":
        return tuple()
    if sort_key == "compare_asc":
        return (_metric_value(by_year, compare_year, metric), name_k, ident, unit_k)
    if sort_key == "base_desc":
        return (-_metric_value(by_year, base_year, metric), -_metric_value(by_year, compare_year, metric), name_k, ident, unit_k)
    if sort_key == "total_desc":
        total = sum((_metric_value(by_year, y, metric) for y in by_year), _ZERO)
        return (-total, name_k, ident, unit_k)
    if sort_key == "delta_desc":
        d = delta.get(abs_f)
        return (d is None, -(d if d is not None else _ZERO), -_metric_value(by_year, compare_year, metric), name_k, ident, unit_k)
    if sort_key == "delta_asc":
        d = delta.get(abs_f)
        return (d is None, d if d is not None else _ZERO, -_metric_value(by_year, base_year, metric), name_k, ident, unit_k)
    if sort_key == "delta_pct_desc":
        p = delta.get(pct_f)
        return (p is None, -(p if p is not None else 0.0), -(delta.get(abs_f) or _ZERO), name_k, ident, unit_k)
    if sort_key == "delta_pct_asc":
        p = delta.get(pct_f)
        return (p is None, p if p is not None else 0.0, delta.get(abs_f) or _ZERO, name_k, ident, unit_k)
    total = sum((_metric_value(by_year, y, metric) for y in by_year), _ZERO)
    return (-_metric_value(by_year, compare_year, metric), -total, name_k, ident, unit_k)


def _sort_items(items: list[dict], sort_key: str, metric: str, base_year: str | None, compare_year: str | None):
    if sort_key == "name_desc":
        items.sort(key=lambda it: (uk_sort_key(it.get("name") or ""), it.get("id") or "", it.get("unit") or ""), reverse=True)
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


def _year_pairs_for_stats(years: list[str], base_year: str | None, compare_year: str | None) -> list[tuple[str, str]]:
    if len(years) < 2:
        return []
    recent = years[-_MAX_PAIR_STATS_YEARS:]
    pairs: set[tuple[str, str]] = set()
    for i, b in enumerate(recent):
        for c in recent:
            if b != c:
                pairs.add((b, c))
    if base_year and compare_year and base_year != compare_year:
        pairs.add((base_year, compare_year))
    return sorted(pairs)


def _units_summary(units_set: set[str]):
    """Strict homogeneity check: blank/unknown unit cannot be merged with a named unit."""
    has_blank = "" in units_set
    mixed = len(units_set) > 1 or has_blank
    single = next(iter(units_set)) if (len(units_set) == 1 and not has_blank) else ""
    return mixed, single


def _slot_has_activity(slot: list | None) -> bool:
    return slot is not None and (slot[0] > _ZERO or slot[8] > 0)


def _slot_metric_value(slot: list | None, metric: str):
    if slot is None:
        return None
    if metric == "profit":
        return (slot[4] - slot[3]) if slot[5] else None
    if metric == "qty":
        return slot[6] - slot[7]
    return slot[0] - slot[1]


def _sku_pair_status(
    yr_slots: dict[str, list],
    base_y: str,
    cmp_y: str,
    metric: str = "net",
) -> tuple[bool, bool, str]:
    b_slot = yr_slots.get(base_y)
    c_slot = yr_slots.get(cmp_y)
    has_b = _slot_has_activity(b_slot)
    has_c = _slot_has_activity(c_slot)
    if not has_b and not has_c:
        return False, False, "flat"
    if not has_b and has_c:
        return False, True, "new"
    if has_b and not has_c:
        return True, False, "lost"
    b_val = _slot_metric_value(b_slot, metric)
    c_val = _slot_metric_value(c_slot, metric)
    if b_val is None or c_val is None:
        return True, True, "flat"
    if c_val > b_val:
        return True, True, "growing"
    if c_val < b_val:
        return True, True, "falling"
    return True, True, "flat"


def _is_price_up_qty_down(yr_slots: dict[str, list], base_y: str, cmp_y: str) -> bool:
    """True when average selling price rose >1% YoY while net sold quantity declined."""
    b_slot = yr_slots.get(base_y)
    c_slot = yr_slots.get(cmp_y)
    if not (_slot_has_activity(b_slot) and _slot_has_activity(c_slot)):
        return False
    assert b_slot is not None and c_slot is not None
    b_sold, c_sold = b_slot[6], c_slot[6]
    if b_sold <= _ZERO or c_sold <= _ZERO:
        return False
    b_price = b_slot[0] / b_sold
    c_price = c_slot[0] / c_sold
    if b_price <= _ZERO or c_price <= b_price * _PRICE_UP_THRESHOLD:
        return False
    b_net_qty = b_slot[6] - b_slot[7]
    c_net_qty = c_slot[6] - c_slot[7]
    return c_net_qty < b_net_qty


def yoy_tree(snapshot, query):
    """Return the hierarchical YoY tree (by category or brand), KPI summary, per-pair SKU stats, and search matches."""
    validate_yoy_query("/yoy", query)
    cube = _yoy_cube(snapshot)
    years = cube["years"]
    as_of = cube["asOfDate"]

    window_mode, quarter, from_month, to_month, window_label = _parse_window(query, as_of)
    base_year, compare_year = _resolve_year_pair(query, years, as_of, window_mode, from_month)

    metric = str(query.get("metric") or "net").strip().lower()
    trend = str(query.get("trend") or "all").strip().lower()
    sort_key = str(query.get("sort") or "compare_desc").strip().lower()
    group_by = _parse_group_by(query)

    org_cf = _clean_dim_param(query.get("org"), "організація").casefold()
    store_cf = _clean_dim_param(query.get("store"), "склад").casefold()
    brand_cf = _clean_dim_param(query.get("brand"), "бренд").casefold()
    origin_cf = _parse_origin(query)
    stockout_only = _parse_stockout(query)
    price_up_qty_down_only = _parse_price_up_qty_down(query)
    search_text = _clean_search(query)

    # Never cache arbitrary search queries or invalid dimension values (prevents cache-eviction DoS)
    dims_valid = (
        (not org_cf or org_cf in cube["validOrgs"])
        and (not store_cf or store_cf in cube["validStores"])
        and (not brand_cf or brand_cf in cube["validBrands"])
        and (not origin_cf or origin_cf in cube["validOrigins"])
    )
    cacheable = not search_text and dims_valid
    tree_cache_key = (
        cube["sig"],
        group_by,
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
        brand_cf,
        origin_cf,
        stockout_only,
        price_up_qty_down_only,
    )
    if cacheable:
        with _cache_lock:
            cached = _tree_cache.get(tree_cache_key)
            if cached is not None:
                _tree_cache.move_to_end(tree_cache_key)
                return cached

    prod_years = _aggregate_window(cube, window_mode, from_month, to_month, org_cf, store_cf, brand_cf, origin_cf)
    cat_names = cube["catNames"]
    cat_paths = cube["catPaths"]
    children_of = cube["childrenOf"]
    descendants = cube["descendants"]
    prod_meta = cube["prodMeta"]
    brand_labels = cube["brandLabels"]

    pq = prepare_query(search_text) if search_text else None
    matched_cat_descendants: set[str] = set()
    matched_brands: set[str] = set()
    if pq is not None:
        for cid, cname in cat_names.items():
            cpath = cat_paths.get(cid, cname)
            if score_record(pq, ((cname, 1.0), (cpath, 0.7))) > 0.0:
                matched_cat_descendants.update(descendants.get(cid, {cid}))
        if group_by == "brand":
            for bcf, blabel in brand_labels.items():
                if score_record(pq, ((blabel, 1.0),)) > 0.0:
                    matched_brands.add(bcf)

    active_by_cat: dict[str, list[tuple[str, str]]] = defaultdict(list)
    matched_products_by_cat: dict[str, list[tuple[float, tuple[str, str]]]] = defaultdict(list)

    for pkey, yr_slots in prod_years.items():
        meta = prod_meta[pkey]
        if stockout_only:
            stock_val = _stock_for_product(cube, meta["id"], org_cf, store_cf)
            if stock_val is None or stock_val > _ZERO:
                continue
            if base_year and compare_year:
                _, _, st = _sku_pair_status(yr_slots, base_year, compare_year, metric)
                if st not in ("falling", "lost"):
                    continue
            else:
                continue
        if price_up_qty_down_only:
            if not (base_year and compare_year and _is_price_up_qty_down(yr_slots, base_year, compare_year)):
                continue

        cid = meta["category"]
        bucket_key = f"{_BRAND_PREFIX}{meta['brandCf'] or _NO_BRAND_KEY}{_BRAND_CAT_SEP}{cid}" if group_by == "brand" else cid
        if pq is None:
            active_by_cat[bucket_key].append(pkey)
        elif cid in matched_cat_descendants or (group_by == "brand" and meta["brandCf"] in matched_brands):
            active_by_cat[bucket_key].append(pkey)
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
                active_by_cat[bucket_key].append(pkey)
                matched_products_by_cat[bucket_key].append((score, pkey))

    # Deduplicate multi-unit SKUs by prod_id for accurate per-year and per-pair SKU statistics
    pairs = _year_pairs_for_stats(years, base_year, compare_year)
    sku_slots_by_id: dict[str, dict[str, list]] = {}
    sku_cat_by_id: dict[str, str] = {}
    for bucket_key, pkeys in active_by_cat.items():
        for pkey in pkeys:
            pid = pkey[0]
            sku_cat_by_id.setdefault(pid, bucket_key)
            acc_map = sku_slots_by_id.get(pid)
            if acc_map is None:
                acc_map = {}
                sku_slots_by_id[pid] = acc_map
            for yr, slot in prod_years[pkey].items():
                target = acc_map.get(yr)
                if target is None:
                    target = _empty_slot()
                    acc_map[yr] = target
                _add_slot(target, slot, 0)

    sku_count_by_year: dict[str, int] = {yr: 0 for yr in years}
    for yr_map in sku_slots_by_id.values():
        for yr, slot in yr_map.items():
            if _slot_has_activity(slot):
                sku_count_by_year[yr] = sku_count_by_year.get(yr, 0) + 1

    zero_stock_pids: set[str] = set()
    for pid in sku_slots_by_id:
        st_val = _stock_for_product(cube, pid, org_cf, store_cf)
        if st_val is not None and st_val <= _ZERO:
            zero_stock_pids.add(pid)

    direct_cat_pair_counts: dict[str, dict[str, list[int]]] = defaultdict(dict)
    global_pair_stats: dict[str, dict[str, int]] = {}
    for b_y, c_y in pairs:
        pk_str = f"{b_y}|{c_y}"
        act_b = act_c = n_cnt = l_cnt = sf_cnt = puqd_cnt = 0
        for pid, yr_map in sku_slots_by_id.items():
            has_b, has_c, st = _sku_pair_status(yr_map, b_y, c_y)
            if has_b:
                act_b += 1
            if has_c:
                act_c += 1
            if _is_price_up_qty_down(yr_map, b_y, c_y):
                puqd_cnt += 1
            if st == "flat":
                continue
            is_sf = st in ("falling", "lost") and pid in zero_stock_pids
            if st == "new":
                n_cnt += 1
            elif st == "lost":
                l_cnt += 1
            if is_sf:
                sf_cnt += 1

            bkey = sku_cat_by_id[pid]
            c_arr = direct_cat_pair_counts[bkey].get(pk_str)
            if c_arr is None:
                c_arr = [0, 0, 0, 0, 0]  # [new, lost, growing, falling, stockoutFalling]
                direct_cat_pair_counts[bkey][pk_str] = c_arr
            if st == "new":
                c_arr[0] += 1
            elif st == "lost":
                c_arr[1] += 1
            elif st == "growing":
                c_arr[2] += 1
            elif st == "falling":
                c_arr[3] += 1
            if is_sf:
                c_arr[4] += 1
        global_pair_stats[pk_str] = {
            "activeBase": act_b,
            "activeCompare": act_c,
            "newCount": n_cnt,
            "lostCount": l_cnt,
            "stockoutFallingCount": sf_cnt,
            "priceUpQtyDownCount": puqd_cnt,
        }

    search_budget = [_MAX_SEARCH_PRODUCTS_TOTAL]
    active_pair_key = f"{base_year}|{compare_year}" if (base_year and compare_year) else None

    if group_by == "brand":
        brand_children: dict[str, list[str]] = defaultdict(list)
        brand_names_map: dict[str, str] = {}
        for bkey in active_by_cat:
            b_cf, cid = _parse_brand_node_id(bkey)
            b_id = f"{_BRAND_PREFIX}{b_cf or _NO_BRAND_KEY}"
            brand_children[b_id].append(bkey)
            if b_id not in brand_names_map:
                brand_names_map[b_id] = brand_labels.get(b_cf or "", "Без бренду") if b_cf else "Без бренду"
            if cid is not None:
                brand_names_map[bkey] = cat_names.get(cid, cid)
        tree_names = brand_names_map
        tree_children_of: dict[str | None, list[str]] = {None: list(brand_children.keys()), **brand_children}
        bottom_pin_id = f"{_BRAND_PREFIX}{_NO_BRAND_KEY}"
    else:
        tree_names = cat_names
        tree_children_of = children_of
        bottom_pin_id = UNKNOWN

    def build_node(cid: str, depth: int):
        direct_pkeys = active_by_cat.get(cid, ())
        child_results = []
        for child_id in tree_children_of.get(cid, ()):
            res = build_node(child_id, depth + 1)
            if res is not None:
                child_results.append(res)

        if not direct_pkeys and not child_results:
            return None

        yr_slots: dict[str, list] = {}
        direct_yr_slots: dict[str, list] = {}
        direct_units: set[str] = set()
        units_set: set[str] = set()
        direct_pids: set[str] = set()
        node_pids: set[str] = set()

        for pkey in direct_pkeys:
            direct_pids.add(pkey[0])
            node_pids.add(pkey[0])
            direct_units.add(pkey[1])
            units_set.add(pkey[1])
            for yr, slot in prod_years[pkey].items():
                acc = yr_slots.get(yr)
                if acc is None:
                    acc = _empty_slot()
                    yr_slots[yr] = acc
                _add_slot(acc, slot, 0)
                if child_results:
                    dacc = direct_yr_slots.get(yr)
                    if dacc is None:
                        dacc = _empty_slot()
                        direct_yr_slots[yr] = dacc
                    _add_slot(dacc, slot, 0)

        pair_counts_acc: dict[str, list[int]] = {
            pk: list(arr) for pk, arr in direct_cat_pair_counts.get(cid, {}).items()
        }

        for child_node, child_slots, child_units, child_pids, child_pairs in child_results:
            node_pids.update(child_pids)
            units_set.update(child_units)
            for yr, slot in child_slots.items():
                acc = yr_slots.get(yr)
                if acc is None:
                    acc = _empty_slot()
                    yr_slots[yr] = acc
                _add_slot(acc, slot, 0)
            for pk, arr in child_pairs.items():
                target = pair_counts_acc.get(pk)
                if target is None:
                    pair_counts_acc[pk] = list(arr)
                else:
                    for i in range(5):
                        target[i] += arr[i]

        mixed_units, single_unit = _units_summary(units_set)
        by_year = {yr: _finalize_cell(slot, include_qty=not mixed_units) for yr, slot in yr_slots.items()}
        delta = _compute_delta(by_year, base_year, compare_year, metric)

        child_nodes = [cn for cn, _, _, _, _ in child_results]
        if trend != "all":
            child_nodes = [cn for cn in child_nodes if cn.pop("_keep", True)]
            node_matches = _matches_trend(delta, trend)
            sku_matches = False
            if active_pair_key and active_pair_key in pair_counts_acc:
                pc = pair_counts_acc[active_pair_key]
                if trend == "new":
                    sku_matches = pc[0] > 0
                elif trend == "lost":
                    sku_matches = pc[1] > 0
                elif trend == "growing":
                    sku_matches = (pc[0] + pc[2]) > 0
                elif trend == "falling":
                    sku_matches = (pc[1] + pc[3]) > 0
            keep = node_matches or sku_matches or bool(child_nodes)
        else:
            keep = True

        _sort_items(child_nodes, sort_key, metric, base_year, compare_year)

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
                take = min(_MAX_SEARCH_PRODUCTS_PER_NODE, search_budget[0])
                matched_rows = rows[:take] if take > 0 else []
                search_budget[0] = max(0, search_budget[0] - len(matched_rows))

        sku_pair_counts_out = {
            pk: {
                "new": arr[0],
                "lost": arr[1],
                "growing": arr[2],
                "falling": arr[3],
                "stockoutFalling": arr[4],
            }
            for pk, arr in pair_counts_acc.items()
        }

        node = {
            "id": cid,
            "name": tree_names.get(cid, cid),
            "depth": depth,
            "skuCount": len(node_pids),
            "directSkuCount": len(direct_pids),
            "childCount": len(child_nodes),
            "unit": single_unit,
            "mixedUnits": mixed_units,
            "byYear": by_year,
            "delta": delta,
            "skuPairCounts": sku_pair_counts_out,
            "children": child_nodes,
        }
        if child_results and direct_pkeys:
            d_mixed, d_unit = _units_summary(direct_units)
            d_by_year = {yr: _finalize_cell(slot, include_qty=not d_mixed) for yr, slot in direct_yr_slots.items()}
            node["directByYear"] = d_by_year
            node["directDelta"] = _compute_delta(d_by_year, base_year, compare_year, metric)
            node["directUnit"] = d_unit
            node["directMixedUnits"] = d_mixed
        if matched_rows is not None:
            node["matchedProducts"] = matched_rows
            node["matchedProductsTotal"] = matched_total
        if trend != "all":
            node["_keep"] = keep
        return node, yr_slots, units_set, node_pids, pair_counts_acc

    root_results = []
    for root_id in tree_children_of.get(None, ()):
        res = build_node(root_id, 0)
        if res is not None:
            root_results.append(res)

    grand_slots: dict[str, list] = {}
    grand_units: set[str] = set()
    for _, r_slots, r_units, _, _ in root_results:
        grand_units.update(r_units)
        for yr, slot in r_slots.items():
            acc = grand_slots.get(yr)
            if acc is None:
                acc = _empty_slot()
                grand_slots[yr] = acc
            _add_slot(acc, slot, 0)

    grand_mixed, grand_unit = _units_summary(grand_units)
    grand_by_year = {yr: _finalize_cell(slot, include_qty=not grand_mixed) for yr, slot in grand_slots.items()}
    grand_delta = _compute_delta(grand_by_year, base_year, compare_year, metric)

    all_roots = [rn for rn, _, _, _, _ in root_results]
    real_roots = [rn for rn in all_roots if rn["id"] != bottom_pin_id]
    kpi_pool = real_roots if real_roots else all_roots
    abs_field, pct_field = _delta_field(metric)

    # For qty metric, only rank top growing/falling if units across pool are homogeneous
    allow_qty_rank = metric != "qty" or not grand_mixed

    top_growing = None
    if allow_qty_rank:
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
    if allow_qty_rank:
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

    unknown_roots = [rn for rn in visible_roots if rn["id"] == bottom_pin_id]
    known_roots = [rn for rn in visible_roots if rn["id"] != bottom_pin_id]
    _sort_items(known_roots, sort_key, metric, base_year, compare_year)
    ordered_roots = known_roots + unknown_roots

    partial_year, unstarted_year = _compute_partial_and_unstarted(as_of, years, window_mode, from_month, to_month)
    cur_pair_stat = global_pair_stats.get(active_pair_key or "", None)
    active_skus_compare = (
        cur_pair_stat["activeCompare"]
        if cur_pair_stat is not None
        else (sku_count_by_year.get(compare_year, 0) if compare_year else 0)
    )
    active_skus_base = (
        cur_pair_stat["activeBase"]
        if cur_pair_stat is not None
        else (sku_count_by_year.get(base_year, 0) if base_year else 0)
    )

    payload = {
        "asOf": cube["asOf"],
        "window": window_mode,
        "windowLabel": window_label,
        "quarter": quarter,
        "fromMonth": from_month,
        "toMonth": to_month,
        "years": years,
        "partialYear": partial_year,
        "unstartedYear": unstarted_year,
        "baseYear": base_year,
        "compareYear": compare_year,
        "metric": metric,
        "trend": trend,
        "sort": sort_key,
        "groupBy": group_by,
        "search": search_text,
        "stockout": stockout_only,
        "priceUpQtyDown": price_up_qty_down_only,
        "summary": {
            "byYear": grand_by_year,
            "delta": grand_delta,
            "mixedUnits": grand_mixed,
            "unit": grand_unit,
            "topGrowing": top_growing,
            "topFalling": top_falling,
            "activeSkusCompare": active_skus_compare,
            "activeSkusBase": active_skus_base,
            "newSkusCount": cur_pair_stat["newCount"] if cur_pair_stat else 0,
            "lostSkusCount": cur_pair_stat["lostCount"] if cur_pair_stat else 0,
            "stockoutFallingCount": cur_pair_stat["stockoutFallingCount"] if cur_pair_stat else 0,
            "priceUpQtyDownCount": cur_pair_stat["priceUpQtyDownCount"] if cur_pair_stat else 0,
            "skuCountByYear": sku_count_by_year,
            "skuPairStats": global_pair_stats,
            "totalGroups": len(ordered_roots),
        },
        "nodes": ordered_roots,
        "options": cube["options"],
    }
    if cacheable:
        with _cache_lock:
            _tree_cache[tree_cache_key] = payload
            while len(_tree_cache) > _MAX_TREE_ENTRIES:
                _tree_cache.popitem(last=False)
    return payload


def yoy_products(snapshot, query):
    """On-demand paginated products for a specific expanded category (direct or full subtree)."""
    validate_yoy_query("/yoy-products", query)
    cube = _yoy_cube(snapshot)
    years = cube["years"]
    as_of = cube["asOfDate"]

    raw_cat = _clean_dim_param(query.get("category") or query.get("categoryId"), "категорія")
    if not raw_cat:
        raise ValueError("Вкажіть категорію для перегляду товарів")
    parsed_brand_cf, parsed_cat_part = _parse_brand_node_id(raw_cat)
    is_brand_node = parsed_brand_cf is not None
    if is_brand_node:
        category_id = raw_cat
        resolved_sub_cat = cube["catIdByCf"].get(parsed_cat_part.casefold(), parsed_cat_part) if parsed_cat_part else None
    else:
        category_id = cube["catIdByCf"].get(raw_cat.casefold(), raw_cat)
        resolved_sub_cat = None

    scope = str(query.get("scope") or "direct").strip().lower()
    window_mode, quarter, from_month, to_month, _ = _parse_window(query, as_of)
    base_year, compare_year = _resolve_year_pair(query, years, as_of, window_mode, from_month)

    metric = str(query.get("metric") or "net").strip().lower()
    trend = str(query.get("trend") or "all").strip().lower()
    sort_key = str(query.get("sort") or "compare_desc").strip().lower()

    org_cf = _clean_dim_param(query.get("org"), "організація").casefold()
    store_cf = _clean_dim_param(query.get("store"), "склад").casefold()
    brand_cf = _clean_dim_param(query.get("brand"), "бренд").casefold()
    origin_cf = _parse_origin(query)
    stockout_only = _parse_stockout(query)
    price_up_qty_down_only = _parse_price_up_qty_down(query)
    search_text = _clean_search(query)

    cacheable = not search_text
    prod_cache_key = (
        cube["sig"],
        category_id,
        scope,
        window_mode,
        from_month,
        to_month,
        base_year,
        compare_year,
        metric,
        trend,
        sort_key,
        org_cf,
        store_cf,
        brand_cf,
        origin_cf,
        stockout_only,
        price_up_qty_down_only,
    )
    rows = None
    if cacheable:
        with _cache_lock:
            rows = _products_cache.get(prod_cache_key)
            if rows is not None:
                _products_cache.move_to_end(prod_cache_key)

    if rows is None:
        prod_years = _aggregate_window(cube, window_mode, from_month, to_month, org_cf, store_cf, brand_cf, origin_cf)
        prod_meta = cube["prodMeta"]
        candidate_pkeys: list[tuple[str, str]] = []
        products_by_cat = cube["productsByCat"]

        if is_brand_node:
            if resolved_sub_cat is not None:
                for pkey in products_by_cat.get(resolved_sub_cat, ()):
                    if pkey in prod_years and prod_meta[pkey]["brandCf"] == parsed_brand_cf:
                        candidate_pkeys.append(pkey)
            else:
                for pkey in prod_years:
                    if prod_meta[pkey]["brandCf"] == parsed_brand_cf:
                        candidate_pkeys.append(pkey)
        else:
            target_cats = cube["descendants"].get(category_id, {category_id}) if scope == "subtree" else {category_id}
            for cid in target_cats:
                for pkey in products_by_cat.get(cid, ()):
                    if pkey in prod_years:
                        candidate_pkeys.append(pkey)

        pq = prepare_query(search_text) if search_text else None
        category_matches_search = False
        if pq is not None:
            if is_brand_node:
                b_label = cube["brandLabels"].get(parsed_brand_cf or "", "Без бренду") if parsed_brand_cf else "Без бренду"
                c_label = cube["catNames"].get(resolved_sub_cat, "") if resolved_sub_cat else ""
                if score_record(pq, ((b_label, 1.0), (c_label, 0.9))) > 0.0:
                    category_matches_search = True
            else:
                cname = cube["catNames"].get(category_id, "")
                cpath = cube["catPaths"].get(category_id, cname)
                if score_record(pq, ((cname, 1.0), (cpath, 0.7))) > 0.0:
                    category_matches_search = True

        built: list[dict] = []
        for pkey in candidate_pkeys:
            if pq is not None and not category_matches_search:
                meta = prod_meta[pkey]
                cat_cpath = meta.get("categoryPath") or ""
                if (
                    score_record(
                        pq,
                        (
                            (meta["name"], 1.0),
                            (meta["catalogName"], 0.85),
                            (meta["sku"], 1.25, True),
                            (meta["brand"], 0.75),
                            (cat_cpath, 0.65),
                        ),
                    )
                    <= 0.0
                ):
                    continue
            if price_up_qty_down_only:
                if not (base_year and compare_year and _is_price_up_qty_down(prod_years[pkey], base_year, compare_year)):
                    continue
            row = _build_product_row(cube, pkey, prod_years[pkey], base_year, compare_year, metric, org_cf, store_cf)
            if stockout_only:
                if row["stock"] is None or row["stock"] > _ZERO:
                    continue
                if row["delta"]["status"] not in ("falling", "lost"):
                    continue
            if trend != "all" and not _matches_trend(row["delta"], trend):
                continue
            built.append(row)

        _sort_items(built, sort_key, metric, base_year, compare_year)
        rows = built
        if cacheable:
            with _cache_lock:
                _products_cache[prod_cache_key] = rows
                while len(_products_cache) > _MAX_PRODUCTS_ENTRIES:
                    _products_cache.popitem(last=False)

    if is_brand_node:
        b_label = cube["brandLabels"].get(parsed_brand_cf or "", "Без бренду") if parsed_brand_cf else "Без бренду"
        display_cat_name = (
            f"{b_label} · {cube['catNames'].get(resolved_sub_cat, resolved_sub_cat)}"
            if resolved_sub_cat
            else b_label
        )
    else:
        display_cat_name = cube["catNames"].get(category_id, category_id)

    paged = page(rows, query, default_size=50)
    return {
        "category": category_id,
        "categoryName": display_cat_name,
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


def _build_monthly_breakdown(
    cube,
    matched_keys: list[tuple[str, str]],
    years: list[str],
    base_year: str | None,
    compare_year: str | None,
    org_cf: str,
    store_cf: str,
    brand_cf: str,
    origin_cf: str,
    include_qty: bool,
):
    prod_slices = cube["prodSlices"]
    prod_meta = cube["prodMeta"]
    monthly_slots: dict[int, dict[str, list]] = {m: {} for m in range(1, 13)}
    yearly_slots: dict[str, list] = {}
    active_pids: set[str] = set()
    filter_org = bool(org_cf)
    filter_store = bool(store_cf)
    filter_brand = bool(brand_cf)
    filter_origin = bool(origin_cf)

    for mk in matched_keys:
        if filter_brand and prod_meta[mk]["brandCf"] != brand_cf:
            continue
        matched_any = False
        for sl in prod_slices[mk]:
            if filter_org and sl[0] != org_cf:
                continue
            if filter_store and sl[1] != store_cf:
                continue
            if filter_origin and sl[2] != origin_cf:
                continue
            matched_any = True
            yr = sl[3]
            m = sl[4]
            mslot = monthly_slots[m].get(yr)
            if mslot is None:
                mslot = _empty_slot()
                monthly_slots[m][yr] = mslot
            _add_slot(mslot, sl, 6)

            yslot = yearly_slots.get(yr)
            if yslot is None:
                yslot = _empty_slot()
                yearly_slots[yr] = yslot
            _add_slot(yslot, sl, 6)
        if matched_any:
            active_pids.add(mk[0])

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
    return totals_by_year, _compute_delta(totals_by_year, base_year, compare_year, "net"), months_payload, len(active_pids)


def yoy_product_months(snapshot, query):
    """O(1) 12-month x multi-year breakdown for a single product (+ unit)."""
    validate_yoy_query("/yoy-product-months", query)
    cube = _yoy_cube(snapshot)
    years = cube["years"]

    product_id = _clean_dim_param(query.get("product"), "товар")
    if not product_id:
        raise ValueError("Вкажіть товар для помісячної деталізації")
    raw_unit = _clean_dim_param(query.get("unit"), "одиниця виміру")
    unit = unit_label(raw_unit) if raw_unit else ""
    org_cf = _clean_dim_param(query.get("org"), "організація").casefold()
    store_cf = _clean_dim_param(query.get("store"), "склад").casefold()
    brand_cf = _clean_dim_param(query.get("brand"), "бренд").casefold()
    origin_cf = _parse_origin(query)
    base_year, compare_year = _resolve_year_pair(query, years)

    prod_slices = cube["prodSlices"]
    prod_meta = cube["prodMeta"]

    # True O(1) lookup by exact `(product, unit)` or product ID index (case-insensitive fallback)
    pkey = (product_id, unit)
    if pkey in prod_slices:
        matched_keys = [pkey]
    else:
        candidates = cube["keysByProductId"].get(product_id) or cube["keysByProductCf"].get(product_id.casefold()) or []
        if unit:
            matched_keys = [k for k in candidates if k[1] == unit]
        else:
            matched_keys = list(candidates)

    if not matched_keys:
        raise YoyNotFoundError("Товар не знайдено в історії продажів")

    primary_meta = prod_meta[matched_keys[0]]
    units_set = {k[1] for k in matched_keys}
    if len(matched_keys) == 1:
        mixed_units = False
        single_unit = matched_keys[0][1]
        include_qty = True
    else:
        mixed_units, single_unit = _units_summary(units_set)
        include_qty = not mixed_units

    totals_by_year, delta, months_payload, _ = _build_monthly_breakdown(
        cube,
        matched_keys,
        years,
        base_year,
        compare_year,
        org_cf,
        store_cf,
        brand_cf,
        origin_cf,
        include_qty,
    )

    return {
        "asOf": cube["asOf"],
        "product": {
            "id": primary_meta["id"],
            "catalogId": primary_meta["catalogId"],
            "name": primary_meta["name"],
            "sku": primary_meta["sku"],
            "brand": primary_meta["brand"],
            "unit": single_unit,
            "mixedUnits": mixed_units,
            "category": primary_meta["category"],
            "categoryPath": primary_meta.get("categoryPath") or "",
            "stock": _stock_for_product(cube, primary_meta["id"], org_cf, store_cf),
        },
        "years": years,
        "baseYear": base_year,
        "compareYear": compare_year,
        "totalsByYear": totals_by_year,
        "delta": delta,
        "months": months_payload,
    }


def yoy_category_months(snapshot, query):
    """12-month x multi-year breakdown for any group, subgroup, or brand node."""
    validate_yoy_query("/yoy-category-months", query)
    cube = _yoy_cube(snapshot)
    years = cube["years"]

    raw_cat = _clean_dim_param(query.get("category") or query.get("categoryId"), "категорія")
    if not raw_cat:
        raise ValueError("Вкажіть категорію для помісячної деталізації")

    scope = str(query.get("scope") or "subtree").strip().lower()
    org_cf = _clean_dim_param(query.get("org"), "організація").casefold()
    store_cf = _clean_dim_param(query.get("store"), "склад").casefold()
    brand_cf = _clean_dim_param(query.get("brand"), "бренд").casefold()
    origin_cf = _parse_origin(query)
    base_year, compare_year = _resolve_year_pair(query, years)

    parsed_brand_cf, parsed_cat_part = _parse_brand_node_id(raw_cat)
    products_by_cat = cube["productsByCat"]
    prod_meta = cube["prodMeta"]
    matched_keys: list[tuple[str, str]] = []

    if parsed_brand_cf is not None:
        b_label = cube["brandLabels"].get(parsed_brand_cf, "Без бренду") if parsed_brand_cf else "Без бренду"
        if parsed_cat_part is not None:
            sub_cid = cube["catIdByCf"].get(parsed_cat_part.casefold())
            if sub_cid is None:
                raise YoyNotFoundError("Категорію не знайдено в історії продажів")
            for pkey in products_by_cat.get(sub_cid, ()):
                if prod_meta[pkey]["brandCf"] == parsed_brand_cf:
                    if brand_cf and prod_meta[pkey]["brandCf"] != brand_cf:
                        continue
                    matched_keys.append(pkey)
            cat_id_out = raw_cat
            cat_name_out = cube["catNames"].get(sub_cid, sub_cid)
            cat_path_out = f"{b_label} / {cat_name_out}"
        else:
            for pkey, meta in prod_meta.items():
                if meta["brandCf"] == parsed_brand_cf:
                    if brand_cf and meta["brandCf"] != brand_cf:
                        continue
                    matched_keys.append(pkey)
            if not matched_keys:
                raise YoyNotFoundError("Бренд не знайдено в історії продажів")
            cat_id_out = raw_cat
            cat_name_out = b_label
            cat_path_out = b_label
    else:
        category_id = cube["catIdByCf"].get(raw_cat.casefold())
        if category_id is None:
            raise YoyNotFoundError("Категорію не знайдено в історії продажів")
        target_cats = cube["descendants"].get(category_id, {category_id}) if scope == "subtree" else {category_id}
        for cid in target_cats:
            for pkey in products_by_cat.get(cid, ()):
                if brand_cf and prod_meta[pkey]["brandCf"] != brand_cf:
                    continue
                matched_keys.append(pkey)
        cat_id_out = category_id
        cat_name_out = cube["catNames"].get(category_id, category_id)
        cat_path_out = cube["catPaths"].get(category_id, "")

    units_set = {k[1] for k in matched_keys}
    mixed_units, single_unit = _units_summary(units_set) if units_set else (False, "")
    include_qty = not mixed_units

    totals_by_year, delta, months_payload, active_sku_count = _build_monthly_breakdown(
        cube,
        matched_keys,
        years,
        base_year,
        compare_year,
        org_cf,
        store_cf,
        brand_cf,
        origin_cf,
        include_qty,
    )

    return {
        "asOf": cube["asOf"],
        "category": {
            "id": cat_id_out,
            "name": cat_name_out,
            "categoryPath": cat_path_out,
            "scope": scope,
            "skuCount": active_sku_count,
            "unit": single_unit,
            "mixedUnits": mixed_units,
        },
        "years": years,
        "baseYear": base_year,
        "compareYear": compare_year,
        "totalsByYear": totals_by_year,
        "delta": delta,
        "months": months_payload,
    }
