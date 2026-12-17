"""Product turnover shares and reconciled DNTrade gross-profit reports."""
from datetime import date
from decimal import Decimal
from itertools import groupby
from threading import Lock
from time import monotonic

from .register import number
from .search_utils import prepare_query, score_record, uk_sort_key
from .source import production

PROFIT_SORTS = frozenset(
    {"profit", "lowest", "margin", "sales", "relevance", "name_asc", "name_desc", "code_asc", "code_desc"}
)
DEFAULT_PAGE_SIZE = 25
MAX_PAGE_SIZE = 200


def turnover_ranking(products, period_net):
    rows = sorted(
        products,
        key=lambda p: (
            -p["net"],
            uk_sort_key(p.get("name")),
            uk_sort_key(p.get("sku")),
            p.get("account") or "",
            p.get("code") or "",
            p.get("catalogId") or "",
            p.get("productRef") or "",
        ),
    )
    positive = sum(p["net"] for p in rows if p["net"] > 0)
    cumulative = Decimal(0)
    for net, tied in groupby(rows, key=lambda p: p["net"]):
        band = None
        if net > 0:
            band = "A" if cumulative < positive * Decimal(".80") else "B" if cumulative < positive * Decimal(".95") else "C"
        for p in tied:
            p["share"] = net / period_net if period_net > 0 else None
            p["abc"] = band
            p["margin"] = p["profit"] / net if p["profit"] is not None and net > 0 else None
            cumulative += max(net, 0)
    return rows


# Archived DNTrade gross-profit reports have been retired; return unavailable cleanly.
GROSS_REPORT = """
SELECT NULL::text AS account, NULL::jsonb AS period, NULL::jsonb AS rows
WHERE %s::date IS NULL AND %s::text IS NULL AND false
"""
HEADERS = ["Код", "Назва", "Од.вим.", "Кількість", "Закупка", "Продаж", "Прибуток", "% націнки"]


def source_money(value):
    text = "".join(str(value).removesuffix("грн.").split()).replace(",", ".").replace("−", "-")
    result = number(text)
    if result is None:
        raise ValueError("Invalid gross profit report amount")
    return result


def parse_profit(report):
    period = report["period"]
    rows = report["rows"]
    start, end = date.fromisoformat(period["from"]), date.fromisoformat(period["to"])
    if start > end or not rows or rows[0] != ["THEAD", HEADERS] or rows[-1][0] != "TFOOT":
        raise ValueError("Invalid gross profit report layout")
    totals = rows[-1][1]
    if len(totals) != 6 or totals[0].strip().rstrip(":") != "Всього":
        raise ValueError("Missing gross profit control totals")
    cost, sales, profit = map(source_money, totals[2:5])
    products = []
    codes = set()
    for section, cells in rows[1:-1]:
        if section != "TBODY" or len(cells) != len(HEADERS):
            raise ValueError("Unexpected gross profit report row")
        code, name = str(cells[0] or "").strip(), str(cells[1] or "").strip()
        if not code or not name or code in codes:
            raise ValueError("Missing or duplicated product code")
        codes.add(code)
        purchase, revenue, earned = map(source_money, cells[4:7])
        products.append(dict(code=code, name=name, cost=purchase, net=revenue, profit=earned,
                             share=revenue/sales if sales > 0 else None, margin=earned/revenue if revenue > 0 else None))
    if any(sum(p[k] for p in products) != control for k, control in (("cost", cost), ("net", sales), ("profit", profit))):
        raise ValueError("Product totals differ from the gross profit report")
    return dict(start=str(start), through=str(end), account=report["account"], net=sales, profit=profit,
                lossCount=sum(p["profit"] < 0 for p in products), products=products)


_lock = Lock()
_cached = None


def clear_cache():
    global _cached
    with _lock:
        _cached = None


def profit_page(today, page, sort, search, account="", code="", page_size=DEFAULT_PAGE_SIZE, refresh=False, supplier=None):
    global _cached
    with _lock:
        cached = None if refresh else _cached
        hit = cached is not None and cached[0] == today and cached[1] > monotonic()
        report = cached[2] if hit else None
    if not hit:
        with production() as conn:
            raw = conn.execute(GROSS_REPORT, (today, str(today))).fetchone()
        report = parse_profit(raw) if raw else None
        with _lock:
            _cached = today, monotonic() + 600, report
    if not report:
        return {"available": False}
    products = report["products"]
    if supplier:
        from .suppliers import selected_products
        scope = selected_products(supplier, date.fromisoformat(report["through"]), refresh)
        products = [p for p in products if scope.matches(report["account"], None, p["code"])]
        net = sum((p["net"] for p in products), Decimal(0))
        products = [dict(p, share=p["net"] / net if net > 0 else None) for p in products]
        report = dict(report, net=net, profit=sum(p["profit"] for p in products),
                      lossCount=sum(p["profit"] < 0 for p in products))
    account_clean = (account or "").strip().casefold()
    code_clean = (code or "").strip().casefold()
    report_account = str(report.get("account") or "").strip().casefold()
    pq = prepare_query(search, max_len=160)

    matches = []
    scores = {}
    for p in products:
        if code_clean and not (account_clean == report_account and code_clean == str(p.get("code") or "").strip().casefold()):
            continue
        if pq is not None:
            fields = [
                (p.get("code"), 3.0, True),
                (p.get("sku"), 2.8, True),
                (p.get("name"), 2.2),
                (p.get("brand"), 1.6),
                (p.get("category"), 1.4),
            ]
            s = score_record(pq, fields)
            if s <= 0.0:
                continue
            scores[p["code"]] = s
        matches.append(p)

    effective_sort = (sort or "").strip().lower() or ("relevance" if pq is not None else "profit")
    if effective_sort not in PROFIT_SORTS:
        raise ValueError("Невідоме сортування рейтингу товарів")

    if effective_sort == "relevance":
        matches.sort(
            key=lambda p: (
                -scores.get(p["code"], 0.0),
                p["profit"] is None,
                -(p["profit"] or Decimal(0)),
                uk_sort_key(p.get("name")),
                p["code"],
            )
        )
    elif effective_sort == "name_asc":
        matches.sort(key=lambda p: (uk_sort_key(p.get("name")), p["code"]))
    elif effective_sort == "name_desc":
        matches.sort(key=lambda p: p["code"])
        matches.sort(key=lambda p: uk_sort_key(p.get("name")), reverse=True)
    elif effective_sort == "code_asc":
        matches.sort(key=lambda p: (uk_sort_key(p.get("code")), uk_sort_key(p.get("name"))))
    elif effective_sort == "code_desc":
        matches.sort(key=lambda p: uk_sort_key(p.get("name")))
        matches.sort(key=lambda p: uk_sort_key(p.get("code")), reverse=True)
    else:
        field = {"profit": "profit", "lowest": "profit", "margin": "margin", "sales": "net"}[effective_sort]
        direction = 1 if effective_sort == "lowest" else -1
        matches.sort(key=lambda p: (p[field] is None, direction * (p[field] or 0), uk_sort_key(p.get("name")), p["code"]))

    effective_size = DEFAULT_PAGE_SIZE if page_size is None else max(1, min(MAX_PAGE_SIZE, int(page_size)))
    total_pages = max(1, (len(matches) + effective_size - 1) // effective_size)
    safe_page = min(max(1, int(page or 1)), total_pages)
    return dict(
        available=True,
        **{k: v for k, v in report.items() if k != "products"},
        total=len(products),
        matches=len(matches),
        page=safe_page,
        pageSize=effective_size,
        totalPages=total_pages,
        rows=matches[(safe_page - 1) * effective_size : safe_page * effective_size],
    )
