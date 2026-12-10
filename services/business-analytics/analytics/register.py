from collections import Counter, defaultdict
from datetime import date, datetime, timedelta, tzinfo
from decimal import Decimal, InvalidOperation
from functools import lru_cache
from graphlib import CycleError, TopologicalSorter
from itertools import groupby
from zoneinfo import ZoneInfo, ZoneInfoNotFoundError

from .search_utils import build_category_tree


def _last_sunday(year: int, month: int) -> date:
    last = date(year, month, 31)
    return last - timedelta(days=(last.weekday() + 1) % 7)


class _KyivTzFallback(tzinfo):
    """Exact Europe/Kyiv EET/EEST DST rules when system tzdata is unavailable (e.g. bare Windows)."""

    def _is_dst(self, dt: datetime | None) -> bool:
        if dt is None:
            return False
        year = dt.year
        spring = datetime.combine(_last_sunday(year, 3), datetime.min.time()).replace(hour=3)
        fall_start = datetime.combine(_last_sunday(year, 10), datetime.min.time()).replace(hour=3)
        fall_end = datetime.combine(_last_sunday(year, 10), datetime.min.time()).replace(hour=4)
        naive = dt.replace(tzinfo=None)
        if naive < spring or naive >= fall_end:
            return False
        if fall_start <= naive < fall_end:
            return getattr(dt, "fold", 0) == 0
        return True

    def fromutc(self, dt: datetime) -> datetime:
        if dt.tzinfo is not self:
            raise ValueError("dt.tzinfo is not self")
        utc_naive = dt.replace(tzinfo=None)
        year = utc_naive.year
        spring_utc = datetime.combine(_last_sunday(year, 3), datetime.min.time()).replace(hour=1)
        fall_utc = datetime.combine(_last_sunday(year, 10), datetime.min.time()).replace(hour=1)
        if spring_utc <= utc_naive < fall_utc:
            return (dt + timedelta(hours=3)).replace(fold=0)
        fold = 1 if fall_utc <= utc_naive < fall_utc + timedelta(hours=1) else 0
        return (dt + timedelta(hours=2)).replace(fold=fold)

    def utcoffset(self, dt: datetime | None) -> timedelta:
        return timedelta(hours=3 if self._is_dst(dt) else 2)

    def dst(self, dt: datetime | None) -> timedelta:
        return timedelta(hours=1 if self._is_dst(dt) else 0)

    def tzname(self, dt: datetime | None) -> str:
        return "EEST" if self._is_dst(dt) else "EET"


def _load_kyiv_tz() -> tzinfo:
    try:
        return ZoneInfo("Europe/Kyiv")
    except ZoneInfoNotFoundError:  # pragma: no cover -- only triggered when OS/Python lacks tzdata
        return _KyivTzFallback()


UNKNOWN = "unknown"
KYIV = _load_kyiv_tz()
ACTIVE = {"active", "активний", "активна"}
INACTIVE = {
    "inactive",
    "deactivated",
    "deleted",
    "draft",
    "cancelled",
    "canceled",
    "видалений",
    "видалена",
    "деактивований",
    "деактивована",
    "чернетка",
}
KINDS = {
    "sale": {"3", "out", "sale", "salesinvoice", "outgoinginvoice", "видаткованакладна"},
    "receipt": {"6", "cash", "receipt", "salereceipt", "salebyreceipt", "продажпочеку", "продажапочеку"},
    "return": {"7", "back", "return", "customerreturn", "поверненнятовару"},
}
UNIT_LABELS = {
    "2009": "шт",
    "796": "шт",
    "2454": "шт",
    "0301": "кг",
    "301": "кг",
    "0304": "г",
    "304": "г",
    "0305": "мг",
    "305": "мг",
    "0306": "т",
    "306": "т",
    "0138": "л",
    "138": "л",
    "0166": "л",
    "166": "л",
    "112": "л",
    "0168": "мл",
    "168": "мл",
    "0003": "мм",
    "003": "мм",
    "0004": "см",
    "004": "см",
    "0006": "м",
    "006": "м",
    "0008": "км",
    "008": "км",
    "0055": "м²",
    "055": "м²",
    "55": "м²",
    "0113": "м³",
    "113": "м³",
    "2006": "уп",
    "2007": "компл",
    "2008": "пара",
    "2010": "рул",
    "2011": "набір",
    "2012": "пачка",
    "2013": "міш",
    "2014": "короб",
    "2015": "бухт",
    "2016": "лист",
    "2017": "банка",
    "2018": "флак",
    "2019": "каністр",
    "2020": "відро",
    "метр": "м",
    "м. п": "м пог",
    "м.п": "м пог",
    "мп": "м пог",
    "кв.м": "м²",
    "кв м": "м²",
    "куб.м": "м³",
    "куб м": "м³",
    "тони": "т",
    "тонна": "т",
    "штук": "шт",
    "штука": "шт",
    "упак": "уп",
    "упаковка": "уп",
    "комплект": "компл",
    "літр": "л",
    "кілограм": "кг",
    "грам": "г",
}


_EMPTY_IDS = frozenset({"", "0", "00000000-0000-0000-0000-000000000000"})
_MAX_NUMBER = Decimal(10**15)
_VALID_UAH_RAW = frozenset({"UAH", "uah", "980"})
_VALID_UAH_OPT = frozenset({"", "0", "UAH", "uah", "980"})


@lru_cache(maxsize=2048)
def _unit_label_str(raw: str) -> str:
    cleaned = raw.strip().lower().rstrip(".")
    return UNIT_LABELS.get(cleaned, cleaned)


def unit_label(value):
    if not value:
        return ""
    return _unit_label_str(value if type(value) is str else str(value))


def identifier(value):
    if value is None:
        return ""
    t = type(value)
    if t is str:
        text = value.strip().lower()
    elif t is dict or isinstance(value, dict):
        v = value.get("external_id") or value.get("id")
        if v is None:
            return ""
        text = (v if type(v) is str else str(v)).strip().lower()
    else:
        text = str(value or "").strip().lower()
    return "" if text in _EMPTY_IDS else text


@lru_cache(maxsize=16384)
def _number_str(raw: str):
    if not raw:
        return None
    try:
        n = Decimal(raw)
        return n if n.is_finite() and n.copy_abs() <= _MAX_NUMBER else None
    except InvalidOperation:
        return None


def number(value):
    if value is None:
        return None
    t = type(value)
    if t is Decimal:
        return value if value.is_finite() and value.copy_abs() <= _MAX_NUMBER else None
    if t is str:
        return _number_str(value)
    if t is int:
        return Decimal(value) if -10**15 <= value <= 10**15 else None
    if t is bool:
        return None
    try:
        n = Decimal(str(value))
        return n if n.is_finite() and n.copy_abs() <= _MAX_NUMBER else None
    except InvalidOperation:
        return None


def _ordered_store_events(batch):
    if len(batch) == 1:
        return batch
    times = {e.get("recorded_at") for e in batch}
    if None in times or len(times) != len(batch):
        return [None]
    ordered = sorted(batch, key=lambda e: e["recorded_at"])
    if any(left["balance"] != right["balance"] - right["delta"] for left, right in zip(ordered, ordered[1:])):
        return [None]
    return ordered


def _day_movements(by_store):
    sequences = {store: _ordered_store_events(batch) for store, batch in by_store.items()}
    if len(sequences) == 1:
        store, events = next(iter(sequences.items()))
        for event in events:
            yield store, event
        return

    # Preserve each warehouse's posting order. The two legs of a transfer
    # may be inserted in either order, but its value comes from the sender.
    graph = TopologicalSorter()
    events = {}
    senders = {}
    for store, sequence in sequences.items():
        for i, event in enumerate(sequence):
            node = (store, i)
            events[node] = event
            graph.add(node)
            if i:
                graph.add(node, (store, i - 1))
            if event and event.get("kind") == "transfer" and event["delta"] < 0:
                senders[event["doc"]] = node
    for node, event in events.items():
        if event and event.get("kind") == "transfer" and event["delta"] > 0 and event["doc"] in senders:
            graph.add(node, senders[event["doc"]])
    try:
        graph.prepare()
    except CycleError:
        pass  # Independent movements can still be valued.
    while graph.is_active():
        ready = graph.get_ready()
        for node in ready:
            yield node[0], events.pop(node)
        graph.done(*ready)
    for store in {node[0] for node in events}:
        yield store, None


def apply_inventory_cost(facts, events):
    """Historical moving average only from an evidenced empty opening balance.

    Movements are evaluated per (org, product) chronologically by day. Transfer outflows
    precede their own inflows. Same-day postings use their recorded time and must
    form a continuous quantity chain.
    """
    by_line = defaultdict(list)
    for r in facts:
        if not r["refund"] and r["cost"] is None:
            by_line[r["doc"], r["org"], r["store"], r["product"]].append(r)

    grouped = defaultdict(list)
    for e in events:
        grouped[e["org"], e["product"]].append(e)

    for (org, product), product_events in grouped.items():
        by_day = defaultdict(lambda: defaultdict(list))
        for e in product_events:
            by_day[e["day"]][e["store"]].append(e)

        state = {}
        # Customer returns refer to the original website shipment, even across days.
        returned_orders = {e["doc"] for e in product_events if e.get("kind") == "orderReturn"}
        shipments = {}
        for day in sorted(by_day):
            transfer_costs = {}
            for store, e in _day_movements(by_day[day]):
                if e is None:
                    state[store] = (None, None)
                    continue
                balance, value = state.get(store, (None, None))
                before = e["balance"] - e["delta"]
                if before == 0:
                    value = Decimal(0)
                elif balance != before:
                    value = None
                balance = e["balance"]
                inflow_cost = e["purchase"]
                if e.get("kind") == "orderReturn":
                    key = (store, e["doc"])
                    unit_cost, remaining = shipments.get(key, (None, 0))
                    inflow_cost = None
                    if unit_cost is not None:
                        if e["delta"] <= remaining:
                            inflow_cost = unit_cost * e["delta"]
                        shipments[key] = (unit_cost, max(0, remaining - e["delta"]))
                if value is not None:
                    if e["delta"] > 0:
                        if inflow_cost is None and e.get("kind") == "transfer":
                            inflow_cost = transfer_costs.get(e["doc"])
                        value = value + inflow_cost if inflow_cost is not None else None
                    elif before > 0:
                        cost = value / before
                        if e.get("kind") == "order" and e["doc"] in returned_orders:
                            shipments[store, e["doc"]] = (cost, -e["delta"])
                        if e.get("kind") == "transfer":
                            transfer_costs[e["doc"]] = -e["delta"] * cost
                        matched = by_line.get((e["doc"], org, store, product))
                        if matched and sum(r["qty"] for r in matched) <= -e["delta"]:
                            for r in matched:
                                r["cost"] = r["qty"] * cost
                        value += e["delta"] * cost
                state[store] = (balance, value)
    original = defaultdict(set)
    for r in facts:
        if not r["refund"]:
            original[r["doc"], r["product"], r["unit"]].add(
                None if r["cost"] is None else r["cost"] / r["qty"]
            )
    for r in facts:
        if r["refund"] and r["cost"] is None:
            costs = original.get((r.get("original"), r["product"], r["unit"]))
            if costs and len(costs) == 1 and None not in costs:
                r["cost"] = next(iter(costs)) * r["qty"]


@lru_cache(maxsize=2048)
def _kind_of_external(code, kind, raw_kind, requested, status, raw_status):
    v0 = "".join(ch for ch in identifier(code) if ch.isalnum())
    v1 = "".join(ch for ch in identifier(kind) if ch.isalnum())
    v2 = "".join(ch for ch in identifier(raw_kind) if ch.isalnum())
    kinds = [k for value in (v0, v1, v2) for k, aliases in KINDS.items() if value in aliases]
    if not kinds or (v0.isdigit() and v0 not in {"3", "6", "7"}):
        return None
    statuses = {identifier(requested), identifier(status), identifier(raw_status)}
    if statuses & INACTIVE:
        return None
    if not statuses & ACTIVE or ("return" in kinds and len(set(kinds)) > 1):
        return "invalid"
    return kinds[0]


def kind_of(doc, *, ignore_code=False):
    if doc["account"] == "polivalko-native":
        if doc["status"] != "posted":
            return None
        entity = doc.get("entity_type") or doc.get("entity")
        raw_kind = str(doc.get("kind") or "").strip().lower()
        if entity == "receipt":
            if raw_kind in ("", "cash", "6", "receipt", "out", "sale", "salereceipt", "salebyreceipt"):
                return "receipt"
            return None
        if doc["kind"] == "out":
            return "sale"
        if (doc["kind"] in ("back", "return", "customerReturn")
                or entity == "customerReturn"):
            return "return"
        return None
    code = None if ignore_code else doc.get("code")
    kind = doc.get("kind")
    raw_kind = doc.get("raw_kind")
    requested = doc.get("requested")
    status = doc.get("status")
    raw_status = doc.get("raw_status")
    if (
        (code is None or type(code) in (str, int))
        and (kind is None or type(kind) in (str, int))
        and (raw_kind is None or type(raw_kind) in (str, int))
        and (requested is None or type(requested) in (str, int))
        and (status is None or type(status) in (str, int))
        and (raw_status is None or type(raw_status) in (str, int))
    ):
        return _kind_of_external(code, kind, raw_kind, requested, status, raw_status)
    values = [
        "".join(ch for ch in identifier(v) if ch.isalnum()) for v in (code, kind, raw_kind)
    ]
    kinds = [k for value in values for k, aliases in KINDS.items() if value in aliases]
    if not kinds or (values[0].isdigit() and values[0] not in {"3", "6", "7"}):
        return None
    statuses = {identifier(requested), identifier(status), identifier(raw_status)}
    if statuses & INACTIVE:
        return None
    if not statuses & ACTIVE or ("return" in kinds and len(set(kinds)) > 1):
        return "invalid"
    return kinds[0]


def sale_line(line, refund):
    if type(line) is not dict and not isinstance(line, dict):
        return None
    p = line.get("product")
    if type(p) is not dict and not isinstance(p, dict):
        return None
    code = identifier(p.get("code"))
    pid = identifier(p.get("id"))
    sku = identifier(p.get("sku"))
    if not (pid or code or sku):
        return None
    qty = number(line.get("quantity"))
    if not qty:
        return None
    amount = number(line.get("total"))
    if amount is None or (not refund and (qty < 0 or amount < 0)):
        return None
    return p, code, pid, sku, qty.copy_abs(), amount.copy_abs()


def reconcile(documents, website, catalog, refs, as_of, categories_rows=None):
    products = {r["id"]: r for r in catalog}
    external_sets = defaultdict(set)
    for r in catalog:
        ext = identifier(r.get("navkolo_id"))
        if ext:
            external_sets[ext].add(r["id"])
    # Deterministic ambiguity-safe mapping (mirrors dashboard.py and stock_turnover.py):
    # duplicate navkolo_id across multiple catalog products never silently picks an arbitrary row.
    external = {ext: next(iter(ids)) for ext, ids in external_sets.items() if len(ids) == 1}
    ref_index = {(r["account"], r["kind"], identifier(r["ref"])): r["id"] for r in refs}
    titles = {r["id"]: r["title"] for r in refs}
    titles[UNKNOWN] = "Не визначено"
    category_source = list(categories_rows or ())
    category_source.extend(
        {
            "id": r["category"],
            "name": r.get("category_name") or r["category"],
            "parent_id": r.get("category_parent_id"),
        }
        for r in catalog
        if r.get("category")
    )
    categories, _, category_paths = build_category_tree(category_source)
    category_parents = {}
    for row in category_source:
        cid = row.get("id")
        if cid:
            pid = row.get("parent_id")
            if cid not in category_parents or pid is not None:
                category_parents[cid] = pid
    categories[UNKNOWN] = "Без категорії"
    category_paths[UNKNOWN] = "Без категорії"
    prod_meta = {}
    for pid_key, meta in products.items():
        cat_id = meta.get("category") or UNKNOWN
        prod_meta[pid_key] = (
            meta.get("name") or "",
            meta.get("catalog_name") or "",
            meta.get("sku") or "",
            meta.get("navkolo_id") or "",
            meta.get("brand") or "",
            meta.get("variant_group") or "",
            meta.get("variant_label") or "",
            cat_id,
            meta.get("category_name") or categories.get(cat_id, ""),
            meta.get("unit") or "",
        )
    unknown_cat_name = categories.get(UNKNOWN, "")

    loc_cache = {}
    day_str_cache = {}
    prod_meta_get = prod_meta.get
    ext_get = external.get

    def location(account, kind, key):
        if key is None or type(key) is str:
            ckey = (account, kind, key)
            cached = loc_cache.get(ckey)
            if cached is not None:
                return cached
            value = identifier(key)
            if not value:
                res = UNKNOWN
            elif value in titles:
                res = value
            else:
                res = ref_index.get((account, kind, value), f"{account}/{kind}/{value}")
            loc_cache[ckey] = res
            return res
        value = identifier(key)
        if not value:
            return UNKNOWN
        if value in titles:
            return value
        return ref_index.get((account, kind, value), f"{account}/{kind}/{value}")

    diagnostics = Counter()
    audits, candidates, orders, aliases = [], {}, {}, {}
    for d in documents:
        day = d["day"]
        if not day or day > as_of:
            continue
        account = d["account"]
        if d["entity"] == "order":
            ref = identifier(d.get("external")) or identifier(d["ref"])
            keys = {ref, identifier(d["ref"]), identifier(d.get("client"))} - {""}
            for key in keys:
                orders[account, key] = keys
            continue
        kind = kind_of(d)
        if not kind:
            continue
        c1 = d.get("currency")
        c2 = d.get("raw_currency")
        if c1 in _VALID_UAH_RAW and (c2 is None or c2 in _VALID_UAH_OPT):
            curr_ok = True
        else:
            currencies = {identifier(c1), identifier(c2)} - {""}
            curr_ok = bool(currencies) and not (currencies - {"uah", "980"})
        if not curr_ok or kind == "invalid":
            diagnostics["unverifiedDocuments"] += 1
            continue
        raw_stores = d["store_ids"] or ()
        org = location(account, "organization", d["org"])
        default_store = raw_stores[0] if len(raw_stores) == 1 else None
        day_str = day_str_cache.get(day)
        if day_str is None:
            day_str = str(day)
            day_str_cache[day] = day_str
        doc_id = d["id"]
        doc_number = d.get("number") or d["ref"]
        partner = d.get("partner_title") or d.get("partner") or ""
        ttn = d.get("ttn") or ""
        is_return = kind == "return"
        is_native = account == "polivalko-native"
        is_dntrade = account == "valko-dntrade"
        rows = []
        invalid = 0
        raw_lines = d.get("products")
        if type(raw_lines) is list or isinstance(raw_lines, list):
            for line in raw_lines:
                parsed = sale_line(line, is_return)
                if parsed is None:
                    invalid += 1
                    continue
                p, code, pid, sku, qty, amount = parsed
                identity = pid or code or sku
                key = None
                if is_native:
                    if pid in products:
                        key = pid
                elif is_dntrade:
                    key = (ext_get("dntrade-code:" + code) if code else None) or (ext_get(pid) if pid else None)
                if key is None:
                    key = f"{account}/product/{identity}"
                    pm = None
                else:
                    pm = prod_meta_get(key)
                line_store = line.get("store")
                if line_store is None:
                    store = location(account, "store", default_store)
                elif type(line_store) is str:
                    store = location(account, "store", line_store or default_store)
                else:
                    store = location(account, "store", identifier(line_store) or default_store)
                    if isinstance(line_store, dict) and line_store.get("title"):
                        titles.setdefault(store, line_store["title"])
                unit = p.get("unit") or line.get("unit")
                if isinstance(unit, dict):
                    unit = unit.get("title") or unit.get("name") or unit.get("external_id") or unit.get("id")
                raw_cogs = line.get("cogs_total")
                cost = number(raw_cogs) if raw_cogs is not None else None
                if pm is not None:
                    m_name, m_cat_name_raw, m_sku, m_nav, m_brand, m_vg, m_vl, cat_id, cat_name, m_unit = pm
                    rows.append(
                        {
                            "day": day_str,
                            "doc": doc_id,
                            "number": doc_number,
                            "origin": "accounting",
                            "product": key,
                            "name": m_name or p.get("title") or identity,
                            "catalog_name": m_cat_name_raw,
                            "sku": m_sku or p.get("sku") or "",
                            "code": code,
                            "navkolo_id": m_nav,
                            "brand": m_brand,
                            "variant_group": m_vg,
                            "variant_label": m_vl,
                            "category": cat_id,
                            "category_name": cat_name,
                            "partner": partner,
                            "ttn": ttn,
                            "org": org,
                            "store": store,
                            "unit": unit_label(unit or m_unit),
                            "qty": qty,
                            "amount": amount,
                            "cost": cost.copy_abs() if cost is not None else None,
                            "refund": is_return,
                        }
                    )
                else:
                    rows.append(
                        {
                            "day": day_str,
                            "doc": doc_id,
                            "number": doc_number,
                            "origin": "accounting",
                            "product": key,
                            "name": p.get("title") or identity,
                            "catalog_name": "",
                            "sku": p.get("sku") or "",
                            "code": code,
                            "navkolo_id": "",
                            "brand": "",
                            "variant_group": "",
                            "variant_label": "",
                            "category": UNKNOWN,
                            "category_name": unknown_cat_name,
                            "partner": partner,
                            "ttn": ttn,
                            "org": org,
                            "store": store,
                            "unit": unit_label(unit or ""),
                            "qty": qty,
                            "amount": amount,
                            "cost": cost.copy_abs() if cost is not None else None,
                            "refund": is_return,
                        }
                    )
        if not rows:
            diagnostics["emptyDocuments"] += 1
            diagnostics["invalidLines"] += invalid
            continue
        ref = identifier(d.get("external")) or identifier(d["ref"])
        parent = identifier(d.get("parent_document")) or identifier(d.get("parent"))
        pos_order = identifier(d.get("pos_order"))
        if not pos_order and isinstance(d.get("pos"), dict):
            pos_order = identifier(d["pos"].get("orderId"))
        doc = {
            "ref": ref,
            "parent": parent,
            "client": identifier(d.get("client")),
            "pos_order": pos_order,
            "kind": kind,
            "day": day_str,
            "id": doc_id,
            "rows": rows,
            "total": number(d.get("total")),
            "invalid": invalid,
        }
        key = (account, ref, is_return)
        aliases[account, identifier(d["ref"])] = ref
        old = candidates.get(key)
        if old:
            diagnostics["duplicateDocuments"] += 1
        if not old or (kind == "receipt", invalid, doc_id) < (
            old["kind"] == "receipt",
            old["invalid"],
            old["id"],
        ):
            candidates[key] = doc

    for (account, _, _), d in candidates.items():
        d["parent"] = aliases.get((account, d["parent"]), d["parent"])
    invoices = {(acc, ref) for (acc, ref, _), d in candidates.items() if d["kind"] == "sale"}
    receipt_parents = {
        (account, ref): d["parent"]
        for (account, ref, _), d in candidates.items()
        if d["kind"] == "receipt" and (account, d["parent"]) in invoices
    }
    pos_orders = {
        d["pos_order"]
        for (account, _, _), d in candidates.items()
        if account == "polivalko-native" and d["kind"] == "sale" and d["pos_order"]
    }
    facts, original_costs, sale_links = [], defaultdict(list), {}
    counted = defaultdict(Decimal)
    for (account, ref, _), d in sorted(
        candidates.items(), key=lambda item: (item[1]["kind"] == "return", item[1]["day"], item[1]["id"])
    ):
        if d["kind"] == "receipt" and (account, ref) in receipt_parents:
            diagnostics["linkedReceipts"] += 1
            continue
        # Lines of a duplicate copy or of a receipt linked to its invoice belong to documents that are not counted.
        diagnostics["invalidLines"] += d["invalid"]
        parent = receipt_parents.get((account, d["parent"]), d["parent"])
        linked = {ref, parent, d["client"], d["pos_order"]} - {""}
        linked.update(orders.get((account, parent), set()))
        if d["kind"] == "return":
            linked.update(sale_links.get((account, parent), set()))
        else:
            sale_links[account, ref] = linked
        for r in d["rows"]:
            if r["refund"]:
                r["original"] = candidates.get((account, parent, False), {}).get("id")
            cost_key = (account, parent if r["refund"] else ref, r["product"], r["unit"])
            if r["refund"]:
                costs = original_costs.get(cost_key, [])
                if r["cost"] is None and costs and None not in costs and len(set(costs)) == 1:
                    r["cost"] = costs[0] * r["qty"]
            else:
                original_costs[cost_key].append(None if r["cost"] is None else r["cost"] / r["qty"])
            for link in linked:
                counted[link, r["product"], r["refund"]] += r["qty"]
            facts.append(r)
        line_total = sum(r["amount"] for r in d["rows"])
        audits.append(
            {
                "day": d["day"],
                "doc": d["id"],
                "number": d["rows"][0]["number"],
                "stores": sorted({r["store"] for r in d["rows"]}),
                "org": d["rows"][0]["org"],
                "recorded": d["total"],
                "lines": line_total,
                "invalid": d["invalid"],
                "difference": None if d["total"] is None else line_total - abs(d["total"]),
            }
        )

    for w in sorted(website, key=lambda row: (row["day"], row["id"], row["product"], row["total"])):
        qty = Decimal(w["quantity"])
        if qty <= 0:
            continue
        order_id = identifier(w["order_id"])
        if not w["refund"] and order_id in pos_orders:
            diagnostics["linkedWebLines"] += 1
            continue
        keys = [
            (key, w["product"], w["refund"])
            for key in {order_id, identifier(w["upstream"])}
            if key
        ]
        overlap = min(qty, max((counted[k] for k in keys), default=0))
        for key in keys:
            counted[key] = max(0, counted[key] - overlap)
        if overlap:
            diagnostics["linkedWebLines"] += 1
        if overlap == qty:
            continue
        meta = products.get(w["product"], {})
        cat_id = meta.get("category") or UNKNOWN
        facts.append(
            {
                "day": str(w["day"]),
                "doc": w["id"],
                "number": w["number"],
                "origin": "web",
                "product": w["product"],
                "name": meta.get("name") or w["name"],
                "catalog_name": meta.get("catalog_name") or "",
                "sku": w["sku"] or meta.get("sku") or "",
                "code": "",
                "navkolo_id": meta.get("navkolo_id") or "",
                "brand": meta.get("brand") or "",
                "variant_group": meta.get("variant_group") or "",
                "variant_label": meta.get("variant_label") or "",
                "category": cat_id,
                "category_name": meta.get("category_name") or categories.get(cat_id, ""),
                "partner": w.get("customer_name") or w.get("partner") or "",
                "ttn": w.get("ttn") or "",
                "org": w["org"] or UNKNOWN,
                "store": w["store"] or UNKNOWN,
                "unit": unit_label(meta.get("unit") or ""),
                "qty": qty - overlap,
                "original": w["order_id"] if w["refund"] else None,
                "amount": w["total"] * (qty - overlap) / qty,
                # A money-only refund reverses revenue without recovering inventory cost.
                "cost": Decimal(0) if w["refund"] and w.get("return_to_stock") is False else None,
                "refund": w["refund"],
            }
        )
    facts.sort(key=lambda r: (r["day"], r["doc"], r["product"]))
    return {
        "asOf": str(as_of),
        "facts": facts,
        "audits": audits,
        "diagnostics": dict(diagnostics),
        "categories": categories,
        "categoryParents": category_parents,
        "categoryPaths": category_paths,
        "locations": titles,
    }
