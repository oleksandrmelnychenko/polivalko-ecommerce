import re
from collections import defaultdict
from collections.abc import Iterable
from dataclasses import dataclass, field
from datetime import date, timedelta
from decimal import Decimal, localcontext
from functools import lru_cache
from typing import NamedTuple

from .demand import ANNUAL_FORECAST_HISTORY_DAYS, FORECAST_HISTORY_DAYS, ZERO, covers, forecast, round_one, seasonality
from .insights import build_insights
from .search_utils import build_category_tree, expand_category_filter, prepare_query, score_record, uk_sort_key

PAGE_SIZE = 20
MAX_PAGE_SIZE = 200
ALLOWED_SORTS = frozenset(
    {
        "relevance",
        "net_desc",
        "net_asc",
        "units_desc",
        "units_asc",
        "name_asc",
        "name_desc",
        "sku_asc",
        "sku_desc",
        "stock_desc",
        "stock_asc",
        "cover_asc",
        "cover_desc",
        "trend_desc",
    }
)


_UUID_RE = re.compile(r"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")


_MAX_DECIMAL_MAGNITUDE = Decimal("1e15")


@lru_cache(maxsize=2048)
def _parse_iso_day_cached(raw: str) -> date:
    return date.fromisoformat(raw)


def _parse_iso_day(raw: str) -> date:
    if not isinstance(raw, str) or len(raw) != 10:
        raise ValueError("Invalid ISO date")
    return _parse_iso_day_cached(raw)


def _to_decimal(value) -> Decimal:
    if isinstance(value, bool):
        raise ValueError("Boolean is not a valid decimal value")
    if type(value) is Decimal:
        result = value
    elif value == 0 or value == "0":
        return ZERO
    else:
        result = Decimal(value)
    if not result.is_finite() or abs(result) > _MAX_DECIMAL_MAGNITUDE:
        raise ValueError("Decimal value out of allowed range")
    return result


class Sale(NamedTuple):
    day: date
    product_key: str
    catalog_id: str | None
    name: str
    sku: str
    sold: Decimal
    returned: Decimal
    gross: Decimal
    refunds: Decimal

    @classmethod
    def read(cls, row: dict) -> "Sale":
        raw_catalog_id = row.get("catalogProductId")
        catalog_id = canonical_id(raw_catalog_id) or (str(raw_catalog_id).strip() if raw_catalog_id else None)
        raw_key = str(row["productKey"])
        product_key = canonical_id(raw_key) or raw_key
        return cls(
            _parse_iso_day(row["day"]),
            product_key,
            catalog_id,
            str(row.get("name") or ""),
            str(row.get("sku") or ""),
            _to_decimal(row["soldUnits"]),
            _to_decimal(row["returnedUnits"]),
            _to_decimal(row["grossRevenue"]),
            _to_decimal(row["returnValue"]),
        )

    @property
    def net(self) -> Decimal:
        return self.gross - self.refunds


def build_report(payload: dict) -> dict:
    # Keep cent-level arithmetic exact even when a long history combines many high-value lines.
    with localcontext() as context:
        context.prec = 40
        return _build_report(payload)


def _normalize_product_key(value: str | None) -> str | None:
    if value is None:
        return None
    trimmed = value.strip()
    if not trimmed:
        return None
    return canonical_id(trimmed) or trimmed


def _build_report(payload: dict) -> dict:
    source = payload["source"]
    start = date.fromisoformat(payload["from"])
    end = date.fromisoformat(payload["to"])
    previous_start = date.fromisoformat(payload["previousFrom"])
    previous_end = start - timedelta(days=1)
    raw_product = payload.get("product")
    product = _normalize_product_key(raw_product)
    sales = payload["sales"]
    ignored = sales["ignoredDocuments"]
    returns_available = sales["returnsAvailable"]
    first = optional_date(sales["firstSourceDay"])
    last = optional_date(sales["lastSourceDay"])
    website = source == "web"
    through = end if website and first is not None else last

    reliable_demand = website or ignored == 0
    comparable = reliable_demand and covers(first, through, start, end) and covers(first, through, previous_start, previous_end)
    recent_start = end - timedelta(days=27)
    stock_coverage = website and payload["currentEnd"] and covers(first, through, recent_start, end)

    catalog = {}
    for item in payload["catalog"]:
        raw_id = item.get("id")
        cid = canonical_id(raw_id) or (str(raw_id).strip() if raw_id else None)
        if cid:
            catalog[cid] = item
            catalog[cid.casefold()] = item

    # Retain one summary per product and per day, not the full decoded history.
    by_product: dict[str, _ProductTotals] = {}
    overall = _Scope()
    matching: dict[str, _Scope] = defaultdict(_Scope)
    target = product.casefold() if product is not None else None
    for row in map(Sale.read, sales["rows"]):
        if row.day > end:
            continue
        key = row.product_key
        totals = by_product.get(key)
        if totals is None:
            totals = by_product[key] = _ProductTotals(row)
        totals.add(row, start, previous_start, recent_start, stock_coverage)
        if target is None:
            overall.add(row, row.gross, start, previous_start, comparable)
        elif key.casefold() == target:
            # Source keys can differ only by case. Keep them separate until ranking breaks ties.
            matching[key].add(row, row.sold, start, previous_start, comparable)

    products, search_meta = rank_products(by_product, catalog, comparable, stock_coverage, product)
    selected = None
    if target is not None:
        selected = next((r for r in products if r["productKey"].casefold() == target), None)
    product_not_found = product is not None and selected is None
    in_units = selected is not None
    scope = matching[selected["productKey"]] if selected is not None else overall
    demand = scope.demand
    metrics = scope.metrics(comparable)
    del by_product, matching

    seasonal_cycle = None
    if not product_not_found and reliable_demand and first is not None and through is not None:
        seasonal_cycle = seasonality(demand, first, min(through, end))
    # The forecast is stated in units, so it exists for one product only.
    projections = None
    if in_units and reliable_demand and covers(first, through, end - timedelta(days=FORECAST_HISTORY_DAYS - 1), end):
        has_annual_history = covers(first, through, end - timedelta(days=ANNUAL_FORECAST_HISTORY_DAYS - 1), end)
        projections = forecast(demand, end, has_annual_history)

    insight_products = [] if product_not_found else (products if selected is None else [selected])
    insights = build_insights(
        metrics,
        insight_products,
        demand,
        to=end,
        first=first,
        through=through,
        forecast=projections,
        stock_coverage=stock_coverage and not product_not_found,
        reliable_demand=reliable_demand,
        website=website,
        ignored_documents=ignored,
        returns_available=returns_available,
        in_units=in_units,
    )

    page_size = payload.get("pageSize")
    sort = payload.get("sort")
    category = payload.get("category")
    inventory = payload["inventory"]
    return {
        "source": source,
        "from": start.isoformat(),
        "to": end.isoformat(),
        "previousFrom": previous_start.isoformat(),
        "previousTo": previous_end.isoformat(),
        "coverage": {
            "firstSourceDay": sales["firstSourceDay"],
            "lastSourceDay": sales["lastSourceDay"],
            "ignoredDocuments": ignored,
            "unmatchedLines": sales["unmatchedLines"],
            "returnsAvailable": returns_available,
        },
        "inventory": {
            "healthyProducts": inventory["healthyProducts"],
            "lowStockProducts": inventory["lowStockProducts"],
            "outOfStockProducts": inventory["outOfStockProducts"],
            "lowStockThreshold": _to_decimal(inventory["lowStockThreshold"]),
        },
        "metrics": metrics,
        "trend": [] if product_not_found else trend(scope.current.values(), start, end, first, through),
        "seasonality": seasonal_cycle,
        "forecast": projections,
        "products": product_page(
            products,
            previous_start,
            product,
            payload.get("search"),
            payload.get("page", 1),
            sort=sort,
            page_size=page_size,
            category=category,
            meta=search_meta,
            catalog_items=payload["catalog"],
            already_net_desc=True,
        ),
        "selectedProduct": selected,
        "insights": insights,
    }


def _extract_meta(catalog_item: dict | None, has_previous_activity: bool = False) -> dict:
    item = catalog_item or {}
    return {
        "rawName": item.get("rawName") or item.get("raw_name") or "",
        "navkoloId": item.get("navkoloId") or item.get("navkolo_id") or "",
        "code": item.get("code") or "",
        "brand": item.get("brand") or "",
        "category": item.get("category") or item.get("categoryName") or item.get("category_name") or "",
        "categoryId": item.get("categoryId") or item.get("category_id") or "",
        "categoryPath": item.get("categoryPath") or item.get("category_path") or "",
        "variantGroup": item.get("variantGroup") or item.get("variant_group") or "",
        "variantLabel": item.get("variantLabel") or item.get("variant_label") or "",
        "slug": item.get("slug") or "",
        "hasPreviousActivity": has_previous_activity,
    }


@dataclass(slots=True)
class _ProductTotals:
    latest: Sale
    sold: Decimal = ZERO
    returned: Decimal = ZERO
    net: Decimal = ZERO
    previous_sold: Decimal = ZERO
    previous_activity: bool = False
    last_sale: date | None = None
    recent_days: set[date] | None = None
    recent_net: Decimal = ZERO

    def add(self, row: Sale, start: date, previous_start: date, recent_start: date, stock_coverage: bool):
        day = row.day
        if day > self.latest.day:
            self.latest = row
        if row.sold > 0 and (self.last_sale is None or day > self.last_sale):
            self.last_sale = day
        if day >= start:
            self.sold += row.sold
            self.returned += row.returned
            self.net += row.net
        elif day >= previous_start:
            self.previous_sold += row.sold
            if row.sold > 0 or row.returned > 0 or row.gross != row.refunds:
                self.previous_activity = True
        if stock_coverage and day >= recent_start:
            if row.sold > 0:
                if self.recent_days is None:
                    self.recent_days = set()
                if len(self.recent_days) < 3:
                    self.recent_days.add(day)
            self.recent_net += row.sold - row.returned


@dataclass(slots=True)
class _Day:
    day: date
    sold: Decimal = ZERO
    returned: Decimal = ZERO
    net: Decimal = ZERO


@dataclass(slots=True)
class _Scope:
    demand: dict[date, Decimal] = field(default_factory=lambda: defaultdict(Decimal))
    current: dict[date, _Day] = field(default_factory=dict)
    active: set[str] = field(default_factory=set)
    sold: Decimal = ZERO
    returned: Decimal = ZERO
    gross: Decimal = ZERO
    refunds: Decimal = ZERO
    net: Decimal = ZERO
    previous_sold: Decimal = ZERO
    previous_net: Decimal = ZERO

    def add(self, row: Sale, demand: Decimal, start: date, previous_start: date, comparable: bool):
        # Demand is measured in units for a single product and money for a mixed assortment.
        day = row.day
        self.demand[day] += demand
        if day >= start:
            daily = self.current.get(day)
            if daily is None:
                daily = self.current[day] = _Day(day)
            net = row.net
            daily.sold += row.sold
            daily.returned += row.returned
            daily.net += net
            self.sold += row.sold
            self.returned += row.returned
            self.gross += row.gross
            self.refunds += row.refunds
            self.net += net
            if row.sold > 0:
                self.active.add(row.product_key)
        elif comparable and day >= previous_start:
            self.previous_sold += row.sold
            self.previous_net += row.net

    def metrics(self, comparable: bool) -> dict:
        return {
            "soldUnits": self.sold,
            "returnedUnits": self.returned,
            "grossRevenue": self.gross,
            "returnValue": self.refunds,
            "netRevenue": self.net,
            "activeProducts": len(self.active),
            "previousSoldUnits": self.previous_sold if comparable else None,
            "previousNetRevenue": self.previous_net if comparable else None,
        }


def rank_products(
    by_product: dict[str, _ProductTotals],
    catalog: dict,
    comparable: bool,
    stock_coverage: bool,
    selected: str | None,
):
    products = []
    product_keys_lower: set[str] = set()
    search_meta: dict[str, dict] = {}
    # Products last sold before both periods stay in the ranking. The table leaves them out
    # (product_page); the signal about stock without recent sales must see them whatever period is shown.
    for key, totals in by_product.items():
        latest = totals.latest
        catalog_item = (
            catalog.get(latest.catalog_id)
            or (catalog.get(latest.catalog_id.casefold()) if latest.catalog_id else None)
            or catalog.get(key)
            or catalog.get(key.casefold())
        )
        stock = _to_decimal(catalog_item["stock"]) if catalog_item is not None else None
        stock_days = None
        if stock_coverage and stock is not None and len(totals.recent_days or ()) >= 3 and totals.recent_net > 0:
            stock_days = round_one(stock * 28 / totals.recent_net)

        raw_name = catalog_item.get("name") if catalog_item is not None else latest.name
        raw_sku = catalog_item.get("sku") if catalog_item is not None else latest.sku
        products.append(
            {
                "productKey": key,
                "catalogProductId": catalog_item["id"] if catalog_item is not None else None,
                "name": str(raw_name or ""),
                "sku": str(raw_sku or ""),
                "soldUnits": totals.sold,
                "returnedUnits": totals.returned,
                "netRevenue": totals.net,
                "previousSoldUnits": totals.previous_sold if comparable else None,
                "stock": stock,
                "stockDays": stock_days,
                "abcClass": None,
                "lastSaleDay": totals.last_sale.isoformat() if totals.last_sale is not None else None,
            }
        )
        product_keys_lower.add(key.casefold())
        search_meta[key] = _extract_meta(catalog_item, has_previous_activity=totals.previous_activity)

    # Insert an explicitly selected catalog product with zero sales BEFORE sorting so it
    # lands in exact revenue/name order instead of trailing negative-net-revenue products.
    selected_key = _normalize_product_key(selected)
    selected_canonical = canonical_id(selected_key) or selected_key
    selected_item = (
        catalog.get(selected_canonical)
        or (catalog.get(selected_canonical.casefold()) if selected_canonical else None)
    )
    if selected_item is not None:
        item_key = canonical_id(selected_item.get("id")) or str(selected_item["id"])
        if item_key.casefold() not in product_keys_lower:
            products.append(
                {
                    "productKey": item_key,
                    "catalogProductId": selected_item["id"],
                    "name": str(selected_item.get("name") or ""),
                    "sku": str(selected_item.get("sku") or ""),
                    "soldUnits": ZERO,
                    "returnedUnits": ZERO,
                    "netRevenue": ZERO,
                    "previousSoldUnits": ZERO if comparable else None,
                    "stock": _to_decimal(selected_item["stock"]),
                    "stockDays": None,
                    "abcClass": None,
                    "lastSaleDay": None,
                }
            )
            search_meta[item_key] = _extract_meta(selected_item, has_previous_activity=False)

    products.sort(key=lambda row: (-row["netRevenue"], -row["soldUnits"], uk_sort_key(row["sku"]), row["productKey"]))

    positive_revenue = sum((row["netRevenue"] for row in products if row["netRevenue"] > 0), ZERO)
    cumulative = ZERO
    for row in products:
        if row["netRevenue"] <= 0:
            break
        share = cumulative / positive_revenue
        row["abcClass"] = "A" if share < Decimal("0.80") else "B" if share < Decimal("0.95") else "C"
        cumulative += row["netRevenue"]
    return products, search_meta


def trend(rows: Iterable[Sale | _Day], start: date, end: date, first: date | None, through: date | None) -> list[dict]:
    if first is None or through is None or first > end or through < start:
        return []

    length = (end - start).days + 1
    step = 1 if length <= 30 else 7 if length <= 180 else 14
    # Count the bars back from the last day. The newest bar is then always a whole step, and the
    # shorter remainder is the oldest bar instead of looking like a drop in sales at the end.
    buckets: dict[int, list[Decimal]] = {}
    end_ord = end.toordinal()
    for row in rows:
        idx = (end_ord - row.day.toordinal()) // step
        acc = buckets.get(idx)
        if acc is None:
            buckets[idx] = [row.sold, row.returned, row.net]
        else:
            acc[0] += row.sold
            acc[1] += row.returned
            acc[2] += row.net

    result = []
    for index in reversed(range(-(-length // step))):
        visible_from = max(end - timedelta(days=(index + 1) * step - 1), start, first)
        visible_to = min(end - timedelta(days=index * step), through)
        if visible_from > visible_to:
            continue
        acc = buckets.get(index)
        result.append(
            {
                "from": visible_from.isoformat(),
                "to": visible_to.isoformat(),
                "soldUnits": acc[0] if acc is not None else ZERO,
                "returnedUnits": acc[1] if acc is not None else ZERO,
                "netRevenue": acc[2] if acc is not None else ZERO,
            }
        )
    return result


def _row_search_fields(row: dict, meta: dict) -> list[tuple]:
    return [
        (row.get("sku"), 3.0, True),
        (row.get("productKey"), 2.5, True),
        (row.get("catalogProductId"), 2.5, True),
        (meta.get("navkoloId"), 2.5, True),
        (meta.get("code"), 2.5, True),
        (row.get("name"), 2.2),
        (meta.get("rawName"), 2.0),
        (meta.get("brand"), 1.6),
        (meta.get("variantLabel"), 1.4),
        (meta.get("variantGroup"), 1.3),
        (meta.get("category"), 1.3),
        (meta.get("categoryPath"), 1.2),
        (meta.get("slug"), 1.1),
        (row.get("abcClass"), 1.0),
    ]


def _matches_category(meta: dict, category_raw: str | None, expanded_ids: set[str] | None) -> bool:
    if not category_raw:
        return True
    target = category_raw.strip().casefold()
    if not target:
        return True
    cid = str(meta.get("categoryId") or "").strip().casefold()
    cname = str(meta.get("category") or "").strip().casefold()
    cpath = str(meta.get("categoryPath") or "").strip().casefold()
    if expanded_ids and cid and cid in expanded_ids:
        return True
    if cid == target or cname == target or cpath == target:
        return True
    if cpath:
        segments = [seg.strip() for seg in cpath.split("/") if seg.strip()]
        if target in segments:
            return True
    return False


def _trend_value(row: dict) -> Decimal | None:
    prev = row.get("previousSoldUnits")
    if prev is None:
        return None
    sold = row["soldUnits"]
    if prev > 0:
        return (sold - prev) / prev
    return sold - prev


def _sort_products(rows: list[dict], sort_key: str, scores: dict[str, float]) -> None:
    if sort_key == "relevance":
        rows.sort(
            key=lambda r: (
                -scores.get(r["productKey"], 0.0),
                -r["netRevenue"],
                -r["soldUnits"],
                uk_sort_key(r.get("sku")),
                r["productKey"],
            )
        )
    elif sort_key == "net_desc":
        rows.sort(key=lambda r: (-r["netRevenue"], -r["soldUnits"], uk_sort_key(r.get("sku")), r["productKey"]))
    elif sort_key == "net_asc":
        rows.sort(key=lambda r: (r["netRevenue"], r["soldUnits"], uk_sort_key(r.get("sku")), r["productKey"]))
    elif sort_key == "units_desc":
        rows.sort(key=lambda r: (-r["soldUnits"], -r["netRevenue"], uk_sort_key(r.get("sku")), r["productKey"]))
    elif sort_key == "units_asc":
        rows.sort(key=lambda r: (r["soldUnits"], r["netRevenue"], uk_sort_key(r.get("sku")), r["productKey"]))
    elif sort_key == "name_asc":
        rows.sort(key=lambda r: (uk_sort_key(r.get("name")), uk_sort_key(r.get("sku")), r["productKey"]))
    elif sort_key == "name_desc":
        rows.sort(key=lambda r: (uk_sort_key(r.get("sku")), r["productKey"]))
        rows.sort(key=lambda r: uk_sort_key(r.get("name")), reverse=True)
    elif sort_key == "sku_asc":
        rows.sort(key=lambda r: (uk_sort_key(r.get("sku")), uk_sort_key(r.get("name")), r["productKey"]))
    elif sort_key == "sku_desc":
        rows.sort(key=lambda r: (uk_sort_key(r.get("name")), r["productKey"]))
        rows.sort(key=lambda r: uk_sort_key(r.get("sku")), reverse=True)
    elif sort_key == "stock_desc":
        rows.sort(
            key=lambda r: (
                r["stock"] is None,
                -(r["stock"] or ZERO),
                -r["netRevenue"],
                uk_sort_key(r.get("name")),
                r["productKey"],
            )
        )
    elif sort_key == "stock_asc":
        rows.sort(
            key=lambda r: (
                r["stock"] is None,
                r["stock"] or ZERO,
                -r["netRevenue"],
                uk_sort_key(r.get("name")),
                r["productKey"],
            )
        )
    elif sort_key == "cover_asc":
        rows.sort(
            key=lambda r: (
                r["stockDays"] is None,
                r["stockDays"] or ZERO,
                -r["netRevenue"],
                uk_sort_key(r.get("name")),
                r["productKey"],
            )
        )
    elif sort_key == "cover_desc":
        rows.sort(
            key=lambda r: (
                r["stockDays"] is None,
                -(r["stockDays"] or ZERO),
                -r["netRevenue"],
                uk_sort_key(r.get("name")),
                r["productKey"],
            )
        )
    elif sort_key == "trend_desc":
        def _trend_key(r: dict):
            tv = _trend_value(r)
            return (
                tv is None,
                -(tv or ZERO),
                -r["netRevenue"],
                uk_sort_key(r.get("name")),
                r["productKey"],
            )

        rows.sort(key=_trend_key)


def product_page(
    rows: list[dict],
    previous_start: date,
    product: str | None,
    search: str | None,
    page: int,
    *,
    sort: str | None = None,
    page_size: int | None = None,
    category: str | None = None,
    meta: dict[str, dict] | None = None,
    catalog_items: list[dict] | None = None,
    already_net_desc: bool = False,
) -> dict:
    meta = meta or {}
    normalized_product = _normalize_product_key(product)
    pq = prepare_query(search, max_len=120)
    previous_floor = previous_start.isoformat()

    expanded_category_ids: set[str] | None = None
    if category and category.strip() and catalog_items:
        cat_rows = [
            {
                "id": item.get("categoryId") or item.get("category_id"),
                "name": item.get("category") or item.get("categoryName") or item.get("category_name"),
                "parent_id": item.get("parentCategoryId") or item.get("category_parent_id"),
            }
            for item in catalog_items
            if item.get("categoryId") or item.get("category_id")
        ]
        if cat_rows:
            names, descendants, paths = build_category_tree(cat_rows)
            expanded_category_ids = expand_category_filter(category, names, descendants, paths)

    filtered: list[dict] = []
    scores: dict[str, float] = {}
    for row in rows:
        row_meta = meta.get(row["productKey"], {})
        is_selected = normalized_product is not None and row["productKey"].casefold() == normalized_product.casefold()
        active_in_window = (
            row["soldUnits"] > 0
            or row["returnedUnits"] > 0
            or row["netRevenue"] != ZERO
            or (row["previousSoldUnits"] or ZERO) > 0
            or bool(row_meta.get("hasPreviousActivity"))
            or (row["lastSaleDay"] is not None and row["lastSaleDay"] >= previous_floor)
            or is_selected
        )
        if not active_in_window:
            continue
        if category and category.strip() and not _matches_category(row_meta, category, expanded_category_ids):
            continue
        if pq is not None:
            score = score_record(pq, _row_search_fields(row, row_meta))
            if score <= 0.0:
                continue
            scores[row["productKey"]] = score
        filtered.append(row)

    effective_sort = (sort or "").strip().lower() or ("relevance" if pq is not None else "net_desc")
    if effective_sort not in ALLOWED_SORTS:
        raise ValueError("Невідоме сортування звіту")
    if not (already_net_desc and effective_sort == "net_desc"):
        _sort_products(filtered, effective_sort, scores)

    effective_size = PAGE_SIZE if page_size is None else max(1, min(MAX_PAGE_SIZE, int(page_size)))
    total_pages = max(1, (len(filtered) + effective_size - 1) // effective_size)
    safe_page = max(1, int(page or 1))
    safe_page = min(safe_page, total_pages)
    offset = (safe_page - 1) * effective_size
    return {
        "items": filtered[offset : offset + effective_size],
        "page": safe_page,
        "pageSize": effective_size,
        "total": len(filtered),
        "totalPages": total_pages,
    }


def optional_date(value: str | None) -> date | None:
    return date.fromisoformat(value) if value is not None else None


@lru_cache(maxsize=16384)
def _canonical_id_str(value: str) -> str | None:
    trimmed = value.strip()
    if len(trimmed) != 36 or _UUID_RE.match(trimmed) is None:
        return None
    return trimmed.lower()


def canonical_id(value: str | None) -> str | None:
    if value is None or not isinstance(value, str) or len(value) > 64:
        return None
    return _canonical_id_str(value)
