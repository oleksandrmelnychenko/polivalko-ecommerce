import json
from bisect import bisect_left, bisect_right
from collections import OrderedDict, defaultdict
from concurrent.futures import Future
from datetime import date, timedelta
from decimal import Decimal
from itertools import chain
from operator import itemgetter
from threading import RLock
from time import monotonic

from .forecast import replenishment
from .register import unit_label
from .search_utils import build_category_tree, expand_category_filter, prepare_query, score_record, uk_sort_key

DEFAULT_PAGE_SIZE = 40
MAX_PAGE_SIZE = 200
MAX_SEARCH_LEN = 160

REPORT_SORTS = frozenset(
    {
        "net_desc",
        "net_asc",
        "name_asc",
        "name_desc",
        "sku_asc",
        "sku_desc",
        "unit_asc",
        "unit_desc",
        "qty_desc",
        "qty_asc",
        "sold_desc",
        "sold_asc",
        "returned_desc",
        "returned_asc",
        "price_desc",
        "price_asc",
        "profit_desc",
        "profit_asc",
        "coverage_desc",
        "coverage_asc",
        "margin_desc",
        "relevance",
    }
)
DOCUMENT_SORTS = frozenset(
    {
        "day_desc",
        "day_asc",
        "amount_desc",
        "amount_asc",
        "net_desc",
        "net_asc",
        "number_asc",
        "number_desc",
        "relevance",
    }
)
FORECAST_SORTS = frozenset(
    {
        "order_desc",
        "name_asc",
        "name_desc",
        "sku_asc",
        "sku_desc",
        "forecast_desc",
        "relevance",
    }
)


def _strict_int(value, default, *, min_value=1, max_value=1000000):
    if value is None:
        return default
    if isinstance(value, int) and not isinstance(value, bool):
        num = value
    elif isinstance(value, str):
        if not value or not value.strip():
            return default
        if not (value.isascii() and value.isdigit()):
            raise ValueError("Некоректне числове значення")
        num = int(value)
    else:
        raise ValueError("Некоректне числове значення")
    if num < min_value or (max_value is not None and num > max_value):
        raise ValueError("Значення поза допустимим діапазоном")
    return num


_cache_lock = RLock()


class ReportCache:
    """Share one in-progress calculation per key. Only retain bounded, reusable results."""

    def __init__(self, capacity, *, ttl=None):
        self.capacity = capacity
        self.ttl = ttl
        self.entries = OrderedDict()
        self.pending = {}

    def clear(self):
        # Existing callers still own their futures. New callers must see a fresh generation.
        with _cache_lock:
            self.entries.clear()
            self.pending.clear()

    def get_or_build(self, key, build, *, retain=True, refresh=False):
        with _cache_lock:
            if refresh:
                self.entries.pop(key, None)
                self.pending.pop(key, None)
            elif key in self.entries:
                expires, value = self.entries[key]
                if expires is None or monotonic() < expires:
                    self.entries.move_to_end(key)
                    return value
                del self.entries[key]
            future = self.pending.get(key)
            owner = future is None
            if owner:
                future = self.pending[key] = Future()

        # Never block with the cache lock held. Report builders also request snapshot metadata.
        if not owner:
            return future.result()
        try:
            value = build()
            with _cache_lock:
                if retain and self.pending.get(key) is future:
                    expires = None if self.ttl is None else monotonic() + self.ttl
                    self.entries[key] = (expires, value)
                    if len(self.entries) > self.capacity:
                        self.entries.popitem(last=False)
        except BaseException as exc:
            future.set_exception(exc)
            raise
        else:
            future.set_result(value)
            return value
        finally:
            with _cache_lock:
                if self.pending.get(key) is future:
                    del self.pending[key]


_snap_meta_cache = ReportCache(4)
_report_cache = ReportCache(32)
_docs_cache = ReportCache(32)
_forecasts_cache = ReportCache(32)


def clear_cache():
    with _cache_lock:
        _snap_meta_cache.clear()
        _report_cache.clear()
        _docs_cache.clear()
        _forecasts_cache.clear()


def _snapshot_signature(snapshot):
    facts = snapshot.get("facts") or ()
    models = snapshot.get("models") or ()
    cats = snapshot.get("categories") or {}
    return (
        snapshot.get("supplierProducts", id(snapshot)),
        snapshot.get("asOf"),
        snapshot.get("updated"),
        len(facts),
        len(models),
        len(cats),
    )


def _build_coverage_rows(cov_acc, first_month, as_of_month):
    expected_by_year = {}
    coverage = []
    for (year, store) in sorted(cov_acc):
        gross, returns, covered, cost, net_covered, covered_lines, docs, months_set, mm_docs = cov_acc[year, store]
        exp = expected_by_year.get(year)
        if exp is None:
            exp = sum(first_month <= f"{year}-{m:02}" <= as_of_month for m in range(1, 13))
            expected_by_year[year] = exp
        total_flow = gross + returns
        coverage.append(
            {
                "year": year,
                "store": store,
                "months": len(months_set),
                "expected": exp,
                "mismatches": len(mm_docs),
                "gross": gross,
                "returns": returns,
                "net": gross - returns,
                "profit": net_covered - cost if covered_lines else None,
                "coverage": covered / total_flow if total_flow else None,
                "documents": len(docs),
            }
        )
    return coverage


def _snapshot_meta(snapshot):
    return _snap_meta_cache.get_or_build(_snapshot_signature(snapshot), lambda: _build_snapshot_meta(snapshot))


def _build_snapshot_meta(snapshot):
    categories = snapshot.get("categories") or {}
    parents = snapshot.get("categoryParents") or {}
    names, descendants, paths = build_category_tree(categories, parents)
    for cid, cpath in (snapshot.get("categoryPaths") or {}).items():
        if cpath:
            paths[cid] = cpath
    facts = snapshot.get("facts") or ()
    models = snapshot.get("models") or ()
    audits_list = snapshot.get("audits") or ()
    audits = {a["doc"]: a for a in audits_list}
    mismatches = {a["doc"] for a in audits_list if a["invalid"] or a["difference"] not in (0, None)}

    years_set = set()
    first_month = ""
    fact_days = []
    is_sorted = True
    prev_day = ""
    all_annual = defaultdict(lambda: defaultdict(Decimal))
    cov_acc = {}
    fact_orgs = set()
    fact_stores = set()
    fact_cats = set()
    fact_prods = set()
    zero = Decimal(0)

    for r in facts:
        day = r["day"]
        if is_sorted:
            if day < prev_day:
                is_sorted = False
            prev_day = day
            fact_days.append(day)
        ym = day[:7]
        if not first_month or ym < first_month:
            first_month = ym
        year = day[:4]
        years_set.add(year)
        month_num = int(day[5:7])
        amt = r["amount"]
        refund = r["refund"]
        cat = r["category"]
        store = r["store"]
        fact_orgs.add(str(r.get("org") or "").strip().casefold())
        fact_stores.add(str(store or "").strip().casefold())
        fact_cats.add(str(cat or "").strip().casefold())
        fact_prods.add(str(r.get("product") or "").strip().casefold())
        all_annual[cat, year][month_num] += -amt if refund else amt

        ckey = (year, store)
        acc = cov_acc.get(ckey)
        if acc is None:
            acc = [zero, zero, zero, zero, zero, 0, set(), set(), set()]
            cov_acc[ckey] = acc
        if refund:
            acc[1] += amt
        else:
            acc[0] += amt
        rcost = r["cost"]
        if rcost is not None:
            acc[5] += 1
            acc[2] += amt
            if refund:
                acc[4] -= amt
                acc[3] -= rcost
            else:
                acc[4] += amt
                acc[3] += rcost
        doc_id = r["doc"]
        acc[6].add(doc_id)
        acc[7].add(ym)
        if doc_id in mismatches:
            acc[8].add(doc_id)

    report_options = {
        **dimension_options(snapshot, chain(facts, models)),
        "years": sorted(snapshot.get("sourceYears", years_set), reverse=True),
    }
    forecast_options = dimension_options(snapshot, models)
    as_of_month = (snapshot.get("asOf") or "")[:7]
    all_coverage = _build_coverage_rows(cov_acc, first_month, as_of_month)
    index = {
        "fact_days": fact_days if is_sorted else None,
        "first_month": first_month,
        "mismatches": mismatches,
        "all_annual": {k: dict(v) for k, v in all_annual.items()},
        "all_coverage": all_coverage,
        "fact_dims": {
            "org": frozenset(fact_orgs),
            "store": frozenset(fact_stores),
            "category": frozenset(fact_cats),
            "product": frozenset(fact_prods),
        },
    }
    return names, descendants, paths, report_options, forecast_options, audits, index


def _category_context(snapshot):
    names, descendants, paths, _, _, _, _ = _snapshot_meta(snapshot)
    return names, descendants, paths


def _clean_search(query):
    raw = query.get("search")
    if raw is None:
        raw = query.get("q")
    if raw is None:
        return ""
    text = str(raw).strip()
    if len(text) > MAX_SEARCH_LEN:
        text = text[:MAX_SEARCH_LEN].strip()
    return text


def window(snapshot, query):
    # A link built from today's date can ask for a day the snapshot does not cover yet, for example
    # before the nightly refresh. Clamping "to" to asOf handles ranges overlapping yesterday, while
    # a single-day "today" query (from == to == asOf + 1) yields an empty window instead of 400.
    as_of = date.fromisoformat(snapshot["asOf"])
    raw_to = str(query.get("to") or "").strip()
    raw_from = str(query.get("from") or "").strip()
    requested_to = date.fromisoformat(raw_to) if raw_to else as_of
    requested_from = (
        date.fromisoformat(raw_from)
        if raw_from
        else min(requested_to, as_of).replace(month=1, day=1)
    )
    if requested_from > requested_to or requested_from.year < 1900:
        raise ValueError("Перевірте дати періоду")
    if requested_from == requested_to == as_of + timedelta(days=1):
        return requested_from, requested_to
    end = min(requested_to, as_of)
    if requested_from > end:
        raise ValueError("Перевірте дати періоду")
    return requested_from, end


def prev_year(day, closing=False):
    try:
        result = day.replace(year=day.year - 1)
    except ValueError:
        return day.replace(year=day.year - 1, day=28)
    # A period that ends with February compares with the whole February a year earlier, the 29th included.
    if closing and (day + timedelta(days=1)).month == 3:
        result = result.replace(month=3, day=1) - timedelta(days=1)
    return result


def _compile_matcher(query, category_ids=None, fact_dims=None):
    org_f = str(query.get("org") or "").strip().casefold()
    store_f = str(query.get("store") or "").strip().casefold()
    prod_f = str(query.get("product") or "").strip().casefold()
    cat_raw = query.get("category") or query.get("categoryId")
    cat_f = str(cat_raw or "").strip().casefold()
    if not (org_f or store_f or prod_f or cat_f):
        return None, True
    if fact_dims is not None:
        noop = (
            (not org_f or fact_dims["org"] <= {org_f})
            and (not store_f or fact_dims["store"] <= {store_f})
            and (not prod_f or fact_dims["product"] <= {prod_f})
            and (
                not cat_f
                or (fact_dims["category"] <= category_ids if category_ids is not None else fact_dims["category"] <= {cat_f})
            )
        )
        if noop:
            return None, True

    org_cache = {}
    store_cache = {}
    prod_cache = {}
    cat_cache = {}

    def _match(row):
        if org_f:
            rv = row.get("org")
            ok = org_cache.get(rv)
            if ok is None:
                ok = str(rv or "").strip().casefold() == org_f
                org_cache[rv] = ok
            if not ok:
                return False
        if store_f:
            rv = row.get("store")
            ok = store_cache.get(rv)
            if ok is None:
                ok = str(rv or "").strip().casefold() == store_f
                store_cache[rv] = ok
            if not ok:
                return False
        if prod_f:
            rv = row.get("product")
            ok = prod_cache.get(rv)
            if ok is None:
                ok = str(rv or "").strip().casefold() == prod_f
                prod_cache[rv] = ok
            if not ok:
                return False
        if cat_f:
            rv = row.get("category")
            ok = cat_cache.get(rv)
            if ok is None:
                norm_c = str(rv or "").strip().casefold()
                ok = (norm_c in category_ids) if category_ids is not None else (norm_c == cat_f)
                cat_cache[rv] = ok
            if not ok:
                return False
        return True

    return _match, False


def matches(row, query, category_ids=None):
    for key in ("org", "store", "product"):
        raw = query.get(key)
        if raw is not None and str(raw).strip():
            if str(row.get(key) or "").strip().casefold() != str(raw).strip().casefold():
                return False
    cat_filter = query.get("category") or query.get("categoryId")
    if cat_filter is not None and str(cat_filter).strip():
        row_cat = str(row.get("category") or "").strip().casefold()
        if category_ids is not None:
            if row_cat not in category_ids:
                return False
        elif row_cat != str(cat_filter).strip().casefold():
            return False
    return True


def page(rows, query, default_size=DEFAULT_PAGE_SIZE):
    n = _strict_int(query.get("page"), 1, min_value=1, max_value=1000000)
    raw_size = query.get("pageSize")
    if raw_size is None or (isinstance(raw_size, str) and not raw_size.strip()):
        raw_size = query.get("limit")
    if raw_size is None or (isinstance(raw_size, str) and not raw_size.strip()):
        size = default_size
    else:
        size = min(MAX_PAGE_SIZE, _strict_int(raw_size, default_size, min_value=1, max_value=1000000))
    total = len(rows)
    total_pages = max(1, (total + size - 1) // size)
    n = min(n, total_pages)
    return {
        "rows": rows[(n - 1) * size : n * size],
        "total": total,
        "page": n,
        "pageSize": size,
        "totalPages": total_pages,
    }


def aggregate(rows):
    if not rows:
        return {
            "gross": None,
            "returns": None,
            "net": None,
            "profit": None,
            "coverage": None,
            "documents": 0,
        }
    gross = returns = covered = cost = net_covered = Decimal(0)
    covered_lines = 0
    docs = set()
    docs_add = docs.add
    for row in rows:
        amount = row["amount"]
        refund = row["refund"]
        if refund:
            returns += amount
        else:
            gross += amount
        rcost = row["cost"]
        if rcost is not None:
            covered_lines += 1
            covered += amount
            if refund:
                net_covered -= amount
                cost -= rcost
            else:
                net_covered += amount
                cost += rcost
        docs_add(row["doc"])
    total_flow = gross + returns
    return {
        "gross": gross,
        "returns": returns,
        "net": gross - returns,
        "profit": net_covered - cost if covered_lines else None,
        "coverage": covered / total_flow if total_flow else None,
        "documents": len(docs),
    }


def group(rows, key):
    result = defaultdict(list)
    for r in rows:
        result[key(r)].append(r)
    return result


def dimension_options(snapshot, rows):
    keys = {name: set() for name in ("org", "store", "category")}
    for row in rows:
        for field, values in keys.items():
            values.add(row[field])
    unknown_labels = {
        "org": "Без організації",
        "store": "Без складу",
        "category": "Без категорії",
    }
    options = {}
    for field, values in keys.items():
        labels = snapshot["categories" if field == "category" else "locations"]
        fallback = unknown_labels[field]
        options[field] = sorted(
            (dict(value=k, label=fallback if k == "unknown" else labels.get(k) or k) for k in values),
            key=lambda item: (uk_sort_key(item["label"]), item["value"]),
        )
    return options


def _sort_report_products(products, sort_key, scores):
    if sort_key == "relevance":
        products.sort(
            key=lambda r: (
                -scores.get((r["id"], r["unit"]), 0.0),
                -(r["net"] or Decimal(0)),
                uk_sort_key(r["name"]),
                r["id"],
                r["unit"],
            )
        )
    elif sort_key == "net_desc":
        products.sort(key=lambda r: (-(r["net"] or Decimal(0)), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "net_asc":
        products.sort(key=lambda r: (r["net"] or Decimal(0), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "name_asc":
        products.sort(key=lambda r: (uk_sort_key(r["name"]), uk_sort_key(r["sku"]), r["id"], r["unit"]))
    elif sort_key == "name_desc":
        products.sort(key=lambda r: (uk_sort_key(r["sku"]), r["id"], r["unit"]))
        products.sort(key=lambda r: uk_sort_key(r["name"]), reverse=True)
    elif sort_key == "sku_asc":
        products.sort(key=lambda r: (uk_sort_key(r["sku"]), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "sku_desc":
        products.sort(key=lambda r: (uk_sort_key(r["name"]), r["id"], r["unit"]))
        products.sort(key=lambda r: uk_sort_key(r["sku"]), reverse=True)
    elif sort_key in ("qty_desc", "sold_desc"):
        products.sort(key=lambda r: (-r["sold"], -(r["net"] or Decimal(0)), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key in ("qty_asc", "sold_asc"):
        products.sort(key=lambda r: (r["sold"], r["net"] or Decimal(0), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "unit_asc":
        products.sort(key=lambda r: (uk_sort_key(r["unit"]), uk_sort_key(r["name"]), r["id"]))
    elif sort_key == "unit_desc":
        products.sort(key=lambda r: (uk_sort_key(r["name"]), r["id"]))
        products.sort(key=lambda r: uk_sort_key(r["unit"]), reverse=True)
    elif sort_key == "returned_desc":
        products.sort(key=lambda r: (-r["returned"], -(r["net"] or Decimal(0)), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "returned_asc":
        products.sort(key=lambda r: (r["returned"], r["net"] or Decimal(0), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "price_desc":
        products.sort(key=lambda r: (r["price"] is None, -(r["price"] or Decimal(0)), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "price_asc":
        products.sort(key=lambda r: (r["price"] is None, r["price"] or Decimal(0), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "profit_desc":
        products.sort(key=lambda r: (r["profit"] is None, -(r["profit"] or Decimal(0)), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "profit_asc":
        products.sort(key=lambda r: (r["profit"] is None, r["profit"] or Decimal(0), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "coverage_desc":
        products.sort(key=lambda r: (r["coverage"] is None, -(r["coverage"] or Decimal(0)), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "coverage_asc":
        products.sort(key=lambda r: (r["coverage"] is None, r["coverage"] or Decimal(0), uk_sort_key(r["name"]), r["id"], r["unit"]))
    elif sort_key == "margin_desc":
        def _margin_key(r):
            profit = r["profit"]
            net = r["net"]
            m = (profit / net) if (profit is not None and net and net > 0) else None
            return (
                m is None,
                -(m or Decimal(0)),
                -(net or Decimal(0)),
                uk_sort_key(r["name"]),
                r["id"],
                r["unit"],
            )

        products.sort(key=_margin_key)


def report(snapshot, q):
    start, end = window(snapshot, q)
    search_text = _clean_search(q)
    raw_sort = str(q.get("sort") or "").strip().lower()
    if raw_sort and raw_sort not in REPORT_SORTS:
        raise ValueError("Невідоме сортування звіту")
    cat_filter = q.get("category") or q.get("categoryId") or ""
    cache_key = (
        _snapshot_signature(snapshot),
        str(start),
        str(end),
        str(q.get("org") or "").strip().casefold(),
        str(q.get("store") or "").strip().casefold(),
        str(cat_filter).strip().casefold(),
        str(q.get("product") or "").strip().casefold(),
        search_text,
        raw_sort,
    )
    base, products = _report_cache.get_or_build(
        cache_key, lambda: _build_report(snapshot, q, start, end, cat_filter, search_text, raw_sort),
        retain=not search_text,
    )
    return {**base, "products": page(products, q)}


def _build_report(snapshot, q, start, end, cat_filter, search_text, raw_sort):
    cat_names, cat_descendants, cat_paths, report_options, _, _, index = _snapshot_meta(snapshot)
    cat_ids = expand_category_filter(cat_filter or None, cat_names, cat_descendants, cat_paths)
    facts = snapshot["facts"]
    current_start, current_end = str(start), str(end)
    previous_start, previous_end = str(prev_year(start)), str(prev_year(end, closing=True))
    matcher, is_unfiltered = _compile_matcher(q, cat_ids, index["fact_dims"])
    fact_days = index["fact_days"]
    first_month = index["first_month"]
    mismatches = index["mismatches"]
    as_of_month = snapshot["asOf"][:7]

    if is_unfiltered:
        if fact_days is not None:
            rows = facts[bisect_left(fact_days, current_start) : bisect_right(fact_days, current_end)]
            before = facts[bisect_left(fact_days, previous_start) : bisect_right(fact_days, previous_end)]
        else:
            rows = [r for r in facts if current_start <= r["day"] <= current_end]
            before = [r for r in facts if previous_start <= r["day"] <= previous_end]
        annual = {
            (cat, year): months_map
            for (cat, year), months_map in index["all_annual"].items()
            if year + "-12-31" <= current_end
        }
        coverage = index["all_coverage"]
    else:
        rows = []
        before = []
        annual = defaultdict(lambda: defaultdict(Decimal))
        cov_acc = {}
        zero = Decimal(0)
        for r in facts:
            if not matcher(r):
                continue
            day = r["day"]
            if current_start <= day <= current_end:
                rows.append(r)
            if previous_start <= day <= previous_end:
                before.append(r)
            year = day[:4]
            amt = r["amount"]
            refund = r["refund"]
            if year + "-12-31" <= current_end:
                annual[r["category"], year][int(day[5:7])] += -amt if refund else amt
            ckey = (year, r["store"])
            acc = cov_acc.get(ckey)
            if acc is None:
                acc = [zero, zero, zero, zero, zero, 0, set(), set(), set()]
                cov_acc[ckey] = acc
            if refund:
                acc[1] += amt
            else:
                acc[0] += amt
            rcost = r["cost"]
            if rcost is not None:
                acc[5] += 1
                acc[2] += amt
                if refund:
                    acc[4] -= amt
                    acc[3] -= rcost
                else:
                    acc[4] += amt
                    acc[3] += rcost
            doc_id = r["doc"]
            acc[6].add(doc_id)
            acc[7].add(day[:7])
            if doc_id in mismatches:
                acc[8].add(doc_id)
        coverage = _build_coverage_rows(cov_acc, first_month, as_of_month)

    monthly = group(rows, lambda r: r["day"][:7])
    earlier = group(before, lambda r: r["day"][:7])
    months = []
    day = start.replace(day=1)
    while day <= end:
        key, previous = str(day)[:7], str(prev_year(day))[:7]
        months.append(
            {
                "month": key,
                "current": aggregate(monthly[key]) if monthly[key] else None,
                "previous": aggregate(earlier[previous]) if earlier[previous] else None,
            }
        )
        day = (day.replace(day=28) + timedelta(days=4)).replace(day=1)

    pq = prepare_query(search_text, max_len=MAX_SEARCH_LEN)
    effective_sort = raw_sort or ("relevance" if pq is not None else "net_desc")

    products = []
    scores = {}
    zero = Decimal(0)
    for (product, unit), items in group(rows, lambda r: (r["product"], unit_label(r["unit"]))).items():
        sold = zero
        returned_qty = zero
        gross = zero
        returns_amt = zero
        covered = zero
        net_covered = zero
        cost = zero
        covered_lines = 0
        docs = set()
        for r in items:
            docs.add(r["doc"])
            amt = r["amount"]
            rcost = r["cost"]
            if r["refund"]:
                returned_qty += r["qty"]
                returns_amt += amt
                if rcost is not None:
                    covered_lines += 1
                    covered += amt
                    net_covered -= amt
                    cost -= rcost
            else:
                sold += r["qty"]
                gross += amt
                if rcost is not None:
                    covered_lines += 1
                    covered += amt
                    net_covered += amt
                    cost += rcost
        total_flow = gross + returns_amt
        first = items[0]
        cat_id = first.get("category") or ""
        cat_name = first.get("category_name") or cat_names.get(cat_id, "")
        cat_path = cat_paths.get(cat_id) or cat_name
        entry = dict(
            id=product,
            name=first.get("name") or "",
            sku=first.get("sku") or "",
            unit=unit,
            sold=sold,
            returned=returned_qty,
            price=gross / sold if sold else None,
            gross=gross,
            returns=returns_amt,
            net=gross - returns_amt,
            profit=net_covered - cost if covered_lines else None,
            coverage=covered / total_flow if total_flow else None,
            documents=len(docs),
        )
        if pq is not None:
            fields = [
                (entry["sku"], 3.0, True),
                (first.get("code"), 2.8, True),
                (first.get("navkolo_id"), 2.6, True),
                (entry["id"], 2.4, True),
                (entry["name"], 2.2),
                (first.get("catalog_name"), 2.0),
                (first.get("brand"), 1.6),
                (first.get("variant_label"), 1.4),
                (first.get("variant_group"), 1.3),
                (cat_name, 1.3),
                (cat_path, 1.2),
            ]
            score = score_record(pq, fields)
            if score <= 0.0:
                continue
            scores[(product, unit)] = score
        products.append(entry)

    _sort_report_products(products, effective_sort, scores)

    contributions = {}
    for dim in ("store", "category"):
        labels = snapshot["categories" if dim == "category" else "locations"]
        unknown_label = "Без категорії" if dim == "category" else "Без складу"
        contributions[dim] = sorted(
            [dict(id=k, **aggregate(v)) for k, v in group(rows, itemgetter(dim)).items()],
            key=lambda r: (
                -(r["net"] or Decimal(0)),
                uk_sort_key(unknown_label if r["id"] == "unknown" else labels.get(r["id"], r["id"])),
                r["id"],
            ),
        )
    seasonal = defaultdict(list)
    for (category, _), values in annual.items():
        total = sum(values.values())
        if len(values) == 12 and total > 0:
            seasonal[category].append([1200 * values[m] / total for m in range(1, 13)])
    heatmap = []
    period_categories = group(rows, itemgetter("category"))
    for cat in sorted(period_categories.keys() | seasonal.keys(), key=lambda c: (uk_sort_key(cat_names.get(c, c)), c)):
        items = period_categories[cat]
        by_month = group(items, lambda r: int(r["day"][5:7]))
        years = len(seasonal[cat])
        heatmap.append(
            {
                "category": cat,
                "years": years,
                "indices": [
                    sum(values[i] for values in seasonal[cat]) / years if years >= 2 else None
                    for i in range(12)
                ],
                # A period longer than a year repeats calendar months. Show a typical month, not their sum.
                "months": [
                    sum((-r["amount"] if r["refund"] else r["amount"] for r in by_month[m]), zero)
                    / len({r["day"][:4] for r in by_month[m]})
                    if by_month[m]
                    else None
                    for m in range(1, 13)
                ],
            }
        )

    base_payload = {
        "asOf": snapshot["asOf"],
        "start": str(start),
        "end": str(end),
        "summary": aggregate(rows),
        "previous": aggregate(before) if before else None,
        "months": months,
        "heatmap": heatmap,
        "contributions": contributions,
        "coverage": coverage,
        "diagnostics": snapshot["diagnostics"],
        "options": report_options,
    }
    return base_payload, products


def documents(snapshot, q):
    start, end = window(snapshot, q)
    search_text = _clean_search(q)
    raw_sort = str(q.get("sort") or "").strip().lower()
    if raw_sort and raw_sort not in DOCUMENT_SORTS and raw_sort not in REPORT_SORTS:
        raise ValueError("Невідоме сортування документів")
    origin_filter = str(q.get("origin") or "").strip().casefold()
    cat_filter = q.get("category") or q.get("categoryId") or ""
    cache_key = (
        _snapshot_signature(snapshot),
        str(start),
        str(end),
        str(q.get("org") or "").strip().casefold(),
        str(q.get("store") or "").strip().casefold(),
        str(cat_filter).strip().casefold(),
        str(q.get("product") or "").strip().casefold(),
        origin_filter,
        search_text,
        raw_sort,
    )
    data = _docs_cache.get_or_build(
        cache_key, lambda: _build_documents(snapshot, q, start, end, cat_filter, origin_filter, search_text, raw_sort),
        retain=not search_text,
    )
    return page(data, q)


def _build_documents(snapshot, q, start, end, cat_filter, origin_filter, search_text, raw_sort):
    cat_names, cat_descendants, cat_paths, _, _, audits, index = _snapshot_meta(snapshot)
    cat_ids = expand_category_filter(cat_filter or None, cat_names, cat_descendants, cat_paths)

    pq = prepare_query(search_text, max_len=MAX_SEARCH_LEN)
    if raw_sort in DOCUMENT_SORTS:
        effective_sort = raw_sort
    else:
        effective_sort = "relevance" if pq is not None else "day_desc"

    start_s, end_s = str(start), str(end)
    facts = snapshot["facts"]
    fact_days = index["fact_days"]
    if fact_days is not None:
        window_facts = facts[bisect_left(fact_days, start_s) : bisect_right(fact_days, end_s)]
    else:
        window_facts = (r for r in facts if start_s <= r["day"] <= end_s)

    matcher, is_unfiltered = _compile_matcher(q, cat_ids, index["fact_dims"])
    by_doc = defaultdict(list)
    for r in window_facts:
        if not is_unfiltered and not matcher(r):
            continue
        if origin_filter and str(r.get("origin") or "").strip().casefold() != origin_filter:
            continue
        by_doc[r["doc"]].append(r)
    data = []
    scores = {}
    zero = Decimal(0)
    for doc, rows in by_doc.items():
        audit = audits.get(doc, {})
        first = rows[0]
        selected_net = sum((-r["amount"] if r["refund"] else r["amount"] for r in rows), zero)
        entry = {
            "id": doc,
            "day": first["day"],
            "number": first.get("number") or "",
            "origin": first.get("origin") or "",
            "selected": selected_net,
            "recorded": audit.get("recorded"),
            "difference": audit.get("difference"),
            "invalid": audit.get("invalid", 0),
        }
        if pq is not None:
            partners = " ".join(dict.fromkeys(str(r.get("partner") or "") for r in rows if r.get("partner")))
            ttns = " ".join(dict.fromkeys(str(r.get("ttn") or "") for r in rows if r.get("ttn")))
            names = " ".join(dict.fromkeys(str(r.get("name") or "") for r in rows if r.get("name")))
            raw_names = " ".join(dict.fromkeys(str(r.get("catalog_name") or "") for r in rows if r.get("catalog_name")))
            skus = " ".join(dict.fromkeys(str(r.get("sku") or "") for r in rows if r.get("sku")))
            codes = " ".join(
                dict.fromkeys(
                    v for r in rows for v in (r.get("code"), r.get("navkolo_id")) if v
                )
            )
            fields = [
                (entry["number"], 3.0, True),
                (entry["id"], 2.6, True),
                (ttns, 2.6, True),
                (skus, 2.2, True),
                (codes, 2.0, True),
                (partners, 2.0),
                (names, 1.8),
                (raw_names, 1.6),
                (entry["origin"], 1.4),
            ]
            score = score_record(pq, fields)
            if score <= 0.0:
                continue
            scores[doc] = score
        data.append(entry)

    if effective_sort == "relevance":
        data.sort(key=lambda r: (r["day"], r["id"]), reverse=True)
        data.sort(key=lambda r: -scores.get(r["id"], 0.0))
    elif effective_sort == "day_desc":
        data.sort(key=lambda r: (r["day"], r["id"]), reverse=True)
    elif effective_sort == "day_asc":
        data.sort(key=lambda r: (r["day"], r["id"]))
    elif effective_sort in ("amount_desc", "net_desc"):
        data.sort(key=lambda r: (r["selected"] is None, -(r["selected"] or Decimal(0)), r["day"], r["id"]))
    elif effective_sort in ("amount_asc", "net_asc"):
        data.sort(key=lambda r: (r["selected"] is None, r["selected"] or Decimal(0), r["day"], r["id"]))
    elif effective_sort == "number_asc":
        data.sort(key=lambda r: (uk_sort_key(r["number"]), r["day"], r["id"]))
    elif effective_sort == "number_desc":
        data.sort(key=lambda r: (r["day"], r["id"]), reverse=True)
        data.sort(key=lambda r: uk_sort_key(r["number"]), reverse=True)

    return data


def policy_key(row):
    return json.dumps([row["org"], row["store"], row["product"], unit_label(row["unit"])], ensure_ascii=False)


def _forecast_total(row):
    weeks = row.get("weeks") or []
    return sum((w.get("value", 0) or 0) for w in weeks) if weeks else None


def _forecast_tie(row):
    return (
        uk_sort_key(row.get("name")),
        row.get("org") or "",
        row.get("store") or "",
        row.get("product") or "",
        row.get("category") or "",
        row.get("unit") or "",
    )


def forecasts(snapshot, q, policies, today):
    kind = str(q.get("kind") or "sku").strip()
    if kind not in ("sku", "category"):
        raise ValueError("Невідомий тип прогнозу")

    raw_sort = str(q.get("sort") or "").strip().lower()
    if raw_sort and raw_sort not in FORECAST_SORTS:
        raise ValueError("Невідоме сортування прогнозу")

    search_text = _clean_search(q)
    pq = prepare_query(search_text, max_len=MAX_SEARCH_LEN)
    effective_sort = raw_sort or ("relevance" if pq is not None else "order_desc")

    cat_filter = q.get("category") or q.get("categoryId") or ""
    policies_sig = (
        tuple(sorted((k, v.get("revision"), v.get("confirmed")) for k, v in policies.items()))
        if policies
        else ()
    )
    fcache_key = (
        _snapshot_signature(snapshot),
        kind,
        str(today),
        q.get("org") or "",
        q.get("store") or "",
        cat_filter,
        q.get("product") or "",
        search_text,
        effective_sort,
        policies_sig,
    )
    base, rows = _forecasts_cache.get_or_build(
        fcache_key, lambda: _build_forecasts(snapshot, q, policies, today, kind, cat_filter, pq, effective_sort),
        retain=not search_text,
    )
    return {**base, **page(rows, q)}


def _build_forecasts(snapshot, q, policies, today, kind, cat_filter, pq, effective_sort):
    cat_names, cat_descendants, cat_paths, _, forecast_options, _, _ = _snapshot_meta(snapshot)
    cat_ids = expand_category_filter(cat_filter, cat_names, cat_descendants, cat_paths)
    matcher, is_unfiltered = _compile_matcher(q, cat_ids)
    locations = snapshot.get("locations") or {}
    stock_meta = snapshot.get("stockMeta") or {}

    start = date.fromisoformat(snapshot["asOf"]) + timedelta(days=1)
    stocks = {(s["org"], s["store"], s["product"]): s for s in snapshot["stocks"]}
    units = defaultdict(set)
    for model in snapshot["models"]:
        if model["kind"] == "sku":
            units[model["org"], model["store"], model["product"]].add(unit_label(model["unit"]))

    has_policies = bool(policies)
    rows = []
    scores = {}
    for m in snapshot["models"]:
        if m["kind"] != kind or (not is_unfiltered and not matcher(m)):
            continue
        row = {k: v for k, v in m.items() if k != "signature"}
        row["unit"] = unit_label(row["unit"])
        prod_meta = stock_meta.get(row.get("product") or "", {}) if kind == "sku" else {}
        sku_val = row.get("sku") or prod_meta.get("sku") or ""
        if kind == "sku" and "sku" not in row:
            row["sku"] = sku_val
        cat_id = row.get("category") or ""
        cat_name = row.get("category_name") or cat_names.get(cat_id, "")
        cat_path = row.get("category_path") or cat_paths.get(cat_id) or cat_name
        org_id = row.get("org")
        store_id = row.get("store")
        org_name = row.get("org_name") or ("Без організації" if org_id == "unknown" else locations.get(org_id, ""))
        store_name = row.get("store_name") or ("Без складу" if store_id == "unknown" else locations.get(store_id, ""))

        if pq is not None:
            fields = [
                (sku_val, 3.0, True),
                (row.get("code"), 2.8, True),
                (row.get("navkolo_id") or prod_meta.get("navkolo_id"), 2.6, True),
                (row.get("product"), 2.4, True),
                (row.get("name"), 2.2),
                (row.get("catalog_name") or prod_meta.get("catalog_name"), 2.0),
                (row.get("brand") or prod_meta.get("brand"), 1.6),
                (row.get("variant_label") or prod_meta.get("variant_label"), 1.4),
                (row.get("variant_group") or prod_meta.get("variant_group"), 1.3),
                (cat_name, 1.4),
                (cat_path, 1.3),
                (org_name, 1.2),
                (store_name, 1.2),
            ]
            score = score_record(pq, fields)
            if score <= 0.0:
                continue
            row_key = (row["org"], row["store"], row.get("product"), row.get("category"), row["unit"])
            scores[row_key] = score

        if row["kind"] == "sku":
            key = (row["org"], row["store"], row["product"])
            policy = policies.get(policy_key(row)) if has_policies else None
            row.update(policy=policy, purchase=replenishment(row, stocks.get(key), policy, start, today))
            if len(units[key]) > 1:
                row["purchase"].update(
                    order=None,
                    stockout=None,
                    reason="Звірте одиниці виміру цього товару зі складським залишком",
                )
        rows.append(row)

    def _row_score(r):
        return scores.get((r["org"], r["store"], r.get("product"), r.get("category"), r["unit"]), 0.0)

    if effective_sort == "relevance":
        if kind == "sku":
            rows.sort(
                key=lambda r: (
                    -_row_score(r),
                    r["purchase"]["order"] is None,
                    -(r["purchase"]["order"] or 0),
                    not r["weeks"],
                    *_forecast_tie(r),
                )
            )
        else:
            rows.sort(key=lambda r: (-_row_score(r), not r["weeks"], *_forecast_tie(r)))
    elif effective_sort == "name_asc":
        rows.sort(key=_forecast_tie)
    elif effective_sort == "name_desc":
        rows.sort(key=lambda r: _forecast_tie(r)[1:])
        rows.sort(key=lambda r: uk_sort_key(r.get("name")), reverse=True)
    elif effective_sort == "sku_asc":
        rows.sort(key=lambda r: (uk_sort_key(r.get("sku")), *_forecast_tie(r)))
    elif effective_sort == "sku_desc":
        rows.sort(key=_forecast_tie)
        rows.sort(key=lambda r: uk_sort_key(r.get("sku")), reverse=True)
    elif effective_sort == "forecast_desc":
        rows.sort(key=lambda r: (_forecast_total(r) is None, -(_forecast_total(r) or 0), *_forecast_tie(r)))
    elif kind == "sku":
        rows.sort(
            key=lambda r: (
                r["purchase"]["order"] is None,
                -(r["purchase"]["order"] or 0),
                not r["weeks"],
                *_forecast_tie(r),
            )
        )
    else:
        rows.sort(key=lambda r: (not r["weeks"], *_forecast_tie(r)))

    coverage = dict(
        ready=sum(bool(r["weeks"]) for r in rows),
        regression=sum(r["model"] in ("ridge", "ridgeRecent") for r in rows),
        intermittent=sum(r["model"] == "intermittent" for r in rows),
    )
    base_payload = dict(
        asOf=snapshot["asOf"],
        start=str(start),
        version=snapshot["version"],
        coverage=coverage,
        options=forecast_options,
    )
    return base_payload, rows
