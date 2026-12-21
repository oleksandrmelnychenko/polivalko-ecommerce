"use client";

import Link from "@/shared/ui/idle-link";
import { useEffect, useMemo, useState } from "react";

export type AnnouncementSlide = {
  token: string;
  text: string;
  link: string | null;
  theme: "promo" | "dark" | "season" | "urgent";
  badge: string | null;
  buttonLabel: string | null;
  endsAtLabel: string | null;
  dismissible: boolean;
};

type Props = {
  slides: AnnouncementSlide[];
  initialDismissed: string[];
  intervalSeconds: number;
  dismissCookie: string;
};

export function AnnouncementBarClient({
  slides,
  initialDismissed,
  intervalSeconds,
  dismissCookie,
}: Props) {
  const [dismissed, setDismissed] = useState<string[]>(initialDismissed);
  const [index, setIndex] = useState(0);
  const [paused, setPaused] = useState(false);

  const visibleSlides = useMemo(() => {
    const set = new Set(dismissed);
    return slides.filter((s) => !s.dismissible || !set.has(s.token));
  }, [slides, dismissed]);

  const count = visibleSlides.length;
  const safeIndex = count > 0 ? index % count : 0;
  const current = visibleSlides[safeIndex];

  useEffect(() => {
    if (count <= 1 || paused) return;
    const ms = Math.max(3, Math.min(30, intervalSeconds || 5)) * 1000;
    const timer = window.setInterval(() => {
      if (document.hidden) return;
      setIndex((prev) => (prev + 1) % count);
    }, ms);
    return () => window.clearInterval(timer);
  }, [count, paused, intervalSeconds]);

  if (!current) return null;

  const ctaText = current.buttonLabel?.trim() || "Переглянути";

  function handleDismissCurrent() {
    const token = current.token;
    const next = Array.from(new Set([...dismissed, token])).slice(-20);
    setDismissed(next);
    if (count > 1 && safeIndex >= count - 1) {
      setIndex(0);
    }
    try {
      document.cookie = `${dismissCookie}=${encodeURIComponent(next.join(","))}; Path=/; SameSite=Lax`;
    } catch {
      // Ignore cookie write restrictions
    }
  }

  function step(delta: number) {
    setIndex((prev) => (prev + delta + count) % count);
  }

  return (
    <aside
      className="announce"
      data-theme={current.theme}
      data-multi={count > 1 ? "" : undefined}
      aria-label="Оголошення"
      data-nosnippet=""
      onMouseEnter={() => setPaused(true)}
      onMouseLeave={() => setPaused(false)}
      onFocus={() => setPaused(true)}
      onBlur={() => setPaused(false)}
    >
      <div className="container announce__inner">
        {count > 1 ? (
          <button
            type="button"
            className="announce__nav announce__nav--prev"
            aria-label="Попереднє оголошення"
            onClick={() => step(-1)}
          >
            ‹
          </button>
        ) : null}

        <div key={current.token} className="announce__slide">
          {current.badge ? (
            <span className="announce__badge">{current.badge}</span>
          ) : (
            <span className="announce__dot" aria-hidden="true" />
          )}
          {current.link ? (
            <Link href={current.link} className="announce__text">
              {current.text}
            </Link>
          ) : (
            <p className="announce__text">{current.text}</p>
          )}
          {current.endsAtLabel ? <span className="announce__until">{current.endsAtLabel}</span> : null}
          {current.link ? (
            <Link href={current.link} className="announce__cta">
              <span>{ctaText}</span>
              <span aria-hidden="true">→</span>
            </Link>
          ) : null}
        </div>

        {count > 1 ? (
          <>
            <div className="announce__dots" role="tablist" aria-label="Перемикання оголошень">
              {visibleSlides.map((slide, i) => (
                <button
                  key={slide.token}
                  type="button"
                  role="tab"
                  aria-selected={i === safeIndex}
                  aria-label={`Оголошення ${i + 1} з ${count}`}
                  className="announce__pip"
                  data-active={i === safeIndex ? "" : undefined}
                  onClick={() => setIndex(i)}
                />
              ))}
            </div>
            <button
              type="button"
              className="announce__nav announce__nav--next"
              aria-label="Наступне оголошення"
              onClick={() => step(1)}
            >
              ›
            </button>
          </>
        ) : null}

        {current.dismissible ? (
          <button
            type="button"
            className="announce__close"
            aria-label="Закрити оголошення"
            onClick={handleDismissCurrent}
          >
            ×
          </button>
        ) : null}
      </div>
    </aside>
  );
}
