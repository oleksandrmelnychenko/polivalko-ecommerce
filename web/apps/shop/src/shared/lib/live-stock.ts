"use client";

import { useEffect, useSyncExternalStore } from "react";
import { browserApi } from "@polivalko/shared/api/browser";

/**
 * Live availability of the products a page shows. The page itself may be minutes old (the CDN keeps a copy), so after
 * loading the browser asks `/api/v1/catalog/availability` for every product on the page in one request, and again
 * when the shopper comes back to the tab. A product sold out a moment ago stops offering «До кошика»; one back in
 * stock offers it again. Checkout checks the stock once more, so this only keeps the page honest.
 */
export type LiveStock = { inStock: boolean; deliveryNote?: string | null } | null;

const MAX_PER_REQUEST = 100;
const REFRESH_AFTER_MS = 15_000;

const known = new Map<string, LiveStock>();
const fetchedAt = new Map<string, number>();
const watched = new Map<string, number>();
const listeners = new Set<() => void>();
let queued = new Set<string>();
let scheduled = false;

function notify() {
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

function setKnown(id: string, next: LiveStock, at: number) {
  fetchedAt.set(id, at);
  const prev = known.get(id);
  if (prev && next && prev.inStock === next.inStock && (prev.deliveryNote ?? null) === (next.deliveryNote ?? null)) {
    return;
  }
  known.set(id, next);
}

async function load(ids: string[]) {
  for (let start = 0; start < ids.length; start += MAX_PER_REQUEST) {
    const chunk = ids.slice(start, start + MAX_PER_REQUEST);
    const now = Date.now();
    try {
      const { data } = await browserApi.GET("/api/v1/catalog/availability", { params: { query: { ids: chunk.join(",") } }, cache: "no-store" });
      if (!data) throw new Error("no answer");
      const answered = new Map(data.map((row) => [row.productId, row]));
      // A product the answer leaves out is hidden or gone: it cannot be bought.
      for (const id of chunk) {
        const row = answered.get(id);
        setKnown(id, row ? { inStock: row.inStock, deliveryNote: row.deliveryNote ?? null } : { inStock: false, deliveryNote: null }, now);
      }
    } catch {
      for (const id of chunk) setKnown(id, null, now);
    }
  }
  notify();
}

function request(ids: Iterable<string>) {
  for (const id of ids) {
    if (id) queued.add(id);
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
  known.delete(productId);
  fetchedAt.delete(productId);
  notify();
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
    if (event.persisted && watched.size > 0) request(watched.keys());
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

  useEffect(() => {
    if (!productId) return;
    const rawIds = packKey ? packKey.split(",") : [productId];
    const ids = rawIds.includes(productId) ? rawIds : [productId, ...rawIds];
    const now = Date.now();
    const toFetch: string[] = [];

    for (const id of ids) {
      watched.set(id, (watched.get(id) ?? 0) + 1);
      // A page reached by client navigation may show products already asked about: ask again once each product's answer is old.
      if (isStale(id, now)) toFetch.push(id);
    }
    if (toFetch.length) request(toFetch);

    return () => {
      for (const id of ids) {
        const left = (watched.get(id) ?? 1) - 1;
        if (left > 0) watched.set(id, left);
        else watched.delete(id);
      }
    };
  }, [productId, packKey]);

  return useSyncExternalStore(
    subscribe,
    () => resolveSnapshot(productId, packIds),
    () => undefined,
  );
}
