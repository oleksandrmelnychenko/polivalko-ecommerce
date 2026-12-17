"""Product membership as of the closing day, shared by sales, comparisons and forecasts."""
from collections import OrderedDict, defaultdict
from dataclasses import dataclass
from datetime import date
from threading import Lock
from time import monotonic

from .register import identifier, sale_line
from .search_utils import uk_sort_key
from .source import has_purchase_lines, production
from .supplier_prices import RECEIPT_PRICES, RECEIPT_PRICES_PROJECTED, index_receipts, latest_receipts


@dataclass(frozen=True)
class SupplierProducts:
    ids: frozenset
    external: frozenset

    def matches(self, account, ref, code):
        if account == "polivalko-native":
            return identifier(ref) in self.ids
        return account == "valko-dntrade" and (
            identifier(ref) in self.external or ("dntrade-code:" + identifier(code)) in self.external
        )

    def selected_lines(self, row):
        selected = []
        for line in row.get("lines") or ():
            parsed = sale_line(line, True)
            if parsed and self.matches(row["account"], parsed[2], parsed[1]):
                selected.append(line)
        return selected

    def documents(self, rows):
        for row in rows:
            lines = self.selected_lines(row)
            if lines:
                yield dict(row, lines=lines, total=sum(sale_line(line, True)[-1] for line in lines))

    def snapshot(self, source):
        # Never mutate the shared snapshot or reuse unfiltered precomputed category models.
        changes = {key: [r for r in source[key] if r.get("product") in self.ids]
                   for key in ("facts", "stocks", "models") if key in source}
        return dict(source, **changes, supplierProducts=(id(source["facts"]), self.ids),
                    sourceYears={row["day"][:4] for row in source["facts"]})


def build_index(catalog, receipts):
    products = {row["id"]: row for row in catalog}
    external = defaultdict(set)
    for row in products.values():
        key = identifier(row.get("navkolo_id"))
        if key:
            external[key].add(row["id"])
    groups = defaultdict(set)
    names = {}
    for product, entries in index_receipts(receipts, products, external).items():
        # Several receipts can share a date without a timestamp. Only attribute the
        # product if every possible last receipt agrees on both product and supplier.
        latest = latest_receipts(entries)
        if not all(matched for _, matched in latest):
            continue
        partners = {(r["account"], identifier(r["partner"])) for r, _ in latest}
        if len(partners) != 1:
            continue
        account, partner = next(iter(partners))
        name = next((r["supplier"] for r, _ in latest if r["supplier"]), None)
        if partner and name:
            key = account + ":" + partner
            groups[key].add(product)
            names[key] = name
    options = [{"value": key, "label": names[key]} for key in sorted(names, key=lambda k: (uk_sort_key(names[k]), k))]
    aliases = {next(iter(ids)): key for key, ids in external.items() if len(ids) == 1}
    return options, {key: SupplierProducts(frozenset(ids), frozenset(aliases[i] for i in ids if i in aliases))
                     for key, ids in groups.items()}


_cache = OrderedDict()
_lock = Lock()
_load_locks = [Lock() for _ in range(8)]


def clear_cache():
    with _lock:
        _cache.clear()


def supplier_index(through, refresh=False):
    # The dashboard starts several requests for the same date in parallel.
    with _load_locks[through.toordinal() % len(_load_locks)]:
        return _index_for_day(through, refresh)


def _index_for_day(through, refresh):
    with _lock:
        cached = _cache.get(through)
        if not refresh and cached and cached[0] > monotonic():
            _cache.move_to_end(through)
            return cached[1]
    with production() as conn:
        catalog = conn.execute("SELECT id::text AS id, navkolo_id FROM catalog.products").fetchall()
        query = RECEIPT_PRICES_PROJECTED if has_purchase_lines(conn) else RECEIPT_PRICES
        result = build_index(catalog, conn.execute(query, (through,)))
    with _lock:
        _cache[through] = (monotonic() + 300, result)
        _cache.move_to_end(through)
        while len(_cache) > 16:
            _cache.popitem(last=False)
    return result


def selected_products(supplier, through: date, refresh=False):
    if not supplier:
        return None
    if len(supplier) > 160 or through.year < 1900:
        raise ValueError("Перевірте постачальника та дату")
    return supplier_index(through, refresh)[1].get(supplier, SupplierProducts(frozenset(), frozenset()))


# Bind product membership as arrays. Never interpolate a query value, an account or a product ID into SQL.
MATCHING_LINES = """
JOIN LATERAL (
    SELECT sum(abs(accounting.stock_number(line->>'total'))) AS amount
    FROM jsonb_array_elements(CASE WHEN jsonb_typeof(d.details->'products')='array'
                                   THEN d.details->'products' ELSE '[]'::jsonb END) line
    WHERE (d.source_account='polivalko-native' AND lower(line#>>'{product,id}')=ANY(%s::text[]))
       OR (d.source_account='valko-dntrade' AND (lower(line#>>'{product,id}')=ANY(%s::text[])
           OR 'dntrade-code:'||lower(line#>>'{product,code}')=ANY(%s::text[])))
    HAVING count(*) > 0
) AS supplied ON true
"""


def line_params(products):
    aliases = list(products.external)
    return list(products.ids), aliases, aliases
