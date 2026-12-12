"""WSGI entrypoint for the standalone Vercel deployment."""

import os

os.environ.setdefault("REQUIRE_INTERNAL_AUTH", "1")

from analytics import server

app = server.app
