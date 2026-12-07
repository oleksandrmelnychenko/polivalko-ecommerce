import type { Quote } from "@polivalko/shared/api/types";
import { formatMoney, formatPrice } from "@polivalko/shared/lib/format";
import type { CartLine } from "./cart-store";

export function cartRows(quote: Quote | null, lines: CartLine[]) {
  return quote
    ? quote.items.map((i) => ({
        ...i,
        quantity: lines.find((l) => l.productId === i.productId)?.quantity ?? i.quantity,
        unit: formatMoney(i.unitPrice),
        total: formatMoney(i.lineTotal),
      }))
    : lines.map((l) => ({
        ...l,
        inStock: true,
        issue: null as string | null,
        deliveryNote: null as string | null,
        unit: formatPrice(l.price),
        total: formatPrice(Number(l.price) * l.quantity),
      }));
}

export type CartRow = ReturnType<typeof cartRows>[number];
