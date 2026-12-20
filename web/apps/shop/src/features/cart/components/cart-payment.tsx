import type { Quote } from "@polivalko/shared/api/types";
import { shippingTerms } from "@/shared/lib/payment-terms";

export function CartPayment({ quote }: { quote: Quote | null }) {
  if (!quote) return <p className="field__help" role="status">Уточнюємо суму й умови оплати…</p>;
  const terms = shippingTerms(quote);
  if (!terms) return null;
  return (
    <div className="cart-payment" role="status" aria-atomic="true">
      <strong>Нова пошта · {terms.full ? "Повна передоплата" : "Якщо обрати післяплату"}</strong>
      <dl className="totals">
        <dt>Передоплата</dt>
        <dd className="money">{terms.upfront}</dd>
        <dt>Залишок за товари</dt>
        <dd className="money">{terms.balance}</dd>
      </dl>
      {quote.requiresConfirmation && <p>Оплата після підтвердження менеджером.</p>}
    </div>
  );
}
