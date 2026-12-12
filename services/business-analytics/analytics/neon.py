"""PostgreSQL sessions over Neon's TLS WebSocket endpoint on port 443."""
import io
import json
import logging
import socket
import ssl
from collections import defaultdict
from contextlib import contextmanager
from decimal import Decimal
from threading import BoundedSemaphore, Lock
from time import monotonic

try:
    import simplejson as _fast_json
except ImportError:  # pragma: no cover -- fallback for minimal test environments without simplejson
    _fast_json = None

try:
    from pg8000 import dbapi
except ImportError:  # pragma: no cover -- only needed when connecting over Neon WebSockets
    dbapi = None

try:
    from websocket import create_connection
except ImportError:  # pragma: no cover -- only needed when connecting over Neon WebSockets
    create_connection = None


def _loads_json_decimal(value):
    if _fast_json is not None:
        return _fast_json.loads(value, use_decimal=True)
    return json.loads(value, parse_float=Decimal)


class FrameStream(io.RawIOBase):
    """Expose binary WebSocket frames as the buffered stream used by pg8000."""

    def __init__(self, ws):
        self.ws = ws
        self.remaining = memoryview(b"")

    def readable(self):
        return True

    def writable(self):
        return True

    def readinto(self, target):
        if not self.remaining:
            frame = self.ws.recv()
            if not frame:
                return 0
            if not isinstance(frame, bytes):
                raise OSError("Expected a binary PostgreSQL frame")
            self.remaining = memoryview(frame)
        length = min(len(target), len(self.remaining))
        target[:length] = self.remaining[:length]
        self.remaining = self.remaining[length:]
        return length

    def write(self, data):
        self.ws.send_binary(bytes(data))
        return len(data)

    def makefile(self, mode):
        return io.BufferedRWPair(self, self)


class Session:
    def __init__(self, connection):
        self.connection = connection
        self._session_verified_db = None
        self._has_purchase_lines = False

    def execute(self, sql, params=()):
        cursor = self.connection.cursor()
        try:
            cursor.execute(sql, params)
        except dbapi.DatabaseError as exc:
            details = exc.args[0] if exc.args and isinstance(exc.args[0], dict) else {}
            # Log only the static query shape, code and parser position. Driver
            # messages and parameters can contain accounting or connection data.
            first_line = sql.strip().splitlines()[0].split(" AS ")[0][:72]
            logging.getLogger(__name__).error("Analytics SQL failed (statement=%s, SQLSTATE=%s, position=%s)",
                                              first_line, details.get("C"), details.get("P"))
            raise
        columns = [c[0] for c in (cursor.description or [])]
        return Rows(dict(zip(columns, row)) for row in cursor) if columns else Rows(())


class Rows:
    def __init__(self, rows):
        self.rows = iter(rows)

    def __iter__(self):
        return self.rows

    def fetchone(self):
        return next(self.rows, None)

    def fetchall(self):
        return list(self.rows)


_POOL_MAX_SIZE = 4
_ACTIVE_MAX_CONNS = 6
_POOL_MAX_IDLE_SEC = 75.0
_POOL_MAX_AGE_SEC = 540.0
_POOL_PING_AFTER_SEC = 15.0
_pool_lock = Lock()
_active_sem = BoundedSemaphore(_ACTIVE_MAX_CONNS)
_pool: dict[tuple, list] = defaultdict(list)


class _PooledConnection:
    __slots__ = ("raw", "tls", "ws", "connection", "session", "created_at", "last_used")

    def __init__(self, raw, tls, ws, connection):
        now = monotonic()
        self.raw = raw
        self.tls = tls
        self.ws = ws
        self.connection = connection
        self.session = Session(connection)
        self.created_at = now
        self.last_used = now

    def close(self):
        for fn in (
            self.connection.close,
            lambda: self.ws.close(timeout=2),
            self.tls.close,
            self.raw.close,
        ):
            try:
                fn()
            except Exception:  # noqa: BLE001 -- best-effort cleanup of broken socket/session
                pass


def _pool_key(settings):
    return (
        settings["host"].split(",")[0],
        settings["dbname"],
        settings["user"],
        settings.get("sslrootcert", ""),
    )


def _open_connection(settings):
    host = settings["host"].split(",")[0]
    certs = ssl.create_default_context(cafile=settings["sslrootcert"])
    # Use only the addresses validated by the production configuration. Prefer IPv4 on Vercel.
    addresses = sorted(settings["hostaddr"].split(","), key=lambda address: ":" in address)
    failures = []
    raw = None
    for address in addresses:
        try:
            raw = socket.create_connection((address, 443), timeout=12)
            break
        except OSError as exc:
            failures.append(("IPv6" if ":" in address else "IPv4", exc.errno))
            if address == addresses[-1]:
                logging.getLogger(__name__).error("Neon HTTPS endpoint unreachable (%s)", failures)
                raise
    tls = None
    ws = None
    try:
        tls = certs.wrap_socket(raw, server_hostname=host)
        try:
            ws = create_connection(
                "wss://" + host + "/v2",
                socket=tls,
                timeout=15,
                redirect_limit=0,
                suppress_origin=True,
            )
        except Exception as exc:
            logging.getLogger(__name__).error(
                "Neon WebSocket upgrade failed (%s, HTTP %s)",
                type(exc).__name__,
                getattr(exc, "status_code", None),
            )
            raise
        ws.settimeout(130)
        # TLS with hostname verification is established before any Postgres credentials are sent.
        connection = dbapi.connect(
            user=settings["user"],
            password=settings["password"],
            database=settings["dbname"],
            host=host,
            sock=FrameStream(ws),
            ssl_context=False,
            application_name="polivalko-business-analytics",
        )
        for oid in (114, 3802):
            connection.register_in_adapter(oid, _loads_json_decimal)
        entry = _PooledConnection(raw, tls, ws, connection)
        check = entry.session.execute(
            "SELECT set_config('default_transaction_isolation', 'repeatable read', false), "
            "set_config('default_transaction_read_only', 'on', false), "
            "set_config('statement_timeout', '120s', false), "
            "set_config('lock_timeout', '3s', false), "
            "current_database() AS db, "
            "current_setting('default_transaction_read_only') AS dro, "
            "(to_regclass('accounting.purchase_lines') IS NOT NULL) AS has_pl"
        ).fetchone()
        connection.rollback()
        if not check or check["db"] != settings["dbname"] or check["dro"] != "on":
            entry.close()
            raise RuntimeError("Не вдалося підтвердити основне підключення")
        entry.session._session_verified_db = check["db"]
        entry.session._has_purchase_lines = bool(check.get("has_pl"))
        return entry
    except Exception:
        for fn in (
            (lambda: ws.close(timeout=2)) if ws is not None else None,
            tls.close if tls is not None else None,
            raw.close if raw is not None else None,
        ):
            if fn is not None:
                try:
                    fn()
                except Exception:  # noqa: BLE001
                    pass
        raise


def _acquire(settings):
    key = _pool_key(settings)
    while True:
        candidate = None
        expired = []
        now = monotonic()
        with _pool_lock:
            bucket = _pool.get(key)
            while bucket:
                entry = bucket.pop()
                if (now - entry.last_used) > _POOL_MAX_IDLE_SEC or (now - entry.created_at) > _POOL_MAX_AGE_SEC:
                    expired.append(entry)
                else:
                    candidate = entry
                    break
        for old in expired:
            old.close()
        if candidate is None:
            return _open_connection(settings)
        if (now - candidate.last_used) > _POOL_PING_AFTER_SEC:
            try:
                candidate.session.execute("SELECT 1").fetchone()
                candidate.connection.rollback()
            except Exception:  # noqa: BLE001 -- discard stale Neon WebSocket and reconnect
                candidate.close()
                continue
        return candidate


def _release(settings, entry, healthy):
    if not healthy:
        entry.close()
        return
    now = monotonic()
    if (now - entry.created_at) > _POOL_MAX_AGE_SEC:
        entry.close()
        return
    try:
        entry.connection.rollback()
    except Exception:  # noqa: BLE001
        entry.close()
        return
    entry.last_used = now
    key = _pool_key(settings)
    evict = None
    with _pool_lock:
        bucket = _pool[key]
        if len(bucket) < _POOL_MAX_SIZE:
            bucket.append(entry)
        else:
            evict = entry
    if evict is not None:
        evict.close()


def close_pool():
    with _pool_lock:
        entries = [entry for bucket in _pool.values() for entry in bucket]
        _pool.clear()
    for entry in entries:
        entry.close()


@contextmanager
def connect(settings):
    if not _active_sem.acquire(timeout=30):
        raise TimeoutError("Перевищено ліміт одночасних підключень до бази даних")
    entry = None
    healthy = False
    try:
        entry = _acquire(settings)
        yield entry.session
        healthy = True
    finally:
        if entry is not None:
            _release(settings, entry, healthy)
        _active_sem.release()


@contextmanager
def websocket_session(tls, settings, host):
    try:
        ws = create_connection("wss://" + host + "/v2", socket=tls, timeout=15, redirect_limit=0,
                               suppress_origin=True)
    except Exception as exc:
        logging.getLogger(__name__).error("Neon WebSocket upgrade failed (%s, HTTP %s)",
                                          type(exc).__name__, getattr(exc, "status_code", None))
        raise
    try:
        ws.settimeout(130)
        # TLS with hostname verification is established before any Postgres credentials are sent.
        with dbapi.connect(user=settings["user"], password=settings["password"], database=settings["dbname"],
                           host=host, sock=FrameStream(ws), ssl_context=False,
                           application_name="polivalko-business-analytics") as connection:
            for oid in (114, 3802):
                connection.register_in_adapter(oid, _loads_json_decimal)
            yield Session(connection)
    finally:
        ws.close(timeout=2)
