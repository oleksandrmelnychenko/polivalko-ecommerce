import gzip
import hmac
import logging
import os
import tempfile
from concurrent.futures import ThreadPoolExecutor
from datetime import date, datetime, timedelta
from decimal import Decimal
from pathlib import Path
from threading import Event, Lock, Thread
from time import monotonic
from urllib.parse import parse_qs

try:
    import simplejson as json
except ImportError:  # pragma: no cover -- fallback for minimal test environments without simplejson
    import json as _stdlib_json

    def _encode_fallback(value):
        if isinstance(value, Decimal):
            if not value.is_finite():
                raise ValueError("Non-finite JSON number")
            return format(value, "f")
        if value is None or isinstance(value, (bool, int, float, str)):
            return _stdlib_json.dumps(value, ensure_ascii=False, allow_nan=False)
        if isinstance(value, dict):
            items = (f"{_stdlib_json.dumps(str(k), ensure_ascii=False)}:{_encode_fallback(v)}" for k, v in value.items())
            return "{" + ",".join(items) + "}"
        if isinstance(value, (list, tuple)):
            return "[" + ",".join(_encode_fallback(v) for v in value) + "]"
        return _stdlib_json.dumps(value, ensure_ascii=False, allow_nan=False)

    class _JsonCompat:
        @staticmethod
        def dumps(obj, *args, **kwargs):
            return _encode_fallback(obj)

        @staticmethod
        def dump(obj, fp, *args, **kwargs):
            fp.write(_encode_fallback(obj))

        @staticmethod
        def loads(s, *args, use_decimal=False, **kwargs):
            if use_decimal:
                kwargs.setdefault("parse_float", Decimal)
            return _stdlib_json.loads(s, *args, **kwargs)

        @staticmethod
        def load(fp, *args, use_decimal=False, **kwargs):
            if use_decimal:
                kwargs.setdefault("parse_float", Decimal)
            return _stdlib_json.load(fp, *args, **kwargs)

    json = _JsonCompat()

from .customer_recommendations import clear_cache as clear_recommendations_cache, customer_recommendations
from .recommendation_results import recommendation_results

from .forecast import VERSION, build_models
from . import suppliers
from .reports import window
from .yoy_tree import supplier_cutoff
from .winter import season_bounds
from .register import KYIV
from .reports import DOCUMENT_SORTS, FORECAST_SORTS, REPORT_SORTS, clear_cache as clear_reports_cache, documents, forecasts, policy_key, report
from .source import hosted, read_register
from .invoices import clear_cache as clear_years_cache, read_year, report_year, report_years
from .dashboard import cached_dashboard, clear_cache as clear_dashboard_cache, dashboard, dashboard_range, summary_only
from .stock_turnover import (
    COVER_OPTIONS,
    DEFAULT_COVER_DAYS,
    STOCK_SORTS,
    SUPPLIER_STOCK_SORTS,
    clear_cache as clear_stock_cache,
    stock_page,
    supplier_stock_page,
)
from .product_contribution import PROFIT_SORTS, clear_cache as clear_profit_cache, profit_page
from .turnover import clear_cache as clear_turnover_cache, forecast_months, history_for
from .markets import MARKET_SORTS, clear_cache as clear_markets_cache, markets
from .order_waybills import order_waybills
from . import organic
from .winter import clear_cache as clear_winter_cache, winter
from .offer_statistics import clear_cache as clear_offer_stats_cache
from .offers import generate
from .shipments import check_shipment_sources
from .yoy_tree import (
    YoyNotFoundError,
    clear_cache as clear_yoy_cache,
    validate_yoy_query,
    yoy_category_months,
    yoy_product_months,
    yoy_products,
    yoy_tree,
)

logger = logging.getLogger(__name__)

_REPORT_PARAMS = frozenset(
    {"from", "to", "org", "store", "category", "categoryId", "product", "page", "pageSize", "limit", "search", "sort", "refresh"}
)
_DOCUMENT_SNAPSHOT_PARAMS = _REPORT_PARAMS | {"origin"}
_FORECAST_PARAMS = frozenset(
    {"kind", "org", "store", "category", "categoryId", "product", "page", "pageSize", "limit", "search", "sort", "refresh"}
)
_YOY_TREE_PARAMS = frozenset(
    {
        "window",
        "quarter",
        "fromMonth",
        "toMonth",
        "baseYear",
        "compareYear",
        "metric",
        "trend",
        "sort",
        "groupBy",
        "org",
        "store",
        "brand",
        "origin",
        "stockout",
        "priceUpQtyDown",
        "search",
    }
)
_YOY_PRODUCTS_PARAMS = _YOY_TREE_PARAMS | {"category", "categoryId", "scope", "page", "pageSize", "limit"}
_YOY_MONTHS_PARAMS = frozenset({"product", "unit", "org", "store", "brand", "origin", "baseYear", "compareYear"})
_YOY_CATEGORY_MONTHS_PARAMS = frozenset({"category", "categoryId", "scope", "org", "store", "brand", "origin", "baseYear", "compareYear"})


def _sqlstate(exc):
    code = getattr(exc, "sqlstate", None)
    if not code and exc.args and isinstance(exc.args[0], dict):
        code = exc.args[0].get("C")
    return code if isinstance(code, str) and code.isascii() and len(code) <= 10 else None


def clear_caches():
    suppliers.clear_cache()
    clear_dashboard_cache()
    clear_stock_cache()
    clear_profit_cache()
    clear_recommendations_cache()
    clear_turnover_cache()
    clear_markets_cache()
    clear_years_cache()
    clear_winter_cache()
    clear_offer_stats_cache()
    clear_reports_cache()
    clear_yoy_cache()


def _parse_query(env, *, max_fields=25):
    parsed = parse_qs(env.get("QUERY_STRING", ""), keep_blank_values=True, max_num_fields=max_fields)
    q = {}
    for k, values in parsed.items():
        val = values[-1]
        if val.strip() == "":
            continue
        q[k] = val
    if "q" in q and "search" not in q:
        q["search"] = q.pop("q")
    return q


def _strict_int(raw, default=None, *, min_value=None, max_value=None):
    if raw is None or (isinstance(raw, str) and not raw.strip()):
        return default
    if not isinstance(raw, str) or not (raw.isascii() and raw.isdigit()):
        raise ValueError("Очікується ціле невід'ємне число")
    value = int(raw)
    if min_value is not None and value < min_value:
        raise ValueError("Значення менше допустимого")
    if max_value is not None and value > max_value:
        raise ValueError("Значення більше допустимого")
    return value


def _parse_page_size(q):
    raw = q.get("pageSize") if "pageSize" in q else q.get("limit")
    if raw is None:
        return None
    val = _strict_int(raw, min_value=1, max_value=1000000)
    return min(200, val)


def _parse_refresh(q):
    raw = q.get("refresh")
    if raw is None:
        return False
    low = raw.strip().lower()
    if low in ("", "0", "false"):
        return False
    if low in ("1", "true"):
        return True
    raise ValueError("Некоректний параметр оновлення")


def now():
    return datetime.now(KYIV)


_MIN_ANALYTICS_DAY = date(2010, 1, 1)
_MAX_FILTER_LEN = 160


def _reject_json_constant(_value):
    raise ValueError("Некоректне числове значення JSON")


def _check_internal_auth(env):
    secret = (os.environ.get("BUSINESS_ANALYTICS_AUTH_SECRET") or "").strip()
    if not secret:
        if (os.environ.get("REQUIRE_INTERNAL_AUTH") or "").strip() == "1":
            return 503, {"title": "Внутрішня автентифікація сервісу аналітики не налаштована"}
        return None
    provided = (env.get("HTTP_X_INTERNAL_AUTH") or "").strip()
    if not provided:
        auth_header = (env.get("HTTP_AUTHORIZATION") or "").strip()
        if auth_header.lower().startswith("bearer "):
            provided = auth_header[7:].strip()
    if not provided or not hmac.compare_digest(provided.encode("utf-8"), secret.encode("utf-8")):
        return 401, {"title": "Неавторизований внутрішній запит"}
    return None


def _check_filter_lengths(q, keys):
    for key in keys:
        val = q.get(key)
        if val is not None and len(val) > _MAX_FILTER_LEN:
            raise ValueError("Занадто довге значення фільтра")


def save(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = None
    try:
        with tempfile.NamedTemporaryFile(
            mode="wb",
            dir=str(path.parent),
            prefix=f".{path.name}.",
            suffix=".tmp",
            delete=False,
        ) as stream:
            tmp_path = Path(stream.name)
            try:
                os.chmod(tmp_path, 0o600)
            except OSError:
                pass
            with gzip.open(stream, "wt", encoding="utf-8", compresslevel=1) as zipped:
                json.dump(value, zipped, ensure_ascii=False, separators=(",", ":"))
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(tmp_path, path)
        tmp_path = None
        try:
            os.chmod(path, 0o600)
        except OSError:
            pass
        if hasattr(os, "O_DIRECTORY"):
            dir_fd = None
            try:
                dir_fd = os.open(str(path.parent), os.O_RDONLY | os.O_DIRECTORY)
                os.fsync(dir_fd)
            except OSError:
                pass
            finally:
                if dir_fd is not None:
                    os.close(dir_fd)
    finally:
        if tmp_path is not None:
            try:
                tmp_path.unlink(missing_ok=True)
            except OSError:
                pass


def load(path, default):
    if not path.exists():
        return default
    with gzip.open(path, "rt", encoding="utf-8") as stream:
        return json.load(stream, use_decimal=True)


class PolicyConflict(Exception):
    pass


class Service:
    def __init__(self):
        self.lock = Lock()
        self.compute_lock = Lock()
        self.models_lock = Lock()
        self.retry_after = 0
        self.wake = Event()
        self.snapshot = None
        self.policies = {}
        self.status = {"state": "waiting", "updated": None, "error": None, "version": VERSION}

    def start(self):
        if hosted():
            if os.environ.get("VERCEL_ENV") == "production" and os.environ.get("PGHOST_UNPOOLED"):
                Thread(target=self._prewarm_hosted, daemon=True, name="business-hosted-warmup").start()
            return
        from hashlib import sha256

        # Never serve a snapshot from another configured production database.
        identity = json.dumps(
            [
                os.environ["PRODUCTION_ANALYTICS_HOST"],
                os.environ["PRODUCTION_ANALYTICS_DATABASE"],
                os.environ.get("PRODUCTION_ANALYTICS_CLUSTER_ID", "").strip(),
            ]
        )
        self.directory = Path("/var/lib/business-analytics") / sha256(identity.encode()).hexdigest()[:24]
        self.directory.mkdir(mode=0o700, exist_ok=True)
        self.policies = load(self.directory / "policies.gz", {})
        self.status = load(self.directory / "run.gz", self.status)
        snapshot = load(self.directory / "snapshot.gz", None)
        if snapshot and snapshot.get("version") == VERSION:
            self.snapshot = snapshot
            self.status["updated"] = snapshot["updated"]
        Thread(target=self.worker, daemon=True, name="business-report-publisher").start()

    def _prewarm_hosted(self):
        today = now().date()
        month_start = today.replace(day=1)

        def warm_dashboard():
            try:
                dashboard(today, 30)
            except Exception as exc:  # noqa: BLE001 -- best-effort startup warmup.
                logger.warning("Dashboard startup warmup skipped (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))

        def warm_month_yoy():
            try:
                dashboard_range(month_start, today, compare="yoy", include_compare_products=True, include_products=True)
            except Exception as exc:  # noqa: BLE001 -- best-effort startup warmup.
                logger.warning("Month YoY startup warmup skipped (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))

        def warm_stock():
            try:
                stock_page(today, 30, 1, "buy", "", seasonal=True)
            except Exception as exc:  # noqa: BLE001 -- best-effort startup warmup.
                logger.warning("Stock turnover startup warmup skipped (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))

        def warm_register():
            try:
                snapshot = self.current()
                if snapshot is not None:
                    # A matching live request can join this build without recomputing the report.
                    report(snapshot, {})
            except Exception as exc:  # noqa: BLE001 -- best-effort startup warmup.
                logger.warning("Business register startup warmup skipped (%s)", type(exc).__name__)

        # Start the common register immediately. Keep the existing three-connection warmup budget.
        with ThreadPoolExecutor(max_workers=3, thread_name_prefix="business-warmup") as pool:
            for warm in (warm_register, warm_dashboard, warm_month_yoy, warm_stock):
                pool.submit(warm)

    def current(self, models=False, force=False):
        if not hosted():
            return self.snapshot
        day = now().date() - timedelta(days=1)
        with self.compute_lock:
            try:
                snapshot = self.snapshot
                if force or ((not snapshot or snapshot["asOf"] != str(day)) and monotonic() >= self.retry_after):
                    self.status = dict(self.status, state="running", error=None)
                    snapshot = read_register(day)
                    snapshot.update(models=[], modelsReady=False, version=VERSION, updated=now().isoformat())
                    self.snapshot = snapshot
                    self.retry_after = 0
                if snapshot and snapshot["asOf"] == str(day) and monotonic() >= self.retry_after:
                    self.status = dict(self.status, state="ready", updated=snapshot["updated"], error=None)
            except Exception as exc:
                logger.error("Production report unavailable (%s)", type(exc).__name__)
                self.retry_after = monotonic() + 30
                self.status = dict(self.status, state="error", error="Не вдалося оновити аналітичний звіт")
            snapshot = self.snapshot
        if snapshot and models and not snapshot["modelsReady"]:
            with self.models_lock:
                # A register refresh can finish while fitting. Retry once against
                # the latest data, but never replace it with an older forecast.
                for _ in range(2):
                    cur = self.snapshot
                    if not cur or cur["modelsReady"]:
                        return cur
                    try:
                        built = dict(cur, models=build_models(cur), modelsReady=True)
                    except Exception as exc:
                        logger.error("Production forecast models unavailable (%s)", type(exc).__name__)
                        return self.snapshot
                    with self.compute_lock:
                        if self.snapshot is cur:
                            self.snapshot = built
                            return built
                return self.snapshot
        return snapshot

    def refresh(self):
        with self.lock:
            if self.status["state"] not in {"queued", "running"}:
                self.status = dict(self.status, state="queued")
                self.wake.set()
            return dict(self.status)

    def worker(self):
        while True:
            with self.lock:
                self.wake.clear()
                self.status = dict(self.status, state="running", error=None)
            try:
                snapshot = read_register(now().date() - timedelta(days=1))
                snapshot.update(
                    models=build_models(snapshot, self.snapshot),
                    version=VERSION,
                    updated=now().isoformat(timespec="seconds"),
                )
                save(self.directory / "snapshot.gz", snapshot)
                with self.lock:
                    self.snapshot = snapshot
                    self.status = dict(self.status, state="ready", updated=snapshot["updated"])
                current = now()
                next_run = current.replace(hour=2, minute=15, second=0, microsecond=0)
                if next_run <= current:
                    next_run += timedelta(days=1)
                delay = next_run.timestamp() - current.timestamp()
            except Exception as exc:  # noqa: BLE001 -- preserve the last snapshot and retry failed background jobs.
                # Driver messages can include connection details. Expose only the class.
                logger.error("Production analytics refresh failed (%s)", type(exc).__name__)
                with self.lock:
                    self.status = dict(
                        self.status, state="error", error="Не вдалося завантажити й обробити обліковий реєстр"
                    )
                delay = 300
            try:
                save(self.directory / "run.gz", self.status)
            except OSError:
                logger.error("Could not persist refresh status")
            self.wake.wait(delay)

    def set_policy(self, data):
        if not isinstance(data, dict):
            raise TypeError("Очікується об’єкт налаштувань")
        if not all(
            isinstance(data.get(k), str) and len(data[k]) <= 512 for k in ("org", "store", "product", "unit")
        ):
            raise ValueError("Вкажіть товар і склад")
        for field in ("lead", "review", "safety"):
            if type(data.get(field)) is not int or not (int(field == "review") <= data[field] <= 365):
                raise ValueError("Перевірте дні поставки, перегляду й резерву")
        today = now().date()
        items = data.get("deliveries")
        if data.get("confirmed") != str(today) or not isinstance(items, list) or len(items) > 100:
            raise ValueError("Підтвердьте список надходжень на сьогодні")
        deliveries = []
        for item in items:
            if not isinstance(item, dict) or not isinstance(item.get("day"), str):
                raise TypeError("Перевірте дату надходження")
            day = date.fromisoformat(item["day"])
            qty = item.get("qty")
            if day < today or type(qty) not in (int, Decimal) or not 0 < qty <= 10**12:
                raise ValueError("Перевірте дату й кількість надходження")
            deliveries.append({"day": str(day), "qty": qty})
        policy = {k: data[k] for k in ("lead", "review", "safety", "confirmed")}
        policy["deliveries"] = deliveries
        with self.lock:
            key = policy_key(data)
            if not self.snapshot or not any(
                m["kind"] == "sku" and policy_key(m) == key for m in self.snapshot["models"]
            ):
                raise ValueError("Рядок прогнозу не знайдено")
            version = self.policies.get(key, {}).get("revision", 0)
            if data.get("revision", 0) != version:
                raise PolicyConflict()
            policy["revision"] = version + 1
            new = dict(self.policies)
            new[key] = policy
            save(self.directory / "policies.gz", new)
            self.policies = new
        return policy


service = Service()


def dispatch(env):
    route = (env["REQUEST_METHOD"], env["PATH_INFO"])
    if route == ("GET", "/health/live"):
        return 200, {"status": "ok"}
    auth_error = _check_internal_auth(env)
    if auth_error is not None:
        return auth_error
    if route == ("POST", "/organic/collect"):
        if not os.environ.get("BUSINESS_ANALYTICS_AUTH_SECRET", "").strip():
            return 503, {"title": "Для SEO потрібна внутрішня автентифікація"}
        if not organic.enabled():
            return 503, {"title": "Синхронізація Google не налаштована"}
        size = _strict_int(env.get("CONTENT_LENGTH"), 0, min_value=1, max_value=4 * 1024 * 1024)
        if not size:
            raise ValueError("Очікується тіло запиту")
        body = env["wsgi.input"].read(size)
        if len(body) != size:
            raise ValueError("Неповне тіло запиту")
        return 200, organic.collect(json.loads(body.decode("utf-8"), parse_constant=_reject_json_constant), now().date())
    if route[0] == "GET" and route[1].startswith(("/order-waybills/", "/configured-order-waybills/")):
        q = _parse_query(env, max_fields=3)
        if set(q) - {"refresh"}:
            raise ValueError("Некоректний запит перевірки ТТН")
        refresh = _parse_refresh(q)
        try:
            if route[1].startswith("/configured-order-waybills/"):
                key = env.get("HTTP_X_NOVA_SENDER_KEY")
                if not os.environ.get("BUSINESS_ANALYTICS_AUTH_SECRET", "").strip() or not key:
                    return 503, {"title": "Реєстр відправника недоступний"}
                return order_waybills(route[1].removeprefix("/configured-order-waybills/"), now().date(), refresh, key)
            return order_waybills(route[1].removeprefix("/order-waybills/"), now().date(), refresh)
        except Exception as exc:
            logger.error("Order shipment lookup unavailable (%s)", type(exc).__name__)
            return 503, {"title": "Не вдалося перевірити ТТН замовлення"}
    if route == ("GET", "/checks/last-closed-year"):
        if (os.environ.get("ENABLE_DIAGNOSTIC_CHECKS") or "").strip() != "1":
            return 404, {"title": "Операцію не знайдено"}
        year = now().year - 1
        try:
            check_shipment_sources(year)
        except Exception as exc:
            logger.error("Shipment source check unavailable (%s)", type(exc).__name__)
        market = None
        try:
            market = markets(year, now().date(), include_carrier=True)
        except Exception as exc:
            logger.error("Buyer geography check unavailable (%s)", type(exc).__name__)
        try:
            annual = read_year(year)
            totals = annual["total"]
        except Exception as exc:
            logger.error("Annual invoice check failed (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
            return 503, {"status": "unavailable"}
        result = "empty"
        if totals["discrepancies"] or totals["cashDiscrepancies"]:
            result = "differences"
        elif totals["documents"] or totals["cashDocuments"]:
            result = "matched"
        logging.getLogger("gunicorn.error").info("Annual invoice check completed (year=%s, result=%s)", year, result)
        try:
            today = now().date()
            history, latest = history_for(today)
            matched = all(history.get(date(year, i, 1)) == period["documentNet"]
                          for i, period in enumerate(annual["months"], 1))
            forecast = forecast_months(history, latest, today, 6)
            logging.getLogger("gunicorn.error").info(
                "Turnover forecast checked (year=%d, ledger=%s, months=%d, last=%s, model=%s, points=%d, "
                "test=%d, wape=%s, baseline=%s, ridge=%s)",
                year, "matched" if matched else "differences", forecast["trainingMonths"], latest,
                forecast["model"], len(forecast["projection"]), len(forecast["validation"]), forecast["wape"],
                forecast["baselineWape"], next((m["holdoutWape"] for m in forecast["comparisons"]
                                                if m["model"] == "ridge"), None))
        except Exception as exc:
            logger.error("Turnover forecast check unavailable (%s)", type(exc).__name__)
        if market:
            for source in ("documents", "registered", "combined"):
                geography = market[source]
                turnover = geography["unknown"]["amount"] + sum(r["amount"] for r in geography["regions"])
                logging.getLogger("gunicorn.error").info(
                    "Buyer geography turnover checked (year=%s, source=%s, ledger=%s)",
                    year, source, "matched" if turnover == totals["documentNet"] else "differences")
        return 200, {"year": year, "status": result}
    if route == ("GET", "/supplier-products"):
        args = _parse_query(env, max_fields=3)
        if set(args) - {"supplier", "to", "archive"} or not {"supplier", "to"} <= set(args):
            raise ValueError("Виберіть дату та постачальника")
        through = min(date.fromisoformat(args["to"]), now().date())
        scope = suppliers.selected_products(args["supplier"], through)
        if args.get("archive") == "1":
            return 200, dict(ids=sorted(scope.ids), archive=sorted(scope.archive),
                             unassigned=scope.excluded_ids is not None)
        return 200, sorted(scope.ids)
    if route == ("GET", "/status"):
        return 200, dict(service.status, policiesWritable=not hosted())
    if route == ("POST", "/refresh"):
        if hosted():
            service.current(force=True)
            if service.status["state"] == "error":
                return 503, service.status
            clear_caches()
            return 200, service.status
        clear_caches()
        return 202, service.refresh()
    if route == ("PUT", "/policy"):
        if hosted():
            return 503, {"title": "Збереження умов закупівлі недоступне в поточній конфігурації"}
        raw_len = env.get("CONTENT_LENGTH") or "0"
        size = _strict_int(raw_len, 0, min_value=0, max_value=16384)
        if not 0 < size <= 16384:
            return 400, {"title": "Перевірте розмір налаштувань"}
        raw_body = env["wsgi.input"].read(size)
        if len(raw_body) != size:
            raise ValueError("Неповне тіло запиту налаштувань")
        parsed_policy = json.loads(raw_body.decode("utf-8"), use_decimal=True, parse_constant=_reject_json_constant)
        return 200, service.set_policy(parsed_policy)
    if route in (("GET", "/winter"), ("POST", "/offer-draft")):
        args = _parse_query(env, max_fields=6)
        today = now().date()
        try:
            if route[1] == "/winter":
                if set(args) - {"year", "refresh", "supplier"}:
                    raise ValueError("Перевірте параметри зимового звіту")
                refresh_winter = _parse_refresh(args)
                default_year = today.year if today.month >= 11 else today.year - 1
                year = _strict_int(args.get("year"), default_year, min_value=2000, max_value=today.year)
                if "supplier" in args:
                    _, last = season_bounds(year, today)
                    products = suppliers.selected_products(args["supplier"], last, refresh_winter)
                    return 200, winter(year, today, refresh=refresh_winter, products=products)
                return 200, winter(year, today, refresh=refresh_winter)
            if set(args) - {"partner", "focus", "method"}:
                raise ValueError("Перевірте параметри чернетки пропозиції")
            return generate(args.get("partner", ""), args.get("focus", "general"), args.get("method", "auto"), today)
        except (ValueError, TypeError):
            raise
        except Exception as exc:
            logger.error("Sales report unavailable (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
            return 503, {"title": "Не вдалося завантажити дані продажів"}

    handlers = {
        "/report": report,
        "/documents": documents,
        "/yoy": yoy_tree,
        "/yoy-products": yoy_products,
        "/yoy-product-months": yoy_product_months,
        "/yoy-category-months": yoy_category_months,
    }
    if route[0] != "GET" or route[1] not in (*handlers, "/forecast"):
        return 404, {"title": "Операцію не знайдено"}
    q = _parse_query(env, max_fields=26)
    supplier = None
    if route[1] != "/documents" or q.get("analysis") in (None, "dashboard", "markets", "stock-turnover", "product-profit"):
        supplier = q.pop("supplier", None)
        if supplier and len(supplier) > 160:
            raise ValueError("Задовгий фільтр постачальника")
    if route[1] == "/documents" and "analysis" in q:
        analysis = q["analysis"]
        refresh = _parse_refresh(q)
        if analysis == "supplier-delta":
            from .supplier_delta import export

            snapshot = service.current(models=False, force=False)
            if not snapshot:
                return 503, {"title": service.status.get("error") or "Триває завантаження облікових даних"}
            return 200, export(snapshot, q)
        if analysis == "suppliers":
            if set(q) - {"analysis", "refresh", "to"}:
                raise ValueError("Перевірте параметри списку постачальників")
            today = now().date()
            through = min(date.fromisoformat(q["to"]), today) if "to" in q else today
            if through.year < 1900:
                raise ValueError("Перевірте кінцеву дату")
            return 200, suppliers.supplier_index(through, refresh)[0]
        if analysis == "recommendation-results":
            if set(q) - {"analysis", "refresh"}:
                raise ValueError("Звіт охоплює 7, 30 і 90 днів")
            try:
                return 200, recommendation_results(now().date())
            except Exception as exc:
                logger.error("Recommendation results unavailable (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
                return 503, {"title": "Не вдалося звірити пропозиції з проведеними накладними"}
        if analysis == "customer-recommendations":
            if set(q) - {"analysis", "days", "refresh", "partner", "product"}:
                raise ValueError("Виберіть 7, 30 або 90 днів")
            days = _strict_int(q.get("days"), 30)
            if days not in (7, 30, 90):
                raise ValueError("Виберіть 7, 30 або 90 днів")
            partner_filter = (q.get("partner") or "").strip().lower()
            product_filter = (q.get("product") or "").strip().lower()
            if len(partner_filter) > _MAX_FILTER_LEN or len(product_filter) > _MAX_FILTER_LEN:
                raise ValueError("Занадто довге значення фільтра")
            try:
                rec_report = customer_recommendations(now().date(), days, refresh=refresh)
                if partner_filter or product_filter:
                    filtered_clients = []
                    for client in rec_report.get("clients") or ():
                        if partner_filter and str(client.get("id", "")).lower() != partner_filter:
                            continue
                        items = client.get("items") or []
                        if product_filter:
                            items = [item for item in items if str(item.get("id", "")).lower() == product_filter]
                            if not items:
                                continue
                        filtered_clients.append({"id": client.get("id"), "items": items})
                    return 200, {"clients": filtered_clients}
                return 200, rec_report
            except Exception as exc:
                logger.error("Customer recommendations unavailable (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
                return 503, {"title": "Не вдалося завантажити історію покупок клієнтів"}
        if analysis == "product-profit":
            allowed = {"analysis", "page", "pageSize", "limit", "sort", "search", "account", "code", "refresh"}
            if set(q) - allowed:
                raise ValueError("Перевірте параметри рейтингу товарів")
            page_num = _strict_int(q.get("page"), 1, min_value=1, max_value=1000000)
            page_size = _parse_page_size(q)
            search = q.get("search", "")
            account = q.get("account", "")
            code = q.get("code", "")
            sort = q.get("sort", "relevance" if search.strip() else "profit")
            if (sort not in PROFIT_SORTS
                    or any(len(val) > 160 for val in (search, account, code))
                    or bool(account) != bool(code)):
                raise ValueError("Перевірте параметри рейтингу товарів")
            try:
                kwargs = {"page_size": page_size} if page_size is not None else {}
                if refresh:
                    kwargs["refresh"] = True
                if supplier:
                    kwargs["supplier"] = supplier
                return 200, profit_page(now().date(), page_num, sort, search, account, code, **kwargs)
            except Exception as exc:
                logger.error("Product gross profit report unavailable (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
                return 503, {"title": "Не вдалося завантажити й звірити звіт про валовий прибуток"}
        if analysis == "supplier-stock":
            allowed = {
                "analysis", "days", "page", "pageSize", "limit", "supplier", "stock",
                "search", "sort", "coverDays", "seasonal", "category", "categoryId", "refresh",
            }
            if set(q) - allowed:
                raise ValueError("Перевірте параметри постачальників і залишків")
            days = _strict_int(q.get("days"), 30)
            page_num = _strict_int(q.get("page"), 1, min_value=1, max_value=1000000)
            page_size = _parse_page_size(q)
            supplier = q.get("supplier", "")
            stock = q.get("stock", "all")
            search = q.get("search", "")
            category = q.get("category") or q.get("categoryId") or ""
            cover_days = _strict_int(q.get("coverDays"), DEFAULT_COVER_DAYS)
            seasonal_raw = q.get("seasonal", "0")
            sort = q.get("sort", "relevance" if search.strip() else "purchase")
            if (days not in (7, 30, 90) or seasonal_raw not in ("0", "1")
                    or cover_days not in COVER_OPTIONS or sort not in SUPPLIER_STOCK_SORTS
                    or stock not in ("all", "buy", "season-review", "supply-review", "ordered", "out", "low", "in-stock")
                    or len(search) > 160 or len(supplier) > 160 or len(category) > 160):
                raise ValueError("Перевірте параметри постачальників і залишків")
            try:
                kwargs = {"refresh": refresh}
                if category:
                    kwargs["category"] = category
                if page_size is not None:
                    kwargs["page_size"] = page_size
                return 200, supplier_stock_page(
                    now().date(), days, page_num, supplier, stock, search, cover_days, sort,
                    seasonal_raw == "1", **kwargs,
                )
            except Exception as exc:
                logger.error("Supplier stock unavailable (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
                return 503, {"title": "Не вдалося сформувати звіт товарів і закупівель за постачальниками"}
        if analysis == "stock-turnover":
            allowed = {
                "analysis", "days", "page", "pageSize", "limit", "stock",
                "search", "sort", "coverDays", "seasonal", "category", "categoryId", "refresh",
            }
            if set(q) - allowed:
                raise ValueError("Перевірте період, стан залишку та параметри списку")
            days = _strict_int(q.get("days"), 30)
            page_num = _strict_int(q.get("page"), 1, min_value=1, max_value=1000000)
            page_size = _parse_page_size(q)
            stock = q.get("stock", "all")
            search = q.get("search", "")
            category = q.get("category") or q.get("categoryId") or ""
            cover_days = _strict_int(q.get("coverDays"), DEFAULT_COVER_DAYS)
            seasonal_raw = q.get("seasonal", "0")
            sort = q.get("sort", "relevance" if search.strip() else "turnover")
            if (days not in (7, 30, 90) or seasonal_raw not in ("0", "1")
                    or cover_days not in COVER_OPTIONS or sort not in STOCK_SORTS
                    or stock not in ("all", "out", "low", "in-stock", "buy", "ordered", "season-review", "supply-review")
                    or len(search) > 160 or len(category) > 160):
                raise ValueError("Перевірте період, стан залишку та параметри списку")
            try:
                kwargs = {}
                if refresh:
                    kwargs["refresh"] = True
                if category:
                    kwargs["category"] = category
                if page_size is not None:
                    kwargs["page_size"] = page_size
                if supplier:
                    kwargs["supplier"] = supplier
                return 200, stock_page(
                    now().date(), days, page_num, stock, search, cover_days, sort, seasonal_raw == "1", **kwargs
                )
            except Exception as exc:
                logger.error("Stock turnover unavailable (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
                return 503, {"title": "Не вдалося звірити наявність товарів із продажами"}
        if analysis == "dashboard":
            allowed = {"analysis", "days", "from", "to", "compare", "compareFrom", "compareTo", "compareProducts", "includeProducts", "refresh"}
            if set(q) - allowed:
                raise ValueError("Перевірте параметри звіту")
            today = now().date()
            compare_mode = q.get("compare", "previous").strip().lower()
            if compare_mode not in ("previous", "yoy", "custom"):
                raise ValueError("Невідомий режим порівняння")
            compare_products = q.get("compareProducts", "0").strip().lower() in ("1", "true")
            include_products = q.get("includeProducts", "1").strip().lower() not in ("0", "false")
            has_custom_range = "from" in q or "to" in q
            has_compare_override = (
                compare_mode != "previous"
                or compare_products
                or not include_products
                or "compareFrom" in q
                or "compareTo" in q
            )
            try:
                if supplier or has_custom_range or has_compare_override:
                    if has_custom_range:
                        if "from" not in q or "to" not in q:
                            raise ValueError("Вкажіть початкову і кінцеву дати")
                        start_day = date.fromisoformat(q["from"])
                        end_day = date.fromisoformat(q["to"])
                    else:
                        days = _strict_int(q.get("days"), 30, min_value=1, max_value=366)
                        if not supplier and not include_products and compare_mode == "previous" and not compare_products and not refresh and days in (7, 30, 90):
                            warm = cached_dashboard(today, days)
                            if warm is not None:
                                return 200, summary_only(warm)
                        end_day = today
                        start_day = end_day - timedelta(days=days - 1)
                    if end_day > today + timedelta(days=1):
                        raise ValueError("Кінцева дата не може бути у майбутньому")
                    if start_day < _MIN_ANALYTICS_DAY:
                        raise ValueError("Початкова дата поза допустимим діапазоном")
                    c_start = date.fromisoformat(q["compareFrom"]) if "compareFrom" in q else None
                    c_end = date.fromisoformat(q["compareTo"]) if "compareTo" in q else None
                    if c_start is not None and c_start < _MIN_ANALYTICS_DAY:
                        raise ValueError("Початкова дата порівняння поза допустимим діапазоном")
                    if c_end is not None and c_end > today + timedelta(days=1):
                        raise ValueError("Кінцева дата порівняння не може бути у майбутньому")
                    return 200, dashboard_range(
                        start_day,
                        end_day,
                        compare=compare_mode,
                        compare_start=c_start,
                        compare_through=c_end,
                        include_compare_products=compare_products,
                        include_products=include_products,
                        refresh=refresh,
                        **({"products": suppliers.selected_products(supplier, end_day, refresh)} if supplier else {}),
                    )
                days = _strict_int(q.get("days"), 30)
                if days not in (7, 30, 90):
                    raise ValueError("Виберіть 7, 30 або 90 днів")
                return 200, (dashboard(today, days, refresh=True) if refresh else dashboard(today, days))
            except ValueError:
                raise
            except Exception as exc:
                logger.error("Sales dashboard unavailable (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
                return 503, {"title": "Не вдалося завантажити показники за документами продажу"}
        if analysis == "years":
            if set(q) - {"analysis", "refresh"}:
                raise ValueError("Перевірте параметри списку років")
            try:
                return 200, (report_years(now().date(), refresh=True) if refresh else report_years(now().date()))
            except Exception as exc:
                logger.error("Sales years unavailable (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
                return 503, {"title": "Не вдалося завантажити роки продажів"}
        if analysis == "markets":
            allowed = {"analysis", "year", "page", "pageSize", "limit", "search", "carrier", "sort", "region", "refresh"}
            if set(q) - allowed:
                raise ValueError("Перевірте рік, номер сторінки та пошук")
            today = now().date()
            year = _strict_int(q.get("year"), today.year, min_value=1900, max_value=today.year)
            page_num = _strict_int(q.get("page"), 1, min_value=1, max_value=1000000)
            page_size = _parse_page_size(q)
            search = q.get("search", "")
            region = q.get("region")
            sort = q.get("sort").strip().lower() if q.get("sort") is not None else None
            if (q.get("carrier") not in (None, "nova-poshta")
                    or len(search) > 160
                    or (region is not None and len(region) > 120)
                    or (sort is not None and sort not in MARKET_SORTS)):
                raise ValueError("Перевірте рік, номер сторінки та пошук")
            try:
                kwargs = {"include_carrier": "carrier" in q}
                if sort is not None:
                    kwargs["sort"] = sort
                if page_size is not None:
                    kwargs["page_size"] = page_size
                if region is not None:
                    kwargs["region"] = region
                if refresh:
                    kwargs["refresh"] = True
                if supplier:
                    kwargs["products"] = suppliers.selected_products(supplier, min(date(year, 12, 31), today), refresh)
                return 200, markets(year, today, page_num, search, **kwargs)
            except Exception as exc:
                logger.error("Buyer geography unavailable (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
                return 503, {"title": "Не вдалося завантажити продажі за покупцями та регіонами"}
        raise ValueError("Невідомий тип аналізу")
    if route[1] == "/forecast" and q.get("kind") == "turnover":
        if set(q) - {"kind", "horizon", "refresh"}:
            raise ValueError("Виберіть період прогнозу: 3, 6 або 12 місяців")
        refresh = _parse_refresh(q)
        horizon = _strict_int(q.get("horizon"), 6)
        if horizon not in (3, 6, 12):
            raise ValueError("Виберіть період прогнозу: 3, 6 або 12 місяців")
        today = now().date()
        try:
            if supplier:
                products = suppliers.selected_products(supplier, today, refresh)
                history, latest = history_for(today, refresh=refresh, products=products)
            else:
                history, latest = history_for(today, refresh=True) if refresh else history_for(today)
            return 200, forecast_months(history, latest, today, horizon)
        except Exception as exc:
            logger.error("Turnover forecast unavailable (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
            return 503, {"title": "Не вдалося розрахувати прогноз за обліковими документами"}

    if route[1] == "/documents" and "year" in q:
        if set(q) - {"year", "refresh"}:
            raise ValueError("Перевірте вибраний рік")
        refresh_year = _parse_refresh(q)
        today = now().date()
        year = _strict_int(q["year"], min_value=1900, max_value=today.year)
        try:
            if supplier:
                products = suppliers.selected_products(supplier, min(date(year, 12, 31), today), refresh_year)
                return 200, report_year(year, today, refresh=refresh_year, products=products)
            return 200, report_year(year, today, refresh=refresh_year)
        except Exception as exc:
            logger.error("Production invoice reconciliation failed (%s, SQLSTATE %s)", type(exc).__name__, _sqlstate(exc))
            return 503, {"title": "Не вдалося завантажити накладні за вибраний рік"}

    # Validate query parameters before falling through to snapshot reports/documents/forecasts.
    refresh = _parse_refresh(q)
    if route[1] == "/forecast":
        if set(q) - _FORECAST_PARAMS:
            raise ValueError("Перевірте параметри прогнозу")
        if "kind" in q and q["kind"] not in ("sku", "category"):
            raise ValueError("Невідомий тип прогнозу")
        if "sort" in q and q["sort"].strip().lower() not in FORECAST_SORTS:
            raise ValueError("Невідоме сортування прогнозу")
        if len(q.get("search", "")) > 160:
            raise ValueError("Занадто довгий пошуковий запит")
        _check_filter_lengths(q, ("org", "store", "category", "categoryId", "product"))
        _parse_page_size(q)
        _strict_int(q.get("page"), 1, min_value=1, max_value=1000000)
    elif route[1] == "/report":
        if set(q) - _REPORT_PARAMS:
            raise ValueError("Перевірте параметри звіту")
        if "sort" in q and q["sort"].strip().lower() not in REPORT_SORTS:
            raise ValueError("Невідоме сортування звіту")
        if len(q.get("search", "")) > 160:
            raise ValueError("Занадто довгий пошуковий запит")
        _check_filter_lengths(q, ("org", "store", "category", "categoryId", "product"))
        _parse_page_size(q)
        _strict_int(q.get("page"), 1, min_value=1, max_value=1000000)
    elif route[1] == "/documents":
        if set(q) - _DOCUMENT_SNAPSHOT_PARAMS:
            raise ValueError("Перевірте параметри реєстру документів")
        if "sort" in q and q["sort"].strip().lower() not in (DOCUMENT_SORTS | REPORT_SORTS):
            raise ValueError("Невідоме сортування документів")
        if len(q.get("search", "")) > 160:
            raise ValueError("Занадто довгий пошуковий запит")
        _check_filter_lengths(q, ("org", "store", "category", "categoryId", "product", "origin"))
        _parse_page_size(q)
        _strict_int(q.get("page"), 1, min_value=1, max_value=1000000)
    elif route[1] in ("/yoy", "/yoy-products", "/yoy-product-months", "/yoy-category-months"):
        if supplier and route[1].endswith("-months"):
            q_window = {name: q.pop(name) for name in ("window", "quarter", "fromMonth", "toMonth") if name in q}
        else:
            q_window = {}
        allowed_map = {
            "/yoy": _YOY_TREE_PARAMS,
            "/yoy-products": _YOY_PRODUCTS_PARAMS,
            "/yoy-product-months": _YOY_MONTHS_PARAMS,
            "/yoy-category-months": _YOY_CATEGORY_MONTHS_PARAMS,
        }
        if set(q) - allowed_map[route[1]]:
            raise ValueError("Перевірте параметри динаміки рік до року")
        q.update(q_window)
        validate_yoy_query(route[1], q)
        if route[1] == "/yoy-products":
            _parse_page_size(q)
            _strict_int(q.get("page"), 1, min_value=1, max_value=1000000)
        refresh = False

    started = monotonic()
    prev_updated = (service.snapshot or {}).get("updated")
    if refresh:
        clear_reports_cache()
        if not hosted():
            service.refresh()
    snapshot = service.current(models=route[1] == "/forecast", force=refresh)
    snapshot_ready = monotonic()
    if refresh and snapshot and snapshot.get("updated") != prev_updated:
        clear_yoy_cache()
    if not snapshot or (route[1] == "/forecast" and hosted() and not snapshot.get("modelsReady")):
        return 503, {"title": service.status.get("error") or "Триває перше завантаження облікових даних"}
    if supplier:
        if route[1] == "/forecast":
            through = date.fromisoformat(snapshot["asOf"])
        else:
            through = supplier_cutoff(snapshot, q) if route[1].startswith("/yoy") else window(snapshot, q)[1]
        snapshot = suppliers.selected_products(supplier, through, refresh).snapshot(snapshot)
        if route[1] == "/forecast" and q.get("kind") == "category":
            snapshot["models"] = build_models(snapshot, snapshot)
    scoped = monotonic()
    if route[1] == "/forecast":
        result = forecasts(snapshot, q, service.policies, now().date())
    else:
        result = handlers[route[1]](snapshot, q)
    finished = monotonic()
    if finished - started >= 1:
        # Only the validated route and phase durations. Query parameters may contain customer data.
        logging.getLogger("gunicorn.error").info(
            "Slow analytics route=%s snapshot_ms=%.0f supplier_ms=%.0f report_ms=%.0f",
            route[1], (snapshot_ready - started) * 1000, (scoped - snapshot_ready) * 1000,
            (finished - scoped) * 1000,
        )
    return 200, result


def app(env, start_response):
    from http import HTTPStatus

    try:
        status, body = dispatch(env)
    except PolicyConflict:
        status, body = 409, {"title": "Умови закупівлі вже змінено. Оновіть сторінку перед збереженням."}
    except YoyNotFoundError as exc:
        status, body = 404, {"title": str(exc) or "Запис не знайдено"}
    except (ValueError, TypeError, OverflowError, UnicodeError, RecursionError):
        status, body = 400, {"title": "Перевірте параметри запиту, дати та кількість"}
    except Exception as exc:
        logger.error("Unhandled business analytics error (%s)", type(exc).__name__)
        status, body = 500, {"title": "Внутрішня помилка сервісу бізнес-аналітики"}
    payload = json.dumps(body, ensure_ascii=False, separators=(",", ":")).encode()
    start_response(
        f"{status} {HTTPStatus(status).phrase}",
        [
            ("Content-Type", "application/json"),
            ("Cache-Control", "private, no-store"),
            ("X-Content-Type-Options", "nosniff"),
            ("Content-Length", str(len(payload))),
        ],
    )
    return [payload]
