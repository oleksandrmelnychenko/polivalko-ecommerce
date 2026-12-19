"use client";

import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, useSyncExternalStore, type ReactNode } from "react";
import { track } from "@/features/analytics";
import { addLines, INITIAL, connect, flushQuantities, watchCart, refreshCart, settledCart, getItemQuantity, getSnapshot, subscribe, update, setQuantity, type CartLine, type CartProduct } from "../lib/cart-store";

import { refreshSession, useCustomer } from "@/features/customer";

type CartActionsValue = {
  settled: typeof settledCart;
  addMany: (lines: readonly CartLine[]) => void;
  add: (product: CartProduct, quantity?: number, showCart?: boolean) => void;
  setQuantity: (productId: string, quantity: number) => void;
  remove: (productId: string) => void;
  clear: () => void;
  open: () => void;
  close: () => void;
};

type CartContextValue = CartActionsValue & {
  ready: boolean;
  saving: boolean;
  error: string | null;
  cart: ReturnType<typeof getSnapshot>["cart"];
  owner: ReturnType<typeof getSnapshot>["owner"];
  refresh: () => Promise<void>;
  lines: CartLine[];
  count: number;
  subtotal: number;
  isOpen: boolean;
};

const CartContext = createContext<CartContextValue | null>(null);
const CartActionsContext = createContext<CartActionsValue | null>(null);
const CartOwnerContext = createContext<string | null>(null);

const removeProduct = (productId: string) => update((current) => current.filter((l) => l.productId !== productId));
const clearCart = () => update(() => []);

export function CartProvider({ children }: { children: ReactNode }) {
  const snapshot = useSyncExternalStore(subscribe, getSnapshot, () => INITIAL);
  const customer = useCustomer();
  const owner = customer.status === "unknown" ? null : customer.me?.id ?? "guest";
  const ownerRef = useRef<string | null>(owner);
  const state = snapshot.owner === owner ? snapshot : INITIAL;
  const { lines } = state;
  const sessionFailed = customer.status === "unknown" && Boolean(customer.failed);
  useEffect(() => {
    ownerRef.current = owner;
    if (owner) connect(owner);
  }, [owner]);
  useEffect(watchCart, []);
  const [isOpen, setOpen] = useState(false);

  const addMany = useCallback((additions: readonly CartLine[], showCart = true) => {
    if (!additions.length) return;
    addLines(additions);
    track("add_to_cart", {
      currency: "UAH",
      value: additions.reduce((sum, line) => sum + Number(line.price) * line.quantity, 0),
      items: additions.map(line => ({
        item_id: line.internalCode || line.productId, item_name: line.name, price: Number(line.price), quantity: line.quantity,
      })),
    });
    if (showCart) setOpen(true);
  }, []);

  const add = useCallback((product: CartProduct, quantity = 1, showCart = true) => {
    addMany([{ ...product, quantity }], showCart);
  }, [addMany]);

  const open = useCallback(() => {
    const currentOwner = ownerRef.current;
    const currentSnapshot = getSnapshot();
    if (!(currentSnapshot.owner === currentOwner && currentSnapshot.cart) && currentOwner) {
      void refreshCart();
    }
    setOpen(true);
  }, []);

  const close = useCallback(() => {
    flushQuantities();
    setOpen(false);
  }, []);

  const actions = useMemo<CartActionsValue>(
    () => ({
      settled: settledCart,
      add,
      addMany,
      setQuantity,
      remove: removeProduct,
      clear: clearCart,
      open,
      close,
    }),
    [add, addMany, open, close],
  );

  const value = useMemo<CartContextValue>(
    () => ({
      ...state,
      ...actions,
      error: state.error ?? (sessionFailed ? "Немає зв’язку із сервером. Кошик завантажиться, щойно зв’язок відновиться." : null),
      refresh: () => (sessionFailed ? refreshSession().then(() => undefined) : refreshCart(true)),
      lines,
      count: lines.some(l => l.byMetre) && lines.some(l => !l.byMetre)
        ? lines.length
        : lines.reduce((n, l) => n + l.quantity, 0),
      subtotal: lines.reduce((sum, l) => sum + Number(l.price) * l.quantity, 0),
      isOpen,
    }),
    [state, actions, lines, isOpen, sessionFailed],
  );

  return (
    <CartOwnerContext.Provider value={owner}>
      <CartActionsContext.Provider value={actions}>
        <CartContext.Provider value={value}>{children}</CartContext.Provider>
      </CartActionsContext.Provider>
    </CartOwnerContext.Provider>
  );
}

export function useCart() {
  const context = useContext(CartContext);
  if (!context) throw new Error("useCart: немає CartProvider");
  return context;
}

/** Stable cart mutations that never change identity when cart lines or drawer state change. */
export function useCartActions() {
  const context = useContext(CartActionsContext);
  if (!context) throw new Error("useCartActions: немає CartProvider");
  return context;
}

/** Narrow primitive-number subscription so changing one cart item does not re-render every product card. */
export function useCartItemQuantity(productId: string): number {
  const owner = useContext(CartOwnerContext);
  return useSyncExternalStore(
    subscribe,
    () => getItemQuantity(owner, productId),
    () => 0,
  );
}
