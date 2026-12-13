"use client";

import { useCallback, useSyncExternalStore } from "react";
import { createTimedAbort } from "./abort-timeout";
import { browserApi } from "@polivalko/shared/api/browser";

/**
 * Live availability of the products a page shows. The page itself may be minutes old (the CDN keeps a copy), so after
 * loading the browser asks `/api/v1/catalog/availability` for every product on the page in one request, and again
 * when the shopper comes back to the tab. A product sold out a moment ago stops offering «До кошика»; one back in
 * stock offers it again. Checkout checks the stock once more, so this only keeps the page honest.
 */
export type LiveStock = { inStock: boolean; deliveryNote?: string | null } | null;

const MAX_PER_REQUEST = 100;
const MAX_INACTIVE = 300;
const REFRESH_AFTER_MS = 15_000;

const known = new Map<string, LiveStock>();
const fetchedAt = new Map<string, number>();
const watched = new Map<string, Set<() => void>>();
const inactive = new Set<string>();
const pending = new Map<string, symbol>();
let queued = new Set<string>();
let scheduled = false;

function notify(ids: Iterable<string>) {
  // A pack group can be watching several products in the same response.
  const listeners = new Set<() => void>();
  for (const id of ids) watched.get(id)?.forEach(listener => listeners.add(listener));
  listeners.forEach(listener => listener());
}

// Only evict products that no visible card or pack still needs.
function rememberInactive(id: string) {
  if (watched.has(id) || !known.has(id)) return;
  inactive.add(id);
  if (inactive.size <= MAX_INACTIVE) return;
  const oldest = inactive.values().next().value;
  if (oldest === undefined) return;
  inactive.delete(oldest);
  known.delete(oldest);
  fetchedAt.delete(oldest);
}

function setKnown(id: string, next: LiveStock, at: number, changed: Set<string>) {
  fetchedAt.set(id, at);
  const prev = known.get(id);
  if (prev === next) return;
  if (prev && next && prev.inStock === next.inStock && (prev.deliveryNote ?? null) === (next.deliveryNote ?? null)) {
    return;
  }
  known.set(id, next);
  rememberInactive(id);
  changed.add(id);
}

async function load(ids: string[]) {
  const batch = Symbol();
  for (const id of ids) pending.set(id, batch);
  for (let start = 0; start < ids.length; start += MAX_PER_REQUEST) {
    const chunk = ids.slice(start, start + MAX_PER_REQUEST).filter(id => {
      if (pending.get(id) !== batch) return false;
      if (start === 0 || watched.has(id)) return true;
      pending.delete(id);
      return false;
    });
    if (!chunk.length) continue;
    const changed = new Set<string>();
    const timed = createTimedAbort(10_000);
    const now = Date.now();
    try {
      const { data } = await browserApi.GET("/api/v1/catalog/availability", { params: { query: { ids: chunk.join(",") } }, cache: "no-store", signal: timed.signal });
      if (!data) throw new Error("no answer");
      const answered = new Map(data.map((row) => [row.productId, row]));
      // A product the answer leaves out is hidden or gone: it cannot be bought.
      for (const id of chunk) {
        if (pending.get(id) !== batch) continue;
        const row = answered.get(id);
        setKnown(id, row ? { inStock: row.inStock, deliveryNote: row.deliveryNote ?? null } : { inStock: false, deliveryNote: null }, now, changed);
      }
    } catch {
      for (const id of chunk) {
        if (pending.get(id) === batch) setKnown(id, null, now, changed);
      }
    } finally {
      timed.cleanup();
      for (const id of chunk) {
        if (pending.get(id) === batch) pending.delete(id);
      }
    }
    notify(changed);
  }
}

function request(ids: Iterable<string>) {
  for (const id of ids) {
    if (id && !pending.has(id)) queued.add(id);
  }
  if (scheduled || queued.size === 0) return;
  scheduled = true;
  // Every component of the page registers in the same render: one request covers them all.
  setTimeout(() => {
    scheduled = false;
    const ids = [...queued];
    queued = new Set();
    if (ids.length) void load(ids);
  }, 0);
}

function isStale(id: string, now = Date.now()): boolean {
  const at = fetchedAt.get(id);
  return at === undefined || !known.has(id) || now - at >= REFRESH_AFTER_MS;
}

/** Asks again for one product, after a failed check. */
export function recheckStock(productId: string) {
  // Explicit retries supersede any older response for this product.
  pending.delete(productId);
  inactive.delete(productId);
  known.delete(productId);
  fetchedAt.delete(productId);
  notify([productId]);
  request([productId]);
}

if (typeof window !== "undefined") {
  const refresh = () => {
    if (document.visibilityState !== "visible") return;
    const now = Date.now();
    const stale = [...watched.keys()].filter((id) => isStale(id, now));
    if (stale.length) request(stale);
  };
  document.addEventListener("visibilitychange", refresh);
  window.addEventListener("pageshow", (event) => {
    if (!event.persisted) return;
    // A request started before the page was frozen can no longer establish freshness.
    for (const id of watched.keys()) pending.delete(id);
    request(watched.keys());
  });
}

function resolveSnapshot(productId: string | null | undefined, packIds?: readonly string[] | null): LiveStock | undefined {
  if (!productId) return undefined;
  if (!packIds || packIds.length <= 1) return known.get(productId);

  const ids = packIds.includes(productId) ? packIds : [productId, ...packIds];
  for (const id of ids) {
    if (!known.has(id)) return undefined;
  }

  const rep = known.get(productId);
  if (rep?.inStock) return rep;

  for (const id of ids) {
    const entry = known.get(id);
    if (entry?.inStock && !entry.deliveryNote) return entry;
  }
  for (const id of ids) {
    const entry = known.get(id);
    if (entry?.inStock) return entry;
  }
  for (const id of ids) {
    const entry = known.get(id);
    if (entry !== null && entry !== undefined) return entry;
  }
  return null;
}

/**
 * The live stock of a product (or pack group when `packIds` has multiple items): undefined until the first answer,
 * null when the check failed, otherwise `{ inStock, deliveryNote }`.
 * The page's own value is what the HTML said; components show it until the live one arrives.
 */
export function useLiveStock(productId: string | null | undefined, packIds?: readonly string[] | null): LiveStock | undefined {
  const packKey = packIds && packIds.length > 1 ? packIds.join(",") : "";

  const subscribe = useCallback((listener: () => void) => {
    if (!productId) return () => {};
    const rawIds = packKey ? packKey.split(",") : [productId];
    const ids = rawIds.includes(productId) ? rawIds : [productId, ...rawIds];
    const now = Date.now();
    const toFetch: string[] = [];

    for (const id of ids) {
      inactive.delete(id);
      const listeners = watched.get(id) ?? new Set<() => void>();
      listeners.add(listener);
      watched.set(id, listeners);
      // A page reached by client navigation may show products already asked about: ask again once each product's answer is old.
      if (isStale(id, now)) toFetch.push(id);
    }
    if (toFetch.length) request(toFetch);

    return () => {
      for (const id of ids) {
        const listeners = watched.get(id);
        listeners?.delete(listener);
        if (!listeners?.size) {
          watched.delete(id);
          queued.delete(id);
          rememberInactive(id);
        }
      }
    };
  }, [productId, packKey]);

  return useSyncExternalStore(
    subscribe,
    () => resolveSnapshot(productId, packIds),
    () => undefined,
  );
}
