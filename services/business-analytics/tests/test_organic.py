import io
import json
import os
import unittest
from datetime import date
from unittest.mock import Mock, patch

from analytics import organic, server


class OrganicTest(unittest.TestCase):
    def test_collect_is_internal_and_requires_a_configured_service(self):
        payload = json.dumps(dict(day=str(server.now().date()), source="search")).encode()
        env = {"REQUEST_METHOD": "POST", "PATH_INFO": "/organic/collect",
               "CONTENT_LENGTH": str(len(payload)), "wsgi.input": io.BytesIO(payload)}
        with patch.dict(os.environ, BUSINESS_ANALYTICS_AUTH_SECRET="", REQUIRE_INTERNAL_AUTH="0"):
            self.assertEqual(server.dispatch(env)[0], 503)
        authorized = dict(env, HTTP_X_INTERNAL_AUTH="test-secret")
        with patch.dict(os.environ, BUSINESS_ANALYTICS_AUTH_SECRET="test-secret", SEO_GOOGLE_ENABLED="0"):
            self.assertEqual(server.dispatch(env)[0], 401)
            self.assertEqual(server.dispatch(authorized)[0], 503)
        with patch.dict(os.environ, BUSINESS_ANALYTICS_AUTH_SECRET="test-secret"), \
             patch.object(organic, "enabled", return_value=True), patch.object(organic, "collect", return_value={"pages": {}}):
            self.assertEqual(server.dispatch(authorized), (200, {"pages": {}}))
            with self.assertRaises(ValueError):
                server.dispatch(dict(authorized, CONTENT_LENGTH="5000000"))

    def test_production_guard_and_json_credentials(self):
        with patch.dict(os.environ, ANALYTICS_PRODUCTION_PROJECT="target", VERCEL_PROJECT_ID="target",
                        VERCEL_ENV="preview", SEO_GOOGLE_CREDENTIALS_JSON="{}", SEO_GOOGLE_ENABLED="1"):
            self.assertFalse(organic.enabled())
            os.environ["VERCEL_ENV"] = "production"
            self.assertTrue(organic.enabled())
            os.environ["VERCEL_PROJECT_ID"] = "another"
            self.assertFalse(organic.enabled())

    def test_collect_rejects_unknown_operations_and_wrong_ga_property(self):
        with patch.object(organic, "_client") as client, patch.dict(os.environ, SEO_GA4_PROPERTY_ID="123"):
            for body in ({"source": "anything"}, {"source": "ga", "property": "124"}):
                with self.assertRaises(ValueError):
                    organic.collect(dict(body, day=str(date.today())), date.today())
            client.assert_not_called()

    def test_collect_search_matches_worker_period(self):
        today = date(2026, 12, 13)
        with patch.object(organic, "_client"), patch.object(organic, "_post", return_value={"rows": []}):
            result = organic.collect({"source": "search", "day": str(today)}, today)
            self.assertEqual(result["updated"], str(today))
            self.assertEqual((result["start"], result["end"]), ("2026-11-12", "2026-12-09"))

    def test_anonymous_traffic_new_query_and_weighted_position(self):
        path = organic.SITE + "catalog/test"
        def row(keys, count, position):
            return dict(keys=keys, clicks=1, impressions=count, position=position)
        post = Mock(side_effect=[
            {"rows": [row([path, "інше"], 1, 2)]},
            {"rows": [row([path, "нове"], 2, 3), row([path, "Інше"], 1, 2)]},
            {"rows": [row([path,], 30, 8), row([path + "?tag=x"], 10, 4),
                      row(["https://other.com/"], 30, 1)]},
        ])
        report = organic.search_report(post, date(2026, 11, 1), date(2026, 11, 28))
        self.assertEqual(post.call_args_list[0].args[1]["startDate"], "2026-10-04")
        self.assertEqual(post.call_args_list[0].args[1]["endDate"], "2026-10-31")
        self.assertEqual(report["pages"], {"/catalog/test": [2, 40, 7]})
        self.assertEqual([r[-1] for r in report["queries"]["/catalog/test"]], [True, False])

    def test_organic_ga_only(self):
        def row(path):
            return {"dimensionValues": [{"value": path}], "metricValues": [
                {"value": v} for v in ("8", "3", "2", "1", "25.5")]}
        post = Mock(return_value={"rows": [row("/catalog/x"), row("(not set)"), row("/order/secret")]})
        report = organic.analytics_report(post, "123", date.today(), date.today())
        self.assertEqual(report["pages"], {"/catalog/x": [8, 3, 2, 1, 25.5]})
        request = post.call_args.args[1]
        self.assertEqual(request["dimensionFilter"]["filter"]["stringFilter"]["value"], "google / organic")
        self.assertEqual(request["currencyCode"], "UAH")
        with self.assertRaises(ValueError):
            organic.analytics_report(post, "G-123", date.today(), date.today())

    def test_inspections_rotate_and_prune(self):
        post = Mock(return_value={"inspectionResult": {"indexStatusResult": {"verdict": "PASS"}}})
        paths = {"/catalog/y", "/product/z"}
        with patch.object(organic, "INSPECTIONS", 1):
            first = organic.check_index(post, paths, {"/removed": {}}, date(2026, 1, 1))
            self.assertEqual(list(first["pages"]), ["/catalog/y"])
            second = organic.check_index(post, paths, first["pages"], date(2026, 1, 2))
            self.assertEqual(second["pages"]["/product/z"]["verdict"], "PASS")
            self.assertEqual(second["pages"]["/catalog/y"]["day"], "2026-01-01")

    def test_inspection_batch_resumes_on_another_instance_and_stops_at_100(self):
        today = date(2026, 12, 13)
        sites = {f"/catalog/x-{n}" for n in range(115)}
        post = Mock(return_value={"inspectionResult": {"indexStatusResult": {"verdict": "PASS"}}})
        state = {}
        for i in range(11):
            state = organic.check_index(post, sites, state.get("pages", {}), today)
            self.assertEqual(len(state["pages"]), min(100, (i + 1) * 10))
            self.assertEqual("updated" in state, i >= 9)
        self.assertEqual(post.call_count, 100)
        self.assertEqual(len({call.args[1]["inspectionUrl"] for call in post.call_args_list}), 100)
