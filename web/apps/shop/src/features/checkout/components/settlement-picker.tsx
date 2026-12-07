"use client";

import { useEffect, useId, useRef, useState } from "react";
import type { Settlement } from "@polivalko/shared/api/types";
import { normalizeSearchText } from "@polivalko/shared/lib/searchEngine";
import { createTimedAbort } from "@/shared/lib/abort-timeout";
import { HighlightText } from "@/shared/ui/highlight-text";
import { getSettlements } from "../api/client";

export function SettlementPicker({
  value,
  onChange,
  error,
}: {
  value: Settlement | null;
  onChange: (s: Settlement | null) => void;
  error?: string;
}) {
  const id = useId();
  const input = useRef<HTMLInputElement>(null);
  const listRef = useRef<HTMLUListElement>(null);
  const [text, setText] = useState(value?.name ?? "");
  const [options, setOptions] = useState<Settlement[]>([]);
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const [shown, setShown] = useState(value);
  const [clearingByTyping, setClearingByTyping] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [status, setStatus] = useState<"loading" | "done" | "error">("loading");

  if (value !== shown) {
    setShown(value);
    if (value) {
      setText(value.name);
    } else if (!clearingByTyping) {
      setText("");
    }
    if (clearingByTyping) setClearingByTyping(false);
  }

  const trimmed = text.trim();
  const tooShort = trimmed.length === 1;

  useEffect(() => {
    if (!open || tooShort) return;
    let timed: ReturnType<typeof createTimedAbort> | null = null;
    const t = setTimeout(async () => {
      timed = createTimedAbort(10_000);
      try {
        const { data } = await getSettlements(trimmed, timed.signal);
        timed.cleanup();
        if (timed.isAbortedByCaller()) return;
        setOptions(data ?? []);
        setStatus(data ? "done" : "error");
        setActive(0);
      } catch {
        timed?.cleanup();
        if (!timed?.isAbortedByCaller()) {
          setOptions([]);
          setStatus("error");
        }
      }
    }, 180);
    return () => {
      clearTimeout(t);
      timed?.abort();
    };
  }, [trimmed, tooShort, open, attempt]);

  const visibleOptions = tooShort ? [] : options;
  const safeActive = visibleOptions.length > 0 ? Math.min(Math.max(active, 0), visibleOptions.length - 1) : -1;

  function startSearch() {
    setOptions([]);
    setStatus("loading");
    setOpen(true);
  }

  function scrollActiveIntoView(index: number) {
    const list = listRef.current;
    const option = visibleOptions[index];
    if (!list || !option) return;
    const item = document.getElementById(`${id}-${option.ref}`);
    if (!item) return;
    const top = item.offsetTop;
    const bottom = top + item.offsetHeight;
    if (top < list.scrollTop) list.scrollTop = top;
    else if (bottom > list.scrollTop + list.clientHeight) list.scrollTop = bottom - list.clientHeight;
  }

  const pick = (s: Settlement) => {
    setClearingByTyping(false);
    onChange(s);
    setText(s.name);
    setOpen(false);
  };

  return (
    <div
      className="field combo"
      onBlur={(event) => {
        if (event.currentTarget.contains(event.relatedTarget)) return;
        if (!value && trimmed && visibleOptions.length > 0) {
          const norm = normalizeSearchText(trimmed);
          const exact = visibleOptions.find((s) => normalizeSearchText(s.name) === norm);
          if (exact) pick(exact);
        }
        setOpen(false);
      }}
    >
      <label htmlFor={`${id}-input`}>Місто або село</label>
      <input
        id={`${id}-input`}
        ref={input}
        role="combobox"
        aria-expanded={open && visibleOptions.length > 0}
        aria-controls={open && visibleOptions.length ? `${id}-list` : undefined}
        aria-autocomplete="list"
        aria-activedescendant={open && safeActive >= 0 && visibleOptions[safeActive] ? `${id}-${visibleOptions[safeActive].ref}` : undefined}
        aria-invalid={Boolean(error) || undefined}
        aria-describedby={error ? `${id}-error` : undefined}
        autoComplete="off"
        placeholder="Почніть вводити назву…"
        value={text}
        onFocus={() => {
          if (!open) startSearch();
        }}
        onChange={(e) => {
          const next = e.target.value;
          const nextTrimmed = next.trim();
          setText(next);
          if (!open || nextTrimmed !== trimmed) startSearch();
          if (value) {
            setClearingByTyping(true);
            onChange(null);
          }
        }}
        onKeyDown={(e) => {
          if (e.key === "ArrowDown") {
            e.preventDefault();
            if (!open) startSearch();
            else if (visibleOptions.length > 0) {
              const next = Math.min(safeActive + 1, visibleOptions.length - 1);
              setActive(next);
              scrollActiveIntoView(next);
            }
          } else if (e.key === "ArrowUp") {
            e.preventDefault();
            if (visibleOptions.length > 0) {
              const prev = Math.max(safeActive - 1, 0);
              setActive(prev);
              scrollActiveIntoView(prev);
            }
          } else if (e.key === "Enter" && open) {
            if (safeActive >= 0 && visibleOptions[safeActive]) {
              e.preventDefault();
              pick(visibleOptions[safeActive]);
            }
          } else if (e.key === "Escape") {
            setOpen(false);
          }
        }}
      />
      {open && tooShort && <p role="status" className="field__help">Введіть щонайменше 2 літери для пошуку.</p>}
      {open && !tooShort && status === "loading" && <p role="status" className="field__help">Шукаємо населений пункт…</p>}
      {open && !tooShort && status === "done" && !visibleOptions.length && <p role="status" className="field__help">Населений пункт не знайдено.</p>}
      {open && !tooShort && status === "error" && (
        <div className="field__error">
          <span role="status">Не вдалося завантажити населені пункти.</span>{" "}
          <button
            type="button"
            className="link"
            onClick={() => {
              input.current?.focus();
              startSearch();
              setAttempt((n) => n + 1);
            }}
          >
            Повторити пошук
          </button>
        </div>
      )}
      {open && visibleOptions.length > 0 && (
        <ul ref={listRef} id={`${id}-list`} role="listbox" className="combo__list">
          {visibleOptions.map((s, i) => (
            <li
              key={s.ref}
              id={`${id}-${s.ref}`}
              role="option"
              aria-selected={i === safeActive}
              onPointerEnter={() => setActive(i)}
              onMouseDown={(e) => {
                e.preventDefault();
                pick(s);
              }}
            >
              <HighlightText text={s.name} query={trimmed} />
              <small>
                <HighlightText text={s.area} query={trimmed} />
              </small>
            </li>
          ))}
        </ul>
      )}
      {!open && !value && trimmed.length >= 2 && !error && (
        <p className="field__help">Оберіть населений пункт зі списку підказок.</p>
      )}
      {error && (
        <p id={`${id}-error`} className="field__error">
          {error}
        </p>
      )}
    </div>
  );
}
