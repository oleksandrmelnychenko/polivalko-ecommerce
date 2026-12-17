"""Dated evidence for attribution only. This is never a purchase or a cost movement."""
from .source import has_supplier_links


def read_links(conn, through):
    if not has_supplier_links(conn):
        return []
    return list(conn.execute("""
        SELECT DISTINCT ON (l.product_id,l.dntrade_ref)
               l.product_id::text AS product, l.dntrade_ref::text AS ref,
               lower(l.product_code) AS code, l.effective_day AS day,
               CASE WHEN p.source_id IS NULL THEN 'polivalko-native:' || p.id::text
                    ELSE p.source_account || ':' || lower(p.source_id) END AS supplier_key,
               trim(p.title) AS supplier
        FROM accounting.product_supplier_links l
        JOIN accounting.partners original ON original.id=l.partner_id
        JOIN accounting.partners p ON p.id=coalesce(original.merged_into,original.id)
        WHERE l.revoked_at IS NULL AND l.effective_day<=%s
        ORDER BY l.product_id,l.dntrade_ref,l.effective_day DESC
    """, (through,)))


def apply_links(assigned, history, links, catalog):
    """A real receipt on the same or a later date wins. Never borrow its price."""
    applied = {}
    for row in links:
        pid = row["product"]
        if pid not in catalog:
            continue
        if any(r["day"] >= row["day"] for r, _ in history.get(pid, ())):
            continue
        assigned[pid] = (row["supplier_key"], row["supplier"])
        applied[pid] = row["day"]
    return applied
