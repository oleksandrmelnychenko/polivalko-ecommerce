"""Price only the lines selected by the sales register, without modifying its cached facts."""
from collections import defaultdict
import json

from .invoices import PARENT_REF
from .purchase_cost import LINES, ORG, enrich_costs
from .register import identifier, kind_of, sale_line, unit_label

DOCUMENTS = f"""
SELECT d.id::text AS id, d.day,d.entity_type,d.source_account AS account,d.kind,d.status,
       {ORG} AS org,d.details->>'date' AS stamp,{PARENT_REF} AS parent,d.parent_kind,
       d.details->>'type' AS raw_kind,d.details->>'status' AS raw_status,{LINES} AS lines
FROM accounting.documents d
JOIN jsonb_array_elements_text(%s::jsonb) ids(ref) ON d.id=ids.ref::uuid
WHERE d.status IN ('active','posted')
"""


def estimated_facts(conn, facts, periods):
    # A refund can refer to a sale outside both periods. The dashboard's cost book
    # fetches its parent and prices the original quantity at the time of that sale.
    dates = [(str(start), str(end)) for start, end in periods]
    selected = [f for f in facts if any(start <= f["day"] <= end for start, end in dates)]
    missing = {f["doc"] for f in selected if f["cost"] is None and f["origin"] == "accounting"}
    if not missing:
        return selected
    refs = {(r["account"], r["kind"], identifier(r["ref"])): r["id"] for r in conn.execute(
        """SELECT id::text,source_account AS account,kind,source_id AS ref FROM accounting.references
           WHERE kind IN ('store','organization')""")}
    docs = conn.execute(DOCUMENTS, (json.dumps(sorted(missing)),)).fetchall()
    enrich_costs(conn, docs, min(p[0] for p in periods))
    return match_costs(selected, docs, refs)


def match_costs(facts, docs, refs):
    # Do not rely on SQL or register line order. A repeated identical line is
    # usable only when all its possible matches carry the same cost.
    prices = defaultdict(set)
    for doc in docs:
        account = doc["account"]
        refund = kind_of(doc) == "return"
        org = identifier(doc["org"])
        if account == "valko-dntrade" and org:
            org = refs.get((account, "organization", org), f"{account}/organization/{org}")
        for line in doc["lines"] or ():
            parsed = sale_line(line, refund)
            if not parsed:
                continue
            _, code, pid, _, qty, amount = parsed
            product = pid if account == "polivalko-native" else code
            store = identifier(line.get("store"))
            if account == "valko-dntrade" and store:
                store = refs.get((account, "store", store), f"{account}/store/{store}")
            if not product or not store or not org:
                continue
            unit = unit_label(line.get("unit")) if account != "polivalko-native" else ""
            key = (doc["id"], str(doc["day"]), org, store, product, unit, refund, qty, amount)
            prices[key].add(line.get("derived_cost"))
    result = []
    for f in facts:
        if f["origin"] == "accounting" and f["cost"] is None:
            for product, unit in ((identifier(f["code"]), unit_label(f["unit"])), (f["product"], "")):
                key = (f["doc"], f["day"], f["org"], f["store"], product, unit, f["refund"], f["qty"], f["amount"])
                candidates = prices.get(key)
                if candidates and len(candidates) == 1 and None not in candidates:
                    f = dict(f, estimate=next(iter(candidates)))
                    break
        result.append(f)
    return result
