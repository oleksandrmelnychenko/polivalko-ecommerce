"use client";

import { useState } from "react";
import { withAccountCsrf } from "@/features/customer";
import { postResendConfirmation } from "../api/client";

export function ConfirmBanner({ owner, email, mailDelivers }: { owner: string; email: string; mailDelivers: boolean }) {
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");

  async function resend() {
    setBusy(true);
    setMessage("");
    try {
      const { response } = await withAccountCsrf(postResendConfirmation, owner);
      setMessage(
        response.ok
          ? `Лист надіслано на ${email}. Перевірте пошту, зокрема «Спам».`
          : response.status === 429
            ? "Забагато запитів. Спробуйте за кілька хвилин."
            : "Надсилання листів тимчасово недоступне. Спробуйте трохи пізніше.",
      );
    } catch {
      setMessage("Немає зв’язку із сервером. Спробуйте ще раз.");
    }
    setBusy(false);
  }

  if (!mailDelivers)
    return (
      <div className="notice cabinet-banner">
        <p>
          <strong>Електронну пошту ще не підтверджено</strong>
          Листи з сайту поки не надсилаються, тому підтвердити електронну пошту зараз неможливо.
        </p>
      </div>
    );

  return (
    <div className="notice cabinet-banner">
      <p>
        <strong>Підтвердьте електронну пошту</strong>
        Ми надіслали лист на <b>{email}</b>. Перейдіть за посиланням у ньому, щоб отримувати листи про замовлення.
      </p>
      <button type="button" className="btn btn--quiet btn--small" onClick={resend} disabled={busy} aria-busy={busy}>
        Надіслати лист ще раз
      </button>
      <p className="cabinet-banner__status" aria-live="polite">
        {message}
      </p>
    </div>
  );
}
