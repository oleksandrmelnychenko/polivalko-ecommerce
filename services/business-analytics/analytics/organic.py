"""Daily Google read models. The console reads the last publication, never calls Google."""
from datetime import timedelta
from functools import lru_cache
import json
import os
from pathlib import Path
import re
from time import monotonic
from urllib.parse import quote, urlsplit
from xml.etree.ElementTree import fromstring

SITE = "https://www.poli-valko.com/"
SEARCH = "https://www.googleapis.com/webmasters/v3/sites/" + quote(SITE, safe="") + "/searchAnalytics/query"
INSPECT = "https://searchconsole.googleapis.com/v1/urlInspection/index:inspect"
SCOPES = ("https://www.googleapis.com/auth/webmasters.readonly", "https://www.googleapis.com/auth/analytics.readonly")
GA_METRICS = ("sessions", "addToCarts", "checkouts", "ecommercePurchases", "purchaseRevenue")
MAX_ROWS = 25000
INSPECTIONS = 100


def public_path(raw, absolute=True):
    if not isinstance(raw, str) or (absolute and not raw.startswith(SITE)):
        return None
    if not absolute and not raw.startswith("/"):
        return None
    parsed = urlsplit(raw)
    path = parsed.path.rstrip("/") or "/"
    # Do not store individual checkout/order URLs, arbitrary parameters or account paths.
    if re.fullmatch(r"/(?:[a-z0-9-]+|(?:catalog|product|brands|blog|services)/[a-z0-9-]+(?:/[a-z0-9-]+)?)?", path) and len(path) <= 300:
        return path + "?" + parsed.query if re.fullmatch(r"page=[1-9]\d{0,4}", parsed.query) else path
    return None


def enabled():
    target = os.getenv("ANALYTICS_PRODUCTION_PROJECT", "").strip()
    if target and (os.getenv("VERCEL_ENV") != "production" or os.getenv("VERCEL_PROJECT_ID") != target):
        return False
    return (os.getenv("SEO_GOOGLE_ENABLED") in ("1", "true")
            and bool(os.getenv("SEO_GOOGLE_CREDENTIALS_FILE", "").strip()
                     or os.getenv("SEO_GOOGLE_CREDENTIALS_JSON", "").strip()))


def _client():
    from google.auth.transport.requests import AuthorizedSession
    from google.oauth2.service_account import Credentials

    file = os.getenv("SEO_GOOGLE_CREDENTIALS_FILE", "").strip()
    data = json.loads(Path(file).read_text(encoding="utf-8") if file else os.environ["SEO_GOOGLE_CREDENTIALS_JSON"])
    if data.get("type") != "service_account" or data.get("token_uri") != "https://oauth2.googleapis.com/token":
        raise ValueError("Invalid service account")
    return AuthorizedSession(Credentials.from_service_account_info(data, scopes=SCOPES))


def _post(session, endpoint, body):
    response = session.post(endpoint, json=body, timeout=35, allow_redirects=False)
    if response.status_code != 200:
        raise RuntimeError("Google API request failed")
    return response.json()


def search_report(post, start, end):
    def fetch(dimensions, first, last):
        result = post(SEARCH, dict(startDate=str(first), endDate=str(last), type="web", dataState="final",
                                   dimensions=dimensions, rowLimit=MAX_ROWS, aggregationType="byPage"))
        return result.get("rows", [])

    previous = fetch(["page", "query"], start - (end - start) - timedelta(days=1), start - timedelta(days=1))
    pairs = fetch(["page", "query"], start, end)
    totals = fetch(["page"], start, end)
    known = {row["keys"][1].casefold() for row in previous}
    pages, queries = {}, {}
    partial = any(len(rows) >= MAX_ROWS for rows in (previous, pairs, totals))

    def add(mapping, key, row):
        clicks, count, pos = mapping.get(key, [0, 0, 0])
        new_count = count + row["impressions"]
        if new_count:
            mapping[key] = [clicks + row["clicks"], new_count,
                            (pos * count + row["position"] * row["impressions"]) / new_count]

    # Page totals must include anonymised traffic. Never reconstruct them from visible queries.
    for row in totals:
        path = public_path(row["keys"][0])
        if path:
            add(pages, path, row)
    by_pair = {}
    for row in pairs:
        url, query = row["keys"]
        path = public_path(url)
        if path and 0 < len(query) <= 180:
            add(by_pair, (path, query), row)
    for (path, query), stats in by_pair.items():
        fresh = bool(known) and not partial and query.casefold() not in known
        queries.setdefault(path, []).append([query, *stats, fresh])
    return dict(start=str(start), end=str(end), pages=pages, queries=queries, partial=partial)


def analytics_report(post, prop, start, end):
    if not re.fullmatch(r"[1-9][0-9]{0,15}", prop):
        raise ValueError("Expected numeric property ID")
    response = post(f"https://analyticsdata.googleapis.com/v1beta/properties/{prop}:runReport", {
        "dateRanges": [{"startDate": str(start), "endDate": str(end)}],
        "dimensions": [{"name": "landingPage"}],
        "metrics": [{"name": key} for key in GA_METRICS],
        "dimensionFilter": {"filter": {"fieldName": "sessionSourceMedium",
                                       "stringFilter": {"matchType": "EXACT", "value": "google / organic"}}},
        "currencyCode": "UAH", "limit": str(MAX_ROWS),
    })
    pages = {}
    for row in response.get("rows", []):
        path = public_path(row["dimensionValues"][0]["value"], absolute=False)
        if path:
            stats = [float(v["value"]) for v in row["metricValues"]]
            pages[path] = [a + b for a, b in zip(pages.get(path, [0] * len(GA_METRICS)), stats, strict=True)]
    meta = response.get("metadata", {})
    partial = bool(response.get("rowCount", 0) > MAX_ROWS or meta.get("subjectToThresholding")
                   or meta.get("dataLossFromOtherRow") or meta.get("samplingMetadatas"))
    return dict(start=str(start), end=str(end), pages=pages, partial=partial)


@lru_cache(maxsize=1)
def sitemap_paths(_hour):
    # Deliberately separate from AuthorizedSession. No Google headers to the storefront.
    import requests

    paths = set()
    for name in ("categories", "brands", "category-brands", "services", "products", "pages"):
        response = requests.get(SITE + "sitemap-" + name + ".xml", timeout=20, allow_redirects=False)
        if response.status_code != 200 or len(response.content) > 12_000_000:
            raise RuntimeError("Sitemap unavailable")
        for loc in fromstring(response.content).iterfind(".//{*}loc"):
            path = public_path(loc.text)
            if path:
                paths.add(path)
    if not paths:
        raise ValueError("Empty sitemap")
    return paths


def check_index(post, paths, old, today):
    pages = {p: old[p] for p in paths if p in old}
    queue = sorted(paths, key=lambda p: (pages.get(p, {}).get("day", ""), p.startswith("/product/"), p))
    checked = sum(entry["day"] == str(today) for entry in pages.values())
    remaining = max(0, min(INSPECTIONS, len(paths)) - checked)
    for path in queue[:min(10, remaining)]:
        result = post(INSPECT, {"siteUrl": SITE, "inspectionUrl": SITE.rstrip("/") + path, "languageCode": "uk-UA"})
        status = result["inspectionResult"]["indexStatusResult"]
        pages[path] = dict(day=str(today), verdict=status.get("verdict", "UNKNOWN"),
                           coverage=status.get("coverageState", ""), canonical=public_path(status.get("googleCanonical")))
    report = dict(pages=pages, total=len(paths), checked=str(today))
    if remaining <= 10:
        report["updated"] = str(today)
    return report


def collect(body, today):
    if not isinstance(body, dict) or body.get("day") != str(today):
        raise ValueError("Invalid day")
    source = body.get("source")
    if source not in ("search", "ga", "inspection"):
        raise ValueError("Invalid source")
    prop = os.getenv("SEO_GA4_PROPERTY_ID", "").strip()
    if source == "ga" and (not prop or prop != body.get("property")):
        raise ValueError("Wrong GA4 property")
    start, end = today - timedelta(days=31), today - timedelta(days=4)
    with _client() as session:
        def post(endpoint, payload):
            return _post(session, endpoint, payload)

        if source == "inspection":
            previous = (body.get("previous") or {}).get("pages", {})
            return check_index(post, sitemap_paths(int(monotonic() // 3600)), previous, today)
        if source == "search":
            data = search_report(post, start, end)
        else:
            data = analytics_report(post, prop, start, end)
        return dict(data, updated=str(today))
