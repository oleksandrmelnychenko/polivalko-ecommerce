"""Suggestions for identified customers based on their own completed sales."""
from collections import defaultdict
from datetime import date, timedelta
from decimal import Decimal, ROUND_DOWN, ROUND_HALF_UP
from statistics import median
from threading import Lock, Thread
from time import monotonic

from .invoices import INDEPENDENT_RECEIPTS, currency_valid, header_not_inactive_filter
from .purchase_cost import UNIT
from .register import identifier, kind_of
from .search_utils import uk_sort_key
from .source import INVENTORY_UNITS, non_sale_invoice_filter, production
from .supplier_orders import unit_label


SIGNAL_PRIORITY = {"due": 0, "season": 1, "repeat": 2, "single": 3}
_HEAD = """SELECT d.* FROM accounting.documents d """
_SALES = _HEAD + f"""WHERE d.day >= %s AND d.day < %s AND d.entity_type IN ('invoice','customerReturn')
    AND {non_sale_invoice_filter('d')} AND {header_not_inactive_filter('d')}
    AND coalesce(d.kind,'') NOT IN ('in','order') UNION ALL """ + _HEAD + INDEPENDENT_RECEIPTS
RETAIL_PLACEHOLDER = (r"(^| )(роздрібний покупець|роздрібні покупці|розничный покупатель|розничные покупатели)"
                      r"( *[(].*[)])?$")
_RECEIPT_NO_DAY = INDEPENDENT_RECEIPTS.replace("WHERE d.entity_type='receipt'", "d.entity_type='receipt'").replace("  AND d.day >= %s AND d.day < %s", "")
HISTORY = f"""
WITH identities AS (
    SELECT source_account,lower(source_id) AS ref,min(coalesce(merged_into,id)::text)::uuid AS id FROM accounting.partners
    WHERE source_id IS NOT NULL
    GROUP BY 1,2 HAVING count(*)=1
), recent AS MATERIALIZED (
    SELECT DISTINCT coalesce(d.native_partner_id, i.id) AS client, p.title AS name
    FROM accounting.documents d
    LEFT JOIN identities i ON d.native_partner_id IS NULL AND i.source_account=d.source_account AND i.ref=lower(d.partner_ref)
    JOIN accounting.partners p ON p.id=coalesce(d.native_partner_id, i.id)
    WHERE d.day BETWEEN %s AND %s AND d.entity_type IN ('invoice','receipt')
      AND (d.native_partner_id IS NOT NULL OR d.partner_ref IS NOT NULL)
      AND trim(p.title)<>''
      AND lower(trim(p.title)) !~ '{RETAIL_PLACEHOLDER}'
      AND lower(trim(p.title)) NOT IN ('кінцевий споживач','покупець','роздріб','розница','анонімний покупець')
), recent_ext AS MATERIALIZED (
    SELECT r.client, r.name, i.source_account, i.ref
    FROM recent r JOIN identities i ON i.id=r.client
), scoped_docs AS (
    SELECT r.client, r.name, d.id, d.source_account, d.entity_type, d.kind, d.status, d.day, d.currency, d.total, d.details
    FROM recent r
    JOIN accounting.documents d ON d.native_partner_id=r.client
    WHERE d.day >= %s AND d.day < %s
      AND lower(btrim(coalesce(d.currency,''))) IN ('','0','uah','980')
      AND (
        (d.entity_type IN ('invoice','customerReturn') AND {non_sale_invoice_filter('d')} AND {header_not_inactive_filter('d')} AND coalesce(d.kind,'') NOT IN ('in','order'))
        OR ({_RECEIPT_NO_DAY})
      )
    UNION ALL
    SELECT r.client, r.name, d.id, d.source_account, d.entity_type, d.kind, d.status, d.day, d.currency, d.total, d.details
    FROM recent_ext r
    JOIN accounting.documents d ON d.native_partner_id IS NULL AND d.source_account=r.source_account AND lower(d.partner_ref)=r.ref
    WHERE d.day >= %s AND d.day < %s
      AND lower(btrim(coalesce(d.currency,''))) IN ('','0','uah','980')
      AND (
        (d.entity_type IN ('invoice','customerReturn') AND {non_sale_invoice_filter('d')} AND {header_not_inactive_filter('d')} AND coalesce(d.kind,'') NOT IN ('in','order'))
        OR ({_RECEIPT_NO_DAY})
      )
), positions AS (
    SELECT d.id,d.client::text,d.name,d.source_account AS account,d.entity_type,d.kind,d.status,d.day,d.currency,
        d.details->>'type' AS raw_kind,d.details->>'status' AS raw_status,d.details->>'currency_iso' AS raw_currency,
        d.total,lower(l#>>'{{product,id}}') AS ref,lower(l#>>'{{product,code}}') AS code,{UNIT} AS unit,
        accounting.stock_number(l->>'quantity') AS qty,accounting.stock_number(l->>'total') AS amount
    FROM scoped_docs d
    CROSS JOIN LATERAL jsonb_array_elements(
        CASE WHEN jsonb_typeof(d.details->'products')='array' THEN d.details->'products' ELSE '[]'::jsonb END) l
), checked AS (
    SELECT *,sum(abs(amount)) OVER doc=abs(total) AND
        bool_and(qty IS NOT NULL AND qty<>0 AND amount IS NOT NULL) OVER doc AS valid,
        bool_and(qty>0 AND amount>=0) OVER doc AS sale_signs
    FROM positions WINDOW doc AS (PARTITION BY id)
)
SELECT id,client,name,account,entity_type,kind,status,day,currency,raw_kind,raw_status,raw_currency,
       ref,code,unit,sale_signs,sum(abs(qty)) AS qty
FROM checked WHERE valid AND amount<>0
GROUP BY id,client,name,account,entity_type,kind,status,day,currency,raw_kind,raw_status,raw_currency,
         ref,code,unit,sale_signs
"""
CATALOG = """
SELECT p.id::text,p.navkolo_id,p.sku,coalesce(nullif(p.display_name,''),p.name) AS name,u.unit,
       (s.quantity-s.reserved_quantity)::numeric AS available,price.amount AS price,p.is_archived
FROM catalog.products p LEFT JOIN catalog.product_prices price ON price.product_id=p.id
LEFT JOIN catalog.product_stock s ON s.product_id=p.id
LEFT JOIN LATERAL (
    SELECT min(lower(trim(l.unit))) AS unit
    FROM accounting.inventory_lines l JOIN accounting.inventory_reports r ON r.id=l.report_id
    WHERE r.source_account='valko-dntrade' AND nullif(trim(l.unit),'') IS NOT NULL
      AND lower(l.code)=substring(lower(p.navkolo_id) from 14)
    HAVING count(DISTINCT lower(trim(l.unit)))=1
) u ON left(lower(p.navkolo_id), 13)='dntrade-code:' AND length(p.navkolo_id)>13
WHERE p.id IN (
    SELECT x::uuid FROM unnest(%s::text[]) AS x
    WHERE x ~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
) OR lower(p.navkolo_id) = ANY(%s::text[])
"""


def suggestion(product, unit, purchases, returned, today):
    days = sorted({day for day, _ in purchases})
    net = sum(purchases.values()) - returned
    step = Decimal(1) if unit == "шт" else Decimal(".001")
    available = product["available"].quantize(step, rounding=ROUND_DOWN)
    if net <= 0 or available <= 0:
        return None
    typical = (net / len(purchases)).quantize(step, rounding=ROUND_HALF_UP)
    requested = max(step, typical)
    quantity = min(available, requested)
    gap = round(median((b-a).days for a, b in zip(days, days[1:]))) if len(days) >= 2 else None
    due = days[-1] + timedelta(days=gap) if gap else None
    seasons = sum(any(start <= d < start+timedelta(days=30) for d in days)
                  for start in (today-timedelta(weeks=52*y) for y in (1, 2)))
    signal = ("due" if due and today-timedelta(days=gap) <= due <= today+timedelta(days=14) else "season" if seasons
              else "repeat" if len(days) > 1 else "single")
    return dict(id=product["id"], name=product["name"], sku=product["sku"], unit=unit,
                purchases=len(purchases), last=str(days[-1]), interval=gap, seasons=seasons, signal=signal,
                available=available, requested=requested, quantity=quantity, price=product["price"],
                dueOn=str(due) if signal == "due" else None,
                amount=(quantity*product["price"]).quantize(Decimal(".01"), rounding=ROUND_HALF_UP))


def rank_clients(rows, catalog, today):
    products = {p["id"]: p for p in catalog}
    external = defaultdict(set)
    for p in products.values():
        if ref := identifier(p["navkolo_id"]):
            external[ref].add(p["id"])
    customers = {}
    sales = defaultdict(lambda: defaultdict(Decimal))
    refunds = defaultdict(Decimal)
    active_cutoff = today - timedelta(days=89)
    day_str_cache = {}
    for row in rows:
        # A position's code is the product code; kind_of reads that name as the document type code.
        kind = "receipt" if row["entity_type"] == "receipt" else kind_of(row, ignore_code=True)
        if kind not in ("sale", "return", "receipt") or not currency_valid(row):
            continue
        if kind != "return" and (not row["sale_signs"] or (kind == "receipt" and row["entity_type"] != "receipt")):
            continue
        client = row["client"]
        rday = row["day"]
        if kind != "return" and rday >= active_cutoff:
            rday_str = day_str_cache.get(rday)
            if rday_str is None:
                rday_str = str(rday)
                day_str_cache[rday] = rday_str
            current = customers.get(client)
            if not current or current["lastSale"] < rday_str:
                customers[client] = dict(id=client, name=row["name"], lastSale=rday_str, items=[])
        ref = identifier(row["ref"])
        if row["account"] == "polivalko-native":
            product = products.get(ref)
        elif row["account"] == "valko-dntrade":
            ids = external.get(ref, set()) | external.get("dntrade-code:"+identifier(row["code"]), set())
            product = products[next(iter(ids))] if len(ids) == 1 else None
        else:
            continue
        if not product or product["is_archived"] or (product["price"] or 0) <= 0 or (product["available"] or 0) <= 0:
            continue
        unit = unit_label(product["unit"])
        if row["unit"] == "catalog-base":
            unit = unit or "од."
        elif not unit or unit != unit_label(row["unit"]):
            continue
        key = client, product["id"], unit
        if kind == "return":
            refunds[key] += row["qty"]
        else:
            sales[key][row["day"], row["id"]] += row["qty"]
    for key, purchases in sales.items():
        client, pid, unit = key
        if client in customers:
            item = suggestion(products[pid], unit, purchases, refunds[key], today)
            if item:
                customers[client]["items"].append(item)
    for customer in customers.values():
        items = customer["items"]
        items.sort(
            key=lambda i: (
                SIGNAL_PRIORITY[i["signal"]],
                -i["seasons"],
                -i["purchases"],
                -i["amount"],
                uk_sort_key(i.get("name")),
                i["id"],
                i["unit"],
            )
        )
    return list(customers.values())


def buyer_priority(entry):
    client_id, item = entry
    last = item["last"]
    return (SIGNAL_PRIORITY[item["signal"]], item["dueOn"] or "", -item["seasons"], -item["purchases"],
            -int(last[:4]), -int(last[5:7]), -int(last[8:10]), client_id, item["unit"])


OFFER_LOG = """
SELECT o.id::text, o.partner_id::text AS client, p.title AS customer, o.product_id::text AS product,
       coalesce(nullif(c.display_name,''),c.name) AS name,c.sku,
       o.last_purchase::text AS last,o.quantity,o.unit,o.price,o.status,o.invoice_id::text AS "invoiceId",
       (s.warehouse_store_id IS NOT NULL AND s.warehouse_org_id IS NOT NULL) AS "hasWarehouseSource",
       (o.offered_at AT TIME ZONE 'Europe/Kyiv')::text AS "offeredAt",
       (o.changed_at AT TIME ZONE 'Europe/Kyiv')::text AS "changedAt"
FROM accounting.recommendation_offers o JOIN accounting.partners p ON p.id=o.partner_id
JOIN catalog.products c ON c.id=o.product_id
LEFT JOIN catalog.product_stock s ON s.product_id=o.product_id
WHERE o.status IN ('offered','reserved') OR o.last_purchase >= %s
   OR o.changed_at >= (%s::date::timestamp AT TIME ZONE 'Europe/Kyiv')
ORDER BY o.offered_at,o.id
"""


def allocate_stock(active, offers=()):
    """Allocate one period's shortlist without modifying the cached sales history."""
    cycles = {(o["client"], o["product"], o["last"]): o for o in offers}
    cycles_by_unit = {
        (o["client"], o["product"], o["last"], unit_label(o.get("unit"))): o
        for o in offers
        if o.get("unit")
    }
    open_pairs = {(o["client"], o["product"]): o for o in offers if o["status"] in ("offered", "reserved")}
    open_pairs_by_unit = {
        (o["client"], o["product"], unit_label(o.get("unit"))): o
        for o in offers
        if o["status"] in ("offered", "reserved") and o.get("unit")
    }
    pending = defaultdict(list)
    for offer in offers:
        if offer["status"] == "offered":
            pending[offer["product"]].append(offer)
    offer_order = {o["id"]: n for n, o in enumerate(offers)}

    dropped = set()
    while True:
        clients = []
        by_product = defaultdict(list)
        for customer in active:
            items = [
                item.copy()
                for item in customer["items"]
                if (customer["id"], item["id"], item["unit"]) not in dropped
            ]
            if not items:
                continue
            clients.append(dict(customer, items=items))
            for item in items:
                by_product[item["id"]].append((customer["id"], item))

        attached_offers = set()
        for product, queue in by_product.items():
            remaining = queue[0][1]["available"]
            assigned = {}
            for offer in pending[product]:
                assigned[offer["id"]] = min(offer["quantity"], remaining)
                remaining -= assigned[offer["id"]]
            for client, item in queue:
                u = unit_label(item.get("unit"))
                offer = (
                    open_pairs_by_unit.get((client, product, u))
                    or cycles_by_unit.get((client, product, item["last"], u))
                    or open_pairs.get((client, product))
                    or cycles.get((client, product, item["last"]))
                )
                if offer and offer["id"] in attached_offers:
                    offer = None
                if offer:
                    attached_offers.add(offer["id"])
                item["offerId"] = offer["id"] if offer else None
                item["offerStatus"] = offer["status"] if offer else None
                if offer and offer["status"] == "offered":
                    item["price"] = offer["price"]
            def priority(entry):
                item = entry[1]
                if item["offerStatus"] == "offered":
                    return (0, offer_order[item["offerId"]])
                return (2 if item["offerId"] else 1, buyer_priority(entry))
            queue.sort(key=priority)
            # A reserved, declined, released or shipped offer is an answer. Such a buyer stays on the list
            # with the decision, but no longer waits for stock: the queue, its need and any shortage are
            # counted from buyers who have not answered or have not been asked yet.
            waiting = sum(not item["offerId"] or item["offerStatus"] == "offered" for _, item in queue)
            # Stock kept for offers without an answer, also those made to customers outside this period.
            held = sum(assigned.values())
            for rank, (_, item) in enumerate(queue, start=1):
                if item["offerId"]:
                    quantity = assigned.get(item["offerId"], 0)
                else:
                    quantity = min(item["requested"], remaining)
                    remaining -= quantity
                if item["offerId"] and item["offerStatus"] != "offered":
                    item.update(rank=0, buyers=0, requested=Decimal(0))
                else:
                    item.update(rank=rank, buyers=waiting)
                item.update(quantity=quantity, held=Decimal(0) if item["offerId"] else held,
                            amount=(quantity * item["price"]).quantize(Decimal(".01"), rounding=ROUND_HALF_UP))

        evicted = set()
        for customer in clients:
            customer["items"].sort(
                key=lambda item: (
                    item["quantity"] == 0,
                    SIGNAL_PRIORITY[item["signal"]],
                    -item["amount"],
                    item["rank"] if item["rank"] > 0 else 10**9,
                    uk_sort_key(item.get("name")),
                    item["id"],
                    item["unit"],
                )
            )
            for item in customer["items"][3:]:
                if item["quantity"] > 0 and not item["offerId"]:
                    evicted.add((customer["id"], item["id"], item["unit"]))
        if not evicted:
            for customer in clients:
                del customer["items"][3:]
            break
        dropped.update(evicted)
    return sorted(clients, key=lambda c: (
        c["items"][0]["quantity"] == 0, SIGNAL_PRIORITY[c["items"][0]["signal"]],
        -sum(i["amount"] for i in c["items"]), uk_sort_key(c.get("name")), c["id"]))


def allocation_report(customers, today, days, offers=()):
    start = str(today-timedelta(days=days-1))
    active = [c for c in customers if c["lastSale"] >= start]
    clients = allocate_stock(active, offers)
    visible_offers = {i["offerId"] for c in clients for i in c["items"] if i["offerId"]}
    return dict(start=start, through=str(today), active=len(active), clients=clients,
                offers=[o for o in reversed(offers) if o["status"] in ("offered","reserved") or o["changedAt"][:10] >= start
                        or o["id"] in visible_offers],
                # Customers still to be asked: a quantity held by an unanswered offer is already offered.
                offeredClients=sum(any(i["quantity"] > 0 and not i["offerId"] for i in c["items"]) for c in clients))


_history_cache = None
_history_stale_until = 0.0
_history_refreshing = False
_lock = Lock()
_history_compute_lock = Lock()
_FRESH_HISTORY_TTL = 300.0
_STALE_HISTORY_TTL = 1800.0


def clear_cache():
    global _history_cache, _history_stale_until, _history_refreshing
    with _lock:
        _history_cache = None
        _history_stale_until = 0.0
        _history_refreshing = False


def _load_history(conn, today):
    global _history_cache, _history_stale_until
    bounds = (today - timedelta(days=729), today + timedelta(days=1))
    rows = conn.execute(HISTORY, (today - timedelta(days=89), today, *bounds, *bounds)).fetchall()
    native_ids, external_ids = set(), set()
    for row in rows:
        ref = identifier(row["ref"])
        if row["account"] == "polivalko-native" and ref:
            native_ids.add(ref)
        elif row["account"] == "valko-dntrade":
            if ref:
                external_ids.add(ref)
            if code := identifier(row["code"]):
                external_ids.add("dntrade-code:" + code)
    now_mono = monotonic()
    entry = (today, now_mono + _FRESH_HISTORY_TTL, rows, (sorted(native_ids), sorted(external_ids)))
    with _lock:
        _history_cache = entry
        _history_stale_until = now_mono + _STALE_HISTORY_TTL
    return entry


def _refresh_history_bg(today):
    global _history_refreshing
    try:
        with _history_compute_lock, production() as conn:
            _load_history(conn, today)
    except Exception:  # noqa: BLE001 -- preserve stale history on background refresh error
        pass
    finally:
        with _lock:
            _history_refreshing = False


def customer_recommendations(today, days, refresh=False):
    global _history_refreshing
    now_mono = monotonic()
    rows = None
    catalog_ids = None
    if not refresh:
        with _lock:
            hist = _history_cache
            if hist and hist[0] == today:
                if hist[1] > now_mono:
                    rows, catalog_ids = hist[2], hist[3]
                elif _history_stale_until > now_mono:
                    if not _history_refreshing:
                        _history_refreshing = True
                        Thread(target=_refresh_history_bg, args=(today,), daemon=True, name="recs-swr").start()
                    rows, catalog_ids = hist[2], hist[3]

    with production() as conn:
        if rows is None:
            with _history_compute_lock:
                with _lock:
                    hist = None if refresh else _history_cache
                if hist and hist[0] == today and hist[1] > monotonic():
                    rows, catalog_ids = hist[2], hist[3]
                else:
                    _, _, rows, catalog_ids = _load_history(conn, today)
        catalog = conn.execute(CATALOG, catalog_ids) if any(catalog_ids) else ()
        customers = rank_clients(rows, catalog, today)
        offers = conn.execute(OFFER_LOG, (today - timedelta(days=729), today - timedelta(days=days))).fetchall()
        return allocation_report(customers, today, days, offers)
