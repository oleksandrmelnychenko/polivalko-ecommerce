"use client";

import { ShoppingBagIcon } from "@polivalko/shared/ui/icons";
import { preloadCartDrawer } from "./cart-drawer";
import { useCart } from "./cart-provider";
import { cartQuantityLabel } from "../lib/cart-quantity";

export function CartButton() {
  const { count, lines, open, close, isOpen } = useCart();
  return (
    <button
      type="button"
      id="header-cart-button"
      className="icon-btn icon-btn--chrome cart-button"
      onPointerEnter={preloadCartDrawer}
      onFocus={preloadCartDrawer}
      onClick={isOpen ? close : open}
      aria-expanded={isOpen}
      aria-controls="mini-cart"
      aria-label={count > 0 ? `Кошик, ${cartQuantityLabel(lines)}` : "Кошик"}
    >
      <ShoppingBagIcon />
      {count > 0 && <span key={count} className="cart-button__count" aria-hidden="true">
        {count}
      </span>}
    </button>
  );
}
