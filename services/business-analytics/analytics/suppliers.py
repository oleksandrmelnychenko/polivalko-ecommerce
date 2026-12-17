"""Product membership as of the closing day, shared by sales, comparisons and forecasts."""
from collections import OrderedDict, defaultdict
from dataclasses import dataclass
from datetime import date
from threading import Lock
from time import monotonic

from .register import identifier, sale_line
from .search_utils import uk_sort_key
from .supplier_links import apply_links, read_links
from .source import has_purchase_lines, production
from .supplier_prices import RECEIPT_PRICES, RECEIPT_PRICES_PROJECTED, index_receipts, receipt_supplier, supplier_labels

UNASSIGNED = "__none__"


@dataclass(frozen=True)
class SupplierProducts:
    ids: frozenset
    external: frozenset
    excluded_external: frozenset | None = None
    excluded_ids: frozenset | None = None
    archive: frozenset = frozenset()

    def matches(self, account, ref, code):
        if account == "polivalko-native":
            if self.excluded_ids is not None:
                return identifier(ref) not in self.excluded_ids
            return identifier(ref) in self.ids
        if self.excluded_external is not None:
            return (identifier(ref) not in self.excluded_external
                    and ("dntrade-code:" + identifier(code)) not in self.excluded_external)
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
        unassigned = self.excluded_external is not None

        def contains(row):
            product = row.get("product") or ""
            # The register retains unmatched document lines with a synthetic product key.
            if "/product/" in product:
                account, _, ref = product.partition("/product/")
                return unassigned != (account == "valko-dntrade" and identifier(ref) in self.archive)
            return product in self.ids

        changes = {key: [r for r in source[key] if contains(r)]
                   for key in ("facts", "stocks", "models") if key in source}
        return dict(source, **changes, supplierProducts=(id(source["facts"]), self.ids, unassigned, self.archive),
                    sourceYears={row["day"][:4] for row in source["facts"]})


def build_index(catalog, receipts, links=()):
    products = {row["id"]: row for row in catalog}
    external = defaultdict(set)
    for row in products.values():
        key = identifier(row.get("navkolo_id"))
        if key:
            external[key].add(row["id"])
    groups = defaultdict(set)
    names = {}
    previous = defaultdict(set)
    receipts = list(receipts)
    for r in receipts:
        if r.get("merged_key") and r.get("partner"):
            old = r["account"] + ":" + identifier(r["partner"])
            previous[r["merged_key"]].add(old)
    history = index_receipts(receipts, products, external)
    assignments = {pid: receipt_supplier(entries) for pid, entries in history.items()}
    apply_links(assignments, history, links, products)
    archive = defaultdict(set)
    for row in links:
        if row["product"] is not None:
            continue
        ref, code = row["ref"], "dntrade-code:" + row["code"]
        if ref in external or code in external:
            continue  # A restored catalog entry must follow its own purchase history.
        key = row["supplier_key"]
        archive[key].update((ref, code))
        groups.setdefault(key, set())
        names[key] = row["supplier"]
    for product, (key, name) in assignments.items():
        if key:
            groups[key].add(product)
            names[key] = name
    labels = supplier_labels(names)
    options = [{"value": k, "label": labels[k], "aliases": sorted(previous[k])}
               for k in sorted(names, key=lambda k: (uk_sort_key(labels[k]), k))]
    options.insert(0, {"value": UNASSIGNED, "label": "Без постачальника"})
    aliases = {next(iter(ids)): key for key, ids in external.items() if len(ids) == 1}
    result = {key: SupplierProducts(frozenset(ids),
                                    frozenset(aliases[i] for i in ids if i in aliases) | archive[key],
                                    archive=frozenset(archive[key]))
              for key, ids in groups.items()}
    all_archive = frozenset().union(*archive.values())
    assigned = {pid for ids in groups.values() for pid in ids}
    missing = products.keys() - assigned
    result[UNASSIGNED] = SupplierProducts(
        frozenset(missing), frozenset(aliases[i] for i in missing if i in aliases),
        frozenset(aliases[i] for i in assigned if i in aliases) | all_archive, frozenset(assigned), all_archive)
    return options, result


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
    with production() as conn:
        # Recheck small manual history across workers even when the receipt index is warm.
        links = read_links(conn, through)
        with _lock:
            cached = _cache.get(through)
            if not refresh and cached and cached[0] > monotonic() and cached[2] == links:
                _cache.move_to_end(through)
                return cached[1]
        catalog = conn.execute("SELECT id::text AS id, navkolo_id FROM catalog.products").fetchall()
        query = RECEIPT_PRICES_PROJECTED if has_purchase_lines(conn) else RECEIPT_PRICES
        result = build_index(catalog, conn.execute(query, (through,)), links)
    with _lock:
        _cache[through] = (monotonic() + 300, result, links)
        _cache.move_to_end(through)
        while len(_cache) > 16:
            _cache.popitem(last=False)
    return result


def selected_products(supplier, through: date, refresh=False):
    if not supplier:
        return None
    if len(supplier) > 160 or through.year < 1900:
        raise ValueError("Перевірте постачальника та дату")
    options, groups = supplier_index(through, refresh)
    if supplier not in groups:
        supplier = next((o["value"] for o in options if supplier in o.get("aliases", ())), supplier)
    return groups.get(supplier, SupplierProducts(frozenset(), frozenset()))


# Bind product membership as arrays. Never interpolate a query value, an account or a product ID into SQL.
MATCHING_LINES = """
JOIN LATERAL (
    SELECT sum(abs(accounting.stock_number(line->>'total'))) AS amount
    FROM jsonb_array_elements(CASE WHEN jsonb_typeof(d.details->'products')='array'
                                   THEN d.details->'products' ELSE '[]'::jsonb END) line
    WHERE (d.source_account='polivalko-native' AND coalesce(lower(line#>>'{product,id}')=ANY(%s::text[]), false) <> %s)
       OR (d.source_account='valko-dntrade' AND (coalesce(lower(line#>>'{product,id}')=ANY(%s::text[])
           OR 'dntrade-code:'||lower(line#>>'{product,code}')=ANY(%s::text[]), false) <> %s))
    HAVING count(*) > 0
) AS supplied ON true
"""


def line_params(products):
    invert = products.excluded_external is not None
    aliases = list(products.excluded_external if invert else products.external)
    ids = products.excluded_ids if invert else products.ids
    return list(ids), invert, aliases, aliases, invert
