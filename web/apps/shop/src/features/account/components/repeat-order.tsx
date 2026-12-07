"use client";

import { useState } from "react";
import { useCart } from "@/features/cart";
import { withActiveSession } from "@/features/customer";
import { MAX_QUANTITY } from "@/shared/lib/quantity";
import type { Order } from "@polivalko/shared/api/types";
import { postQuote } from "../api/client";
import { offline, type Status } from "../lib/form-status";
import { repeatQuantity, repeatStatus } from "../lib/repeat-result";
import { FormStatus } from "./form-status";

export function RepeatOrder({ owner, order }: { owner: string; order: Order }) {
  const { add, settled } = useCart();
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState<Status>(null);

  async function repeat() {
    setBusy(true);
    setStatus(null);
    try {
      await withActiveSession(async (assertActive) => {
        const result = await postQuote(order.items.map((i) => ({ productId: i.productId, quantity: i.quantity })));
        assertActive();
        const { data } = result;
        if (!data) throw new Error("quote");
        const cart = await settled();
        assertActive();
        const quantities = new Map(cart.items.map(item => [item.productId, item.quantity]));
        const missing: string[] = [];
        const reduced: string[] = [];
        const inCart: string[] = [];
        let added = 0;
        for (const line of data.items) {
          const name = order.items.find((i) => i.productId === line.productId)?.name ?? line.name;
          if (line.issue === "unavailable" || !line.inStock) {
            missing.push(name);
            continue;
          }
          const quantity = repeatQuantity(line.quantity, MAX_QUANTITY, quantities.get(line.productId) ?? 0);
          if (quantity === 0) {
            inCart.push(name);
            continue;
          }
          if (quantity < line.quantity) reduced.push(name);
          add({ productId: line.productId, name: line.name, slug: line.slug, sku: line.sku, price: line.unitPrice.value, imageUrl: line.imageUrl }, quantity);
          added += 1;
        }
        if (added) await settled();
        assertActive();
        setStatus(repeatStatus(added, data.items.length, missing, reduced, inCart));
        return result;
      }, owner);
    } catch {
      setStatus(offline);
    }
    setBusy(false);
  }

  return (
    <div className="repeat-order">
      <button type="button" className="btn btn--quiet" onClick={repeat} disabled={busy} aria-busy={busy}>
        {busy ? "Додаємо…" : "Повторити замовлення"}
      </button>
      <FormStatus status={status} />
    </div>
  );
}
