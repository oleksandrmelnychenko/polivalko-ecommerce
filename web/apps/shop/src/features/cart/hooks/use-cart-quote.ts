"use client";

import { useCallback, useEffect, useEffectEvent, useMemo, useRef, useState } from "react";
import type { Quote } from "@polivalko/shared/api/types";
import { quoteCart } from "@/shared/api/quote-cart";
import { useCart } from "../components/cart-provider";

export function useCartQuote() {
  const { lines } = useCart();
  const items = useMemo(() => lines.map((l) => ({ productId: l.productId, quantity: l.quantity })), [lines]);
  return useQuoteItems(items);
}

export function useProductQuote(productId: string, quantity: number) {
  const { isOpen } = useCart();
  const items = useMemo(() => quantity > 0 ? [{ productId, quantity }] : [], [productId, quantity]);
  // The open mini-cart already checks the entire basket. Avoid polling an idle product page.
  return useQuoteItems(items, !isOpen, quantity > 1);
}

function useQuoteItems(items: { productId: string; quantity: number }[], enabled = true, poll = true) {
  const [result, setResult] = useState<{ key: string; quote: Quote | null; pending: boolean } | null>(null);
  const latest = useRef<AbortController | null>(null);

  const key = useMemo(() => JSON.stringify(items), [items]);

  const refresh = useCallback(async () => {
    latest.current?.abort();
    if (items.length === 0) {
      setResult(null);
      return null;
    }
    const controller = new AbortController();
    latest.current = controller;
    setResult((previous) => previous && { ...previous, pending: true });
    let data: Quote | undefined;
    try {
      data = (await quoteCart(items, AbortSignal.any([controller.signal, AbortSignal.timeout(10000)]))).data;
    } catch {
      data = undefined;
    }
    if (controller.signal.aborted) return null;
    setResult({ key, quote: data ?? null, pending: false });
    return data ?? null;
  }, [items, key]);

  // Saving a cart replaces the line objects. Only a change in IDs or quantities needs a new quote.
  const request = useEffectEvent(() => void refresh());
  useEffect(() => {
    if (!enabled || !items.length) return;
    const t = setTimeout(() => request(), 200);
    const timer = poll ? window.setInterval(() => {
      if (document.visibilityState === "visible") request();
    }, 30_000) : undefined;
    return () => {
      clearTimeout(t);
      window.clearInterval(timer);
      latest.current?.abort();
    };
  }, [enabled, items.length, key, poll]);

  const matches = items.length > 0 && result?.key === key;
  const current = matches && !result.pending;
  return {
    items,
    quote: matches ? result.quote : null,
    deliveryQuote: matches ? result.quote : null,
    current,
    failed: current && !result.quote,
    refresh,
  };
}
