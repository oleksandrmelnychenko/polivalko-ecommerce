"use client";

import { useState, type FormEvent, type ReactNode } from "react";
import { InCartButton } from "./in-cart-button";
import { recheckStock, useLiveStock } from "@/shared/lib/live-stock";
import { MAX_QUANTITY } from "@/shared/lib/quantity";
import { PurchaseIcon } from "./purchase-icon";
import { QuantityStepper } from "@/shared/ui/quantity-stepper";
import type { CartProduct } from "../lib/cart-store";
import { useCartActions, useCartItemQuantity } from "./cart-provider";
import { useProductQuote } from "../hooks/use-cart-quote";
import { shortageMessage } from "../lib/shortage";
import { StockWarning } from "./stock-warning";

export function BuyForm({
  product,
  inStock,
  className,
  actionsClassName,
  children,
  aside,
}: {
  product: CartProduct;
  inStock: boolean;
  className?: string;
  actionsClassName?: string;
  children?: ReactNode;
  aside?: ReactNode;
}) {
  const { add } = useCartActions();
  const inCartQuantity = useCartItemQuantity(product.productId);
  // The page may be minutes old: the live answer decides, the page's own value holds until it arrives.
  const live = useLiveStock(product.productId);
  const inStockNow = live ? live.inStock : inStock;
  const [quantity, setQuantity] = useState(1);
  const requested = inCartQuantity || quantity;
  const { quote, failed } = useProductQuote(product.productId, inStockNow && live !== null ? requested : 0);
  const item = quote?.items[0];

  function onSubmit(event: FormEvent) {
    event.preventDefault();
    if (inCartQuantity === 0 && live !== null && inStockNow) {
      add(product, Math.min(MAX_QUANTITY, Math.max(1, quantity)));
    }
  }

  return (
    <form className={className} onSubmit={onSubmit} aria-label={`До кошика: ${product.name}`}>
      {children}
      <div className={actionsClassName}>
        {inCartQuantity > 0 ? (
          <InCartButton name={product.name} byMetre={product.byMetre} quantity={inCartQuantity} className="btn btn--graphite" />
        ) : live === null ? (
          <button type="button" className="btn btn--quiet" onClick={() => recheckStock(product.productId)}>
            Повторити перевірку наявності
          </button>
        ) : inStockNow ? (
          <>
            {product.byMetre && <span className="line__note">Метрів</span>}
            <QuantityStepper max={MAX_QUANTITY} value={quantity} onChange={setQuantity} label={`Кількість: ${product.name}`} />
            <button type="submit" className="btn btn--graphite cart-purchase">
              <PurchaseIcon />
              До кошика
            </button>
          </>
        ) : (
          <button type="button" className="btn btn--quiet" disabled>
            Немає в наявності
          </button>
        )}
        {aside}
      </div>
      <StockWarning message={item ? shortageMessage(item) : failed ? "Не вдалося перевірити залишок. Уточнимо наявність у кошику." : null} />
    </form>
  );
}
