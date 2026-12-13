"""As-of acquisition prices for dashboard sales, isolated by stock owner and warehouse."""
from bisect import bisect_left
from collections import defaultdict
from datetime import datetime
import json

from .invoices import currency_valid
from .register import ACTIVE, INACTIVE, KINDS, identifier, kind_of, number, sale_line, unit_label
from .source import has_purchase_lines


ORG = "lower(coalesce(d.native_org_id::text, nullif(d.organization_id,''), d.details#>>'{organization,external_id}'))"
STORE = "lower(coalesce(nullif(l#>>'{store,external_id}',''),nullif(l#>>'{store,id}',''),d.native_store_id::text))"
UNIT = """lower(coalesce(nullif(l#>>'{product,unit,external_id}',''),nullif(l#>>'{product,unit,id}',''),
    nullif(l#>>'{product,unit,title}',''), CASE WHEN jsonb_typeof(l#>'{product,unit}') IN ('number','string') THEN l#>>'{product,unit}' END,
    CASE WHEN d.source_account='polivalko-native' THEN 'catalog-base' END))"""
LINES = f"""(SELECT jsonb_agg(jsonb_build_object('quantity',l->'quantity','total',l->'total','cogs_total',l->'cogs_total',
    'store',{STORE},'unit',{UNIT},'product',jsonb_build_object('id',l#>'{{product,id}}','sku',l#>'{{product,sku}}',
    'code',l#>'{{product,code}}','title',l#>'{{product,title}}')))
    FROM jsonb_array_elements(CASE WHEN jsonb_typeof(d.details->'products')='array' THEN d.details->'products' ELSE '[]'::jsonb END) l)"""
PARENTS = f"""
SELECT d.source_account AS account, lower(d.source_id) AS ref, d.entity_type,d.kind,d.status,d.currency,d.total,
       {ORG} AS org, d.day, d.details->>'date' AS stamp,d.details->>'type' AS raw_kind,
       d.details->>'status' AS raw_status,d.details->>'currency_iso' AS raw_currency,{LINES} AS lines
FROM jsonb_to_recordset(%s::jsonb) n(a text,r text) JOIN accounting.documents d
 ON d.source_account=n.a AND lower(d.source_id)=n.r AND d.entity_type IN ('receipt','invoice')
"""
# Console receipts without documents (stockOperation/income) price stock like a purchase invoice.
# Only transfer invoices for requested products and dates. Keep one previous buying day
# per stock key as the opening price, including an unpriced day if its checks failed.
def checked_purchases(document_filter=""):
    return f"""positions AS (
  SELECT d.id,d.number,d.day,d.source_account AS a,{ORG} AS o,{STORE} AS s,
    CASE WHEN nullif(l#>>'{{product,id}}','') IS NOT NULL THEN 'id:'||lower(l#>>'{{product,id}}')
         ELSE 'code:'||lower(l#>>'{{product,code}}') END AS p,{UNIT} AS u,d.details->>'date' AS stamp,
    lower(l#>>'{{product,code}}') AS external_code,coalesce(d.details->>'load','1') AS loaded,d.total,
    accounting.stock_number(l->>'quantity') AS qty,accounting.stock_number(l->>'total') AS amount,
    d.details->>'extra_costs' AS extras
  FROM accounting.documents d CROSS JOIN LATERAL jsonb_array_elements(
    CASE WHEN jsonb_typeof(d.details->'products')='array' THEN d.details->'products' ELSE '[]'::jsonb END) l
  WHERE (d.entity_type,d.kind) IN (('invoice','in'),('stockOperation','income')) AND d.day <= (SELECT max(last_day) FROM needed)
    AND ((d.source_account='polivalko-native' AND d.status='posted') OR (d.source_account<>'polivalko-native'
         AND lower(d.status) IN ('active','активний','активна','posted')
         AND coalesce(lower(d.details->>'status'),'active') IN ('active','активний','активна','posted')
         AND coalesce(lower(d.details->>'type'),'in') IN ('in','2')))
    AND lower(d.currency) IN ('uah','980') AND coalesce(lower(d.details->>'currency_iso'),'uah') IN ('uah','980')
    {document_filter}
), checked AS (
  SELECT positions.*, round(sum(amount) OVER doc,2)=round(total,2)
    AND bool_and(qty IS NOT NULL AND qty>0 AND amount IS NOT NULL AND amount>0) OVER doc
    AND (extras IS NULL OR extras IN ('[]','{{}}') OR accounting.stock_number(extras)=0) AS ok
  FROM positions WINDOW doc AS (PARTITION BY id)
)"""


PURCHASES = """
WITH needed AS (
  SELECT n.*,
         CASE WHEN n.a='polivalko-native' AND n.p ~ '^id:[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
              THEN substring(n.p from 4)::uuid END AS prod_uuid,
         CASE WHEN n.a='polivalko-native' AND n.o ~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
              THEN n.o::uuid END AS org_uuid,
         CASE WHEN n.a='polivalko-native' AND n.s ~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
              THEN n.s::uuid END AS store_uuid
  FROM jsonb_to_recordset(%s::jsonb) AS n(a text,o text,s text,p text,u text,first_day date,last_day date)
), resolved AS (
  SELECT n.*,
         lower(prod.navkolo_id) AS ext_product,
         lower(org_ref.source_id) AS ext_org,
         lower(store_ref.source_id) AS ext_store,
         iu.unit AS catalog_unit
  FROM needed n
  LEFT JOIN catalog.products prod
    ON prod.id=n.prod_uuid
  LEFT JOIN accounting.references org_ref
    ON org_ref.id=n.org_uuid
   AND org_ref.source_account='valko-dntrade' AND org_ref.kind='organization'
  LEFT JOIN accounting.references store_ref
    ON store_ref.id=n.store_uuid
   AND store_ref.source_account='valko-dntrade' AND store_ref.kind='store'
  LEFT JOIN LATERAL (
    SELECT min(lower(trim(l.unit))) AS unit
    FROM accounting.inventory_lines l JOIN accounting.inventory_reports r ON r.id=l.report_id
    WHERE r.source_account='valko-dntrade' AND nullif(trim(l.unit),'') IS NOT NULL
      AND lower(l.code)=substring(lower(prod.navkolo_id) from 14)
    HAVING count(DISTINCT lower(trim(l.unit)))=1
  ) iu ON left(lower(prod.navkolo_id), 13)='dntrade-code:' AND length(prod.navkolo_id)>13
), """ + checked_purchases() + """, matched_direct AS (
  SELECT n.a,n.o,n.s,n.p,n.u,c.a AS src_a,c.u AS src_u,n.catalog_unit,
         c.day,c.stamp,c.id,c.number,c.qty,c.amount,n.first_day,
         c.ok AND (
           c.a=n.a
           OR (
             (eo_id.cnt IS NULL OR (eo_id.cnt=1 AND 'id:'||eo_id.sole_id=n.p))
             AND (eo_code.cnt IS NULL OR (eo_code.cnt=1 AND 'id:'||eo_code.sole_id=n.p))
           )
         ) AS valid
  FROM checked c JOIN resolved n ON c.day<=n.last_day AND (
    (c.a=n.a AND c.o=n.o AND c.s=n.s AND c.p=n.p)
    OR (n.a='polivalko-native' AND c.a='valko-dntrade' AND c.loaded='1'
        AND c.o=n.ext_org AND c.s=n.ext_store
        AND (c.p='id:'||n.ext_product
             OR (nullif(c.external_code,'') IS NOT NULL AND 'dntrade-code:'||c.external_code=n.ext_product)))
  )
  LEFT JOIN LATERAL (
    SELECT count(*) AS cnt, min(lower(id::text)) AS sole_id
    FROM catalog.products WHERE lower(navkolo_id)=substring(c.p from 4)
    HAVING count(*)>0
  ) eo_id ON c.a<>n.a AND left(c.p, 3)='id:'
  LEFT JOIN LATERAL (
    SELECT count(*) AS cnt, min(lower(id::text)) AS sole_id
    FROM catalog.products WHERE lower(navkolo_id)='dntrade-code:'||c.external_code
    HAVING count(*)>0
  ) eo_code ON c.a<>n.a AND nullif(c.external_code,'') IS NOT NULL
), transfer_targets AS (
  SELECT DISTINCT org_uuid, store_uuid, max(last_day) AS max_day
  FROM resolved
  WHERE a='polivalko-native' AND org_uuid IS NOT NULL AND store_uuid IS NOT NULL
  GROUP BY 1, 2
), transfer_lines AS (
  SELECT n.org_uuid, n.store_uuid, d.id, d.number, d.day, d.details->>'date' AS stamp,
         lower(d.native_store_id::text) AS src_s,
         lower(src_ref.source_id) AS src_ext_store,
         'id:'||lower(l#>>'{product,id}') AS p,
         sum(accounting.stock_number(l->>'quantity')) AS qty
  FROM transfer_targets n
  JOIN accounting.documents d
    ON d.source_account='polivalko-native'
   AND d.entity_type='stockOperation' AND d.kind='transfer' AND d.status='posted'
   AND d.native_org_id=n.org_uuid AND d.native_target_store_id=n.store_uuid
   AND d.day<=n.max_day
  LEFT JOIN accounting.references src_ref
    ON src_ref.id=d.native_store_id AND src_ref.source_account='valko-dntrade' AND src_ref.kind='store'
  CROSS JOIN LATERAL jsonb_array_elements(
    CASE WHEN jsonb_typeof(d.details->'products')='array' THEN d.details->'products' ELSE '[]'::jsonb END) l
  WHERE accounting.stock_number(l->>'quantity')>0
  GROUP BY n.org_uuid, n.store_uuid, d.id, d.number, d.day, d.details->>'date',
           lower(d.native_store_id::text), lower(src_ref.source_id), 'id:'||lower(l#>>'{product,id}')
), transfers AS (
  SELECT n.a,n.o,n.s,n.p,n.u,n.catalog_unit,n.first_day,n.ext_org,n.ext_product,
         tl.id,tl.number,tl.day,tl.stamp,tl.src_s,tl.src_ext_store,tl.qty
  FROM resolved n
  JOIN transfer_lines tl
    ON n.a='polivalko-native' AND tl.org_uuid=n.org_uuid AND tl.store_uuid=n.store_uuid
   AND tl.p=n.p AND tl.day<=n.last_day
), transfer_priced AS (
  SELECT t.a,t.o,t.s,t.p,t.u,src.src_a,src.src_u,t.catalog_unit,
         t.day,t.stamp,t.id,t.number,t.qty,
         CASE WHEN src.valid AND src.src_qty>0 THEN t.qty * (src.src_amount / src.src_qty) END AS amount,
         t.first_day,src.valid,src.src_day,src.src_qty,src.src_amount
  FROM transfers t
  JOIN LATERAL (
    SELECT c.a AS src_a,c.u AS src_u,max(c.day) AS src_day,
           bool_and(c.ok AND (
             c.a='polivalko-native'
             OR (
               (eo_id.cnt IS NULL OR (eo_id.cnt=1 AND 'id:'||eo_id.sole_id=t.p))
               AND (eo_code.cnt IS NULL OR (eo_code.cnt=1 AND 'id:'||eo_code.sole_id=t.p))
             )
           )) AS valid,
           sum(c.qty) AS src_qty,sum(c.amount) AS src_amount
    FROM (
      SELECT c.a,c.u,c.p,c.external_code,c.day,c.ok,c.qty,c.amount,max(c.day) OVER (PARTITION BY c.a,c.u) AS latest_day
      FROM checked c
      WHERE c.day<=t.day AND (
        (c.a='polivalko-native' AND c.o=t.o AND c.s=t.src_s AND c.p=t.p)
        OR (c.a='valko-dntrade' AND c.loaded='1' AND c.o=t.ext_org AND c.s=t.src_ext_store
            AND (c.p='id:'||t.ext_product
                 OR (nullif(c.external_code,'') IS NOT NULL AND 'dntrade-code:'||c.external_code=t.ext_product)))
      )
    ) c
    LEFT JOIN LATERAL (
      SELECT count(*) AS cnt, min(lower(id::text)) AS sole_id
      FROM catalog.products WHERE lower(navkolo_id)=substring(c.p from 4)
      HAVING count(*)>0
    ) eo_id ON c.a<>'polivalko-native' AND left(c.p, 3)='id:'
    LEFT JOIN LATERAL (
      SELECT count(*) AS cnt, min(lower(id::text)) AS sole_id
      FROM catalog.products WHERE lower(navkolo_id)='dntrade-code:'||c.external_code
      HAVING count(*)>0
    ) eo_code ON c.a<>'polivalko-native' AND nullif(c.external_code,'') IS NOT NULL
    WHERE c.day=c.latest_day
    GROUP BY c.a,c.u
  ) src ON true
), combined AS (
  SELECT a,o,s,p,u,src_a,src_u,catalog_unit,day,stamp,id,number,qty,amount,first_day,valid,
         NULL::date AS src_day,NULL::numeric AS src_qty,NULL::numeric AS src_amount FROM matched_direct
  UNION ALL
  SELECT a,o,s,p,u,src_a,src_u,catalog_unit,day,stamp,id,number,qty,amount,first_day,valid,
         src_day,src_qty,src_amount FROM transfer_priced
), matched AS (
  SELECT *,max(day) FILTER (WHERE day<first_day) OVER (PARTITION BY a,o,s,p,u,src_a,src_u) AS prior_day
  FROM combined
)
SELECT a,o,s,p,u,src_a,src_u,catalog_unit,day,stamp,id::text AS id,number,sum(qty) AS qty,
       CASE WHEN bool_and(coalesce(valid,false)) THEN sum(amount) END AS amount,
       src_day,src_qty,src_amount
FROM matched WHERE day>=first_day OR day=prior_day
GROUP BY a,o,s,p,u,src_a,src_u,catalog_unit,day,stamp,id,number,src_day,src_qty,src_amount
ORDER BY a,o,s,p,u,day,id
"""

PURCHASES_PROJECTED = """
WITH needed AS (
  SELECT n.*,
         CASE WHEN n.a='polivalko-native' AND n.p ~ '^id:[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
              THEN substring(n.p from 4)::uuid END AS prod_uuid,
         CASE WHEN n.a='polivalko-native' AND n.o ~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
              THEN n.o::uuid END AS org_uuid,
         CASE WHEN n.a='polivalko-native' AND n.s ~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
              THEN n.s::uuid END AS store_uuid
  FROM jsonb_to_recordset(%s::jsonb) AS n(a text,o text,s text,p text,u text,first_day date,last_day date)
), resolved AS (
  SELECT n.*,
         lower(prod.navkolo_id) AS ext_product,
         lower(org_ref.source_id) AS ext_org,
         lower(store_ref.source_id) AS ext_store,
         iu.unit AS catalog_unit
  FROM needed n
  LEFT JOIN catalog.products prod
    ON prod.id=n.prod_uuid
  LEFT JOIN accounting.references org_ref
    ON org_ref.id=n.org_uuid
   AND org_ref.source_account='valko-dntrade' AND org_ref.kind='organization'
  LEFT JOIN accounting.references store_ref
    ON store_ref.id=n.store_uuid
   AND store_ref.source_account='valko-dntrade' AND store_ref.kind='store'
  LEFT JOIN LATERAL (
    SELECT min(lower(trim(l.unit))) AS unit
    FROM accounting.inventory_lines l JOIN accounting.inventory_reports r ON r.id=l.report_id
    WHERE r.source_account='valko-dntrade' AND nullif(trim(l.unit),'') IS NOT NULL
      AND lower(l.code)=substring(lower(prod.navkolo_id) from 14)
    HAVING count(DISTINCT lower(trim(l.unit)))=1
  ) iu ON left(lower(prod.navkolo_id), 13)='dntrade-code:' AND length(prod.navkolo_id)>13
), matched_direct_raw AS (
  SELECT n.a,n.o,n.s,n.p,n.u,n.catalog_unit,n.first_day,
         c.source_account AS src_a,c.unit_key AS src_u,c.product_key AS src_p,c.external_code,
         c.day,c.doc_stamp AS stamp,c.document_id AS id,c.doc_number AS number,c.qty,c.amount,c.cost_ok AS ok
  FROM resolved n
  JOIN accounting.purchase_lines c
    ON c.cost_eligible AND c.uah
   AND c.source_account=n.a AND c.org_key=n.o AND c.store_key=n.s AND c.product_key=n.p
   AND c.day<=n.last_day
  UNION ALL
  SELECT n.a,n.o,n.s,n.p,n.u,n.catalog_unit,n.first_day,
         c.source_account AS src_a,c.unit_key AS src_u,c.product_key AS src_p,c.external_code,
         c.day,c.doc_stamp AS stamp,c.document_id AS id,c.doc_number AS number,c.qty,c.amount,c.cost_ok AS ok
  FROM resolved n
  JOIN accounting.purchase_lines c
    ON n.a='polivalko-native' AND n.ext_product IS NOT NULL
   AND c.cost_eligible AND c.uah
   AND c.source_account='valko-dntrade' AND c.loaded='1'
   AND c.org_key=n.ext_org AND c.store_key=n.ext_store
   AND c.product_key='id:'||n.ext_product
   AND c.day<=n.last_day
  UNION ALL
  SELECT n.a,n.o,n.s,n.p,n.u,n.catalog_unit,n.first_day,
         c.source_account AS src_a,c.unit_key AS src_u,c.product_key AS src_p,c.external_code,
         c.day,c.doc_stamp AS stamp,c.document_id AS id,c.doc_number AS number,c.qty,c.amount,c.cost_ok AS ok
  FROM resolved n
  JOIN accounting.purchase_lines c
    ON n.a='polivalko-native' AND left(n.ext_product, 13)='dntrade-code:' AND length(n.ext_product)>13
   AND c.cost_eligible AND c.uah
   AND c.source_account='valko-dntrade' AND c.loaded='1'
   AND c.org_key=n.ext_org AND c.store_key=n.ext_store
   AND nullif(c.external_code,'') IS NOT NULL
   AND c.external_code=substring(n.ext_product from 14)
   AND c.product_key IS DISTINCT FROM 'id:'||n.ext_product
   AND c.day<=n.last_day
), matched_direct AS (
  SELECT m.a,m.o,m.s,m.p,m.u,m.src_a,m.src_u,m.catalog_unit,
         m.day,m.stamp,m.id,m.number,m.qty,m.amount,m.first_day,
         m.ok AND (
           m.src_a=m.a
           OR (
             (eo_id.cnt IS NULL OR (eo_id.cnt=1 AND 'id:'||eo_id.sole_id=m.p))
             AND (eo_code.cnt IS NULL OR (eo_code.cnt=1 AND 'id:'||eo_code.sole_id=m.p))
           )
         ) AS valid
  FROM matched_direct_raw m
  LEFT JOIN LATERAL (
    SELECT count(*) AS cnt, min(lower(id::text)) AS sole_id
    FROM catalog.products WHERE lower(navkolo_id)=substring(m.src_p from 4)
    HAVING count(*)>0
  ) eo_id ON m.src_a<>m.a AND left(m.src_p, 3)='id:'
  LEFT JOIN LATERAL (
    SELECT count(*) AS cnt, min(lower(id::text)) AS sole_id
    FROM catalog.products WHERE lower(navkolo_id)='dntrade-code:'||m.external_code
    HAVING count(*)>0
  ) eo_code ON m.src_a<>m.a AND nullif(m.external_code,'') IS NOT NULL
), transfer_targets AS (
  SELECT DISTINCT org_uuid, store_uuid, max(last_day) AS max_day
  FROM resolved
  WHERE a='polivalko-native' AND org_uuid IS NOT NULL AND store_uuid IS NOT NULL
  GROUP BY 1, 2
), transfer_lines AS (
  SELECT n.org_uuid, n.store_uuid, d.id, d.number, d.day, d.details->>'date' AS stamp,
         lower(d.native_store_id::text) AS src_s,
         lower(src_ref.source_id) AS src_ext_store,
         'id:'||lower(l#>>'{product,id}') AS p,
         sum(accounting.stock_number(l->>'quantity')) AS qty
  FROM transfer_targets n
  JOIN accounting.documents d
    ON d.source_account='polivalko-native'
   AND d.entity_type='stockOperation' AND d.kind='transfer' AND d.status='posted'
   AND d.native_org_id=n.org_uuid AND d.native_target_store_id=n.store_uuid
   AND d.day<=n.max_day
  LEFT JOIN accounting.references src_ref
    ON src_ref.id=d.native_store_id AND src_ref.source_account='valko-dntrade' AND src_ref.kind='store'
  CROSS JOIN LATERAL jsonb_array_elements(
    CASE WHEN jsonb_typeof(d.details->'products')='array' THEN d.details->'products' ELSE '[]'::jsonb END) l
  WHERE accounting.stock_number(l->>'quantity')>0
  GROUP BY n.org_uuid, n.store_uuid, d.id, d.number, d.day, d.details->>'date',
           lower(d.native_store_id::text), lower(src_ref.source_id), 'id:'||lower(l#>>'{product,id}')
), transfers AS (
  SELECT n.a,n.o,n.s,n.p,n.u,n.catalog_unit,n.first_day,n.ext_org,n.ext_product,
         tl.id,tl.number,tl.day,tl.stamp,tl.src_s,tl.src_ext_store,tl.qty
  FROM resolved n
  JOIN transfer_lines tl
    ON n.a='polivalko-native' AND tl.org_uuid=n.org_uuid AND tl.store_uuid=n.store_uuid
   AND tl.p=n.p AND tl.day<=n.last_day
), transfer_priced AS (
  SELECT t.a,t.o,t.s,t.p,t.u,src.src_a,src.src_u,t.catalog_unit,
         t.day,t.stamp,t.id,t.number,t.qty,
         CASE WHEN src.valid AND src.src_qty>0 THEN t.qty * (src.src_amount / src.src_qty) END AS amount,
         t.first_day,src.valid,src.src_day,src.src_qty,src.src_amount
  FROM transfers t
  JOIN LATERAL (
    SELECT c.a AS src_a,c.u AS src_u,max(c.day) AS src_day,
           bool_and(c.ok AND (
             c.a='polivalko-native'
             OR (
               (eo_id.cnt IS NULL OR (eo_id.cnt=1 AND 'id:'||eo_id.sole_id=t.p))
               AND (eo_code.cnt IS NULL OR (eo_code.cnt=1 AND 'id:'||eo_code.sole_id=t.p))
             )
           )) AS valid,
           sum(c.qty) AS src_qty,sum(c.amount) AS src_amount
    FROM (
      SELECT s.a,s.u,s.p,s.external_code,s.day,s.ok,s.qty,s.amount,max(s.day) OVER (PARTITION BY s.a,s.u) AS latest_day
      FROM (
        SELECT c.source_account AS a,c.unit_key AS u,c.product_key AS p,c.external_code,c.day,c.cost_ok AS ok,c.qty,c.amount
        FROM accounting.purchase_lines c
        WHERE c.cost_eligible AND c.uah
          AND c.source_account='polivalko-native' AND c.org_key=t.o AND c.store_key=t.src_s AND c.product_key=t.p
          AND c.day<=t.day
        UNION ALL
        SELECT c.source_account AS a,c.unit_key AS u,c.product_key AS p,c.external_code,c.day,c.cost_ok AS ok,c.qty,c.amount
        FROM accounting.purchase_lines c
        WHERE t.ext_product IS NOT NULL AND c.cost_eligible AND c.uah
          AND c.source_account='valko-dntrade' AND c.loaded='1'
          AND c.org_key=t.ext_org AND c.store_key=t.src_ext_store AND c.product_key='id:'||t.ext_product
          AND c.day<=t.day
        UNION ALL
        SELECT c.source_account AS a,c.unit_key AS u,c.product_key AS p,c.external_code,c.day,c.cost_ok AS ok,c.qty,c.amount
        FROM accounting.purchase_lines c
        WHERE left(t.ext_product, 13)='dntrade-code:' AND length(t.ext_product)>13
          AND c.cost_eligible AND c.uah
          AND c.source_account='valko-dntrade' AND c.loaded='1'
          AND c.org_key=t.ext_org AND c.store_key=t.src_ext_store
          AND nullif(c.external_code,'') IS NOT NULL
          AND c.external_code=substring(t.ext_product from 14)
          AND c.product_key IS DISTINCT FROM 'id:'||t.ext_product
          AND c.day<=t.day
      ) s
    ) c
    LEFT JOIN LATERAL (
      SELECT count(*) AS cnt, min(lower(id::text)) AS sole_id
      FROM catalog.products WHERE lower(navkolo_id)=substring(c.p from 4)
      HAVING count(*)>0
    ) eo_id ON c.a<>'polivalko-native' AND left(c.p, 3)='id:'
    LEFT JOIN LATERAL (
      SELECT count(*) AS cnt, min(lower(id::text)) AS sole_id
      FROM catalog.products WHERE lower(navkolo_id)='dntrade-code:'||c.external_code
      HAVING count(*)>0
    ) eo_code ON c.a<>'polivalko-native' AND nullif(c.external_code,'') IS NOT NULL
    WHERE c.day=c.latest_day
    GROUP BY c.a,c.u
  ) src ON true
), combined AS (
  SELECT a,o,s,p,u,src_a,src_u,catalog_unit,day,stamp,id,number,qty,amount,first_day,valid,
         NULL::date AS src_day,NULL::numeric AS src_qty,NULL::numeric AS src_amount FROM matched_direct
  UNION ALL
  SELECT a,o,s,p,u,src_a,src_u,catalog_unit,day,stamp,id,number,qty,amount,first_day,valid,
         src_day,src_qty,src_amount FROM transfer_priced
), matched AS (
  SELECT *,max(day) FILTER (WHERE day<first_day) OVER (PARTITION BY a,o,s,p,u,src_a,src_u) AS prior_day
  FROM combined
)
SELECT a,o,s,p,u,src_a,src_u,catalog_unit,day,stamp,id::text AS id,number,sum(qty) AS qty,
       CASE WHEN bool_and(coalesce(valid,false)) THEN sum(amount) END AS amount,
       src_day,src_qty,src_amount
FROM matched WHERE day>=first_day OR day=prior_day
GROUP BY a,o,s,p,u,src_a,src_u,catalog_unit,day,stamp,id,number,src_day,src_qty,src_amount
ORDER BY a,o,s,p,u,day,id
"""


def direct_cost(line):
    cost = number(line.get("cogs_total"))
    return cost if cost is not None and cost != 0 else None


def canonical_kind(value):
    clean = "".join(ch for ch in identifier(value) if ch.isalnum())
    if not clean:
        return ""
    for kind, aliases in KINDS.items():
        if clean in aliases:
            return kind
    return clean


def product_key(line):
    product = line.get("product")
    if isinstance(product, dict):
        for field in ("id", "code"):
            value = identifier(product.get(field))
            if value:
                return field + ":" + value
    return None


def stock_key(doc, line):
    return (doc["account"], identifier(doc.get("org")), identifier(line.get("store")),
            product_key(line), unit_label(identifier(line.get("unit"))))


def timestamp(raw, day):
    """The moment of a document, to order documents of one day. The stamp is the shop's clock as written."""
    if not raw:
        return None
    try:
        dt = datetime.fromisoformat(raw)
        if dt.tzinfo and dt.date() == day:
            return dt
    except (ValueError, TypeError):
        pass
    return None


class PurchaseBook:
    def __init__(self, purchases):
        rows = list(purchases)
        bridged_units = defaultdict(set)
        for row in rows:
            src_a = row.get("src_a")
            if src_a and src_a != row["a"]:
                key = row["a"], row["o"], row["s"], row["p"], unit_label(identifier(row["u"]))
                receipt_unit = unit_label(identifier(row.get("src_u")))
                if receipt_unit:
                    bridged_units[key].add(receipt_unit)
        self.groups = defaultdict(lambda: defaultdict(list))
        transfers = defaultdict(list)
        for row in rows:
            u = unit_label(identifier(row["u"]))
            key = row["a"], row["o"], row["s"], row["p"], u
            src_a = row.get("src_a")
            src_u = row.get("src_u")
            if src_a is not None and src_a != row["a"]:
                receipt_unit = unit_label(identifier(src_u))
                cat_unit = unit_label(identifier(row.get("catalog_unit")))
                if cat_unit:
                    if receipt_unit != cat_unit:
                        continue
                else:
                    units = bridged_units[key]
                    if not units or not receipt_unit:
                        continue
                    if len(units) > 1:
                        row = dict(row, amount=None)
            elif src_u is not None and unit_label(identifier(src_u)) != u:
                continue
            if row.get("src_day") is not None:
                transfers[key, row["day"], row["id"]].append(row)
            else:
                self.groups[key][row["day"]].append(row)
        for (key, day, _), candidates in transfers.items():
            # A transfer can match candidate source purchases across accounts or raw unit keys;
            # value it from the single newest eligible source purchase day, not a mix of older dates.
            latest_src = max(r["src_day"] for r in candidates)
            best = [r for r in candidates if r["src_day"] == latest_src]
            first = best[0]
            if any(r["amount"] is None or r["amount"] <= 0 or not r["qty"] or r["qty"] <= 0 for r in best):
                self.groups[key][day].append(dict(first, amount=None))
            elif len(best) == 1:
                self.groups[key][day].append(first)
            elif all(r.get("src_qty") and r["src_qty"] > 0 and r.get("src_amount") is not None for r in best):
                unit_cost = sum(r["src_amount"] for r in best) / sum(r["src_qty"] for r in best)
                self.groups[key][day].append(dict(first, amount=first["qty"] * unit_cost))
            else:
                unit_cost = sum(r["amount"] for r in best) / sum(r["qty"] for r in best)
                self.groups[key][day].append(dict(first, amount=first["qty"] * unit_cost))
        self.days = {key: sorted(groups) for key, groups in self.groups.items()}
        self._day_prices = {}
        self._day_stamps = {}

    def _prior_day_price(self, key, day):
        cache_key = (key, day)
        cached = self._day_prices.get(cache_key)
        if cached is not None:
            return cached
        receipts = self.groups[key][day]
        if any(p["amount"] is None or p["amount"] <= 0 or not p["qty"] or p["qty"] <= 0 for p in receipts):
            result = (None, ())
        else:
            day_str = str(day)
            unit_cost = sum(p["amount"] for p in receipts) / sum(p["qty"] for p in receipts)
            refs = tuple((p["id"], p["number"], day_str) for p in receipts)
            result = (unit_cost, refs)
        self._day_prices[cache_key] = result
        return result

    def _same_day_stamps(self, key, day, purchases):
        cache_key = (key, day)
        cached = self._day_stamps.get(cache_key)
        if cached is not None:
            return cached
        parsed = tuple((p, timestamp(p["stamp"], day)) for p in purchases)
        self._day_stamps[cache_key] = parsed
        return parsed

    def cost(self, doc, line, qty):
        key = stock_key(doc, line)
        days = self.days.get(key)
        if not days:
            return None, ()
        day = doc["day"]
        groups = self.groups[key]
        same_day = groups.get(day)
        if same_day:
            moment = timestamp(doc.get("stamp"), day)
            if moment:
                receipts = [p for p, posted in self._same_day_stamps(key, day, same_day) if posted and posted < moment]
                if receipts:
                    if any(p["amount"] is None or p["amount"] <= 0 or not p["qty"] or p["qty"] <= 0 for p in receipts):
                        return None, ()
                    unit_cost = sum(p["amount"] for p in receipts) / sum(p["qty"] for p in receipts)
                    day_str = str(day)
                    return qty * unit_cost, tuple((p["id"], p["number"], day_str) for p in receipts)
        index = bisect_left(days, day) - 1
        if index < 0:
            return None, ()
        unit_cost, refs = self._prior_day_price(key, days[index])
        if unit_cost is None:
            return None, ()
        return qty * unit_cost, refs


def original_sale(row):
    if not currency_valid(row):
        return False
    if row["entity_type"] == "receipt":
        if row.get("account") == "polivalko-native":
            return kind_of(row) == "receipt"
        return (canonical_kind(row["kind"]) == "receipt" and identifier(row["status"]) in ACTIVE | {"posted"}
                and identifier(row.get("raw_status")) not in INACTIVE)
    return kind_of(row) == "sale"


def reconcile_original(doc):
    lines = doc["lines"] or []
    parsed = [sale_line(line, False) for line in lines]
    return parsed and all(parsed) and sum(p[-1] for p in parsed) == number(doc["total"])


def before_return(parent, refund):
    if parent["day"] != refund["day"]:
        return parent["day"] < refund["day"]
    original = timestamp(parent.get("stamp"), parent["day"])
    returned = timestamp(refund.get("stamp"), refund["day"])
    return not original or not returned or original <= returned


def return_cost(parent, line, qty, book):
    key = product_key(line), unit_label(identifier(line.get("unit")))
    if not all(key):
        return None, ()
    portions = []
    sources = set()
    for original in parent["lines"]:
        if (product_key(original), unit_label(identifier(original.get("unit")))) != key:
            continue
        sold = number(original["quantity"])
        cost = direct_cost(original)
        if cost is None:
            cost, refs = book.cost(parent, original, sold)
            sources.update(refs)
        if cost is None or cost <= 0:
            return None, ()
        portions.append((sold, cost))
    sold = sum(q for q, _ in portions)
    if qty > sold or not sold:
        return None, ()
    if qty < sold and len({c/q for q,c in portions}) != 1:
        return None, ()
    return sum(c for _,c in portions) * qty / sold, tuple(sorted(sources))


def enrich_costs(conn, rows, start):
    sales, refunds = [], []
    for doc in rows:
        if doc["day"] < start or not doc["lines"]:
            continue
        kind = "receipt" if doc["entity_type"] == "receipt" else kind_of(doc)
        if kind in ("receipt", "sale"):
            sales.append(doc)
        elif kind == "return":
            refunds.append(doc)
    refs = {(d["account"], identifier(d.get("parent"))) for d in refunds if identifier(d.get("parent"))}
    parents = defaultdict(list)
    if refs:
        for row in conn.execute(PARENTS, (json.dumps([dict(a=a,r=r) for a,r in refs]),)):
            if original_sale(row) and reconcile_original(row):
                parents[row["account"], row["ref"]].append(row)
    valuation_docs = sales + [p for candidates in parents.values() for p in candidates]
    ranges = {}
    for doc in valuation_docs:
        for line in doc["lines"]:
            if not isinstance(line, dict) or direct_cost(line) is not None:
                continue
            key = stock_key(doc,line)
            if all(key):
                first, last = ranges.get(key,(doc["day"],doc["day"]))
                ranges[key] = min(first,doc["day"]), max(last,doc["day"])
    needs = [dict(a=a,o=o,s=s,p=p,u=u,first_day=str(first),last_day=str(last))
             for (a,o,s,p,u),(first,last) in ranges.items()]
    purchases_sql = PURCHASES_PROJECTED if has_purchase_lines(conn) else PURCHASES
    book = PurchaseBook(conn.execute(purchases_sql, (json.dumps(needs),)) if needs else [])
    for doc in sales + refunds:
        refund = doc["entity_type"] == "customerReturn" or kind_of(doc) == "return"
        parent = None
        if refund:
            parent_kind = canonical_kind(doc.get("parent_kind"))
            candidates = [p for p in parents[doc["account"], identifier(doc.get("parent"))]
                          if before_return(p,doc) and doc.get("org") and p.get("org") == doc["org"]
                          and (not parent_kind or parent_kind in (canonical_kind(p["kind"]), identifier(p.get("entity_type"))))]
            if len(candidates) == 1:
                parent = candidates[0]
        for line in doc["lines"]:
            if not isinstance(line,dict) or direct_cost(line) is not None:
                continue
            qty = number(line.get("quantity"))
            if not qty or (not refund and qty < 0):
                continue
            if refund and parent is None:
                continue
            cost, sources = return_cost(parent,line,abs(qty),book) if refund else book.cost(doc,line,qty)
            if cost is not None:
                line["derived_cost"], line["purchase_sources"] = cost, sources
