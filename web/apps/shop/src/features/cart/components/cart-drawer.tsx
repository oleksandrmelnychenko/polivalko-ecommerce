"use client";

import dynamic from "next/dynamic";
import { useCart } from "./cart-provider";

const CartDrawerBody = dynamic(() => import("./cart-drawer-body").then((m) => m.CartDrawerBody), { ssr: false });

export function preloadCartDrawer() {
  void import("./cart-drawer-body");
}

export function CartDrawer() {
  const { isOpen } = useCart();
  if (!isOpen) {
    return <aside id="mini-cart" className="drawer" role="region" aria-label="Кошик" hidden />;
  }
  return <CartDrawerBody />;
}
