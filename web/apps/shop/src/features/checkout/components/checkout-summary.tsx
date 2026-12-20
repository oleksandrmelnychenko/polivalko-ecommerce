import Link from "next/link";
import { memo, type ReactNode } from "react";
import type { Quote } from "@polivalko/shared/api/types";
import { formatMoney } from "@polivalko/shared/lib/format";
import { selectedTerms } from "@/shared/lib/payment-terms";
import { thumb } from "@/shared/lib/images";
import { QuantityStepper } from "@/shared/ui/quantity-stepper";
import { cartQuantityLabel, RemoveCartItem, StockWarning, type CartRow } from "@/features/cart";

const SummaryLine = memo(function SummaryLine({ setQuantity, remove, ...item }: Pick<CartRow,
  "issue" | "warning" | "deliveryNote" | "productId" | "imageUrl" | "slug" | "name" | "unit" | "byMetre" | "quantity" | "total"
> & {
  setQuantity: (productId: string, quantity: number) => void;
  remove: (productId: string) => void;
}) {
  const unavailable = item.issue === "unavailable";
  const deliveryNote = !unavailable && item.deliveryNote?.trim() ? item.deliveryNote.trim() : null;
  return (
    <li className="line">
      <span className="line__photo">{item.imageUrl && <img src={thumb(item.imageUrl)} alt="" width={56} height={56} loading="lazy" />}</span>
      <div>
        <p className="line__name">
          {item.slug ? <Link href={`/product/${item.slug}`}>{item.name}</Link> : item.name}
        </p>
        <p className="co-summary__unit">
          <span className="money">{item.unit}</span> за {item.byMetre ? "м" : "шт."}
        </p>
        {deliveryNote && <p className="line__note">{deliveryNote}</p>}
        <div className="line__controls">
          <QuantityStepper
            small
            disabled={unavailable}
            value={item.quantity}
            onChange={(q) => setQuantity(item.productId, q)}
            label={`Кількість: ${item.name}`}
          />
          <RemoveCartItem name={item.name} onRemove={() => remove(item.productId)} />
        </div>
        {unavailable && <p className="line__issue">Немає в наявності</p>}
      </div>
      <p className="line__total"><span className="money">{item.total}</span></p>
      <StockWarning message={item.warning} />
    </li>
  );
});

export function CheckoutSummary({
  quote,
  quoteError,
  retryQuote,
  delivery,
  payment,
  priceNote,
  sending,
  canConfirm,
  rows,
  setQuantity,
  remove,
  consent,
}: {
  quote: Quote | null;
  quoteError: boolean;
  retryQuote: () => void;
  delivery: string;
  payment: string;
  priceNote?: string | null;
  sending: boolean;
  canConfirm: boolean;
  rows: CartRow[];
  setQuantity: (productId: string, quantity: number) => void;
  remove: (productId: string) => void;
  consent: ReactNode;
}) {
  const terms = quote && !quote.items.some(item => item.issue) ? selectedTerms(quote, payment) : null;
  return (
    <aside className="summary co-summary" aria-labelledby="summary-title">
      <header className="co-summary__head">
        <h2 id="summary-title">Ваше замовлення</h2>
        {rows.length > 0 && <span>{cartQuantityLabel(rows)}</span>}
      </header>
      {quoteError && (
        <p className="notice notice--error" role="alert">
          <strong>Не вдалося перевірити ціни</strong>
          Перевірте зв’язок і спробуйте ще раз.{" "}
          <button type="button" className="btn btn--quiet btn--small" onClick={retryQuote}>
            Спробувати ще раз
          </button>
        </p>
      )}
      {quote && !quote.dataFresh ? (
        <p className="notice">
          <strong>Ціни й наявність потребують підтвердження</strong>
          Зараз ми не можемо звірити їх зі складом. Менеджер підтвердить замовлення телефоном, після цього стане доступною оплата карткою. Товар
          резервується одразу після оформлення.
        </p>
      ) : quote?.requiresConfirmation ? (
        <p className="notice">
          <strong>Підтвердження комплектації</strong>
          Наявність повної комплектації та термін відправлення підтвердить менеджер — оплата стане доступною одразу після підтвердження.
        </p>
      ) : null}
      <ul className="co-summary__lines">
        {rows.map((item) => (
          <SummaryLine
            key={item.productId}
            issue={item.issue}
            warning={item.warning}
            deliveryNote={item.deliveryNote}
            productId={item.productId}
            imageUrl={item.imageUrl}
            slug={item.slug}
            name={item.name}
            unit={item.unit}
            byMetre={item.byMetre}
            quantity={item.quantity}
            total={item.total}
            setQuantity={setQuantity}
            remove={remove}
          />
        ))}
      </ul>
      {!quote && !quoteError && <p role="status" className="field__help">Уточнюємо суму замовлення…</p>}
      {quote && (
        <dl className="totals">
          <dt>Товари</dt>
          <dd><span className="money">{formatMoney(quote.subtotal)}</span></dd>
          <dt>Доставка</dt>
          <dd>{delivery === "pickup" ? "Безкоштовно" : priceNote || "За тарифами перевізника"}</dd>
          <dt className="grand">{delivery === "pickup" ? "До сплати" : "Разом за товари"}</dt>
          <dd className="grand"><span className="money">{formatMoney(quote.total)}</span></dd>
          {terms && (
            <>
              <dt>Передоплата</dt>
              <dd className="money">{terms.upfront}</dd>
              <dt>{payment === "pay_on_pickup" ? "При самовивозі" : "Залишок за товари"}</dt>
              <dd className="money">{terms.balance}</dd>
            </>
          )}
        </dl>
      )}
      <div className="co-summary__confirm">
        {consent}
        <button type="submit" className="btn btn--wide" disabled={sending || !canConfirm} aria-busy={sending}>
          {sending ? "Оформлюємо…" : "Підтвердити замовлення"}
        </button>
      </div>
    </aside>
  );
}
