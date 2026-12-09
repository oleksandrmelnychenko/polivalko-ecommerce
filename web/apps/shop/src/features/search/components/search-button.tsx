"use client";

import dynamic from "next/dynamic";
import Form from "next/form";
import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { Suspense, useCallback, useEffect, useRef, useState, type FormEvent, type KeyboardEvent } from "react";
import { CloseIcon, SearchIcon } from "@polivalko/shared/ui/icons";

const SearchSuggestions = dynamic(() => import("./search-suggestions").then((m) => m.SearchSuggestions), { ssr: false });
const preloadSearchSuggestions = () => {
  void import("./search-suggestions");
};

const SEARCH_PATH = "/search";

function SearchLocation({ onChange }: { onChange: (pathname: string, term: string) => void }) {
  const pathname = usePathname();
  const params = useSearchParams();
  const term = pathname === SEARCH_PATH ? params.get("q")?.trim() ?? "" : "";
  useEffect(() => onChange(pathname, term), [pathname, term, onChange]);
  return null;
}

export function SearchButton() {
  const router = useRouter();
  const root = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const toggle = useRef<HTMLButtonElement>(null);
  const [query, setQuery] = useState("");
  const [mobileOpen, setMobileOpen] = useState(false);
  const [expanded, setExpanded] = useState(false);
  const [onSearchPage, setOnSearchPage] = useState(false);
  const location = useRef<string | null>(null);
  const syncLocation = useCallback((pathname: string, urlQuery: string) => {
    const key = JSON.stringify([pathname, urlQuery]);
    if (location.current === key) return;
    const initial = location.current === null;
    location.current = key;
    setOnSearchPage(pathname === SEARCH_PATH);
    if (initial && pathname !== SEARCH_PATH) return;
    setQuery((current) => (initial && current ? current : urlQuery));
    if (toggle.current?.offsetWidth) setMobileOpen(pathname === SEARCH_PATH);
    if (!initial) setExpanded(false);
  }, []);
  const term = query.trim();
  const showResults = expanded && term.length >= 2;

  useEffect(() => {
    function shortcut(event: globalThis.KeyboardEvent) {
      if (
        event.key !== "/" ||
        event.ctrlKey ||
        event.metaKey ||
        event.altKey ||
        (event.target as HTMLElement).closest("input,textarea,select,[contenteditable]")
      ) {
        return;
      }
      event.preventDefault();
      if (toggle.current?.offsetWidth) setMobileOpen(true);
      requestAnimationFrame(() => input.current?.focus());
    }
    document.addEventListener("keydown", shortcut);
    return () => document.removeEventListener("keydown", shortcut);
  }, []);

  useEffect(() => {
    if (!expanded) return;
    const outside = (event: PointerEvent) => {
      if (!root.current?.contains(event.target as Node)) setExpanded(false);
    };
    document.addEventListener("pointerdown", outside);
    return () => document.removeEventListener("pointerdown", outside);
  }, [expanded]);

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setExpanded(false);
    if (!term) return;
    if (query !== term) setQuery(term);
    router.push(`${SEARCH_PATH}?q=${encodeURIComponent(term)}`);
  }

  function handleClear() {
    setQuery("");
    setExpanded(false);
    if (onSearchPage) router.replace(SEARCH_PATH);
    input.current?.focus();
  }

  function handleKey(event: KeyboardEvent<HTMLDivElement>) {
    if (event.nativeEvent.isComposing) return;
    if (event.key === "Escape") {
      event.preventDefault();
      if (showResults) {
        input.current?.focus();
        setExpanded(false);
      } else if (toggle.current?.offsetWidth) {
        setMobileOpen(false);
        toggle.current.focus();
      }
      return;
    }
    if (!showResults || (event.key !== "ArrowDown" && event.key !== "ArrowUp")) return;
    const controls = Array.from(
      root.current?.querySelectorAll<HTMLElement>(".header-search__results a, .header-search__results button:not(:disabled)") ?? [],
    );
    if (controls.length === 0) return;
    const index = controls.indexOf(event.target as HTMLElement);
    if (event.target !== input.current && index === -1) return;
    event.preventDefault();
    if (event.key === "ArrowDown") {
      const next = index + 1;
      (next < controls.length ? controls[next] : input.current)?.focus();
    } else {
      const prev = index === -1 ? controls.length - 1 : index - 1;
      (prev >= 0 ? controls[prev] : input.current)?.focus();
    }
  }

  return (
    <div
      ref={root}
      className="header-search"
      data-open={mobileOpen}
      onKeyDown={handleKey}
      onBlur={(event) => {
        if (!event.currentTarget.contains(event.relatedTarget)) setExpanded(false);
      }}
    >
      <Suspense fallback={null}>
        <SearchLocation onChange={syncLocation} />
      </Suspense>
      <button
        ref={toggle}
        type="button"
        className="icon-btn header-search__toggle"
        aria-label={mobileOpen ? "Закрити пошук" : "Пошук"}
        aria-expanded={mobileOpen}
        aria-controls="header-search-form"
        onClick={() => {
          setMobileOpen(!mobileOpen);
          setExpanded(false);
          if (!mobileOpen) requestAnimationFrame(() => input.current?.focus());
        }}
      >
        {mobileOpen ? <CloseIcon /> : <SearchIcon />}
      </button>
      <Form
        id="header-search-form"
        action={SEARCH_PATH}
        role="search"
        className="header-search__form"
        onSubmit={handleSubmit}
      >
        <SearchIcon />
        <input
          ref={input}
          name="q"
          type="search"
          role="combobox"
          aria-expanded={showResults}
          aria-autocomplete="list"
          aria-controls={showResults ? "header-search-results" : undefined}
          value={query}
          onChange={(e) => {
            setQuery(e.target.value);
            setExpanded(true);
          }}
          onFocus={() => {
            preloadSearchSuggestions();
            setExpanded(true);
          }}
          onClick={() => setExpanded(true)}
          placeholder="Пошук товарів, категорій, артикулів…"
          aria-label="Пошук у каталозі"
          autoComplete="off"
          spellCheck={false}
          enterKeyHint="search"
        />
        {query && (
          <button type="button" className="header-search__clear" aria-label="Очистити пошук" onClick={handleClear}>
            <CloseIcon />
          </button>
        )}
        {showResults && <SearchSuggestions term={term} onSelect={() => setExpanded(false)} />}
      </Form>
    </div>
  );
}
