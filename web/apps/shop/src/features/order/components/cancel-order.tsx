"use client";

import { useRef, useState } from "react";
import { useRouter } from "next/navigation";
import type { Problem } from "@polivalko/shared/api/problem";
import { postGuestCancelOrder } from "../api/client";

type CancelResult = { data?: unknown; error?: unknown; response?: Response };

type CancelOrderProps = {
  number: string;
  cancel: (reason: string) => Promise<CancelResult>;
  onCancelled: () => void;
};

export function CancelOrder({ number, cancel, onCancelled }: CancelOrderProps) {
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const inFlight = useRef(false);

  async function confirm() {
    if (inFlight.current) return;
    inFlight.current = true;
    setBusy(true);
    setError(null);
    try {
      const result = await cancel(reason);
      if (result.data) {
        setOpen(false);
        setReason("");
        onCancelled();
        return;
      }
      const problem = result.error as Problem | undefined;
      if (result.response?.status === 409) {
        onCancelled();
      }
      setError(problem?.detail ?? problem?.title ?? "Не вдалося скасувати замовлення. Спробуйте ще раз.");
    } catch {
      setError("Немає зв’язку із сервером. Перевірте інтернет і спробуйте ще раз.");
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }

  if (!open) {
    return (
      <div className="order-cancel order-cancel--closed">
        <button
          type="button"
          className="order-cancel__trigger"
          onClick={() => {
            setError(null);
            setOpen(true);
          }}
        >
          Скасувати замовлення
        </button>
      </div>
    );
  }

  return (
    <section className="order-card order-cancel" aria-labelledby="order-cancel-title">
      <h2 id="order-cancel-title">Скасувати замовлення №{number}?</h2>
      <p className="order-cancel__hint">Після скасування товар повернеться у продаж, а посилання на оплату стане недійсним.</p>
      <label className="order-cancel__field">
        <span>Причина (необов’язково)</span>
        <textarea
          rows={2}
          maxLength={300}
          value={reason}
          disabled={busy}
          placeholder="Наприклад: помилився з товаром або передумав"
          onChange={(event) => setReason(event.currentTarget.value)}
        />
      </label>
      {error && (
        <p className="notice notice--error" role="alert">
          {error}
        </p>
      )}
      <div className="order-cancel__actions">
        <button
          type="button"
          className="btn btn--quiet"
          disabled={busy}
          onClick={() => {
            setOpen(false);
            setError(null);
          }}
        >
          Не скасовувати
        </button>
        <button type="button" className="btn order-cancel__confirm" disabled={busy} aria-busy={busy} onClick={() => void confirm()}>
          {busy ? "Скасовуємо…" : "Підтвердити скасування"}
        </button>
      </div>
    </section>
  );
}

export function GuestCancelOrder({ number, token }: { number: string; token: string }) {
  const router = useRouter();
  return (
    <CancelOrder
      number={number}
      cancel={(reason) => postGuestCancelOrder(number, token, reason)}
      onCancelled={() => router.refresh()}
    />
  );
}
