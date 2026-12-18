import json
import logging
import os
import re
import socket
from contextlib import contextmanager
from decimal import Decimal
from functools import partial
from ipaddress import ip_address
from pathlib import Path
from threading import Lock
from time import monotonic

try:
    import simplejson as _fast_json
except ImportError:  # pragma: no cover -- fallback for minimal test environments without simplejson
    _fast_json = None


def _loads_decimal(text):
    if _fast_json is not None:
        return _fast_json.loads(text, use_decimal=True)
    return json.loads(text, parse_float=Decimal)

try:
    import psycopg
    from psycopg.conninfo import conninfo_to_dict
    from psycopg.rows import dict_row
    from psycopg.types.json import set_json_loads
except ImportError:  # pragma: no cover -- fallback for minimal environments without psycopg
    class _MissingPsycopg:
        @staticmethod
        def connect(*args, **kwargs):
            raise RuntimeError("psycopg is required for direct PostgreSQL connections")

    psycopg = _MissingPsycopg()
    dict_row = None

    def set_json_loads(*args, **kwargs):
        return None

    _CONNINFO_PAIR_RE = re.compile(r"([a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*(?:'((?:\\.|[^'])*)'|(\S+))")

    def conninfo_to_dict(conninfo):
        result = {}
        pos = 0
        text = conninfo.strip()
        while pos < len(text):
            while pos < len(text) and text[pos].isspace():
                pos += 1
            if pos >= len(text):
                break
            match = _CONNINFO_PAIR_RE.match(text, pos)
            if not match:
                raise ValueError("Invalid libpq connection string")
            key = match.group(1)
            val = match.group(2).replace("\\'", "'").replace("\\\\", "\\") if match.group(2) is not None else match.group(3)
            result[key] = val
            pos = match.end()
        return result


_NEON_HOST_RE = re.compile(r"^(?=.{1,253}$)(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+neon\.tech$")


def hosted():
    return bool(os.environ.get("ANALYTICS_PRODUCTION_PROJECT"))


_target_lock = Lock()
_target_cache: tuple | None = None
_TARGET_CACHE_TTL = 60.0
_purchase_lines_lock = Lock()
_purchase_lines_conns: set[int] = set()
_supplier_link_conns: set[int] = set()


def has_supplier_links(conn) -> bool:
    with _purchase_lines_lock:
        return id(conn) in _supplier_link_conns


def has_purchase_lines(conn) -> bool:
    if conn is None:
        return False
    with _purchase_lines_lock:
        return id(conn) in _purchase_lines_conns


def _target_env_key():
    pg_items = tuple(sorted((k, v) for k, v in os.environ.items() if k.startswith("PG")))
    if hosted():
        return (
            "hosted",
            os.environ.get("ANALYTICS_PRODUCTION_PROJECT"),
            os.environ.get("VERCEL_ENV"),
            os.environ.get("VERCEL_PROJECT_ID"),
            pg_items,
            id(socket.getaddrinfo),
        )
    dsn_file = os.environ.get("PRODUCTION_ANALYTICS_DSN_FILE", "")
    try:
        mtime = os.path.getmtime(dsn_file) if dsn_file else None
    except OSError:
        mtime = None
    return (
        "direct",
        os.environ.get("PRODUCTION_ANALYTICS_HOST"),
        os.environ.get("PRODUCTION_ANALYTICS_DATABASE"),
        os.environ.get("PRODUCTION_ANALYTICS_CLUSTER_ID"),
        dsn_file,
        mtime,
        pg_items,
        id(socket.getaddrinfo),
    )


def target():
    global _target_cache
    env_key = _target_env_key()
    now = monotonic()
    with _target_lock:
        if _target_cache is not None and _target_cache[0] == env_key and _target_cache[1] > now:
            return dict(_target_cache[2])
    if hosted():
        if (os.environ.get("VERCEL_ENV") != "production"
                or os.environ.get("VERCEL_PROJECT_ID") != os.environ["ANALYTICS_PRODUCTION_PROJECT"]):
            raise ValueError("Підключення дозволено лише в робочому проєкті")
        host = os.environ["PGHOST_UNPOOLED"].strip().lower()
        database = os.environ["PGDATABASE"].strip()
        if not _NEON_HOST_RE.match(host):
            raise ValueError("Невідомий сервер основної інтеграції")
        config = dict(host=host, dbname=database, user=os.environ["PGUSER"],
                      password=os.environ["PGPASSWORD"], port="5432", sslmode="verify-full",
                      sslrootcert="/etc/ssl/certs/ca-certificates.crt")
        platform_vars = {"PGHOST_UNPOOLED", "PGHOST", "PGDATABASE", "PGUSER", "PGPASSWORD", "PGPORT", "PGSSLMODE"}
    else:
        host = os.environ["PRODUCTION_ANALYTICS_HOST"].strip().lower()
        database = os.environ["PRODUCTION_ANALYTICS_DATABASE"].strip()
        dsn = Path(os.environ["PRODUCTION_ANALYTICS_DSN_FILE"]).read_text().strip()
        config = conninfo_to_dict(dsn)
        platform_vars = set()
    # Pin both identities separately from the secret. Never inherit a service,
    # socket, alternate endpoint, or libpq environment override.
    allowed = {"host", "port", "dbname", "user", "password", "sslmode", "sslrootcert", "sslcert", "sslkey"}
    if (
        not host
        or not database
        or not config.get("user")
        or set(config) - allowed
        or config.get("host", "").lower() != host
        or config.get("dbname") != database
        or any(c in host for c in ",/\\")
        or host == "localhost"
        or host.endswith(".localhost")
        or host in {"host.docker.internal", "gateway.docker.internal"}
        or any(key.startswith("PG") and key not in platform_vars for key in os.environ)
    ):
        raise ValueError("Некоректне основне підключення")
    config.setdefault("sslmode", "verify-full")
    cluster = os.environ.get("PRODUCTION_ANALYTICS_CLUSTER_ID", "").strip()
    internal = host == "production-analytics-postgres"
    if internal and not (cluster.isascii() and cluster.isdigit() and len(cluster) <= 20):
        raise ValueError("Вкажіть ідентифікатор основного кластера PostgreSQL")
    if config["sslmode"] not in {"verify-full", "verify-ca"} and not (
        internal and config["sslmode"] == "disable"
    ):
        raise ValueError("Основне підключення потребує TLS із перевіркою сертифіката")
    if config["sslmode"] == "verify-full":
        config.setdefault("sslrootcert", "system")
    addresses = list(
        dict.fromkeys(
            a[4][0] for a in socket.getaddrinfo(host, config.get("port", 5432), type=socket.SOCK_STREAM)
        )
    )
    for value in addresses:
        ip = ip_address(value)
        ip = getattr(ip, "ipv4_mapped", None) or ip
        if ip.is_loopback or ip.is_unspecified or ip.is_link_local or ip.is_multicast:
            raise ValueError("Локальне підключення заборонено")
    connection = dict(
        config,
        host=",".join([host] * len(addresses)),
        hostaddr=",".join(addresses),
        connect_timeout=12,
        application_name="polivalko-business-analytics",
    )
    if not hosted():
        connection["options"] = "-c default_transaction_read_only=on -c statement_timeout=120000 -c lock_timeout=3000"
    with _target_lock:
        _target_cache = (env_key, monotonic() + _TARGET_CACHE_TTL, dict(connection))
    return connection


@contextmanager
def production():
    settings = target()
    is_hosted = hosted()
    if is_hosted:
        from .neon import connect
        connection = connect(settings)
    else:
        connection = psycopg.connect(**settings, row_factory=dict_row)
    with connection as conn:
        database = os.environ["PGDATABASE" if is_hosted else "PRODUCTION_ANALYTICS_DATABASE"]
        cluster = os.environ.get("PRODUCTION_ANALYTICS_CLUSTER_ID", "").strip()
        # Pool checkout starts a fresh transaction. A previous rollback also reverts SET,
        # so verify the active transaction rather than trusting a cached session flag.
        if not is_hosted:
            set_json_loads(_loads_decimal, conn)
        conn.execute("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ, READ ONLY")
        if is_hosted:
            check = conn.execute(
                "SELECT set_config('statement_timeout', '120s', true), "
                "set_config('lock_timeout', '3s', true), "
                "current_database() AS db, current_setting('transaction_read_only') AS ro, "
                "(to_regclass('accounting.purchase_lines') IS NOT NULL) AS has_pl, "
                "(to_regclass('accounting.product_supplier_links') IS NOT NULL) AS has_links"
            ).fetchone()
        else:
            check = conn.execute(
                "SELECT current_database() AS db, current_setting('transaction_read_only') AS ro, "
                "(to_regclass('accounting.purchase_lines') IS NOT NULL) AS has_pl, "
                "(to_regclass('accounting.product_supplier_links') IS NOT NULL) AS has_links"
            ).fetchone()
        if check["db"] != database or check["ro"] != "on":
            raise RuntimeError("Не вдалося підтвердити основне підключення")
        if cluster:
            identity = conn.execute(
                "SELECT system_identifier::text AS id FROM pg_catalog.pg_control_system()"
            ).fetchone()
            if identity["id"] != cluster:
                raise RuntimeError("Ідентифікатор основного кластера не збігається")
        has_pl = bool(check.get("has_pl"))
        conn_id = id(conn)
        with _purchase_lines_lock:
            if has_pl:
                _purchase_lines_conns.add(conn_id)
            if check.get("has_links"):
                _supplier_link_conns.add(conn_id)
        try:
            yield conn
        finally:
            with _purchase_lines_lock:
                _purchase_lines_conns.discard(conn_id)
                _supplier_link_conns.discard(conn_id)


def archived_rows(conn, query, params, *, limit=128):
    # Page on the (day, id) index inside the caller's repeatable-read
    # transaction. Each statement releases its execution memory before the next.
    after = ()
    fetch_seconds = 0.0
    while True:
        seek = " AND (r.day, r.id) > (%s::date, %s::uuid)" if after else ""
        started = monotonic()
        batch = conn.execute(query.replace("/*seek*/", seek), (*params, *after, limit)).fetchall()
        fetch_seconds += monotonic() - started
        for row in batch:
            payload = row.pop("payload")
            if isinstance(payload, str):
                payload = _loads_decimal(payload)
            payload = payload if isinstance(payload, dict) else {}
            if "raw" in payload and isinstance(payload["raw"], dict):
                envelope, raw = payload, payload["raw"]
            else:
                envelope, raw = {}, payload
            partner_raw = raw.get("partner")
            partner_title = row.get("partner_title") or (
                partner_raw.get("title") if isinstance(partner_raw, dict) else None
            )
            delivery_raw = raw.get("delivery")
            ttn = (
                raw.get("delivery_ttn")
                or (delivery_raw.get("delivery_ttn") if isinstance(delivery_raw, dict) else None)
                or raw.get("ttn")
                or raw.get("tracking_number")
            )
            yield dict(row, code=envelope.get("providerTypeCode"), requested=envelope.get("requestedStatus"),
                       raw_status=raw.get("status"), raw_kind=raw.get("type"), external=raw.get("external_id"),
                       client=raw.get("client_external_id"), raw_currency=raw.get("currency_iso"),
                       number=str(raw["number"]) if raw.get("number") is not None else None,
                       parent_document=raw.get("parent_document"),
                       partner_title=partner_title,
                       ttn=ttn,
                       products=None if row["entity"] == "order" else raw.get("products"))
        if len(batch) < limit:
            # Only time database reads and decoding, not work done by the consumer.
            if fetch_seconds >= 1:
                logging.getLogger("gunicorn.error").info("Slow archive archive_fetch_ms=%.0f", fetch_seconds * 1000)
            return
        after = (batch[-1]["day"], batch[-1]["id"])


INVENTORY_UNITS = """
LEFT JOIN (
    SELECT 'dntrade-code:' || lower(l.code) AS navkolo_id, min(lower(trim(l.unit))) AS unit
    FROM accounting.inventory_lines l JOIN accounting.inventory_reports r ON r.id=l.report_id
    WHERE r.source_account='valko-dntrade' AND nullif(trim(l.unit),'') IS NOT NULL
    GROUP BY lower(l.code) HAVING count(DISTINCT lower(trim(l.unit)))=1
) u ON u.navkolo_id=lower(p.navkolo_id)
"""
CATEGORIES = "SELECT id::text AS id, name, parent_id::text AS parent_id FROM catalog.categories"
CATALOG = """
SELECT p.id::text AS id, p.navkolo_id, p.sku, coalesce(nullif(p.display_name,''),p.name) AS name,
       p.name AS catalog_name, p.brand, p.variant_group, p.variant_label,
       p.category_id::text AS category, c.name AS category_name, c.parent_id::text AS category_parent_id, u.unit
FROM catalog.products p LEFT JOIN catalog.categories c ON c.id=p.category_id
""" + INVENTORY_UNITS
REFERENCES = (
    "SELECT id::text, source_account AS account, kind, source_id AS ref, title FROM accounting.references"
)
def non_sale_invoice_filter(alias=""):
    """SQL predicate dropping known non-sale invoice kinds (e.g. purchases, stocktakes) when body/envelope agrees."""
    p = f"{alias}." if alias else ""
    return (
        f"NOT ({p}entity_type='invoice' "
        f"AND lower(btrim(coalesce({p}kind,''))) IN ("
        "'in','2','order','17','18','start','comming','inventarization','move','writeoff','correct','back_from_provider'"
        ") "
        f"AND lower(btrim(coalesce({p}details->>'type',''))) NOT IN ("
        "'3','6','7','out','cash','back','sale','receipt','return','salesinvoice','outgoinginvoice',"
        "'salereceipt','salebyreceipt','customerreturn','видаткованакладна','видаткова накладна',"
        "'продажпочеку','продаж по чеку','продажапочеку','продажа по чеку','поверненнятовару','повернення товару'"
        ") "
        f"AND {p}details->'raw' IS NULL)"
    )


_ARCHIVE_PAYLOAD = """CASE WHEN r.details IS NULL THEN NULL WHEN r.details ? 'raw' THEN r.details
WHEN r.entity_type='order' THEN jsonb_build_object(
    'external_id', r.details->'external_id',
    'client_external_id', r.details->'client_external_id'
)
ELSE jsonb_build_object(
    'status', r.details->'status',
    'type', r.details->'type',
    'external_id', r.details->'external_id',
    'client_external_id', r.details->'client_external_id',
    'currency_iso', r.details->'currency_iso',
    'number', r.details->'number',
    'parent_document', r.details->'parent_document',
    'partner', CASE WHEN jsonb_typeof(r.details->'partner')='object'
                    THEN jsonb_build_object('title', r.details#>'{partner,title}') END,
    'delivery_ttn', r.details->'delivery_ttn',
    'delivery', CASE WHEN jsonb_typeof(r.details->'delivery')='object'
                     THEN jsonb_build_object('delivery_ttn', r.details#>'{delivery,delivery_ttn}') END,
    'ttn', r.details->'ttn',
    'tracking_number', r.details->'tracking_number',
    'products', CASE WHEN r.entity_type<>'order' AND jsonb_typeof(r.details->'products')='array' THEN (
        SELECT coalesce(jsonb_agg(CASE WHEN jsonb_typeof(l)='object' THEN jsonb_build_object(
            'quantity', l->'quantity',
            'total', l->'total',
            'cogs_total', l->'cogs_total',
            'store', l->'store',
            'unit', l->'unit',
            'product', CASE WHEN jsonb_typeof(l->'product')='object' THEN jsonb_build_object(
                'id', l#>'{product,id}',
                'code', l#>'{product,code}',
                'sku', l#>'{product,sku}',
                'title', l#>'{product,title}',
                'unit', l#>'{product,unit}'
            ) ELSE l->'product' END
        ) ELSE l END), '[]'::jsonb)
        FROM jsonb_array_elements(r.details->'products') l
    ) END
) END"""

# Read imported documents directly from accounting.documents.
# The day of a document is the date written in it. DNTrade marks the shop's own clock
# time as UTC: reading the stamp as an instant would move late-evening documents to the next day.
_ARCHIVE_INACTIVE_STATUSES = (
    "'canceled','cancelled','deactivated','deleted','draft','inactive',"
    "'видалена','видалений','деактивована','деактивований','чернетка'"
)
# Apply the keyset and limit before projecting lines. The empty JSONB path
# returns the original value, detoasted once for all fields in the outer query.
# Keep the outer order explicit: the last key becomes the next page cursor.
ARCHIVE_SQL = (
    "SELECT r.id::text, r.source_account AS account, r.source_id AS ref, r.entity_type AS entity,\n"
    "       r.day AS day, r.kind AS kind, r.status, r.currency, r.total, r.store_ids, r.organization_id AS org,\n"
    f"       r.parent_ref AS parent, r.partner_title, {_ARCHIVE_PAYLOAD} AS payload\n"
    "FROM (\n"
    "    SELECT r.id, r.source_account, r.source_id, r.entity_type, r.day, r.kind, r.status, r.currency,\n"
    "           r.total, r.store_ids, r.organization_id, r.parent_ref, r.partner_title, r.details #> '{}' AS details\n"
    "    FROM accounting.documents r\n"
    "    WHERE r.native_partner_id IS NULL AND r.entity_type IN ('invoice','receipt','customerReturn','order')\n"
    f"      AND (r.entity_type='order' OR lower(btrim(coalesce(r.status,''))) NOT IN ({_ARCHIVE_INACTIVE_STATUSES}))\n"
    f"      AND {non_sale_invoice_filter('r')} AND DAY_FILTER /*seek*/\n"
    "    ORDER BY r.day, r.id LIMIT %s\n"
    ") r ORDER BY r.day, r.id"
)
ARCHIVE = ARCHIVE_SQL.replace("DAY_FILTER", "r.day <= %s")
NATIVE = """
SELECT id::text, source_account AS account,source_id AS ref,entity_type AS entity,day,kind,status,currency,total,
       native_org_id::text AS org, ARRAY[native_store_id::text] AS store_ids,
       coalesce(nullif(parent_ref,''), CASE WHEN details->>'origin'='pos' AND kind='out' THEN nullif(details#>>'{pos,orderId}','') END) AS parent,
       CASE WHEN details->>'origin'='pos' THEN nullif(details#>>'{pos,orderId}','') END AS pos_order,
       number, partner_title,
       coalesce(nullif(details->>'delivery_ttn',''),nullif(details#>>'{delivery,delivery_ttn}',''),nullif(details->>'ttn','')) AS ttn,
       details->'products' AS products
FROM accounting.documents WHERE native_partner_id IS NOT NULL AND kind IN ('out','customerReturn') AND status='posted' AND day <= %s
"""
WEB = """
SELECT o.id::text AS order_id, o.number AS number, o.navkolo_order_ref AS upstream,
       (o.created_at AT TIME ZONE 'Europe/Kyiv')::date AS day, i.product_id::text AS product,
       i.name, i.sku, i.quantity, i.line_total AS total, sh.org_id::text AS org, sh.store_id::text AS store,
       o.id::text AS id, false AS refund, NULL::boolean AS return_to_stock
FROM ordering.orders o JOIN ordering.order_items i ON i.order_id=o.id
LEFT JOIN accounting.order_shipments sh ON sh.order_id=o.id AND sh.product_id=i.product_id
WHERE (o.status IN ('Confirmed','Paid','Shipped','ReadyForPickup','Completed')
    OR (o.status='Cancelled' AND EXISTS (SELECT 1 FROM ordering.order_status_changes h WHERE h.order_id=o.id AND h."to"='Paid')
        AND EXISTS (SELECT 1 FROM ordering.order_refunds r JOIN ordering.order_refund_lines l ON r.id=l.refund_id
                    WHERE r.order_id=o.id AND r.status='Succeeded')))
  AND o.created_at < ((%s::date + 1)::timestamp AT TIME ZONE 'Europe/Kyiv')
UNION ALL
SELECT o.id::text, o.number, o.navkolo_order_ref,(r.completed_at AT TIME ZONE 'Europe/Kyiv')::date,
       i.product_id::text,i.name,i.sku,l.quantity,l.amount,sh.org_id::text,sh.store_id::text,r.id::text,true,
       r.return_to_stock
FROM ordering.order_refunds r JOIN ordering.orders o ON o.id=r.order_id
JOIN ordering.order_refund_lines l ON l.refund_id=r.id JOIN ordering.order_items i ON i.id=l.order_item_id
LEFT JOIN accounting.order_shipments sh ON sh.order_id=o.id AND sh.product_id=i.product_id
WHERE r.status='Succeeded'
  AND (o.status IN ('Confirmed','Paid','Shipped','ReadyForPickup','Completed')
       OR (o.status='Cancelled' AND EXISTS (SELECT 1 FROM ordering.order_status_changes h WHERE h.order_id=o.id AND h."to"='Paid')))
  AND r.completed_at < ((%s::date + 1)::timestamp AT TIME ZONE 'Europe/Kyiv')
"""
COST_EVENTS = """
SELECT d.native_org_id::text AS org,COALESCE(m.store_id,d.native_store_id)::text AS store,m.product_id::text AS product,
       d.day,d.id::text AS doc,d.kind AS kind,m.delta,m.resulting_quantity AS balance,
       CASE WHEN d.kind IN ('in','income') AND lower(d.currency) IN ('uah','980') THEN
        (SELECT sum((x->>'total')::numeric) FROM jsonb_array_elements(
          CASE WHEN jsonb_typeof(d.details->'products')='array' THEN d.details->'products' ELSE '[]'::jsonb END) x
         WHERE x#>>'{product,id}'=m.product_id::text) END AS purchase,
       extract(epoch FROM m.recorded_at) AS recorded_at
FROM accounting.stock_movements m JOIN accounting.documents d ON d.id=m.document_id
WHERE d.status='posted' AND NOT m.is_reversal AND d.day<=%s
UNION ALL
SELECT org_id::text,store_id::text,product_id::text,(posted_at AT TIME ZONE 'Europe/Kyiv')::date,
       order_id::text,'order',-quantity,balance,NULL::numeric,extract(epoch FROM posted_at) FROM accounting.order_shipments
WHERE posted_at < ((%s::date + 1)::timestamp AT TIME ZONE 'Europe/Kyiv')
UNION ALL
SELECT org_id::text,store_id::text,product_id::text,(posted_at AT TIME ZONE 'Europe/Kyiv')::date,
       order_id::text,'orderReturn',quantity,balance,NULL::numeric,extract(epoch FROM posted_at) FROM accounting.order_returns
WHERE posted_at < ((%s::date + 1)::timestamp AT TIME ZONE 'Europe/Kyiv')
"""
COST_EVENTS_PROJECTED = """
SELECT d.native_org_id::text AS org,COALESCE(m.store_id,d.native_store_id)::text AS store,m.product_id::text AS product,
       d.day,d.id::text AS doc,d.kind AS kind,m.delta,m.resulting_quantity AS balance,
       CASE WHEN d.kind IN ('in','income') AND lower(d.currency) IN ('uah','980') THEN
         CASE WHEN d.source_account='polivalko-native' AND (d.entity_type, d.kind) IN (('invoice','in'),('stockOperation','income'))
           THEN (SELECT sum(pl.amount) FROM accounting.purchase_lines pl
                 WHERE pl.document_id=m.document_id AND pl.product_ref=lower(m.product_id::text))
           ELSE (SELECT sum((x->>'total')::numeric) FROM jsonb_array_elements(
             CASE WHEN jsonb_typeof(d.details->'products')='array' THEN d.details->'products' ELSE '[]'::jsonb END) x
            WHERE x#>>'{product,id}'=m.product_id::text)
         END
       END AS purchase,
       extract(epoch FROM m.recorded_at) AS recorded_at
FROM accounting.stock_movements m JOIN accounting.documents d ON d.id=m.document_id
WHERE d.status='posted' AND NOT m.is_reversal AND d.day<=%s
UNION ALL
SELECT org_id::text,store_id::text,product_id::text,(posted_at AT TIME ZONE 'Europe/Kyiv')::date,
       order_id::text,'order',-quantity,balance,NULL::numeric,extract(epoch FROM posted_at) FROM accounting.order_shipments
WHERE posted_at < ((%s::date + 1)::timestamp AT TIME ZONE 'Europe/Kyiv')
UNION ALL
SELECT org_id::text,store_id::text,product_id::text,(posted_at AT TIME ZONE 'Europe/Kyiv')::date,
       order_id::text,'orderReturn',quantity,balance,NULL::numeric,extract(epoch FROM posted_at) FROM accounting.order_returns
WHERE posted_at < ((%s::date + 1)::timestamp AT TIME ZONE 'Europe/Kyiv')
"""
STOCK = """
SELECT w.org_id::text AS org, w.store_id::text AS store, w.product_id::text AS product,
       w.quantity, coalesce(s.reserved_quantity,0) AS reserved
FROM accounting.warehouse_stock w LEFT JOIN catalog.product_stock s
  ON (s.warehouse_org_id,s.warehouse_store_id,s.product_id)=(w.org_id,w.store_id,w.product_id)
"""
# The balance stored with a movement is the balance at the moment the document was posted, and a
# document can be dated earlier than it was posted. Several documents can also move one product on
# the same day, and their stored balances cannot be put in order. The balance at the end of a day is
# therefore rebuilt from quantities alone: opening stock plus every change dated up to that day.
# The rebuilt ledger is trusted only if it ends at the current stock. Otherwise the stored balances
# decide, as before: a day counts as the start of an outage only if every balance that day was zero.
STOCK_MOVEMENTS = """
WITH movements AS (
 SELECT d.native_org_id AS org,COALESCE(m.store_id,d.native_store_id) AS store,m.product_id AS product,d.day,
        m.resulting_quantity AS balance,m.delta AS change
 FROM accounting.stock_movements m JOIN accounting.documents d ON d.id=m.document_id
 WHERE d.status='posted' AND NOT m.is_reversal
 UNION ALL SELECT org_id,store_id,product_id,(posted_at AT TIME ZONE 'Europe/Kyiv')::date,balance,-quantity
 FROM accounting.order_shipments
 UNION ALL SELECT org_id,store_id,product_id,(posted_at AT TIME ZONE 'Europe/Kyiv')::date,balance,quantity
 FROM accounting.order_returns
 UNION ALL SELECT org_id,store_id,product_id,day,quantity,quantity FROM accounting.stock_openings
)
"""
OUTAGES = STOCK_MOVEMENTS + """, daily AS (
 SELECT org,store,product,day,min(balance) AS minimum,max(balance) AS maximum,sum(change) AS change
 FROM movements GROUP BY org,store,product,day
), ledger AS (
 SELECT l.*,sum(l.change) OVER (PARTITION BY l.org,l.store,l.product ORDER BY l.day) AS closing,
        sum(l.change) OVER (PARTITION BY l.org,l.store,l.product)=w.quantity AS verified
 FROM daily l LEFT JOIN accounting.warehouse_stock w
   ON (w.org_id,w.store_id,w.product_id)=(l.org,l.store,l.product)
), spans AS (
 SELECT *,lead(day,1,%s::date+1) OVER (PARTITION BY org,store,product ORDER BY day) AS next_day,
        CASE WHEN verified THEN closing<=0 ELSE maximum=0 END AS sold_out
 FROM ledger WHERE day<=%s
)
SELECT org::text,store::text,product::text,greatest(day,%s::date-1092) AS day,
       CASE WHEN sold_out THEN next_day-1 ELSE day END AS through
FROM spans WHERE (minimum=0 OR sold_out) AND (CASE WHEN sold_out THEN next_day-1 ELSE day END)>=%s::date-1092
"""


def read_register(as_of):
    from .register import reconcile

    started = monotonic()
    with production() as conn:
        connected = monotonic()
        categories_rows = conn.execute(CATEGORIES).fetchall()
        catalog = conn.execute(CATALOG).fetchall()
        refs = conn.execute(REFERENCES).fetchall()
        native = conn.execute(NATIVE, (as_of,)).fetchall()
        from itertools import chain

        inputs_ready = monotonic()
        source = reconcile(chain(archived_rows(conn, ARCHIVE, (as_of,), limit=3000), native),
                           conn.execute(WEB, (as_of, as_of)), catalog, refs, as_of,
                           categories_rows=categories_rows)
        reconciled = monotonic()
        source["stocks"] = conn.execute(STOCK).fetchall()
        stocked = {s["product"] for s in source["stocks"]}
        source["stockMeta"] = {p["id"]: p for p in catalog if p["id"] in stocked}
        source["outages"] = [
            dict(row, day=str(row["day"]), through=str(row["through"]))
            for row in conn.execute(OUTAGES, (as_of,) * 4)
        ]
        from .register import apply_inventory_cost

        stocks_ready = monotonic()
        cost_sql = COST_EVENTS_PROJECTED if has_purchase_lines(conn) else COST_EVENTS
        apply_inventory_cost(source["facts"], conn.execute(cost_sql, (as_of, as_of, as_of)))
    finished = monotonic()
    if finished - started >= 1:
        logging.getLogger("gunicorn.error").info(
            "Slow register connect_ms=%.0f inputs_ms=%.0f archive_and_reconcile_ms=%.0f stock_ms=%.0f cost_and_close_ms=%.0f",
            (connected - started) * 1000, (inputs_ready - connected) * 1000, (reconciled - inputs_ready) * 1000,
            (stocks_ready - reconciled) * 1000, (finished - stocks_ready) * 1000,
        )
    return source
