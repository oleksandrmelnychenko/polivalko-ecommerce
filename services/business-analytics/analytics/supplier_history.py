"""Historical stock for the supplier export before the native opening ledger."""
from collections import defaultdict
from decimal import Decimal

from .register import identifier, number, unit_label
from .source import _loads_decimal

# Imported stocktakes count physical goods per warehouse, across stock owners.
# Aggregate the narrow fields per product in Postgres, leaving the superseded
# (pre-stocktake) movements and the two period boundaries easy to test together.
ARCHIVE = """
WITH docs AS MATERIALIZED (
    SELECT d.day,d.kind,d.organization_id,d.details->>'date' AS stamp,d.details->>'store_recipient' AS dest,
           d.details->'products' AS products
    FROM accounting.documents d
    WHERE d.source_account='valko-dntrade' AND d.day<=%s AND d.status='active'
      AND ((d.entity_type='invoice' AND d.details->>'load'='1' AND d.kind NOT IN ('start','order'))
           OR d.entity_type IN ('receipt','customerReturn'))
)
SELECT lower(trim(l#>>'{product,code}')) AS code,
       json_agg(json_build_array(day, stamp, kind, l#>>'{store,external_id}',
           dest, l#>'{product,unit}', l->>'quantity',
           l->>'fact_quantity', l->>'res_quantity', organization_id))::text AS events
FROM docs CROSS JOIN LATERAL jsonb_array_elements(
    CASE WHEN jsonb_typeof(products)='array' THEN products ELSE '[]'::jsonb END) l
WHERE nullif(trim(l#>>'{product,code}'),'') IS NOT NULL
GROUP BY 1
"""
OPENINGS = """
SELECT o.product_id::text AS id,lower(r.source_id) AS store,o.day,sum(o.quantity) AS qty
FROM accounting.stock_openings o JOIN accounting.references r ON r.id=o.store_id
WHERE r.kind='store' AND r.source_account='valko-dntrade' AND o.day<=%s
GROUP BY 1,2,3
"""
SIGNS = {"in": 1, "comming": 1, "back": 1, "out": -1, "cash": -1, "move": -1,
         "writeoff": -1, "back_from_provider": -1}
LEDGER = "Облік"
MATCH = "Звірено"
REBUILT = "За документами"
DISPUTED = "Розбіжність"
MISSING = "Бракує даних"


def movement_history(events):
    stores = defaultdict(list)
    for day, stamp, kind, source, target, unit, raw, actual, adjustment, owner in events:
        src, dest = identifier(source), identifier(target)
        if isinstance(unit, dict):
            unit = unit.get("title") or unit.get("name") or identifier(unit)
        unit = unit_label(unit)
        stamp = stamp if isinstance(stamp, str) and stamp.startswith(day + "T") else ""
        qty = number(raw)
        valid = bool(src and unit and stamp and qty is not None)
        if kind == "inventarization":
            count = number(actual)
            valid = valid and count is not None and count >= 0 and count - qty == number(adjustment)
            stores[src].append((day, stamp, unit, "count", count if valid else None, qty, owner))
        else:
            valid = valid and kind in SIGNS and qty > 0
            if kind == "move":
                valid = valid and bool(dest and dest != src)
                stores[dest].append((day, stamp, unit, "change", qty if valid else None, None, owner))
            stores[src].append((day, stamp, unit, "change", qty * SIGNS[kind] if valid else None, None, owner))
    for events in stores.values():
        events.sort(key=lambda e: e[:2])
    return stores


def balance(events, cutoff, opening):
    # Future documents can verify an earlier balance but never supply its quantity.
    anchor = next((i for i in range(len(events) - 1, -1, -1)
                   if events[i][0] <= cutoff and events[i][3] == "count"), None)
    if anchor is None:
        return None, MISSING, ""
    day, stamp, unit, _, qty, _, owner = events[anchor]
    if qty is None or any(e[0] == day and (not e[1] or e[1] == stamp) for e in events[:anchor]):
        return None, MISSING, unit
    closing = qty
    same_owner = bool(owner)
    for i in range(anchor + 1, len(events)):
        event_day, when, label, kind, change, before, org = events[i]
        same_owner = same_owner and owner == org
        if opening and event_day >= opening[0]:
            # The imported opening has a date but no intra-day sequence.
            if event_day == opening[0]:
                return closing, REBUILT, unit
            break
        if change is None or label != unit or (when == stamp and event_day == day):
            return None, MISSING, unit
        if kind == "count":
            if events[i - 1][:2] == events[i][:2] or (i+1 < len(events) and events[i+1][:2] == events[i][:2]):
                return None, MISSING, unit
            # A different owner's book balance cannot verify the whole warehouse.
            # In that case require agreement with the physical count itself.
            if (before if same_owner else change) != qty:
                return None, DISPUTED, unit
            return closing, MATCH, unit
        qty += change
        if event_day <= cutoff:
            closing = qty
    if opening:
        if qty != opening[1]:
            return None, DISPUTED, unit
        return closing, MATCH, unit
    return closing, REBUILT, unit


def reconstruct(stores, cutoff, openings, unit):
    active = [(key, events) for key, events in stores.items() if events[0][0] <= cutoff]
    if not active:
        return None, MISSING
    total, status = Decimal(0), MATCH
    for key, events in active:
        qty, check, label = balance(events, cutoff, openings.get(key))
        if qty is None:
            return None, check
        if not label or label != unit:
            return None, "Різні одиниці"
        if qty < 0:
            return None, DISPUTED
        if check != MATCH:
            status = REBUILT
        total += qty
    return total, status


def historical_closings(conn, catalog, closings, periods, as_of):
    cutoffs = [(str(periods[0][1]), "current_qty"), (str(periods[1][1]), "prior_qty")]
    rows = {r["id"]: r for r in closings}
    for row in rows.values():
        if not row["verified"]:
            for _, field in cutoffs:
                row[field] = None
                row[field + "_status"] = DISPUTED
    codes = defaultdict(list)
    for pid, item in catalog.items():
        ref = identifier(item.get("navkolo_id"))
        if ref.startswith("dntrade-code:"):
            codes[ref[13:]].append(pid)
    needed = {}
    for code, ids in codes.items():
        if len(ids) != 1:
            continue
        pid = ids[0]
        row = rows.get(pid)
        # Never override a discrepancy or double-count the native ledger.
        if not row or (row["verified"] and any(not row.get("first_day") or str(row["first_day"]) > day
                                               for day, _ in cutoffs)):
            needed[code] = pid
    if not needed:
        return closings
    openings = defaultdict(dict)
    for r in conn.execute(OPENINGS, (as_of,)):
        first = openings[r["id"]].get(r["store"])
        if not first or str(r["day"]) < first[0]:
            openings[r["id"]][r["store"]] = (str(r["day"]), r["qty"])
    for doc in conn.execute(ARCHIVE, (as_of,)):
        pid = needed.get(doc["code"])
        if not pid:
            continue
        row = rows.setdefault(pid, dict(id=pid, current_qty=None, prior_qty=None))
        stores = movement_history(_loads_decimal(doc["events"]))
        unit = unit_label(catalog[pid].get("unit"))
        for cutoff, field in cutoffs:
            if row[field] is None and (not row.get("first_day") or cutoff < str(row["first_day"])):
                row[field], row[field + "_status"] = reconstruct(stores, cutoff, openings[pid], unit)
    return list(rows.values())
