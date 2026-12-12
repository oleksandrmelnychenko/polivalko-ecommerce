from datetime import date
from decimal import Decimal
from io import BytesIO
import json
import os
from time import perf_counter
from unittest import TestCase
from unittest.mock import patch

from analytics import markets as mk
from analytics import offers
from analytics.search_utils import build_category_tree, normalize_text
from analytics.server import app
from analytics.source import target


def _wsgi_call(method, path, qs="", body=b"", headers=None):
    env = {
        "REQUEST_METHOD": method,
        "PATH_INFO": path,
        "QUERY_STRING": qs,
        "CONTENT_LENGTH": str(len(body)) if body else "",
        "wsgi.input": BytesIO(body),
    }
    if headers:
        env.update(headers)
    status = []
    chunks = app(env, lambda s, _h: status.append(s))
    return status[0], json.loads(b"".join(chunks).decode("utf-8"))


class BusinessAnalyticsSecurityTests(TestCase):
    def test_internal_auth_and_diagnostic_route_gating(self):
        with patch.dict(os.environ, {"BUSINESS_ANALYTICS_AUTH_SECRET": "top-secret-key"}, clear=False):
            live_status, _ = _wsgi_call("GET", "/health/live")
            self.assertTrue(live_status.startswith("200"))

            unauth_status, _ = _wsgi_call("GET", "/status")
            self.assertTrue(unauth_status.startswith("401"))

            bad_status, _ = _wsgi_call("GET", "/status", headers={"HTTP_X_INTERNAL_AUTH": "nope"})
            self.assertTrue(bad_status.startswith("401"))

            ok_status, _ = _wsgi_call("GET", "/status", headers={"HTTP_X_INTERNAL_AUTH": "top-secret-key"})
            self.assertTrue(ok_status.startswith("200"))

            bearer_status, _ = _wsgi_call(
                "GET",
                "/status",
                headers={"HTTP_AUTHORIZATION": "Bearer top-secret-key"},
            )
            self.assertTrue(bearer_status.startswith("200"))

            # /checks/last-closed-year disabled by default even when authenticated
            diag_status, _ = _wsgi_call(
                "GET",
                "/checks/last-closed-year",
                headers={"HTTP_X_INTERNAL_AUTH": "top-secret-key"},
            )
            self.assertTrue(diag_status.startswith("404"))

        with patch.dict(
            os.environ,
            {"BUSINESS_ANALYTICS_AUTH_SECRET": "", "REQUIRE_INTERNAL_AUTH": "1"},
            clear=False,
        ):
            closed_status, _ = _wsgi_call("GET", "/status")
            self.assertTrue(closed_status.startswith("503"))

    def test_markets_exact_phone_and_edrpou_search_blocks_prefix_oracle(self):
        today = date(2026, 6, 1)
        headers = [
            dict(
                account="a",
                entity_type="invoice",
                kind="out",
                status="active",
                currency="UAH",
                partner="p-1",
                name="ФОП Коваленко",
                partner_phone="+380501234567",
                partner_edrpou="12345678",
                region="Одеська",
                city="Одеса",
                buyer_region="Одеська",
                buyer_city="Одеса",
                count=1,
                amount=Decimal("500"),
                invalid=0,
                last_day=date(2026, 5, 1),
            ),
        ]
        summary = mk.summarize(headers, [])
        with patch.dict("analytics.markets._cache", {2026: (float("inf"), today, summary)}, clear=True):
            # Full phone (local, international, formatted) and full EDRPOU match cleanly
            for exact_query in ("0501234567", "+380501234567", "+38 (050) 123-45-67", "12345678"):
                res = mk.markets(2026, today, page=1, search=exact_query)
                self.assertEqual([p["id"] for p in res["partners"]], ["p-1"], f"Expected exact match for {exact_query}")

            # Partial prefixes MUST NOT match (eliminates character-by-character extraction oracle)
            for prefix_query in ("05", "050", "050123", "380501", "1234", "123456", "4567"):
                res = mk.markets(2026, today, page=1, search=prefix_query)
                self.assertEqual(res["partners"], [], f"Prefix oracle leaked match for {prefix_query}")

    def test_unit_regex_has_no_quadratic_redos_and_category_depth_is_capped(self):
        pathological = "9" * 15000 + "x"
        t0 = perf_counter()
        normalize_text(pathological)
        self.assertLess(perf_counter() - t0, 0.2)

        rows = [{"id": f"c{i}", "name": f"Cat {i}", "parent_id": f"c{i - 1}" if i > 0 else None} for i in range(80)]
        _, descendants, paths = build_category_tree(rows)
        self.assertLessEqual(len(descendants["c0"]), 33)
        self.assertLessEqual(len(paths["c79"].split(" / ")), 32)

    def test_offers_output_validation_rejects_injected_links_phones_iban_and_html(self):
        self.assertEqual(
            offers._validate_generated_intro("Добрий день! Підкажіть, які позиції та кількість вам потрібні."),
            "Добрий день! Підкажіть, які позиції та кількість вам потрібні.",
        )
        for bad in (
            "Оплатіть за посиланням https://evil.example/pay",
            "Надішліть на user@evil.example",
            "Перекажіть на UA213223130000026007233566001",
            "Зателефонуйте +380501234567",
            "Привіт <script>alert(1)</script>",
        ):
            with self.assertRaises(ValueError, msg=f"Should reject unsafe output: {bad}"):
                offers._validate_generated_intro(bad)

    def test_source_rejects_sslmode_require_and_invalid_neon_host(self):
        with patch.dict(
            os.environ,
            {
                "ANALYTICS_PRODUCTION_PROJECT": "prj_123",
                "VERCEL_ENV": "production",
                "VERCEL_PROJECT_ID": "prj_123",
                "PGHOST_UNPOOLED": "bad..host.neon.tech",
                "PGDATABASE": "neondb",
                "PGUSER": "ro",
                "PGPASSWORD": "pw",
            },
            clear=True,
        ):
            with self.assertRaises(ValueError):
                target()

        import tempfile
        with tempfile.NamedTemporaryFile("w", delete=False) as tf:
            tf.write("host=prod.example dbname=sales user=ro sslmode=require")
            dsn_path = tf.name
        try:
            with patch.dict(
                os.environ,
                {
                    "PRODUCTION_ANALYTICS_HOST": "prod.example",
                    "PRODUCTION_ANALYTICS_DATABASE": "sales",
                    "PRODUCTION_ANALYTICS_DSN_FILE": dsn_path,
                },
                clear=True,
            ):
                with self.assertRaises(ValueError):
                    target()
        finally:
            os.unlink(dsn_path)

    def test_dashboard_custom_range_rejects_ancient_from_date(self):
        status, _ = _wsgi_call("GET", "/documents", "analysis=dashboard&from=0001-01-01&to=0001-01-10")
        self.assertTrue(status.startswith("400"))
