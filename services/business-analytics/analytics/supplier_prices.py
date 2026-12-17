"""Last received purchase price and supplier for replenishment estimates."""
from collections import defaultdict
from decimal import Decimal, ROUND_HALF_UP

from .purchase_cost import ORG, STORE, UNIT, timestamp
from .register import identifier
from .search_utils import uk_sort_key
from .supplier_orders import unit_label


RECEIPT_PRICES = f"""
WITH positions AS (
    SELECT d.source_account AS account,d.id::text AS doc,d.number,d.day,d.details->>'date' AS stamp,
           {ORG} AS org,{STORE} AS store,{UNIT} AS unit,
           d.native_partner_id,d.partner_ref,d.partner_title,
           d.details#>>'{{partner,title}}' AS raw_partner_title,
           coalesce(d.native_partner_id::text,nullif(d.partner_ref,''),d.details#>>'{{partner,external_id}}') AS partner,
           lower(l#>>'{{product,id}}') AS ref,lower(l#>>'{{product,code}}') AS code,
           accounting.stock_number(l->>'quantity') AS qty,accounting.stock_number(l->>'total') AS amount,
           lower(d.currency) IN ('uah','980') AND coalesce(lower(d.details->>'currency_iso'),'uah') IN ('uah','980') AS uah,
           d.total AS invoice_total
    FROM accounting.documents d CROSS JOIN LATERAL jsonb_array_elements(
        CASE WHEN jsonb_typeof(d.details->'products')='array' THEN d.details->'products' ELSE '[]'::jsonb END) l
    WHERE d.day <= %s AND d.entity_type='invoice' AND d.kind='in'
      AND ((d.source_account='polivalko-native' AND d.status='posted')
        OR (d.source_account='valko-dntrade' AND lower(d.status) IN ('active','активна','активний','posted')
        AND coalesce(lower(d.details->>'status'),'active') IN ('active','активна','активний','posted')
        AND coalesce(lower(d.details->>'type'),'in') IN ('in','2')
        AND coalesce(d.details->>'load','1')='1'))
), checked AS (
    SELECT *,uah AND round(sum(amount) OVER doc_lines,2)=round(invoice_total,2)
            AND bool_and(qty IS NOT NULL AND qty>0 AND amount IS NOT NULL AND amount>=0) OVER doc_lines AS valid,
           max(day) OVER (PARTITION BY account,org,store,ref,code) AS latest
    FROM positions WINDOW doc_lines AS (PARTITION BY doc)
), latest_rows AS (
    SELECT account,doc,number,day,stamp,org,store,ref,code,partner,unit,
           native_partner_id,partner_ref,partner_title,raw_partner_title,
           sum(qty) AS qty,
           CASE WHEN bool_and(valid) THEN sum(amount) END AS amount
    FROM checked WHERE day=latest
    GROUP BY account,doc,number,day,stamp,org,store,ref,code,partner,unit,
             native_partner_id,partner_ref,partner_title,raw_partner_title
), partner_names AS (
    SELECT DISTINCT ON (c.source_account, lower(c.source_id))
           c.source_account, lower(c.source_id) AS ref,
           CASE WHEN m.id IS NOT NULL THEN
                CASE WHEN m.source_id IS NULL THEN 'polivalko-native:' || m.id::text
                     ELSE m.source_account || ':' || lower(m.source_id) END
           END AS merged_key,
           nullif(trim(coalesce(m.title, c.title)), '') AS title
    FROM accounting.partners c LEFT JOIN accounting.partners m ON m.id=c.merged_into
    WHERE c.source_id IS NOT NULL
    ORDER BY c.source_account, lower(c.source_id), c.id
)
SELECT r.account,r.doc,r.number,r.day,r.stamp,r.org,r.store,r.ref,r.code,r.partner,
       coalesce(pn.merged_key,
                CASE WHEN nm.id IS NOT NULL THEN
                    CASE WHEN nm.source_id IS NULL THEN 'polivalko-native:' || nm.id::text
                         ELSE nm.source_account || ':' || lower(nm.source_id) END
                END) AS merged_key,
       coalesce(nullif(trim(coalesce(nm.title, np.title)), ''),
                pn.title,
                nullif(trim(r.partner_title),''),nullif(trim(r.raw_partner_title),'')) AS supplier,
       r.unit,r.qty,r.amount
FROM latest_rows r
LEFT JOIN accounting.partners np ON np.id=r.native_partner_id
LEFT JOIN accounting.partners nm ON nm.id = np.merged_into
LEFT JOIN partner_names pn ON r.native_partner_id IS NULL AND pn.source_account=r.account
                          AND pn.ref=lower(r.partner_ref)
"""

RECEIPT_PRICES_PROJECTED = """
WITH ranked AS (
    SELECT pl.source_account AS account, pl.document_id::text AS doc, pl.doc_number AS number,
           pl.day, pl.doc_stamp AS stamp, pl.org_key AS org, pl.store_key AS store,
           pl.unit_key AS unit, pl.native_partner_id, pl.partner_ref, pl.partner_title,
           pl.raw_partner_title, pl.partner_key AS partner,
           pl.product_ref AS ref, pl.external_code AS code,
           pl.qty, pl.amount, pl.receipt_ok AS valid,
           first_value(pl.day) OVER (
               PARTITION BY pl.source_account, pl.org_key, pl.store_key, pl.product_ref, pl.external_code
               ORDER BY pl.day DESC
           ) AS latest
    FROM accounting.purchase_lines pl
    WHERE pl.cost_eligible
      AND pl.entity_type = 'invoice'
      AND pl.kind = 'in'
      AND pl.day <= %s
      AND (pl.source_account = 'polivalko-native'
        OR (pl.source_account = 'valko-dntrade' AND pl.loaded = '1'))
), latest_rows AS (
    SELECT account, doc, number, day, stamp, org, store, ref, code, partner, unit,
           native_partner_id, partner_ref, partner_title, raw_partner_title,
           sum(qty) AS qty,
           CASE WHEN bool_and(valid) THEN sum(amount) END AS amount
    FROM ranked WHERE day = latest
    GROUP BY account, doc, number, day, stamp, org, store, ref, code, partner, unit,
             native_partner_id, partner_ref, partner_title, raw_partner_title
), needed_partners AS (
    SELECT DISTINCT account AS source_account, lower(partner_ref) AS ref
    FROM latest_rows
    WHERE native_partner_id IS NULL AND nullif(partner_ref, '') IS NOT NULL
), partner_names AS (
    SELECT DISTINCT ON (c.source_account, lower(c.source_id))
           c.source_account, lower(c.source_id) AS ref,
           CASE WHEN m.id IS NOT NULL THEN
                CASE WHEN m.source_id IS NULL THEN 'polivalko-native:' || m.id::text
                     ELSE m.source_account || ':' || lower(m.source_id) END
           END AS merged_key,
           nullif(trim(coalesce(m.title, c.title)), '') AS title
    FROM needed_partners np
    JOIN accounting.partners c
      ON c.source_account = np.source_account AND lower(c.source_id) = np.ref
    LEFT JOIN accounting.partners m ON m.id = c.merged_into
    ORDER BY c.source_account, lower(c.source_id), c.id
)
SELECT r.account, r.doc, r.number, r.day, r.stamp, r.org, r.store, r.ref, r.code, r.partner,
       coalesce(pn.merged_key,
                CASE WHEN nm.id IS NOT NULL THEN
                    CASE WHEN nm.source_id IS NULL THEN 'polivalko-native:' || nm.id::text
                         ELSE nm.source_account || ':' || lower(nm.source_id) END
                END) AS merged_key,
       coalesce(nullif(trim(coalesce(nm.title, np.title)), ''),
                pn.title,
                nullif(trim(r.partner_title), ''), nullif(trim(r.raw_partner_title), '')) AS supplier,
       r.unit, r.qty, r.amount
FROM latest_rows r
LEFT JOIN accounting.partners np ON np.id = r.native_partner_id
LEFT JOIN accounting.partners nm ON nm.id = np.merged_into
LEFT JOIN partner_names pn ON r.native_partner_id IS NULL AND pn.source_account = r.account
                          AND pn.ref = lower(r.partner_ref)
"""


def supplier_key(row):
    partner = identifier(row.get("partner"))
    return row.get("merged_key") or (row["account"] + ":" + partner if partner else None)


def supplier_labels(names):
    # Never combine namesakes without a confirmed partner merge.
    by_title = defaultdict(list)
    for key, title in names.items():
        by_title[title.casefold()].append(key)
    labels = dict(names)
    for keys in by_title.values():
        if len(keys) > 1:
            for number, key in enumerate(sorted(keys), 1):
                labels[key] = f"{names[key]} · №{number}"
    return labels


def receipt_supplier(entries):
    if not entries:
        return None, None
    latest = latest_receipts(entries)
    keys = {supplier_key(row) for row, _ in latest}
    if len(keys) != 1 or not all(matched for _, matched in latest):
        return None, None
    name = next((r["supplier"] for r, _ in latest if r.get("supplier")), None)
    key = keys.pop()
    return (key, name) if key and name else (None, None)


def index_receipts(receipts, catalog, external_ids, *, respect_binding=True):
    indexed = defaultdict(list)
    for r in receipts:
        if r["account"] == "polivalko-native":
            ids = {r["ref"]} if r["ref"] in catalog else set()
        else:
            code = identifier(r["code"])
            code_ids = external_ids.get("dntrade-code:" + code, set()) if code else set()
            ids = external_ids.get(identifier(r["ref"]), set()) | code_ids
        for product_id in ids:
            product = catalog[product_id]
            if respect_binding and product.get("bound"):
                native = r["account"] == "polivalko-native"
                org = product.get("native_org" if native else "org")
                store = product.get("native_store" if native else "store")
                if ((product["native_org"] and (not org or r["org"] != org))
                        or (product["native_store"] and (not store or r["store"] != store))):
                    continue
            indexed[product_id].append((r, len(ids) == 1))
    return indexed


def latest_receipts(entries):
    day = max(r["day"] for r, _ in entries)
    latest = [(r, matched) for r, matched in entries if r["day"] == day]
    if len({r["doc"] for r, _ in latest}) > 1:
        moments = [timestamp(r["stamp"], day) for r, _ in latest]
        if all(moments):
            last = max(moments)
            latest = [entry for entry, moment in zip(latest, moments) if moment == last]
    return latest


def latest_purchase(entries, unit, buy_quantity):
    if not entries:
        return None
    latest = latest_receipts(entries)
    day = latest[0][0]["day"]
    purchase = dict(day=str(day), documentId=None, number=None, supplierId=None, supplier=None,
                    unit=None, unitPrice=None, amount=None, issue=None)
    if len({r["doc"] for r, _ in latest}) != 1 or not all(matched for _, matched in latest):
        return dict(purchase, issue="ambiguous")
    lines = [r for r, _ in latest]
    doc = lines[0]
    purchase.update(documentId=doc["doc"], number=doc["number"], supplier=doc["supplier"],
                    supplierId=supplier_key(doc))
    units = {unit_label(r["unit"]) if r["unit"] != "catalog-base" else unit for r in lines}
    if len(units) != 1 or not all(units):
        return dict(purchase, issue="unit")
    purchase["unit"] = units.pop()
    if any(r["amount"] is None or not r["qty"] or r["qty"] <= 0 for r in lines):
        return dict(purchase, issue="price")
    quantity = sum(r["qty"] for r in lines)
    amount = sum(r["amount"] for r in lines)
    if amount <= 0:
        return dict(purchase, issue="price")
    purchase["unitPrice"] = amount / quantity
    if purchase["unit"] != unit:
        return dict(purchase, issue="unit")
    if buy_quantity is not None:
        purchase["amount"] = (buy_quantity * amount / quantity).quantize(Decimal("0.01"), rounding=ROUND_HALF_UP)
    return purchase


def supplier_budget(rows, through):
    groups = {}
    # A price is old when its receipt is more than a year before the plan. The calendar year is no
    # measure: on 2 January a receipt of 30 December is three days old. Leap day maps to Feb 28.
    try:
        year_ago = through.replace(year=through.year - 1).isoformat()
    except ValueError:
        year_ago = through.replace(year=through.year - 1, day=28).isoformat()
    historical_count, historical_amount = 0, Decimal(0)
    for row in rows:
        if row["buyQuantity"] is None:
            continue
        purchase = row["lastPurchase"] or {}
        key = purchase.get("supplierId") if purchase.get("supplier") else None
        group = groups.setdefault(key, dict(id=key, name=purchase.get("supplier") if key else None,
                                             subtotal=Decimal(0), unpriced=0, items=[]))
        amount = purchase.get("amount")
        if amount is None:
            group["unpriced"] += 1
        else:
            group["subtotal"] += amount
            if purchase["day"] < year_ago:
                historical_count += 1
                historical_amount += amount
        group["items"].append(dict(id=row["id"], sku=row["sku"], name=row["name"], quantity=row["buyQuantity"],
                                   unit=row["unit"], unitPrice=purchase.get("unitPrice") if amount is not None else None,
                                   amount=amount, season=row.get("season"), priceDay=purchase.get("day") if amount is not None else None,
                                   receiptId=purchase.get("documentId") if amount is not None else None))
    for group in groups.values():
        group["items"].sort(
            key=lambda i: (
                i["amount"] is None,
                -(i["amount"] or Decimal(0)),
                uk_sort_key(i.get("name")),
                uk_sort_key(i.get("sku")),
                i["id"],
            )
        )
    suppliers = sorted(
        groups.values(),
        key=lambda g: (not g["id"], -g["subtotal"], uk_sort_key(g.get("name")), g["id"] or ""),
    )
    return dict(subtotal=sum((g["subtotal"] for g in suppliers), Decimal(0)),
                historicalCount=historical_count, historicalAmount=historical_amount,
                unpriced=sum(g["unpriced"] for g in suppliers), suppliers=suppliers)
