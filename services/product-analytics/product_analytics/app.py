"""Private WSGI boundary for the normalized product analytics contract."""

import hmac
import json
import logging
import os
from datetime import date
from decimal import Decimal, DecimalException

try:
    import simplejson
except ImportError:  # pragma: no cover -- fallback for minimal test environments without simplejson
    simplejson = None

from .report import ALLOWED_SORTS, MAX_PAGE_SIZE, build_report

MAX_REQUEST_BYTES = 64 * 1024 * 1024
MAX_CATALOG_ITEMS = 100_000
MAX_SALES_ROWS = 250_000
MAX_ITEM_STR_LEN = 512
REPORT_PATH = "/v1/product-analytics"
HEALTH_PATH = "/health/live"
REPORT_WINDOWS = (30, 90, 180, 365)
LOGGER = logging.getLogger(__name__)


def _encode_json_fallback(value):
    if isinstance(value, Decimal):
        if not value.is_finite() or abs(value.adjusted()) > 20:
            raise ValueError("Non-finite or out-of-range JSON number")
        return format(value, "f")
    if value is None or isinstance(value, (bool, int, float, str)):
        return json.dumps(value, ensure_ascii=False, allow_nan=False)
    if isinstance(value, dict):
        items = (f"{json.dumps(str(k), ensure_ascii=False)}:{_encode_json_fallback(v)}" for k, v in value.items())
        return "{" + ",".join(items) + "}"
    if isinstance(value, (list, tuple)):
        return "[" + ",".join(_encode_json_fallback(v) for v in value) + "]"
    return json.dumps(value, ensure_ascii=False, allow_nan=False)


def _dumps_json(payload):
    if simplejson is not None:
        return simplejson.dumps(payload, ensure_ascii=False, use_decimal=True, separators=(",", ":"))
    return _encode_json_fallback(payload)


class RequestError(Exception):
    def __init__(self, status, code):
        self.status = status
        self.code = code


def _reject_constant(_value):
    raise ValueError("Non-finite JSON number")


def _iso_day(value):
    if not isinstance(value, str) or len(value) != 10:
        raise ValueError("Invalid ISO date")
    day = date.fromisoformat(value)
    if day.isoformat() != value:
        raise ValueError("Invalid ISO date")
    return day


def _optional_iso_day(value):
    if value is None:
        return None
    return _iso_day(value)


def _check_internal_auth(environ):
    secret = (os.environ.get("PRODUCT_ANALYTICS_AUTH_SECRET") or "").strip()
    if not secret:
        if (os.environ.get("REQUIRE_INTERNAL_AUTH") or "").strip() == "1":
            raise RequestError("503 Service Unavailable", "InternalAuthUnconfigured")
        return
    provided = (environ.get("HTTP_X_INTERNAL_AUTH") or "").strip()
    if not provided:
        auth_header = (environ.get("HTTP_AUTHORIZATION") or "").strip()
        if auth_header.lower().startswith("bearer "):
            provided = auth_header[7:].strip()
    if not provided or not hmac.compare_digest(provided.encode("utf-8"), secret.encode("utf-8")):
        raise RequestError("401 Unauthorized", "Unauthorized")


def _validate_item_strings(obj, keys):
    if not isinstance(obj, dict):
        raise ValueError("Expected object item")
    for key in keys:
        val = obj.get(key)
        if val is not None and (not isinstance(val, str) or len(val) > MAX_ITEM_STR_LEN):
            raise ValueError(f"Invalid string field {key}")


def _read_payload(environ):
    media_type = environ.get("CONTENT_TYPE", "").partition(";")[0].strip().lower()
    if media_type != "application/json":
        raise RequestError("415 Unsupported Media Type", "ExpectedJson")

    declared_length = environ.get("CONTENT_LENGTH", "")
    if not declared_length:
        raise RequestError("411 Length Required", "ContentLengthRequired")
    if not declared_length.isascii() or not declared_length.isdecimal():
        raise ValueError("Invalid Content-Length")
    length = int(declared_length)
    if length > MAX_REQUEST_BYTES:
        raise RequestError("413 Content Too Large", "PayloadTooLarge")

    body = environ["wsgi.input"].read(length)
    if len(body) != length:
        raise ValueError("Incomplete request body")
    text = body.decode("utf-8")
    if simplejson is not None:
        payload = simplejson.loads(text, use_decimal=True, parse_constant=_reject_constant)
    else:
        payload = json.loads(text, parse_float=Decimal, parse_constant=_reject_constant)
    if not isinstance(payload, dict) or payload.get("source") not in ("web", "dntrade"):
        raise ValueError("Invalid report source")
    start = _iso_day(payload["from"])
    end = _iso_day(payload["to"])
    previous_start = _iso_day(payload["previousFrom"])
    days = (end - start).days + 1
    if days not in REPORT_WINDOWS or (start - previous_start).days != days:
        raise ValueError("Invalid report dates")
    if type(payload.get("page")) is not int or payload["page"] < 1 or type(payload.get("currentEnd")) is not bool:
        raise ValueError("Invalid report filters")
    for name, limit in (("product", 512), ("search", 120), ("category", 200)):
        value = payload.get(name)
        if value is not None and (not isinstance(value, str) or len(value) > limit):
            raise ValueError("Invalid report filter")
    page_size = payload.get("pageSize")
    if page_size is not None and (type(page_size) is not int or not 1 <= page_size <= MAX_PAGE_SIZE):
        raise ValueError("Invalid report pageSize")
    sort = payload.get("sort")
    if sort is not None:
        if not isinstance(sort, str):
            raise ValueError("Invalid report sort")
        normalized_sort = sort.strip().lower()
        if normalized_sort and normalized_sort not in ALLOWED_SORTS:
            raise ValueError("Invalid report sort")
    catalog = payload.get("catalog")
    inventory = payload.get("inventory")
    if not isinstance(catalog, list) or len(catalog) > MAX_CATALOG_ITEMS or not isinstance(inventory, dict):
        raise ValueError("Invalid catalog snapshot")
    if "available" in inventory and type(inventory["available"]) is not bool:
        raise ValueError("Invalid inventory metadata")
    if "stockByProduct" in inventory and not isinstance(inventory["stockByProduct"], dict):
        raise ValueError("Invalid inventory metadata")
    for item in catalog:
        _validate_item_strings(
            item,
            ("productId", "productKey", "sku", "name", "brand", "category", "categoryId", "categoryName", "parentCategoryId"),
        )

    sales = payload.get("sales")
    if not isinstance(sales, dict) or not isinstance(sales.get("rows"), list) or len(sales["rows"]) > MAX_SALES_ROWS:
        raise ValueError("Invalid sales history")
    ignored = sales.get("ignoredDocuments")
    if type(ignored) is not int or ignored < 0:
        raise ValueError("Invalid sales ignoredDocuments")
    if type(sales.get("returnsAvailable")) is not bool:
        raise ValueError("Invalid sales returnsAvailable")
    _optional_iso_day(sales.get("firstSourceDay"))
    _optional_iso_day(sales.get("lastSourceDay"))
    for row in sales["rows"]:
        _validate_item_strings(row, ("day", "productKey", "catalogProductId", "name", "sku"))
    return payload


def _response(start_response, status, payload, *, allow=None):
    body = _dumps_json(payload).encode("utf-8")
    headers = [
        ("Content-Type", "application/json; charset=utf-8"),
        ("Content-Length", str(len(body))),
        ("Cache-Control", "no-store"),
        ("X-Content-Type-Options", "nosniff"),
    ]
    if allow is not None:
        headers.append(("Allow", allow))
    start_response(status, headers)
    return [body]


def app(environ, start_response):
    path = environ.get("PATH_INFO")
    method = environ.get("REQUEST_METHOD")
    if path == HEALTH_PATH:
        if method != "GET":
            return _response(start_response, "405 Method Not Allowed", {"code": "MethodNotAllowed"}, allow="GET")
        return _response(start_response, "200 OK", {"status": "ok"})
    if path != REPORT_PATH:
        return _response(start_response, "404 Not Found", {"code": "RouteNotFound"})
    if method != "POST":
        return _response(start_response, "405 Method Not Allowed", {"code": "MethodNotAllowed"}, allow="POST")

    try:
        _check_internal_auth(environ)
        payload = _read_payload(environ)
        report = build_report(payload)
    except RequestError as error:
        return _response(start_response, error.status, {"code": error.code})
    except (ValueError, KeyError, TypeError, DecimalException, RecursionError):
        return _response(start_response, "400 Bad Request", {"code": "InvalidAnalyticsPayload"})
    except Exception as error:
        LOGGER.error("Product analytics report failed (%s)", type(error).__name__)
        return _response(start_response, "500 Internal Server Error", {"code": "AnalyticsReportFailed"})
    return _response(start_response, "200 OK", report)
