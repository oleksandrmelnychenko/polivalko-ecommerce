import { ProductCodes } from "@/shared/ui/product-codes";
import { memo } from "react";
import Link from "next/link";
import type { Quote } from "@polivalko/shared/api/types";
import { thumb } from "@/shared/lib/images";
import { RemoveCartItem } from "./remove-cart-item";
import { QuantityStepper } from "@/shared/ui/quantity-stepper";
import type { CartRow } from "../lib/cart-rows";
import { StockWarning } from "./stock-warning";

const CartLineItem = memo(function CartLineItem({ setQuantity, remove, ...row }: Pick<CartRow,
  "issue" | "warning" | "deliveryNote" | "productId" | "slug" | "imageUrl" | "name" | "sku" | "internalCode" | "byMetre" | "oldPrice" | "unit" | "quantity" | "total"
> & {
  setQuantity: (productId: string, quantity: number) => void;
  remove: (productId: string) => void;
}) {
  const unavailable = row.issue === "unavailable";
  const deliveryNote = !unavailable && row.deliveryNote?.trim() ? row.deliveryNote.trim() : null;
  return (
    <li className="cart-line">
      {row.slug ? (
        <Link href={`/product/${row.slug}`} className="cart-line__photo" tabIndex={-1} aria-hidden="true">
          {row.imageUrl && <img src={thumb(row.imageUrl)} alt="" width={96} height={96} loading="lazy" />}
        </Link>
      ) : (
        <span className="cart-line__photo" aria-hidden="true">
          {row.imageUrl && <img src={thumb(row.imageUrl)} alt="" width={96} height={96} loading="lazy" />}
        </span>
      )}
      <div className="cart-line__info">
        <p className="line__name">
          {row.slug ? <Link href={`/product/${row.slug}`}>{row.name}</Link> : row.name}
        </p>
        {row.internalCode && (
          <p className="code line__sku" translate="no">
            <ProductCodes product={row} />
          </p>
        )}
        {deliveryNote && <p className="line__note">{deliveryNote}</p>}
        {unavailable && <p className="line__issue">Немає в наявності</p>}
      </div>
      <p className="cart-line__price">
        <span className="cart-line__label">Ціна: </span>
        {row.oldPrice && <span className="line__note">Акція <s>{row.oldPrice}</s> </span>}
        <span className="money">{row.byMetre && `${row.quantity} м × `}{row.unit}</span>
      </p>
      <div className="cart-line__qty">
        <QuantityStepper small disabled={unavailable} value={row.quantity} onChange={(q) => setQuantity(row.productId, q)} label={`Кількість: ${row.name}`} />
      </div>
      <p className="line__total"><span className="money">{row.total}</span></p>
      <RemoveCartItem name={row.name} onRemove={() => remove(row.productId)} />
      <StockWarning message={row.warning} />
    </li>
  );
});

export function CartLines({
  rows,
  quote,
  failed,
  retryQuote,
  setQuantity,
  remove,
  clear,
}: {
  rows: CartRow[];
  quote: Quote | null;
  failed: boolean;
  retryQuote: () => void;
  setQuantity: (productId: string, quantity: number) => void;
  remove: (productId: string) => void;
  clear: () => void;
}) {
  return (
    <section className="cart__main" aria-labelledby="cart-lines-title">
      <h2 id="cart-lines-title" className="visually-hidden">
        Товари в кошику
      </h2>
      {failed && (
        <p className="notice notice--error" role="alert">
          <strong>Не вдалося перевірити ціни й наявність</strong>
          Перевірте зв’язок і спробуйте ще раз.{" "}
          <button type="button" className="btn btn--quiet btn--small" onClick={retryQuote}>
            Спробувати ще раз
          </button>
        </p>
      )}
      {quote && !quote.dataFresh && (
        <p className="notice">
          <strong>Ціни й наявність потребують підтвердження</strong>
          Зараз ми не можемо звірити їх зі складом. Після оформлення менеджер підтвердить замовлення телефоном.
        </p>
      )}
      <div className="cart__head" aria-hidden="true">
        <span>Товар</span>
        <span>Ціна</span>
        <span>Кількість</span>
        <span>Сума</span>
      </div>
      <ul className="cart__lines">
        {rows.map((row) => (
          <CartLineItem
            key={row.productId}
            issue={row.issue}
            warning={row.warning}
            deliveryNote={row.deliveryNote}
            productId={row.productId}
            slug={row.slug}
            imageUrl={row.imageUrl}
            name={row.name}
            sku={row.sku}
            byMetre={row.byMetre}
            oldPrice={row.oldPrice}
            internalCode={row.internalCode}
            unit={row.unit}
            quantity={row.quantity}
            total={row.total}
            setQuantity={setQuantity}
            remove={remove}
          />
        ))}
      </ul>
      <div className="cart__after">
        <Link href="/catalog" className="btn btn--quiet">
          Продовжити покупки
        </Link>
        <button type="button" className="remove" onClick={clear}>
          Очистити кошик
        </button>
      </div>
    </section>
  );
}
