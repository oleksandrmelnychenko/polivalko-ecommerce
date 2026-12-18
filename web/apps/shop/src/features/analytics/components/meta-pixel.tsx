"use client";

import Link from "next/link";
import { usePathname, useSearchParams } from "next/navigation";
import { useEffect, useSyncExternalStore } from "react";
import { pixelAllowed, setPixel } from "../lib/meta-pixel";
import "./meta-pixel.css";

const KEY = "pv-meta-consent-v2";
function subscribe(update: () => void) {
  window.addEventListener("storage", update);
  window.addEventListener(KEY, update);
  return () => {
    window.removeEventListener("storage", update);
    window.removeEventListener(KEY, update);
  };
}

export function MetaPixel({ id }: { id: string }) {
  const path = usePathname();
  const query = useSearchParams().toString();
  const key = KEY + "-" + id;
  const choice = useSyncExternalStore(subscribe, () => {
    if (!pixelAllowed(id)) return null;
    try { return window.localStorage.getItem(key) ?? "ask"; } catch { return null; }
  }, () => null);

  useEffect(() => {
    setPixel(choice === "yes" ? id : "");
  }, [choice, id, path, query]);

  function choose(value: string) {
    try {
      window.localStorage.setItem(key, value);
      window.dispatchEvent(new Event(KEY));
    } catch { setPixel(""); }
  }

  if (!choice || (choice !== "ask" && path !== "/privacy")) return null;
  return (
    <aside className={choice === "ask" ? "meta-choice" : "meta-choice meta-choice--settings"} aria-label="Рекламні cookies">
      <p>
        <span className="meta-choice__short">Дозволити Meta Pixel і передачу покупок із сервера для реклами? <Link href="/privacy">Деталі</Link></span>
        <span className="meta-choice__full">Дозволити рекламні cookies Meta Pixel? Для оцінки реклами передаємо Meta перегляди, кошик, покупки й заявки. Сервер також передає відомості про покупку, ідентифікатор cookie та тип браузера. Вибір можна змінити в <Link href="/privacy">політиці конфіденційності</Link>.</span>
      </p>
      <div>
        <button className="btn btn--quiet" type="button" aria-pressed={choice === "no"} onClick={() => choose("no")}>Відхилити</button>
        <button className="btn btn--quiet" type="button" aria-pressed={choice === "yes"} onClick={() => choose("yes")}>Дозволити</button>
      </div>
    </aside>
  );
}
