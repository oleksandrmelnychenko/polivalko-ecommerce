"""WSGI entrypoint for the standalone Vercel deployment."""

import os

os.environ.setdefault("REQUIRE_INTERNAL_AUTH", "1")

from product_analytics import app as product_service

app = product_service.app
