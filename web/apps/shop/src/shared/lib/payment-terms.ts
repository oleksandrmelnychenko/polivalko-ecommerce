import type { Quote } from "@polivalko/shared/api/types";
import { formatMoney, formatPrice } from "@polivalko/shared/lib/format";

type PaymentOption = Quote["deliveryMethods"][number]["paymentMethods"][number];

// The server prices the entire basket, including discounts and items awaiting confirmation.
export function paymentTerms(plan: Quote["codPrepayment"]) {
  if (!plan) return null;
  return {
    full: Number(plan.onDelivery.value) === 0,
    upfront: formatMoney(plan.required),
    balance: formatMoney(plan.onDelivery),
  };
}

export function paymentTitle(option: PaymentOption, terms: ReturnType<typeof paymentTerms>, postomat = false) {
  if (option.code !== "cash_on_delivery") return option.name;
  if (!terms) return "Умови оплати уточнюються";
  if (terms.full) return "Повна передоплата";
  return postomat ? "Післяплата в поштоматі" : option.name;
}

export function shippingTerms(quote: Quote) {
  const methods = quote.deliveryMethods.filter(d => d.code !== "pickup").flatMap(d => d.paymentMethods);
  if (!methods.length || quote.items.some(item => item.issue)) return null;
  if (methods.some(p => p.code === "cash_on_delivery")) return selectedTerms(quote, "cash_on_delivery");
  if (!methods.every(p => p.code === "card" || p.code === "bank_transfer")) return null;
  return selectedTerms(quote, methods[0].code);
}

export function selectedTerms(quote: Quote, payment: string) {
  if (payment === "cash_on_delivery") return paymentTerms(quote.codPrepayment);
  if (payment === "pay_on_pickup") return { full: false, upfront: formatPrice(0), balance: formatMoney(quote.total) };
  if (payment === "card" || payment === "bank_transfer") {
    return { full: true, upfront: formatMoney(quote.total), balance: formatPrice(0) };
  }
  return null;
}
