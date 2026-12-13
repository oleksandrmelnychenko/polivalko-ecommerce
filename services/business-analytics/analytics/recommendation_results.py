"""Offer cohorts and revenue from their posted, explicitly linked outgoing invoices."""
import json
from collections import defaultdict
from datetime import timedelta
from decimal import Decimal, ROUND_HALF_UP

from .purchase_cost import LINES, ORG, PurchaseBook, checked_purchases, reconcile_original
from .register import identifier, number
from .search_utils import uk_sort_key
from .source import has_purchase_lines, production
from .supplier_orders import unit_label


PERIODS = (7, 30, 90)
# The date on the invoice is the day the draft was created at acceptance, and it can be edited.
# The sale happened when the invoice was posted: posting sets the offer to fulfilled and stamps
# changed_at in the same transaction, and a fulfilled offer does not change again.
JOURNAL = f"""
SELECT (o.offered_at AT TIME ZONE 'Europe/Kyiv')::date AS offered_day,o.status AS decision,
       o.partner_id::text AS client,partner.title AS client_name,
       coalesce(nullif(p.display_name,''),p.name) AS product_name,p.sku,
       o.product_id::text AS product,o.unit,lower(p.navkolo_id) AS external,
       d.id::text AS invoice_id,d.number,d.day,
       CASE WHEN d.id IS NOT NULL THEN (o.changed_at AT TIME ZONE 'Europe/Kyiv')::date END AS sold_day,
       d.total,d.native_org_id::text AS org,d.native_store_id::text AS store,
       lower(org.source_id) AS external_org,lower(store.source_id) AS external_store,
       CASE WHEN o.changed_at >= (%s::date::timestamp AT TIME ZONE 'Europe/Kyiv') THEN {LINES} END AS lines
FROM accounting.recommendation_offers o
LEFT JOIN accounting.documents d ON d.id=o.invoice_id AND o.status='fulfilled'
  AND d.native_partner_id=o.partner_id AND d.source_account='polivalko-native'
  AND d.entity_type='invoice' AND d.kind='out' AND d.status='posted' AND d.currency='UAH'
LEFT JOIN catalog.products p ON p.id=o.product_id
LEFT JOIN accounting.partners partner ON partner.id=o.partner_id
LEFT JOIN accounting.references org ON org.id=d.native_org_id AND org.source_account='valko-dntrade' AND org.kind='organization'
LEFT JOIN accounting.references store ON store.id=d.native_store_id AND store.source_account='valko-dntrade' AND store.kind='store'
WHERE (o.offered_at >= (%s::date::timestamp AT TIME ZONE 'Europe/Kyiv')
       AND o.offered_at < (%s::date::timestamp AT TIME ZONE 'Europe/Kyiv'))
   OR (o.status='fulfilled' AND o.changed_at >= (%s::date::timestamp AT TIME ZONE 'Europe/Kyiv')
       AND o.changed_at < (%s::date::timestamp AT TIME ZONE 'Europe/Kyiv'))
ORDER BY sold_day DESC NULLS LAST,d.number,d.id
"""

# Normalize both accounting sources to the invoice's actual owner, warehouse and catalog product.
# Retain the last prior buying day for each raw unit before combining equivalent units and sources.
OWNERS = f"""AND ((d.source_account='polivalko-native' AND d.native_org_id IN (SELECT org::uuid FROM needed))
    OR (d.source_account='valko-dntrade' AND {ORG} IN (SELECT external_org FROM needed)
        AND coalesce(d.details->>'load','1')='1'))"""
RECEIPTS = """
WITH needed AS (SELECT * FROM jsonb_to_recordset(%s::jsonb) AS n(
    org text,store text,product text,external text,external_org text,external_store text,first_day date,last_day date)),
""" + checked_purchases(OWNERS) + """, matched AS (
    SELECT n.org,n.store,n.product,c.a,c.u,c.day,c.id,c.number,c.stamp,c.qty,c.amount,
       c.ok AND (c.a='polivalko-native' OR NOT EXISTS (
         SELECT 1 FROM catalog.products other WHERE other.id::text<>n.product
           AND (c.p='id:'||lower(other.navkolo_id) OR lower(other.navkolo_id)='dntrade-code:'||c.external_code)
       )) AS valid,n.first_day
    FROM checked c JOIN needed n ON c.day<=n.last_day AND (
      (c.a='polivalko-native' AND c.o=n.org AND c.s=n.store AND c.p='id:'||n.product)
      OR (c.a='valko-dntrade' AND c.o=n.external_org AND c.s=n.external_store
          AND (c.p='id:'||n.external OR 'dntrade-code:'||c.external_code=n.external)))
), recent AS (
    SELECT *,max(day) FILTER (WHERE day<first_day) OVER (PARTITION BY org,store,product,a,u) AS prior
    FROM matched
)
SELECT org,store,product,a,u,day,id::text AS id,number,stamp,sum(qty) AS qty,
       CASE WHEN bool_and(coalesce(valid,false)) THEN sum(amount) END AS amount
FROM recent WHERE day>=first_day OR day=prior GROUP BY org,store,product,a,u,day,id,number,stamp
"""

RECEIPTS_PROJECTED = """
WITH needed AS (SELECT * FROM jsonb_to_recordset(%s::jsonb) AS n(
    org text,store text,product text,external text,external_org text,external_store text,first_day date,last_day date)),
matched_raw AS (
    SELECT n.org,n.store,n.product,n.first_day,
           c.source_account AS a,c.unit_key AS u,c.product_key AS p,c.external_code,
           c.day,c.document_id AS id,c.doc_number AS number,c.doc_stamp AS stamp,c.qty,c.amount,c.cost_ok AS ok
    FROM needed n
    JOIN accounting.purchase_lines c
      ON c.cost_eligible AND c.uah
     AND c.source_account='polivalko-native' AND c.org_key=n.org AND c.store_key=n.store
     AND c.product_key='id:'||n.product AND c.day<=n.last_day
    UNION ALL
    SELECT n.org,n.store,n.product,n.first_day,
           c.source_account AS a,c.unit_key AS u,c.product_key AS p,c.external_code,
           c.day,c.document_id AS id,c.doc_number AS number,c.doc_stamp AS stamp,c.qty,c.amount,c.cost_ok AS ok
    FROM needed n
    JOIN accounting.purchase_lines c
      ON n.external IS NOT NULL AND c.cost_eligible AND c.uah
     AND c.source_account='valko-dntrade' AND c.loaded='1'
     AND c.org_key=n.external_org AND c.store_key=n.external_store
     AND c.product_key='id:'||n.external AND c.day<=n.last_day
    UNION ALL
    SELECT n.org,n.store,n.product,n.first_day,
           c.source_account AS a,c.unit_key AS u,c.product_key AS p,c.external_code,
           c.day,c.document_id AS id,c.doc_number AS number,c.doc_stamp AS stamp,c.qty,c.amount,c.cost_ok AS ok
    FROM needed n
    JOIN accounting.purchase_lines c
      ON left(n.external, 13)='dntrade-code:' AND length(n.external)>13
     AND c.cost_eligible AND c.uah
     AND c.source_account='valko-dntrade' AND c.loaded='1'
     AND c.org_key=n.external_org AND c.store_key=n.external_store
     AND nullif(c.external_code,'') IS NOT NULL
     AND c.external_code=substring(n.external from 14)
     AND c.product_key IS DISTINCT FROM 'id:'||n.external
     AND c.day<=n.last_day
), matched AS (
    SELECT m.org,m.store,m.product,m.a,m.u,m.day,m.id,m.number,m.stamp,m.qty,m.amount,
       m.ok AND (
         m.a='polivalko-native'
         OR (
           (eo_id.cnt IS NULL OR (eo_id.cnt=1 AND eo_id.sole_id=m.product))
           AND (eo_code.cnt IS NULL OR (eo_code.cnt=1 AND eo_code.sole_id=m.product))
         )
       ) AS valid,m.first_day
    FROM matched_raw m
    LEFT JOIN LATERAL (
      SELECT count(*) AS cnt, min(lower(id::text)) AS sole_id
      FROM catalog.products WHERE lower(navkolo_id)=substring(m.p from 4)
      HAVING count(*)>0
    ) eo_id ON m.a<>'polivalko-native' AND left(m.p, 3)='id:'
    LEFT JOIN LATERAL (
      SELECT count(*) AS cnt, min(lower(id::text)) AS sole_id
      FROM catalog.products WHERE lower(navkolo_id)='dntrade-code:'||m.external_code
      HAVING count(*)>0
    ) eo_code ON m.a<>'polivalko-native' AND nullif(m.external_code,'') IS NOT NULL
), recent AS (
    SELECT *,max(day) FILTER (WHERE day<first_day) OVER (PARTITION BY org,store,product,a,u) AS prior
    FROM matched
)
SELECT org,store,product,a,u,day,id::text AS id,number,stamp,sum(qty) AS qty,
       CASE WHEN bool_and(coalesce(valid,false)) THEN sum(amount) END AS amount
FROM recent WHERE day>=first_day OR day=prior GROUP BY org,store,product,a,u,day,id,number,stamp
"""


def stock(doc):
    return doc["org"], doc["store"], doc["product"]


def receipt_book(conn, sales):
    needs = {}
    for doc in sales:
        if not any(isinstance(line, dict) and line.get("cogs_total") is None for line in doc["lines"] or ()):
            continue
        key = stock(doc)
        if key not in needs:
            needs[key] = {k: doc[k] for k in ("product","org","store","external","external_org","external_store")}
            needs[key].update(first_day=doc["day"], last_day=doc["day"])
        needs[key]["first_day"] = min(needs[key]["first_day"], doc["day"])
        needs[key]["last_day"] = max(needs[key]["last_day"], doc["day"])
    receipts_sql = RECEIPTS_PROJECTED if has_purchase_lines(conn) else RECEIPTS
    rows = conn.execute(receipts_sql, (json.dumps(list(needs.values()), default=str),)) if needs else ()
    # Native quantities are already in the catalog base unit. Use the agreed unit for that product.
    indexed = []
    units = {}
    for doc in sales:
        units.setdefault(stock(doc), set()).add(unit_label(doc["unit"]))
    for row in rows:
        native = row["a"] == "polivalko-native"
        labels = units[stock(row)] if native else {unit_label(row["u"])}
        # "од" stands for a catalog product without a unit, so it names the same base unit as a real label.
        # Two real labels mean the unit itself changed, and the receipt cannot price either of them.
        ambiguous = native and len(labels - {"од"}) > 1
        for unit in labels:
            indexed.append(dict(row, a="journal", o=row["org"], s=row["store"], p="id:"+row["product"], u=unit,
                                amount=None if ambiguous else row["amount"]))
    return PurchaseBook(indexed)


def invoice_profit(doc, book):
    if not reconcile_original(doc) or len(doc["lines"]) != 1:
        return None, False
    line, = doc["lines"]
    if identifier(line["product"].get("id")) != doc["product"]:
        return None, False
    estimated = line.get("cogs_total") is None
    if estimated:
        priced_line = dict(line, store=doc["store"], unit=unit_label(doc["unit"]))
        cost, _ = book.cost(dict(day=doc["day"], account="journal", org=doc["org"]), priced_line, number(line["quantity"]))
    else:
        cost = number(line["cogs_total"])
    if cost is None or cost < 0:
        return None, False
    return (doc["total"]-cost).quantize(Decimal(".01"), rounding=ROUND_HALF_UP), estimated


def results_for(cohort, invoices, since, through=None):
    """Offers made since `since` beside invoices posted since then; some of those come from earlier offers."""
    sold = sum(
        bool(r["invoice_id"]) and (through is None or (r.get("sold_day") is not None and r["sold_day"] <= through))
        for r in cohort
    )
    priced = [invoice for invoice in invoices if invoice["profit"] is not None]
    covered_profit = sum((i["profit"] for i in priced), Decimal(0))
    return dict(offered=len(cohort), accepted=sum(r["decision"] in ("reserved","released","fulfilled") for r in cohort),
                sold=sold, conversionRate=Decimal(sold) / len(cohort) if cohort else None,
                invoices=len(invoices), earlierInvoices=sum(i["offeredDay"] < str(since) for i in invoices),
                turnover=sum((i["turnover"] for i in invoices), Decimal(0)),
                profit=covered_profit if len(priced)==len(invoices) else None,
                coveredProfit=covered_profit, priced=len(priced), estimated=sum(i["estimated"] for i in priced))


def breakdown(cohort, invoices, dimension, labels, since, through=None):
    offers_by_id = defaultdict(list)
    invoices_by_id = defaultdict(list)
    for offer in cohort:
        offers_by_id[offer[dimension]].append(offer)
    for invoice in invoices:
        invoices_by_id[invoice[dimension]].append(invoice)
    rows = [dict(id=key, **labels[key], **results_for(offers_by_id[key], invoices_by_id[key], since, through))
            for key in offers_by_id.keys() | invoices_by_id.keys()]
    return sorted(rows, key=lambda r: (-r["turnover"], uk_sort_key(r.get("name")), r["id"]))


def recommendation_results(today):
    start = today-timedelta(days=89)
    end_exclusive = today + timedelta(days=1)
    with production() as conn:
        rows = conn.execute(JOURNAL, (start, start, end_exclusive, start, end_exclusive)).fetchall()
        sales = [r for r in rows if r["invoice_id"] and r["sold_day"] is not None and start <= r["sold_day"] <= today]
        book = receipt_book(conn, sales)
    customers = {r["client"]: {"name": r["client_name"] or r["client"]} for r in rows}
    products = {r["product"]: {"name": r["product_name"] or r["product"], "sku": r["sku"]} for r in rows}
    invoices = []
    for doc in sales:
        profit, estimated = invoice_profit(doc, book)
        invoices.append(dict(id=doc["invoice_id"], number=doc["number"], day=str(doc["day"]), soldDay=str(doc["sold_day"]),
                             offeredDay=str(doc["offered_day"]),
                             turnover=doc["total"], profit=profit, estimated=estimated,
                             client=doc["client"], product=doc["product"]))
    periods = []
    today_iso = str(today)
    for days in PERIODS:
        since = today-timedelta(days=days-1)
        cohort = [r for r in rows if since <= r["offered_day"] <= today]
        sales_period = [i for i in invoices if str(since) <= i["soldDay"] <= today_iso]
        periods.append(dict(days=days, start=str(since), **results_for(cohort, sales_period, since, today),
                            customers=breakdown(cohort, sales_period, "client", customers, since, today),
                            products=breakdown(cohort, sales_period, "product", products, since, today)))
    return dict(through=str(today), periods=periods, invoices=invoices)
