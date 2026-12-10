"""Rank available products from repeat purchases and the shop's seasonal basket mix."""
from collections import Counter
from datetime import timedelta
from threading import Lock
from time import monotonic

from .invoices import BODY_ACTIVE, BODY_IN_HRYVNIA, PARENT_BODY_ACTIVE, PARENT_REF
from .register import identifier
from .search_utils import uk_sort_key


# A receipt attached to a posted sales invoice describes the same sale.
SALES = """
    lower(btrim(d.status)) IN ('active','активна','активний','posted')
    AND lower(btrim(d.currency)) IN ('980','uah') AND BODY_ACTIVE AND BODY_IN_HRYVNIA
    AND ((d.entity_type='invoice' AND lower(btrim(d.kind)) IN ('out','3','sale','salesinvoice','outgoinginvoice','видаткова накладна','видаткованакладна')
          AND coalesce(lower(btrim(d.details->>'type')),'out') IN ('out','3','sale','salesinvoice','outgoinginvoice','видаткова накладна','видаткованакладна'))
      OR (d.entity_type='receipt' AND lower(btrim(d.kind)) IN ('cash','6','receipt','salereceipt','salebyreceipt','продаж по чеку','продажа по чеку','продажпочеку','продажапочеку')
          AND (
            (nullif(btrim(d.parent_ref),'') IS NULL AND (d.details IS NULL OR NOT (d.details ? 'parent_document')))
            OR NOT EXISTS (
              SELECT 1 FROM accounting.documents i WHERE i.source_account=d.source_account
                AND lower(i.source_id)=lower(PARENT_REF) AND i.entity_type='invoice'
                AND lower(btrim(i.kind)) IN ('out','3','sale','salesinvoice','outgoinginvoice','видаткова накладна','видаткованакладна')
                AND lower(btrim(i.status)) IN ('active','активна','активний','posted') AND PARENT_BODY_ACTIVE)))
      OR ((d.entity_type='customerReturn' AND lower(btrim(coalesce(d.kind,'back'))) IN ('back','7','return','customerreturn','поверненнятовару'))
          OR (d.entity_type='invoice' AND lower(btrim(d.kind)) IN ('back','7','return','customerreturn','поверненнятовару'))))
""".replace("PARENT_REF", PARENT_REF).replace("PARENT_BODY_ACTIVE", PARENT_BODY_ACTIVE).replace("BODY_ACTIVE", BODY_ACTIVE).replace("BODY_IN_HRYVNIA", BODY_IN_HRYVNIA)
_PERSONAL_DOCS = """
    WITH partner_refs AS MATERIALIZED (
        SELECT source_account, lower(source_id) AS ref
        FROM accounting.partners
        WHERE source_id IS NOT NULL
        GROUP BY source_account, lower(source_id)
        HAVING count(*) = 1 AND (array_agg(coalesce(merged_into, id)))[1] = %s::uuid
    ), documents AS (
        SELECT d.id,d.source_account,d.details,d.day,true AS personal,
               CASE WHEN d.entity_type='customerReturn' OR lower(d.kind) IN ('back','7','return','customerreturn')
                    THEN -1 ELSE 1 END AS sign
        FROM accounting.documents d
        WHERE d.native_partner_id=%s::uuid AND d.day BETWEEN %s AND %s AND """ + SALES + """
        UNION ALL
        SELECT d.id,d.source_account,d.details,d.day,true AS personal,
               CASE WHEN d.entity_type='customerReturn' OR lower(d.kind) IN ('back','7','return','customerreturn')
                    THEN -1 ELSE 1 END AS sign
        FROM partner_refs pr
        JOIN accounting.documents d
          ON d.native_partner_id IS NULL AND d.source_account=pr.source_account AND lower(d.partner_ref)=pr.ref
        WHERE d.day BETWEEN %s AND %s AND """ + SALES + """
    )"""
_BASKETS_TAIL = """
    , baskets AS (
        SELECT DISTINCT d.id,d.day,d.personal,d.sign,v.ref
        FROM documents d CROSS JOIN LATERAL jsonb_array_elements(
            CASE WHEN jsonb_typeof(d.details->'products')='array' THEN d.details->'products' ELSE '[]'::jsonb END
        ) AS item
        CROSS JOIN LATERAL (
            SELECT lower(item#>>'{product,id}') AS ref WHERE d.source_account='polivalko-native'
            UNION ALL
            SELECT 'dntrade-code:'||lower(item#>>'{product,code}')
            WHERE d.source_account='valko-dntrade' AND nullif(item#>>'{product,code}','') IS NOT NULL
            UNION ALL
            SELECT lower(item#>>'{product,id}')
            WHERE d.source_account='valko-dntrade' AND nullif(item#>>'{product,id}','') IS NOT NULL
        ) v
    )
"""
PERSONAL_HISTORY = _PERSONAL_DOCS + _BASKETS_TAIL + """
SELECT ref,
       greatest(0, coalesce(sum(sign), 0))::int AS purchases,
       max(day) FILTER (WHERE sign > 0) AS last_day,
       greatest(0::float8, coalesce(sum(sign * power(0.5::float8,(%s::date-day)/180.0)), 0)) AS weight
FROM baskets WHERE nullif(ref,'') IS NOT NULL GROUP BY ref
"""
SEASONAL_HISTORY = """
WITH documents AS (
    SELECT d.id,d.source_account,d.details,d.day,false AS personal,
           CASE WHEN d.entity_type='customerReturn' OR lower(d.kind) IN ('back','7','return','customerreturn')
                THEN -1 ELSE 1 END AS sign
    FROM accounting.documents d WHERE ((d.day >= %s AND d.day < %s) OR (d.day >= %s AND d.day < %s))
      AND """ + SALES + """
)""" + _BASKETS_TAIL + """
SELECT ref,
       greatest(0, coalesce(sum(sign), 0))::int AS seasonal
FROM baskets WHERE nullif(ref,'') IS NOT NULL GROUP BY ref
"""
HISTORY = _PERSONAL_DOCS[:-5] + """
        UNION ALL
        SELECT d.id,d.source_account,d.details,d.day,false AS personal,
               CASE WHEN d.entity_type='customerReturn' OR lower(d.kind) IN ('back','7','return','customerreturn')
                    THEN -1 ELSE 1 END AS sign
        FROM accounting.documents d WHERE ((d.day >= %s AND d.day < %s) OR (d.day >= %s AND d.day < %s))
          AND """ + SALES + """
    )""" + _BASKETS_TAIL + """
SELECT ref,
       greatest(0, coalesce(sum(sign) FILTER (WHERE personal), 0))::int AS purchases,
       max(day) FILTER (WHERE personal AND sign > 0) AS last_day,
       greatest(0::float8, coalesce(sum(sign * power(0.5::float8,(%s::date-day)/180.0)) FILTER (WHERE personal), 0)) AS weight,
       greatest(0, coalesce(sum(sign) FILTER (WHERE NOT personal), 0))::int AS seasonal
FROM baskets WHERE nullif(ref,'') IS NOT NULL GROUP BY ref
"""
CATALOG = """
WITH RECURSIVE cat_tree AS (
    SELECT id, name, parent_id, ARRAY[name::text] AS ancestors
    FROM catalog.categories WHERE parent_id IS NULL
    UNION ALL
    SELECT c.id, c.name, c.parent_id, ct.ancestors || c.name::text
    FROM catalog.categories c JOIN cat_tree ct ON c.parent_id = ct.id
    WHERE NOT (c.name::text = ANY(ct.ancestors))
)
SELECT p.id::text,p.navkolo_id,p.name,p.sku,c.name AS category,price.amount AS price,
       s.quantity-s.reserved_quantity AS available
FROM catalog.products p JOIN catalog.product_prices price ON price.product_id=p.id
JOIN catalog.product_stock s ON s.product_id=p.id JOIN catalog.categories c ON c.id=p.category_id
LEFT JOIN cat_tree ct ON ct.id=c.id
WHERE NOT p.is_archived AND price.amount>0 AND s.quantity-s.reserved_quantity>0
  AND (NOT %s OR c.name IN ('Hunter','Irritec','Капельний полив','Труби/Фумка/Крани','Шланги')
       OR ct.ancestors && ARRAY['Hunter','Irritec','Капельний полив','Труби/Фумка/Крани','Шланги']::text[])
"""


def season_window(today, years_ago):
    first = today.replace(year=today.year-years_ago, month=today.month, day=1)
    return first, (first + timedelta(days=32)).replace(day=1)


_seasonal_lock = Lock()
_seasonal_cache: tuple | None = None
_SEASONAL_TTL = 900.0


def clear_cache():
    global _seasonal_cache
    with _seasonal_lock:
        _seasonal_cache = None


def _seasonal_counts(conn, today):
    global _seasonal_cache
    now = monotonic()
    with _seasonal_lock:
        if _seasonal_cache is not None and _seasonal_cache[0] == today and _seasonal_cache[1] > now:
            return _seasonal_cache[2]
    rows = conn.execute(SEASONAL_HISTORY, (*season_window(today, 1), *season_window(today, 2)))
    counts = {row["ref"]: row["seasonal"] for row in rows}
    with _seasonal_lock:
        _seasonal_cache = (today, monotonic() + _SEASONAL_TTL, counts)
    return counts


def recommendations(conn, partner, focus, today):
    since = today - timedelta(days=730)
    personal = conn.execute(PERSONAL_HISTORY, (partner, partner, since, today, since, today, today))
    seasonal = _seasonal_counts(conn, today)
    merged = {}
    for ref, count in seasonal.items():
        merged[ref] = dict(ref=ref, purchases=0, last_day=None, weight=0.0, seasonal=count)
    for row in personal:
        ref = row["ref"]
        merged[ref] = dict(
            ref=ref,
            purchases=row["purchases"],
            last_day=row["last_day"],
            weight=row["weight"],
            seasonal=seasonal.get(ref, 0),
        )
    catalog = conn.execute(CATALOG, (focus == "irrigation",))
    return rank(catalog, merged, today)


def rank(catalog, history, today):
    history_index = {}
    for ref, row in history.items():
        key = identifier(ref)
        if key:
            history_index[key] = row
    items = []
    categories = Counter()
    for product in catalog:
        refs = {identifier(product["id"]), identifier(product.get("navkolo_id"))} - {""}
        rows = [history_index[ref] for ref in refs if ref in history_index]
        purchases = max(0, sum(row["purchases"] for row in rows))
        weight = max(0.0, sum(float(row["weight"] or 0) for row in rows)) if purchases > 0 else 0.0
        categories[product["category"]] += weight
        seasonal = max(0, sum(row["seasonal"] for row in rows))
        last = max((row["last_day"] for row in rows if row["last_day"]), default=None) if purchases > 0 else None
        item = {key: value for key, value in product.items() if key != "navkolo_id"}
        item.update(purchases=purchases, seasonal=seasonal)
        reasons = []
        if last:
            reasons.append(f"Документів продажу клієнту за два роки — {purchases}. Остання покупка {last:%d.%m.%Y}.")
        if seasonal:
            reasons.append(f"Документів магазину з цим товаром за {today:%m}.{today.year-2} і {today:%m}.{today.year-1} — {seasonal}.")
        item["reason"] = " ".join(reasons)
        items.append((item, weight))
    # Smooth the time-decayed personal counts with three equivalent observations
    # distributed by seasonal frequency, favouring categories the buyer has used.
    personal_total = sum(categories.values())
    def prior(item):
        affinity = categories[item["category"]] / personal_total if personal_total else 0
        return item["seasonal"] * (1 + affinity)
    prior_total = sum(prior(item) for item, _ in items)
    scored = []
    for item, weight in items:
        item["related"] = categories[item["category"]] > 0
        score = weight + (3 * prior(item) / prior_total if prior_total else 0)
        if score:
            scored.append((score, item))
    if scored:
        scored.sort(key=lambda entry: (-entry[0], uk_sort_key(entry[1].get("name")), entry[1]["id"]))
        return "statistics", [item for _, item in scored[:3]]
    fallback = sorted((item for item, _ in items), key=lambda item: (uk_sort_key(item.get("name")), item["id"]))[:3]
    for item in fallback:
        item["reason"] = "Доступна позиція каталогу. Даних для статистичної рекомендації бракує."
    return "catalog", fallback
