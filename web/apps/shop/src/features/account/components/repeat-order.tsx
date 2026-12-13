"use client";

import { useState } from "react";
import { useCart } from "@/features/cart";
import { withActiveSession } from "@/features/customer";
import type { Order } from "@polivalko/shared/api/types";
import { postQuote } from "../api/client";
import { offline, type Status } from "../lib/form-status";
import { planRepeat } from "../lib/repeat-result";
import { FormStatus } from "./form-status";

export function RepeatOrder({ owner, order }: { owner: string; order: Order }) {
  const { addMany, settled } = useCart();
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
        const plan = planRepeat(data.items, order.items, quantities);
        if (plan.additions.length) {
          addMany(plan.additions);
          await settled();
        }
        assertActive();
        setStatus(plan.status);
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
