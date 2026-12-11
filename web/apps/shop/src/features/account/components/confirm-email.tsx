"use client";

import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useEffect, useRef, useState } from "react";
import { loginHref, refreshSession, signOut, useCustomer, withAccountCsrf } from "@/features/customer";
import { fieldErrors } from "@polivalko/shared/api/problem";
import { postConfirmEmail } from "../api/client";

type State = { kind: "pending" } | { kind: "ok" } | { kind: "error"; text: string };
type Attempt = { owner: string; token: string; request: ReturnType<typeof postConfirmEmail> };

export function ConfirmEmail({ mailDelivers }: { mailDelivers: boolean }) {
  const token = useSearchParams().get("token") ?? "";
  const customer = useCustomer();
  const owner = customer.me?.id;
  const [result, setResult] = useState<{ attempt: Attempt; state: State } | null>(null);
  const [logoutFailed, setLogoutFailed] = useState(false);
  const sent = useRef<Attempt | null>(null);

  useEffect(() => {
    if (!token || !owner) {
      sent.current = null;
      return;
    }
    if (sent.current?.token !== token || sent.current.owner !== owner) {
      sent.current = { owner, token, request: withAccountCsrf((h) => postConfirmEmail(h, token), owner) };
    }
    const attempt = sent.current;
    let cancelled = false;
    function finish(state: State) {
      if (!cancelled && sent.current === attempt) setResult({ attempt, state });
    }
    void attempt.request.then(
      ({ response, error }) => {
        if (cancelled) return;
        if (response.ok) {
          finish({ kind: "ok" });
          void refreshSession();
        } else {
          finish({ kind: "error", text: fieldErrors(error).token ?? "Не вдалося підтвердити електронну пошту. Спробуйте ще раз." });
        }
      },
      () => finish({ kind: "error", text: "Немає зв’язку із сервером. Оновіть сторінку." }),
    );
    return () => { cancelled = true; };
  }, [token, owner]);

  async function switchAccount() {
    setLogoutFailed(false);
    if (await signOut(owner ?? null)) sent.current = null;
    else setLogoutFailed(true);
  }

  if (token && customer.status === "guest") return (
    <div className="auth__done">
      <p className="notice">Увійдіть до кабінету, для якого надіслано цей лист. Якщо ви не реєструвалися, спочатку відновіть пароль.</p>
      <Link href={loginHref(`/account/confirm-email?token=${encodeURIComponent(token)}`)} className="btn">Увійти й підтвердити пошту</Link>
      <Link href="/account/forgot-password">Відновити пароль</Link>
    </div>
  );

  const current: State = !token
    ? { kind: "error", text: "У посиланні немає коду. Відкрийте його з листа повністю." }
    : result?.attempt.owner === owner && result?.attempt.token === token ? result.state : { kind: "pending" };

  return (
    <div className="auth__done" aria-live="polite">
      {current.kind === "pending" && <p className="notice">Підтверджуємо електронну пошту…</p>}
      {current.kind === "ok" && (
        <p className="notice notice--ok">
          <strong>Пошту підтверджено</strong>
          {mailDelivers
            ? "Дякуємо. Листи про замовлення надходитимуть на цю адресу, а замовлення, оформлені з нею раніше, з’являться в кабінеті."
            : "Дякуємо. Замовлення, оформлені з цією адресою раніше, з’являться в кабінеті."}
        </p>
      )}
      {current.kind === "error" && (
        <p className="notice notice--error">
          <strong>Посилання не спрацювало</strong>
          {current.text}{" "}
          {mailDelivers ? "Перевірте, чи ви увійшли до потрібного кабінету, або надішліть лист ще раз." : "Перевірте, чи ви увійшли до потрібного кабінету."}
        </p>
      )}
      {current.kind === "error" && customer.status === "signedIn" && (
        <button type="button" className="btn" onClick={switchAccount}>Увійти в інший кабінет</button>
      )}
      {logoutFailed && (
        <p className="notice notice--error" role="alert">
          Не вдалося вийти. Спробуйте ще раз.
        </p>
      )}
      {current.kind !== "pending" && (
        <Link href="/account" className="btn">
          Перейти до кабінету
        </Link>
      )}
    </div>
  );
}
