import type { CreateOrderRequest, Quote, Settlement } from "@polivalko/shared/api/types";
import { orderName } from "@polivalko/shared/lib/orderContact";

export function readContact(form: FormData, scope: "customer" | "recipient") {
  return {
    lastName: String(form.get(scope + ".lastName") ?? ""),
    firstName: String(form.get(scope + ".firstName") ?? ""),
    middleName: String(form.get(scope + ".middleName") ?? ""),
  };
}

export function orderRequest(
  form: FormData,
  {
    items,
    quote,
    delivery,
    settlement,
    warehouseRef,
    payment,
  }: {
    items: { productId: string; quantity: number }[];
    quote: Quote;
    delivery: string;
    settlement: Settlement | null;
    warehouseRef: string;
    payment: string;
  },
): CreateOrderRequest {
  const novaPoshta = delivery === "nova_poshta" || delivery === "nova_poshta_courier";
  return {
    items,
    expectedTotal: quote.total.value,
    customer: {
      name: orderName(readContact(form, "customer")),
      phone: String(form.get("phone") ?? "").trim(),
      email: String(form.get("email") ?? "").trim(),
    },
    recipient: form.get("otherRecipient") === "on" ? {
      name: orderName(readContact(form, "recipient")),
      phone: String(form.get("recipientPhone") ?? "").trim(),
    } : null,
    delivery: {
      method: delivery,
      settlementRef: novaPoshta ? (settlement?.ref ?? null) : null,
      warehouseRef: delivery === "nova_poshta" ? warehouseRef || null : null,
      address:
        delivery === "nova_poshta_courier"
          ? {
              street: String(form.get("street") ?? ""),
              house: String(form.get("house") ?? ""),
              apartment: String(form.get("apartment") ?? "") || null,
            }
          : null,
    },
    payment: { method: payment },
    comment: String(form.get("comment") ?? "").trim() || null,
    acceptOffer: form.get("acceptOffer") === "on",
    invoiceRequested: form.get("invoiceRequested") === "on",
    noCallback: form.get("noCallback") === "on",
  };
}
