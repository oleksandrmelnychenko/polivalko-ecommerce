from decimal import Decimal
from io import BytesIO
import json
import os
from time import perf_counter
from unittest import TestCase
from unittest.mock import patch

from product_analytics.app import _encode_json_fallback, app
from product_analytics.report import _to_decimal
from product_analytics.search_utils import build_category_tree, normalize_text


def _wsgi_call(method, path, body=b"", headers=None):
    env = {
        "REQUEST_METHOD": method,
        "PATH_INFO": path,
        "CONTENT_TYPE": "application/json",
        "CONTENT_LENGTH": str(len(body)),
        "wsgi.input": BytesIO(body),
    }
    if headers:
        env.update(headers)
    status = []
    chunks = app(env, lambda s, _h: status.append(s))
    return status[0], json.loads(b"".join(chunks).decode("utf-8"))


class ProductAnalyticsSecurityTests(TestCase):
    def test_internal_auth_enforced_when_configured_and_health_stays_public(self):
        with patch.dict(os.environ, {"PRODUCT_ANALYTICS_AUTH_SECRET": "s3cr3t-token"}, clear=False):
            status, payload = _wsgi_call("GET", "/health/live")
            self.assertTrue(status.startswith("200"))
            self.assertEqual(payload, {"status": "ok"})

            unauth_status, _ = _wsgi_call("POST", "/v1/product-analytics", b"{}")
            self.assertTrue(unauth_status.startswith("401"))

            wrong_status, _ = _wsgi_call(
                "POST",
                "/v1/product-analytics",
                b"{}",
                {"HTTP_X_INTERNAL_AUTH": "wrong-token"},
            )
            self.assertTrue(wrong_status.startswith("401"))

            # Valid token proceeds to payload validation (400 instead of 401)
            ok_status, _ = _wsgi_call(
                "POST",
                "/v1/product-analytics",
                b"{}",
                {"HTTP_X_INTERNAL_AUTH": "s3cr3t-token"},
            )
            self.assertTrue(ok_status.startswith("400"))

        with patch.dict(os.environ, {"PRODUCT_ANALYTICS_AUTH_SECRET": "", "REQUIRE_INTERNAL_AUTH": "1"}, clear=False):
            closed_status, _ = _wsgi_call("POST", "/v1/product-analytics", b"{}")
            self.assertTrue(closed_status.startswith("503"))

    def test_unit_regex_has_no_quadratic_redos(self):
        pathological = "9" * 15000 + "x"
        t0 = perf_counter()
        normalize_text(pathological)
        elapsed = perf_counter() - t0
        self.assertLess(elapsed, 0.2, f"Expected linear time, took {elapsed:.3f}s")

    def test_category_tree_caps_pathological_depth(self):
        rows = [{"id": f"c{i}", "name": f"Cat {i}", "parent_id": f"c{i - 1}" if i > 0 else None} for i in range(100)]
        _, descendants, paths = build_category_tree(rows)
        self.assertLessEqual(len(descendants["c0"]), 33)
        self.assertLessEqual(len(paths["c99"].split(" / ")), 32)

    def test_decimal_rejects_bool_and_extreme_exponents(self):
        with self.assertRaises(ValueError):
            _to_decimal(True)
        with self.assertRaises(ValueError):
            _to_decimal(False)
        with self.assertRaises(ValueError):
            _to_decimal("1e20")
        with self.assertRaises(ValueError):
            _encode_json_fallback(Decimal("1e50"))
