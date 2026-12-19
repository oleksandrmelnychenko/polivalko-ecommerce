"use client";

import { useMemo } from "react";
import { useHydrated } from "@/shared/hooks/use-hydrated";
import { useCartQuote } from "../hooks/use-cart-quote";
import { cartRows } from "../lib/cart-rows";
import { cartQuantityLabel } from "../lib/cart-quantity";
import { CartSuggestions } from "./cart-suggestions";
import { CartEmpty } from "./cart-empty";
import { CartLines } from "./cart-lines";
import { useCart } from "./cart-provider";
import { CartSummary } from "./cart-summary";

export function CartView() {
  const { ready, saving, error, refresh, lines, setQuantity, remove, clear } = useCart();
  const { quote, failed, refresh: refreshQuote } = useCartQuote();
  const hydrated = useHydrated();
  const rows = useMemo(() => cartRows(quote, lines), [quote, lines]);

  if (!hydrated) return <div className="skeleton" style={{ height: "var(--space-4xl)" }} aria-busy="true" />;

  if (!ready || error) return <p role="status">{error ?? "Завантажуємо кошик…"} {error && <button type="button" onClick={() => void refresh()}>Спробувати ще раз</button>}</p>;

  if (lines.length === 0) return <CartEmpty />;

  const blocking = quote?.items.some((i) => i.issue) ?? false;

  return (
    <div className="cart">
      <p role="status" className="visually-hidden">{saving ? "Зберігаємо кошик…" : ""}</p>
      <CartLines rows={rows} quote={quote} failed={failed} retryQuote={() => void refreshQuote()} setQuantity={setQuantity} remove={remove} clear={clear} />
      <CartSummary quote={quote} quantityLabel={cartQuantityLabel(rows)} blocking={blocking} />
      <CartSuggestions />
    </div>
  );
}
