from collections import Counter, defaultdict
from datetime import date, datetime, timedelta, tzinfo
from decimal import Decimal, InvalidOperation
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


def unit_label(value):
    value = str(value or "").strip().lower().rstrip(".")
    return UNIT_LABELS.get(value, value)


def identifier(value):
    if isinstance(value, dict):
        value = value.get("external_id") or value.get("id")
    text = str(value or "").strip().lower()
    return "" if text in {"0", "00000000-0000-0000-0000-000000000000"} else text


def number(value):
    try:
        n = Decimal(str(value))
        return n if n.is_finite() and n.copy_abs() <= 10**15 else None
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
                        matched = by_line[e["doc"], org, store, product]
                        if sum(r["qty"] for r in matched) <= -e["delta"]:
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


def kind_of(doc):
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
    values = [
        "".join(ch for ch in identifier(doc.get(k)) if ch.isalnum()) for k in ("code", "kind", "raw_kind")
    ]
    kinds = [k for value in values for k, aliases in KINDS.items() if value in aliases]
    if not kinds or (values[0].isdigit() and values[0] not in {"3", "6", "7"}):
        return None
    statuses = {identifier(doc.get(k)) for k in ("requested", "status", "raw_status")}
    if statuses & INACTIVE:
        return None
    if not statuses & ACTIVE or ("return" in kinds and len(set(kinds)) > 1):
        return "invalid"
    return kinds[0]


def sale_line(line, refund):
    if not isinstance(line, dict) or not isinstance(line.get("product"), dict):
        return None
    p = line["product"]
    code, pid, sku = (identifier(p.get(k)) for k in ("code", "id", "sku"))
    qty, amount = number(line.get("quantity")), number(line.get("total"))
    if not (pid or code or sku) or not qty or amount is None or (not refund and min(qty, amount) < 0):
        return None
    return p, code, pid, sku, abs(qty), abs(amount)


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

    def location(account, kind, key):
        value = identifier(key)
        if not value:
            return UNKNOWN
        if value in titles:
            return value
        return ref_index.get((account, kind, value), f"{account}/{kind}/{value}")

    diagnostics = Counter()
    audits, candidates, orders, aliases = [], {}, {}, {}
    for d in documents:
        account = d["account"]
        ref = identifier(d.get("external")) or identifier(d["ref"])
        day = d["day"]
        if not day or day > as_of:
            continue
        if d["entity"] == "order":
            keys = {ref, identifier(d["ref"]), identifier(d.get("client"))} - {""}
            for key in keys:
                orders[account, key] = keys
            continue
        kind = kind_of(d)
        if not kind:
            continue
        currencies = {identifier(d.get(k)) for k in ("currency", "raw_currency")} - {""}
        if not currencies or currencies - {"uah", "980"} or kind == "invalid":
            diagnostics["unverifiedDocuments"] += 1
            continue
        raw_stores = d["store_ids"] or []
        org = location(account, "organization", d["org"])
        default_store = raw_stores[0] if len(raw_stores) == 1 else None
        rows = []
        invalid = 0
        raw_lines = d.get("products")
        for line in raw_lines if isinstance(raw_lines, list) else []:
            parsed = sale_line(line, kind == "return")
            if parsed is None:
                invalid += 1
                continue
            p, code, pid, sku, qty, amount = parsed
            identity = pid or code or sku
            key = None
            if account == "polivalko-native" and pid in products:
                key = pid
            elif account == "valko-dntrade":
                key = external.get("dntrade-code:" + code) or external.get(pid)
            key = key or f"{account}/product/{identity}"
            meta = products.get(key, {})
            store = location(account, "store", identifier(line.get("store")) or default_store)
            if isinstance(line.get("store"), dict) and line["store"].get("title"):
                titles.setdefault(store, line["store"]["title"])
            unit = p.get("unit") or line.get("unit")
            if isinstance(unit, dict):
                unit = unit.get("title") or unit.get("name") or unit.get("external_id") or unit.get("id")
            unit = unit_label(unit or meta.get("unit") or "")
            cost = number(line.get("cogs_total"))
            cat_id = meta.get("category") or UNKNOWN
            rows.append(
                {
                    "day": str(day),
                    "doc": d["id"],
                    "number": d.get("number") or d["ref"],
                    "origin": "accounting",
                    "product": key,
                    "name": meta.get("name") or p.get("title") or identity,
                    "catalog_name": meta.get("catalog_name") or "",
                    "sku": meta.get("sku") or p.get("sku") or "",
                    "code": code or "",
                    "navkolo_id": meta.get("navkolo_id") or "",
                    "brand": meta.get("brand") or "",
                    "variant_group": meta.get("variant_group") or "",
                    "variant_label": meta.get("variant_label") or "",
                    "category": cat_id,
                    "category_name": meta.get("category_name") or categories.get(cat_id, ""),
                    "partner": d.get("partner_title") or d.get("partner") or "",
                    "ttn": d.get("ttn") or "",
                    "org": org,
                    "store": store,
                    "unit": unit,
                    "qty": abs(qty),
                    "amount": abs(amount),
                    "cost": abs(cost) if cost is not None else None,
                    "refund": kind == "return",
                }
            )
        if not rows:
            diagnostics["emptyDocuments"] += 1
            diagnostics["invalidLines"] += invalid
            continue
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
            "day": str(day),
            "id": d["id"],
            "rows": rows,
            "total": number(d.get("total")),
            "invalid": invalid,
        }
        key = (account, ref, kind == "return")
        aliases[account, identifier(d["ref"])] = ref
        old = candidates.get(key)
        if old:
            diagnostics["duplicateDocuments"] += 1
        if not old or (kind == "receipt", invalid, d["id"]) < (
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
