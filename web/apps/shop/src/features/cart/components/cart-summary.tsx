import Link from "next/link";
import type { Quote } from "@polivalko/shared/api/types";
import { formatMoney } from "@polivalko/shared/lib/format";
import { DeliveryIcon } from "@/shared/ui/delivery-icon";
import { paymentTerms, paymentTitle } from "@/shared/lib/payment-terms";
import { CartPayment } from "./cart-payment";

export function CartSummary({ quote, quantityLabel, blocking }: { quote: Quote | null; quantityLabel: string; blocking: boolean }) {
  const terms = paymentTerms(quote?.codPrepayment);
  return (
    <aside className="summary" aria-labelledby="cart-summary-title">
      <h2 id="cart-summary-title">Разом</h2>
      <dl className="totals">
        <dt>Товари, {quantityLabel}</dt>
        <dd><span className="money">{quote ? formatMoney(quote.subtotal) : "…"}</span></dd>
        <dt className="grand">Сума</dt>
        <dd className="grand"><span className="money">{quote ? formatMoney(quote.total) : "…"}</span></dd>
      </dl>
      {quote && <CartPayment quote={quote} />}

      {quote && quote.deliveryMethods.length > 0 && (
        <section className="cart-ways" aria-labelledby="cart-ways-title">
          <h3 id="cart-ways-title">Отримання й оплата</h3>
          <ul>
            {quote.deliveryMethods.map((d) => (
              <li key={d.code}>
                <span className="cart-ways__icon" aria-hidden="true"><DeliveryIcon code={d.code} /></span>
                <div className="cart-ways__info">
                  <b>{d.name}</b>
                  {d.description && <span>{d.description}</span>}
                  <span>{d.priceNote || (d.code === "pickup" ? "Безкоштовно" : "За тарифами перевізника")}</span>
                  {d.paymentMethods.length > 0 && <small>Оплата: {d.paymentMethods.map((p) => paymentTitle(p, terms)).join(", ")}</small>}
                </div>
              </li>
            ))}
          </ul>
          <p className="field__help">Спосіб отримання й оплати оберете під час оформлення.</p>
        </section>
      )}

      {blocking && <p className="notice notice--error">Частини товарів зараз немає в наявності. Приберіть позначені позиції, щоб продовжити.</p>}
      {blocking ? (
        <button type="button" className="btn btn--wide" disabled>
          Оформити замовлення
        </button>
      ) : (
        <Link href="/checkout" className="btn btn--wide">
          Оформити замовлення
        </Link>
      )}
    </aside>
  );
}
