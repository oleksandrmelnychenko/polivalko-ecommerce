import type { Quote } from "@polivalko/shared/api/types";
import { formatMoney, formatPrice } from "@polivalko/shared/lib/format";
import type { CartLine } from "./cart-store";
import { shortageMessage } from "./shortage";

export function cartRows(quote: Quote | null, lines: CartLine[]) {
  if (quote) {
    const quantities = new Map(lines.map(line => [line.productId, line.quantity]));
    return quote.items.map((i) => ({
      ...i,
      warning: quantities.get(i.productId) === i.quantity ? shortageMessage(i) : null,
      quantity: quantities.get(i.productId) ?? i.quantity,
      oldPrice: i.oldPrice ? formatMoney(i.oldPrice) : null,
      unit: formatMoney(i.unitPrice),
      total: formatMoney(i.lineTotal),
    }));
  }
  return lines.map((l) => ({
    ...l,
    inStock: true,
    issue: null as string | null,
    deliveryNote: null as string | null,
    warning: null,
    oldPrice: l.oldPrice ? formatPrice(l.oldPrice) : null,
    unit: formatPrice(l.price),
    total: formatPrice(Number(l.price) * l.quantity),
  }));
}

export type CartRow = ReturnType<typeof cartRows>[number];
