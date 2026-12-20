"use client";

import { ProductCodes } from "@/shared/ui/product-codes";
import Link from "next/link";
import { memo, useEffect, useEffectEvent, useRef } from "react";
import { formatMoney, formatPrice } from "@polivalko/shared/lib/format";
import { thumb } from "@/shared/lib/images";
import { CloseIcon } from "@polivalko/shared/ui/icons";
import { CartSuggestions } from "./cart-suggestions";
import { CartEmpty } from "./cart-empty";
import { RemoveCartItem } from "./remove-cart-item";
import { QuantityStepper } from "@/shared/ui/quantity-stepper";
import type { CartLine } from "../lib/cart-store";
import { cartQuantityLabel } from "../lib/cart-quantity";
import { useCart, useCartActions } from "./cart-provider";
import { useCartQuote } from "../hooks/use-cart-quote";
import { shortageMessage } from "../lib/shortage";
import { StockWarning } from "./stock-warning";
import { CartPayment } from "./cart-payment";

const DrawerLine = memo(function DrawerLine({ unavailable, deliveryNote, warning, total, ...line }: CartLine & {
  unavailable: boolean;
  warning: string | null;
  deliveryNote: string | null;
  total: number;
}) {
  const { close, setQuantity, remove } = useCartActions();
  return (
    <li className="line">
      <span className="line__photo">{line.imageUrl && <img src={thumb(line.imageUrl)} alt="" width={72} height={72} loading="lazy" />}</span>
      <div>
        <p className="line__name">
          {line.slug ? <Link href={`/product/${line.slug}`} onClick={close}>
            {line.name}
          </Link> : line.name}
        </p>
        {line.internalCode && (
          <p className="code line__sku" translate="no">
            <ProductCodes product={line} />
          </p>
        )}
        {line.oldPrice && <p className="line__note">Акція <s>{formatPrice(line.oldPrice)}</s></p>}
        {line.byMetre && <p className="line__note">{line.quantity} м × {formatPrice(line.price)}</p>}
        {deliveryNote && <p className="line__note">{deliveryNote}</p>}
        {unavailable && (
          <p className="line__issue" role="status">Немає в наявності</p>
        )}
        <div className="line__controls">
          <QuantityStepper small disabled={unavailable} value={line.quantity} onChange={(q) => setQuantity(line.productId, q)} label={`Кількість: ${line.name}`} />
          <RemoveCartItem name={line.name} onRemove={() => remove(line.productId)} />
        </div>
      </div>
      <p className="line__total"><span className="money">{formatPrice(total)}</span></p>
      <StockWarning message={warning} />
    </li>
  );
});

export function CartDrawerBody() {
  const { ready, saving, error, cart, lines, isOpen, close, refresh } = useCart();
  const panel = useRef<HTMLElement>(null);
  const { quote, failed, refresh: retryQuote } = useCartQuote();
  const items = quote?.items ?? cart?.items;
  const quoted = new Map(items?.map(item => [item.productId, item]));
  const amount = (line: typeof lines[number]) => {
    const item = quoted.get(line.productId);
    if (quote && item) return Number(item.lineTotal.value);
    return item?.issue === "unavailable" ? 0 : Number(line.price) * line.quantity;
  };
  const subtotal = lines.reduce((sum, line) => sum + amount(line), 0);
  const blocked = items?.some(item => item.issue) ?? false;
  const sync = useEffectEvent(() => {
    if (document.visibilityState === "visible" && ready && !saving && lines.length) void refresh();
  });
  useEffect(() => {
    if (!isOpen) return;
    sync();
    const timer = window.setInterval(sync, 30_000);
    return () => window.clearInterval(timer);
  }, [isOpen]);

  const dismiss = useEffectEvent(() => close());

  useEffect(() => {
    const el = panel.current;
    if (!el || !isOpen) return;
    const anchor = document.getElementById("header-cart-button");
    const position = () => {
      if (!anchor) return;
      const rect = anchor.getBoundingClientRect();
      const top = rect.bottom > 0 && rect.bottom < window.innerHeight / 2 ? Math.round(rect.bottom + 8) : 8;
      el.style.setProperty("--cart-top", `${top}px`);
      el.style.setProperty("--cart-right", `${Math.max(8, Math.round(document.documentElement.clientWidth - rect.right))}px`);
    };
    const onPointerDown = (event: PointerEvent) => {
      const target = event.target;
      if (!(target instanceof Node)) return;
      if (el.contains(target)) return;
      if (target instanceof Element && target.closest("#header-cart-button, .cart-purchase")) return;
      dismiss();
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") dismiss();
    };
    position();
    window.addEventListener("resize", position);
    window.addEventListener("scroll", position, { passive: true });
    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("keydown", onKeyDown);
    return () => {
      window.removeEventListener("resize", position);
      window.removeEventListener("scroll", position);
      document.removeEventListener("pointerdown", onPointerDown);
      document.removeEventListener("keydown", onKeyDown);
    };
  }, [isOpen]);

  return (
    <aside
      ref={panel}
      id="mini-cart"
      className="drawer"
      role="region"
      aria-labelledby="cart-title"
      hidden={!isOpen}
    >
      <div className="drawer__inner">
        <div className="drawer__head">
          <h2 id="cart-title">Кошик</h2>
          <button type="button" className="icon-btn" onClick={close} aria-label="Закрити кошик">
            <CloseIcon />
          </button>
        </div>

        {(error || !ready) && <p role="status">{error ?? "Завантажуємо кошик…"}{" "}
          {error && <button type="button" className="link" onClick={() => void refresh()}>Спробувати ще раз</button>}
        </p>}
        <p role="status" className={saving && lines.length === 0 ? undefined : "visually-hidden"}>{ready && !error && saving ? "Зберігаємо кошик…" : ""}</p>
        {ready && !saving && !error && lines.length === 0 ? (
          <div className="drawer__lines drawer__lines--empty">
            <CartEmpty drawer onNavigate={close} />
          </div>
        ) : (
          <ul className="drawer__lines">
            {lines.map((line) => {
              const quotedItem = quoted.get(line.productId);
              const unavailable = quotedItem?.issue === "unavailable";
              const deliveryNote = !unavailable && quotedItem?.deliveryNote?.trim() ? quotedItem.deliveryNote.trim() : null;
              const warning = quotedItem && quote ? shortageMessage(quotedItem) : null;
              return <DrawerLine key={line.productId} {...line} unavailable={unavailable} deliveryNote={deliveryNote} warning={warning} total={amount(line)} />;
            })}
            {isOpen && lines.length > 0 && <li style={{ minWidth: 0 }}><CartSuggestions /></li>}
          </ul>
        )}

        {lines.length > 0 && (
          <div className="drawer__foot">
            <dl className="totals">
              <dt>Разом, {cartQuantityLabel(lines)}</dt>
              <dd className="num"><span className="money">{quote ? formatMoney(quote.total) : formatPrice(subtotal)}</span></dd>
            </dl>
            {failed ? (
              <p className="field__help" role="status">
                Не вдалося перевірити залишки й оплату.{" "}
                <button className="link" type="button" onClick={() => void retryQuote()}>Повторити</button>
              </p>
            ) : <CartPayment quote={quote} />}
            <div className="drawer__actions">
              <Link href="/cart" className="btn btn--quiet" onClick={close}>Перейти до кошика</Link>
              {!blocked && <Link href="/checkout" className="btn drawer__checkout" onClick={close}>
                Оформити замовлення
              </Link>}
            </div>
          </div>
        )}
      </div>
    </aside>
  );
}
