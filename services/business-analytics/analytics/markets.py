"""Annual buyer and delivery geography reports.

No address, phone, or EDRPOU leaves the service; phone and EDRPOU lookup supports
exact normalized full-value matching only (no prefix/substring indexing).
"""
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from datetime import date, timedelta
from decimal import Decimal
from functools import lru_cache
import logging
import re
from threading import Lock
from time import monotonic

from .invoices import INDEPENDENT_RECEIPTS, PARENT_REF, currency_valid, header_not_inactive_filter
from .nova_poshta import read_history, sender_api_key
from .register import kind_of
from .reports import ReportCache
from .search_utils import prepare_query, score_record, uk_sort_key
from .settlements import address_fields, resolve
from .shipments import ShipmentIndex, keys as shipment_keys
from .source import non_sale_invoice_filter, production


MARKET_SORTS = frozenset(
    {
        "net_desc",
        "net_asc",
        "amount_desc",
        "amount_asc",
        "orders_desc",
        "count_desc",
        "count_asc",
        "returns_desc",
        "returns_asc",
        "lastpurchase_desc",
        "lastpurchase_asc",
        "name_asc",
        "name_desc",
        "relevance",
    }
)
DEFAULT_PAGE_SIZE = 25
MAX_PAGE_SIZE = 200

REGIONS = {
    "05": "Вінницька", "07": "Волинська", "09": "Луганська", "12": "Дніпропетровська",
    "14": "Донецька", "18": "Житомирська", "21": "Закарпатська", "23": "Запорізька",
    "26": "Івано-Франківська", "30": "м. Київ", "32": "Київська", "35": "Кіровоградська",
    "40": "м. Севастополь", "43": "АР Крим", "46": "Львівська", "48": "Миколаївська",
    "51": "Одеська", "53": "Полтавська", "56": "Рівненська", "59": "Сумська",
    "61": "Тернопільська", "63": "Харківська", "65": "Херсонська", "68": "Хмельницька",
    "71": "Черкаська", "74": "Чернігівська", "77": "Чернівецька",
}
NAMES = {name.casefold(): code for code, name in REGIONS.items()}
NAMES.update({
    # Ukrainian city & republic short forms
    "київ": "30",
    "севастополь": "40",
    "крим": "43",
    "автономна республіка крим": "43",
    # Russian oblast & special city aliases common in legacy DNTrade records
    "винницкая": "05",
    "винница": "05",
    "волынская": "07",
    "луганская": "09",
    "днепропетровская": "12",
    "днепр": "12",
    "днепропетровск": "12",
    "донецкая": "14",
    "житомирская": "18",
    "закарпатская": "21",
    "запорожская": "23",
    "запорожье": "23",
    "ивано-франковская": "26",
    "киев": "30",
    "г. киев": "30",
    "город киев": "30",
    "киевская": "32",
    "кировоградская": "35",
    "г. севастополь": "40",
    "город севастополь": "40",
    "крым": "43",
    "ар крым": "43",
    "автономная республика крым": "43",
    "львовская": "46",
    "львов": "46",
    "николаевская": "48",
    "николаев": "48",
    "одесская": "51",
    "одесса": "51",
    "полтавская": "53",
    "ровенская": "56",
    "ровно": "56",
    "сумская": "59",
    "тернопольская": "61",
    "харьковская": "63",
    "харьков": "63",
    "херсонская": "65",
    "хмельницкая": "68",
    "черкасская": "71",
    "черниговская": "74",
    "черновицкая": "77",
})


@lru_cache(maxsize=4096)
def region_code(raw, city=None):
    value = (raw or "").strip().casefold().replace("’", "'").replace("ʼ", "'").replace("ё", "е")
    if value.startswith("ua-") and value[3:] in REGIONS:
        code = value[3:]
    elif value.startswith("ua") and len(value) == 4 and value[2:] in REGIONS:
        code = value[2:]
    elif value in REGIONS:
        code = value
    else:
        cleaned = value.removesuffix(" область").removesuffix(" обл.").removesuffix(" обл").strip()
        code = NAMES.get(cleaned)
    return resolve(code, city, not value)[0] if city else code


DELIVERY_CITY, DELIVERY_REGION = address_fields("shipping_address")
BUYER_CITY, BUYER_REGION = address_fields("buyer_address")


# A customer return, however the source names it. kind_of decides the same in Python.
REFUND = """ (d.entity_type='customerReturn' OR lower(btrim(coalesce(d.kind,''))) IN ('back','7','return','customerreturn','поверненнятовару')
         OR coalesce(d.details->>'type','')='7')"""
DOCUMENTS = """
WITH returned AS NOT MATERIALIZED (
 -- Read the few returns of the period directly. Taking them from the located rows would make
 -- PostgreSQL keep every document of the year in memory to read it twice. The list is used twice;
 -- kept as one stored result, it was compared with every sale row by row instead of by hash.
 SELECT DISTINCT d.source_account AS account,lower(""" + PARENT_REF + """) AS ref FROM accounting.documents d
 WHERE d.entity_type IN ('invoice','customerReturn') AND """ + header_not_inactive_filter("d") + """
   AND d.day >= %s AND d.day < %s AND""" + REFUND + """
   AND """ + PARENT_REF + """ IS NOT NULL
), sale_rows AS (
 SELECT d.*,false AS earlier FROM accounting.documents d WHERE d.entity_type IN ('invoice','customerReturn')
   AND """ + non_sale_invoice_filter("d") + """ AND """ + header_not_inactive_filter("d") + """
   AND d.day >= %s AND d.day < %s
 UNION ALL SELECT d.*,false FROM accounting.documents d
""" + INDEPENDENT_RECEIPTS + """
 -- A sale made before the period that a return of the period refers to. It is not a purchase of
 -- the period; it only tells where the returned goods had been delivered.
 -- OFFSET 0 keeps this a lookup by identifier for each return. Joined freely, PostgreSQL may
 -- read every earlier document instead.
 UNION ALL SELECT d.*,true FROM returned r CROSS JOIN LATERAL (
   SELECT p.* FROM accounting.documents p WHERE p.source_account=r.account AND lower(p.source_id)=r.ref
     AND p.entity_type IN ('invoice','receipt') AND p.day < %s
     AND lower(btrim(coalesce(p.status,''))) IN ('active','активна','активний','posted')
     AND lower(btrim(coalesce(p.currency,''))) IN ('uah','980')
     AND lower(btrim(coalesce(p.kind,''))) NOT IN ('back','7','return','customerreturn','поверненнятовару','in','2','order','17','18','move','start','comming','writeoff','inventarization','correct','back_from_provider') OFFSET 0) d
), sales AS (
 -- Read the full JSONB value once, before extracting the many delivery fields.
 -- OFFSET 0 keeps PostgreSQL from repeating the extraction for every key.
 SELECT source_account, entity_type, kind, status, currency, partner_ref, native_partner_id,
        total, day, earlier, source_id, parent_ref, parent_kind, details #> '{}' AS details
 FROM sale_rows OFFSET 0
), identities AS (
 SELECT source_account,lower(source_id) AS ref,min(coalesce(merged_into,id)::text)::uuid AS id FROM accounting.partners
 GROUP BY 1,2 HAVING count(*)=1
), selected AS MATERIALIZED (
 SELECT d.source_account AS account,d.entity_type,d.kind,d.status,d.currency,d.details->>'type' AS raw_kind,
        d.details->>'status' AS raw_status,d.details->>'currency_iso' AS raw_currency,
        p.id::text AS partner,p.title AS name,
        p.source_id AS partner_source_id,
        coalesce(nullif(p.details->>'phone',''),nullif(p.details#>>'{contact,phone}',''),nullif(p.details#>>'{contacts,phone}','')) AS partner_phone,
        coalesce(nullif(p.details->>'edrpou',''),nullif(p.details->>'code','')) AS partner_edrpou,
        d.total,d.day,d.earlier,
        lower(d.source_id) AS ref,lower(""" + PARENT_REF + """) AS parent,""" + REFUND + """ AS refund,
        coalesce(nullif(profile#>>'{address,region,title}',''),nullif(profile#>>'{address,region}',''),
                 nullif(profile#>>'{region,title}',''),nullif(profile->>'region',''),profile->>'oblast') AS partner_region,
        coalesce(nullif(profile#>>'{address,katottg}',''),nullif(profile#>>'{address,city,title}',''),
                 nullif(profile#>>'{address,city,name}',''),nullif(profile#>>'{address,city}',''),
                 nullif(profile#>>'{city,title}',''),nullif(profile#>>'{city,name}',''),profile->>'city') AS partner_city,
        CASE WHEN jsonb_typeof(profile->'address')='string' THEN profile->>'address' END AS buyer_address,
        nullif(d.details->>'delivery_region','') AS delivery_region, nullif(d.details->>'shipping_region','') AS shipping_region,
        nullif(d.details->>'delivery_city','') AS delivery_city, nullif(d.details->>'shipping_city','') AS shipping_city,
        coalesce(nullif(d.details->>'order_number',''),nullif(d.details#>>'{order,number}',''),
                 nullif(d.details->>'customer_order_number',''),nullif(d.details#>>'{delivery,order_number}',''),
                 CASE WHEN o.id IS NOT NULL OR lower(d.parent_kind) IN ('order','customerorder','замовлення клієнта')
                      THEN nullif(d.details#>>'{parent_document,number}','') END,
                 substring(d.details->>'parent_document' from '^(PV-[0-9]+)$'),
                 substring(d.details->>'note' from '^(PV-[0-9]+)[.] Оплата:')) AS order_number,
        coalesce(nullif(d.details->>'delivery_ttn',''),nullif(d.details#>>'{delivery,delivery_ttn}',''),
                 nullif(d.details->>'ttn',''),nullif(d.details->>'tracking_number',''),
                 substring(d.details->>'note' from '(?:^|[[:space:]])[Тт][Тт][Нн][[:space:]№:#-]*([0-9]{14})(?:[^0-9]|$)')) AS waybill,
        coalesce(nullif(d.details#>>'{order,external_id}',''), o.source_id,
                 CASE WHEN lower(d.parent_kind) IN ('order','customerorder','замовлення клієнта')
                      THEN d.parent_ref END) AS order_ref,
        d.details->>'delivery_address' AS direct_address,
        coalesce(nullif(nullif(d.details->'delivery','{}'::jsonb),'null'::jsonb),o.details->'delivery') AS delivery
 FROM sales d LEFT JOIN identities i ON i.source_account=d.source_account AND i.ref=lower(d.partner_ref)
 LEFT JOIN accounting.partners p ON p.id=coalesce(d.native_partner_id,i.id)
 CROSS JOIN LATERAL (SELECT CASE
   WHEN (jsonb_typeof(d.details#>'{partner,address}')='string' AND nullif(trim(d.details#>>'{partner,address}'),'') IS NOT NULL)
     OR (d.details#>'{partner,address}') ?| array['katottg','region','city']
   THEN d.details->'partner' ELSE p.details END AS profile OFFSET 0) buyer_profile
 LEFT JOIN accounting.documents o ON o.entity_type='order' AND o.source_account=d.source_account
     AND lower(o.source_id)=lower(coalesce(nullif(d.parent_ref,''), CASE WHEN jsonb_typeof(d.details->'parent_document')='string'
          THEN nullif(d.details->>'parent_document','') END))
     AND (lower(d.parent_kind) IN ('order','customerorder','замовлення клієнта')
          OR (nullif(d.parent_kind,'') IS NULL AND NOT EXISTS (
              SELECT 1 FROM accounting.documents other WHERE other.source_account=o.source_account
              AND lower(other.source_id)=lower(o.source_id) AND other.entity_type<>'order')))
), addresses AS (
 SELECT s.*, coalesce(nullif(delivery->>'delivery_address',''), direct_address) AS shipping_address
 FROM selected s
), located AS (
 SELECT a.*,
   CASE WHEN lower(coalesce(delivery->>'delivery_type','')) NOT IN ('самовивіз','самовывоз','pickup') THEN
     coalesce(nullif(delivery#>>'{region,title}',''),nullif(delivery->>'region',''), delivery_region,shipping_region,
              """ + DELIVERY_REGION + """) END AS region,
   CASE WHEN lower(coalesce(delivery->>'delivery_type','')) NOT IN ('самовивіз','самовывоз','pickup') THEN
     coalesce(nullif(delivery->>'katottg',''),nullif(delivery#>>'{city,title}',''),nullif(delivery#>>'{city,name}',''),
              nullif(delivery->>'city',''),nullif(delivery#>>'{settlement,name}',''),nullif(delivery->>'settlement',''),
              delivery_city,shipping_city,""" + DELIVERY_CITY + """) END AS city,
   coalesce(partner_region,""" + BUYER_REGION + """) AS buyer_region,
   coalesce(nullif(partner_city,''),""" + BUYER_CITY + """) AS buyer_city
 FROM addresses a
), linked AS (
 -- A return and the sale it refers to share a link, so the return can leave the place where the sale was counted.
 SELECT l.*,CASE WHEN l.refund THEN l.parent ELSE r.ref END AS link
 FROM located l LEFT JOIN returned r ON NOT l.refund AND r.account=l.account AND r.ref=l.ref
)
SELECT account,entity_type,kind,status,currency,raw_kind,raw_status,raw_currency,partner,name,region,buyer_region,city,buyer_city,
       nullif(trim(shipping_address),'') IS NOT NULL AS has_delivery_address,
       nullif(trim(buyer_address),'') IS NOT NULL AS has_buyer_address,
       order_number,waybill,order_ref,link,earlier,
       partner_source_id,partner_phone,partner_edrpou,
       count(*) AS count,sum(abs(total)) FILTER (WHERE abs(total)<=1e15) AS amount,
       max(day) FILTER (WHERE abs(total)<=1e15) AS last_day,
       count(*) FILTER (WHERE total IS NULL OR abs(total)>1e15) AS invalid
FROM linked GROUP BY 1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24
"""
WEB = """
SELECT s.area AS region,s.name AS city,
       count(*) AS count,sum(o.total) AS amount
FROM ordering.orders o LEFT JOIN delivery.np_settlements s
  ON o.delivery_method IN ('NovaPoshta','NovaPoshtaCourier','nova_poshta','nova_poshta_courier') AND s.ref=o.settlement_ref
WHERE o.created_at >= (%s::date::timestamp AT TIME ZONE 'Europe/Kyiv')
  AND o.created_at < (%s::date::timestamp AT TIME ZONE 'Europe/Kyiv')
  AND o.status IN ('Confirmed','Paid','Shipped','ReadyForPickup','Completed')
GROUP BY 1,2
"""


def bucket():
    return dict(count=0, returns=0, amount=Decimal(0), lastPurchase=None)


def placed(row, match):
    """Where a sale was delivered: the linked shipment when it names a region, otherwise the document itself."""
    if match.status in ("ttn", "number", "ref") and resolve(region_code(match.region), match.city,
                                                           not (match.region or "").strip())[0]:
        return match.region, match.city
    return row["region"], row.get("city")


def add(bucket_, count, amount, refund=False, last=None):
    if refund:
        bucket_["returns"] += count
        bucket_["amount"] -= amount
    else:
        bucket_["count"] += count
        bucket_["amount"] += amount
        if last:
            last_str = last if type(last) is str else str(last)
            prev = bucket_["lastPurchase"]
            if prev is None or last_str > prev:
                bucket_["lastPurchase"] = last_str


class Geography:
    def __init__(self):
        self.regions = defaultdict(bucket)
        self.places = defaultdict(dict)
        self.with_address = 0

    def record(self, region, city, count, amount, refund=False, last=None, has_address=False):
        if not refund and (has_address or region or city):
            self.with_address += count
        code, place = resolve(region_code(region), city, not (region or "").strip())
        add(self.regions[code], count, amount, refund, last)
        if place:
            places = self.places[code]
            pcode = place.code
            pb = places.get(pcode)
            if pb is None:
                prefix = {"M": "м.", "C": "с.", "X": "с-ще"}.get(place.kind, "")
                pb = places[pcode] = dict(code=pcode, name=f"{prefix} {place.name}".strip(),
                                          x=place.x, y=place.y, **bucket())
            add(pb, count, amount, refund, last)
        return code, place

    def report(self):
        return dict(withAddress=self.with_address, unknown=self.regions.get(None, bucket()), regions=[
            dict(
                code="UA" + code,
                name=name,
                settlements=sorted(
                    self.places[code].values(),
                    key=lambda s: (-s["amount"], -s["count"], uk_sort_key(s["name"]), s["code"]),
                ),
                **self.regions.get(code, bucket()),
            )
            for code, name in REGIONS.items()
        ])


def location(region, city):
    return resolve(region_code(region), city, not (region or "").strip())


def summarize(headers, web, shipments=None, carrier=None):
    buyers = defaultdict(bucket)
    regions, registered, online, combined = Geography(), Geography(), Geography(), Geography()
    shipments = shipments if shipments is not None else ShipmentIndex()
    linkage = dict(ttn=0, number=0, ref=0, ambiguous=0, mapped=0, mappedByRegion={})
    carrier_links = dict(ttn=0, number=0, ambiguous=0, addedByRegion={})
    purchases_with_key = 0
    breakdown = dict(invoices=0, receipts=0, returns=0)
    names, invalid = {}, 0
    partner_meta = defaultdict(
        lambda: dict(
            source_ids=set(),
            phones=set(),
            edrpous=set(),
            region_codes=set(),
            places=set(),
            orders=set(),
            waybills=set(),
        )
    )
    # Where each sale that has a return was counted. Sales come first so that a return finds its sale.
    sold = defaultdict(set)
    non_returns = []
    returns_list = []
    day_str_cache = {}
    kind_bucket = {"sale": "invoices", "receipt": "receipts", "return": "returns"}
    for row in headers:
        entity_type = row["entity_type"]
        kind = "receipt" if entity_type == "receipt" else kind_of(row)
        if row.get("earlier"):
            if row.get("link"):
                if kind not in ("sale", "receipt") or (kind == "receipt" and entity_type != "receipt"):
                    continue
                if entity_type != "receipt" and not currency_valid(row):
                    continue
                sold[row["account"], row["link"]].add(placed(row, shipments.match(row)))
            continue
        if kind not in ("sale", "return", "receipt", "invalid") or (kind == "receipt" and entity_type != "receipt"):
            continue
        if kind == "return":
            returns_list.append((row, kind))
        else:
            non_returns.append((row, kind))

    ordered_rows = non_returns
    ordered_rows.extend(returns_list)
    for row, kind in ordered_rows:
        entity_type = row["entity_type"]
        if entity_type != "receipt" and (kind == "invalid" or not currency_valid(row)):
            invalid += row["count"]
            continue
        invalid += row["invalid"]
        count = row["count"] - row["invalid"]
        if not count or row["amount"] is None:
            continue
        breakdown[kind_bucket[kind]] += count
        key = row["partner"]
        names[key] = row["name"] or ""
        last_day = row["last_day"]
        if last_day is None:
            last_str = None
        else:
            last_str = day_str_cache.get(last_day)
            if last_str is None:
                last_str = str(last_day)
                day_str_cache[last_day] = last_str
        is_return = kind == "return"
        values = count, row["amount"], is_return, last_str
        add(buyers[key], *values)
        supplied_keys = shipment_keys(row)
        match = shipments.match(row, supplied_keys) if hasattr(shipments, "aliases") else shipments.match(row)
        if not is_return and (supplied_keys[0][1] or supplied_keys[1][1] or supplied_keys[2][1]):
            purchases_with_key += count
        linked = match.status in ("ttn", "number", "ref")
        if not is_return and (linked or match.status == "ambiguous"):
            linkage[match.status] += count
        delivery = (row["region"], row.get("city"))
        if linked:
            code, place = resolve(region_code(match.region), match.city, not (match.region or "").strip())
            if code:
                delivery = (match.region, match.city)
                if place and not is_return:
                    linkage["mapped"] += count
                    regional = linkage["mappedByRegion"]
                    regional["UA"+code] = regional.get("UA"+code, 0) + count
        buyer = (row["buyer_region"], row.get("buyer_city"))
        if carrier is not None and kind == "sale" and entity_type == "invoice":
            hit = carrier.match(row)
            if hit.status == "ambiguous":
                carrier_links["ambiguous"] += count
            elif hit.status in ("ttn", "number"):
                old_code, old_place = location(*delivery)
                code, place = location(hit.region, hit.city)
                conflict = (match.status == "ambiguous" or (old_code and code and old_code != code)
                            or (old_place and place and old_place.code != place.code))
                if conflict:
                    carrier_links["ambiguous"] += count
                else:
                    carrier_links[hit.status] += count
                    if place:
                        previous = old_place if old_code else location(*buyer)[1]
                        if not previous or previous.region != code:
                            added = carrier_links["addedByRegion"]
                            added["UA"+code] = added.get("UA"+code, 0) + count
                    # A city without a point on the map still tells the region when the documents give none.
                    if place or (code and not old_code):
                        delivery = (hit.region, hit.city)
        link = row.get("link") and (row["account"], row["link"])
        if link and not is_return:
            sold[link].add(delivery)
        elif link and len(sold[link]) == 1:
            # A return rarely repeats the delivery address. Subtract it where its sale was added,
            # otherwise the region keeps the returned amount and "region unknown" goes negative.
            delivery, = sold[link]
        has_deliv_addr = row.get("has_delivery_address")
        has_buyer_addr = row.get("has_buyer_address")
        known, deliv_place = regions.record(*delivery, *values, has_address=has_deliv_addr)
        reg_code, reg_place = registered.record(*buyer, *values, has_address=has_buyer_addr)
        comb_code, comb_place = combined.record(*(delivery if known else buyer), *values,
                                                has_address=has_deliv_addr or has_buyer_addr)
        if key:
            meta = partner_meta[key]
            if row.get("partner_source_id"):
                meta["source_ids"].add(str(row["partner_source_id"]))
            if row.get("partner_phone"):
                meta["phones"].add(str(row["partner_phone"]))
            if row.get("partner_edrpou"):
                meta["edrpous"].add(str(row["partner_edrpou"]))
            if row.get("order_number"):
                meta["orders"].add(str(row["order_number"]))
            if row.get("waybill"):
                meta["waybills"].add(str(row["waybill"]))
            for rcode in (known, reg_code, comb_code):
                if rcode and rcode in REGIONS:
                    meta["region_codes"].add(rcode)
                    meta["places"].add(REGIONS[rcode])
                    meta["places"].add("UA" + rcode)
            for place_obj in (deliv_place, reg_place, comb_place):
                if place_obj:
                    meta["places"].add(place_obj.name)
            for raw_loc in (delivery[0], delivery[1], buyer[0], buyer[1]):
                if raw_loc:
                    meta["places"].add(str(raw_loc))
    for row in web:
        online.record(row["region"], row["city"], row["count"], row["amount"])

    ordered = sorted(
        (dict(id=k, name=names[k], **v) for k, v in buyers.items() if k),
        key=lambda r: (-r["amount"], -r["count"], uk_sort_key(r["name"]), r["id"]),
    )
    if carrier is not None:
        status = dict(status=carrier.status, months=carrier.months)
        if carrier.status == "complete":
            status.update(documents=carrier.documents, **carrier_links)
        linkage["novaPoshta"] = status
    prepped_meta = {}
    for pid, meta in partner_meta.items():
        meta["_search_source_ids"] = " ".join(sorted(meta["source_ids"])) if meta["source_ids"] else ""
        meta["_exact_phones"] = _normalize_phone_set(meta["phones"])
        meta["_exact_edrpous"] = _normalize_edrpou_set(meta["edrpous"])
        meta["_search_waybills"] = " ".join(sorted(meta["waybills"])) if meta["waybills"] else ""
        meta["_search_orders"] = " ".join(sorted(meta["orders"])) if meta["orders"] else ""
        meta["_search_places"] = " ".join(sorted(meta["places"])) if meta["places"] else ""
        prepped_meta[pid] = meta
    return dict(partners=ordered, unlinked=buyers.get(None, bucket()), excluded=invalid,
                documents=regions.report(), registered=registered.report(), online=online.report(),
                combined=combined.report(), documentCounts=breakdown,
                shipmentLinks=dict(linkage, purchasesWithKey=purchases_with_key, senderRegisterConfigured=bool(sender_api_key())),
                _partnerMeta=prepped_meta)


_lock = Lock()
_cache = {}
_carrier_lock = Lock()
_carrier_cache = {}
_supplier_markets = ReportCache(4, ttl=60)


def clear_cache():
    _supplier_markets.clear()
    with _lock:
        _cache.clear()
    with _carrier_lock:
        _carrier_cache.clear()


def log_coverage(year, data):
    for source in ("documents", "registered", "online", "combined"):
        geography = data[source]
        regions = geography["regions"]
        kyiv = next(r for r in regions if r["code"] == "UA32")
        unknown = geography["unknown"]["count"]
        logging.getLogger("gunicorn.error").info(
            "Buyer geography checked (year=%s, source=%s, partners=%s, sales=%s, unknown=%s, "
            "withAddress=%s, places=%s, kyivRegionSales=%s, kyivPlaces=%s, kyivMappedSales=%s)",
            year, source, len(data["partners"]), unknown + sum(r["count"] for r in regions), unknown,
            geography["withAddress"], sum(len(r["settlements"]) for r in regions),
            kyiv["count"], len(kyiv["settlements"]), sum(p["count"] for p in kyiv["settlements"]))
    logging.getLogger("gunicorn.error").info(
        "Shipment links checked (year=%s, purchasesWithKey=%s, ttn=%s, orderNumber=%s, orderRef=%s, ambiguous=%s, mapped=%s, kyivMapped=%s)",
        year, *(data["shipmentLinks"][k] for k in ("purchasesWithKey","ttn","number","ref","ambiguous","mapped")),
        data["shipmentLinks"]["mappedByRegion"].get("UA32",0))


_CONTACT_FORMAT_RE = re.compile(r"[\s+\-().]+")


def _normalize_phone_set(raw_values) -> frozenset[str]:
    forms: set[str] = set()
    for raw in raw_values or ():
        digits = re.sub(r"\D+", "", str(raw))
        if 9 <= len(digits) <= 15:
            forms.add(digits)
            if len(digits) == 12 and digits.startswith("380"):
                forms.add(digits[2:])  # 10-digit local format: 0XXXXXXXXX
            elif len(digits) == 10 and digits.startswith("0"):
                forms.add("38" + digits)  # 12-digit international format: 380XXXXXXXXX
    return frozenset(forms)


def _normalize_edrpou_set(raw_values) -> frozenset[str]:
    forms: set[str] = set()
    for raw in raw_values or ():
        digits = re.sub(r"\D+", "", str(raw))
        if len(digits) in (8, 10):
            forms.add(digits)
    return frozenset(forms)


def _extract_exact_contact_query(search: str) -> str | None:
    """Return digits if the entire search query is a formatted full phone (9-15 digits) or EDRPOU (8/10 digits)."""
    cleaned = _CONTACT_FORMAT_RE.sub("", (search or "").strip())
    if cleaned.isascii() and cleaned.isdigit() and 8 <= len(cleaned) <= 15:
        return cleaned
    return None


def _matches_exact_contact(contact_digits: str | None, meta: dict) -> bool:
    if not contact_digits:
        return False
    edrpous = meta.get("_exact_edrpous")
    if edrpous is None:
        edrpous = _normalize_edrpou_set(meta.get("edrpous"))
    if len(contact_digits) in (8, 10) and contact_digits in edrpous:
        return True
    if len(contact_digits) >= 9:
        phones = meta.get("_exact_phones")
        if phones is None:
            phones = _normalize_phone_set(meta.get("phones"))
        if contact_digits in phones:
            return True
    return False


def _partner_search_fields(partner, meta):
    return [
        (partner.get("name"), 2.4),
        (partner.get("id"), 2.2, True),
        (meta.get("_search_source_ids") if "_search_source_ids" in meta else " ".join(sorted(meta.get("source_ids") or ())), 2.2, True),
        (meta.get("_search_waybills") if "_search_waybills" in meta else " ".join(sorted(meta.get("waybills") or ())), 2.4, True),
        (meta.get("_search_orders") if "_search_orders" in meta else " ".join(sorted(meta.get("orders") or ())), 2.2, True),
        (meta.get("_search_places") if "_search_places" in meta else " ".join(sorted(meta.get("places") or ())), 1.8),
    ]


_year_locks: dict[int, Lock] = {}
_year_refreshing: set[int] = set()
_carrier_year_locks: dict[int, Lock] = {}
_carrier_year_refreshing: set[int] = set()
_markets_swr_executor = ThreadPoolExecutor(max_workers=2, thread_name_prefix="markets-swr")
_STALE_TTL = 3600


def _compute_markets(year, today, include_carrier, products=None):
    started = monotonic()
    cache = _carrier_cache if include_carrier else _cache
    bounds = date(year, 1, 1), min(date(year + 1, 1, 1), today + timedelta(days=1))
    with production() as conn:
        if products is None:
            headers = list(conn.execute(DOCUMENTS, bounds * 3 + bounds[:1]))
            web = list(conn.execute(WEB, bounds))
        else:
            from .suppliers import MATCHING_LINES, line_params
            scoped = DOCUMENTS.replace("d.total,d.day", "supplied.amount AS total,d.day").replace(
                "FROM sales d", "FROM sales d " + MATCHING_LINES)
            headers = list(conn.execute(scoped, bounds * 3 + bounds[:1] + line_params(products)))
            web_sql = WEB.replace("sum(o.total)", "sum(items.amount)").replace("FROM ordering.orders o", """
                FROM ordering.orders o JOIN (
                    SELECT order_id, sum(line_total) AS amount FROM ordering.order_items
                    WHERE product_id = ANY(%s::uuid[]) GROUP BY order_id
                ) items ON items.order_id=o.id""")
            web = list(conn.execute(web_sql, (list(products.ids), *bounds)))
        sales_ready = monotonic()
        shipments = ShipmentIndex.read(conn, headers)
    shipments_ready = monotonic()
    carrier = None
    if include_carrier:
        invoices = (r for r in headers if r["entity_type"] == "invoice" and kind_of(r) == "sale"
                    and not r.get("earlier") and currency_valid(r) and r["count"] > r["invalid"])
        carrier = read_history(year, today, invoices)
    carrier_ready = monotonic()
    data = summarize(headers, web, shipments, carrier)
    finished = monotonic()
    if finished - started >= 1:
        logging.getLogger("gunicorn.error").info(
            "Slow markets sales_ms=%.0f shipments_ms=%.0f carrier_ms=%.0f summarize_ms=%.0f",
            (sales_ready - started) * 1000, (shipments_ready - sales_ready) * 1000,
            (carrier_ready - shipments_ready) * 1000, (finished - carrier_ready) * 1000,
        )
    log_coverage(year, data)
    if carrier is not None and carrier.status == "complete":
        stats = data["shipmentLinks"]["novaPoshta"]
        logging.getLogger("gunicorn.error").info(
            "Nova Poshta register (year=%d, status=%s, months=%d, documents=%d, ttn=%d, "
            "number=%d, ambiguous=%d, kyivAdded=%d, providerCode=%s)", year, carrier.status, carrier.months,
            carrier.documents, stats["ttn"], stats["number"], stats["ambiguous"],
            stats["addedByRegion"].get("UA32", 0), carrier.error_code)
    elif carrier is not None:
        logging.getLogger("gunicorn.error").info("Nova Poshta register (year=%d, status=%s, months=%d, providerCode=%s)",
                                                year, carrier.status, carrier.months, carrier.error_code)
    now_mono = monotonic()
    if products is not None:
        return data
    ttl = 60 if carrier is not None and carrier.status != "complete" else 600
    lock = _carrier_lock if include_carrier else _lock
    with lock:
        if year not in cache and len(cache) >= 8:
            cache.pop(next(iter(cache)))
        cache[year] = (now_mono + ttl, today, data, now_mono + _STALE_TTL)
    return data


def _refresh_markets_bg(year, today, include_carrier):
    lock = _carrier_lock if include_carrier else _lock
    year_locks = _carrier_year_locks if include_carrier else _year_locks
    year_refreshing = _carrier_year_refreshing if include_carrier else _year_refreshing
    with lock:
        key_lock = year_locks.setdefault(year, Lock())
    try:
        with key_lock:
            _compute_markets(year, today, include_carrier)
    except Exception as exc:  # noqa: BLE001 -- preserve stale markets on background error
        logging.getLogger(__name__).warning("Background markets refresh failed (%s)", type(exc).__name__)
    finally:
        with lock:
            year_refreshing.discard(year)


def markets(year, today, page=1, search="", include_carrier=False, sort=None, page_size=DEFAULT_PAGE_SIZE,
            region=None, refresh=False, products=None):
    cache = _carrier_cache if include_carrier else _cache
    lock = _carrier_lock if include_carrier else _lock
    year_locks = _carrier_year_locks if include_carrier else _year_locks
    year_refreshing = _carrier_year_refreshing if include_carrier else _year_refreshing
    now_mono = monotonic()
    data = None
    if products is not None:
        # Only share the annual source. Search, region, sorting and paging are applied below.
        data = _supplier_markets.get_or_build(
            (year, today, include_carrier, products),
            lambda: _compute_markets(year, today, include_carrier, products),
            refresh=refresh,
        )
    with lock:
        item = None if refresh or products is not None else cache.get(year)
        if item and item[1] == today:
            if item[0] > now_mono:
                data = item[2]
            elif len(item) > 3 and item[3] > now_mono:
                if year not in year_refreshing:
                    year_refreshing.add(year)
                    _markets_swr_executor.submit(_refresh_markets_bg, year, today, include_carrier)
                data = item[2]
        if data is None:
            if year not in year_locks and len(year_locks) >= 16:
                for stale_year in list(year_locks):
                    if stale_year not in cache and stale_year not in year_refreshing:
                        year_locks.pop(stale_year, None)
            key_lock = year_locks.setdefault(year, Lock())
    if data is None:
        with key_lock:
            if not refresh:
                with lock:
                    item = cache.get(year)
                    if item and item[1] == today and item[0] > monotonic():
                        data = item[2]
            if data is None:
                data = _compute_markets(year, today, include_carrier)

    partner_meta = data.get("_partnerMeta") or {}
    region_filter = region_code(region) if region and str(region).strip() else None
    contact_digits = _extract_exact_contact_query(search)
    pq = prepare_query(search, max_len=160)

    buyers = []
    scores = {}
    for r in data["partners"]:
        meta = partner_meta.get(r["id"], {})
        if region and str(region).strip():
            codes = meta.get("region_codes") or set()
            if region_filter:
                if region_filter not in codes:
                    continue
            else:
                continue
        if pq is not None:
            if _matches_exact_contact(contact_digits, meta):
                s = 10.0
            else:
                s = score_record(pq, _partner_search_fields(r, meta))
            if s <= 0.0:
                continue
            scores[r["id"]] = s
        buyers.append(r)

    effective_sort = (sort or "").strip().lower() or ("relevance" if pq is not None else "net_desc")
    if effective_sort not in MARKET_SORTS:
        raise ValueError("Невідоме сортування покупців")

    if effective_sort == "relevance":
        buyers.sort(key=lambda r: (-scores.get(r["id"], 0.0), -r["amount"], -r["count"], uk_sort_key(r["name"]), r["id"]))
    elif effective_sort in ("net_asc", "amount_asc"):
        buyers.sort(key=lambda r: (r["amount"], r["count"], uk_sort_key(r["name"]), r["id"]))
    elif effective_sort in ("orders_desc", "count_desc"):
        buyers.sort(key=lambda r: (-r["count"], -r["amount"], uk_sort_key(r["name"]), r["id"]))
    elif effective_sort == "count_asc":
        buyers.sort(key=lambda r: (r["count"], r["amount"], uk_sort_key(r["name"]), r["id"]))
    elif effective_sort == "returns_desc":
        buyers.sort(key=lambda r: (-r["returns"], -r["amount"], uk_sort_key(r["name"]), r["id"]))
    elif effective_sort == "returns_asc":
        buyers.sort(key=lambda r: (r["returns"], r["amount"], uk_sort_key(r["name"]), r["id"]))
    elif effective_sort == "lastpurchase_desc":
        buyers.sort(key=lambda r: (r["lastPurchase"] is None, uk_sort_key(r["name"]), r["id"]))
        buyers.sort(key=lambda r: (r["lastPurchase"] is not None, r["lastPurchase"] or ""), reverse=True)
    elif effective_sort == "lastpurchase_asc":
        buyers.sort(key=lambda r: (r["lastPurchase"] is None, r["lastPurchase"] or "", uk_sort_key(r["name"]), r["id"]))
    elif effective_sort == "name_asc":
        buyers.sort(key=lambda r: (uk_sort_key(r["name"]), -r["amount"], r["id"]))
    elif effective_sort == "name_desc":
        buyers.sort(key=lambda r: (-r["amount"], r["id"]))
        buyers.sort(key=lambda r: uk_sort_key(r["name"]), reverse=True)
    else:  # "net_desc" or "amount_desc"
        buyers.sort(key=lambda r: (-r["amount"], -r["count"], uk_sort_key(r["name"]), r["id"]))

    effective_size = DEFAULT_PAGE_SIZE if page_size is None else max(1, min(MAX_PAGE_SIZE, int(page_size)))
    total_pages = max(1, (len(buyers) + effective_size - 1) // effective_size)
    safe_page = min(max(1, int(page or 1)), total_pages)

    # Strip internal _partnerMeta so no address/contact/phone leaves the service!
    public_data = {k: v for k, v in data.items() if k != "_partnerMeta"}
    return dict(
        public_data,
        year=year,
        through=str(min(today, date(year, 12, 31))),
        partnerCount=len(data["partners"]),
        matches=len(buyers),
        page=safe_page,
        pageSize=effective_size,
        totalPages=total_pages,
        partners=buyers[(safe_page - 1) * effective_size : safe_page * effective_size],
    )
