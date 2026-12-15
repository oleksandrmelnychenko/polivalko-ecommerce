"use client";

import Link from "next/link";
import { useEffect, useRef, useState } from "react";
import { browserApi } from "@polivalko/shared/api/browser";
import { formatMoney } from "@polivalko/shared/lib/format";
import type { ExtendedProductSearch } from "@/features/catalog";
import { createTimedAbort } from "@/shared/lib/abort-timeout";
import { thumb } from "@/shared/lib/images";
import { hasPrice, PRICE_ON_REQUEST } from "@/shared/lib/price";
import { HighlightText } from "@/shared/ui/highlight-text";

type CachedEntry = { data: ExtendedProductSearch; expiresAt: number };
const CACHE_TTL_MS = 60_000;
const CACHE_LIMIT = 30;
const suggestionCache = new Map<string, CachedEntry>();

function readCached(term: string): ExtendedProductSearch | null {
  const key = term.toLocaleLowerCase("uk");
  const entry = suggestionCache.get(key);
  if (!entry) return null;
  if (Date.now() > entry.expiresAt) {
    suggestionCache.delete(key);
    return null;
  }
  return entry.data;
}

function writeCached(term: string, data: ExtendedProductSearch) {
  const key = term.toLocaleLowerCase("uk");
  if (suggestionCache.size >= CACHE_LIMIT) {
    const oldest = suggestionCache.keys().next().value;
    if (oldest !== undefined) suggestionCache.delete(oldest);
  }
  suggestionCache.set(key, { data, expiresAt: Date.now() + CACHE_TTL_MS });
}

export function SearchSuggestions({ term, onSelect }: { term: string; onSelect: () => void }) {
  const panel = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const element = panel.current;
    const viewport = window.visualViewport;
    if (!element || !viewport) return;
    // A mobile keyboard can shrink the visual viewport without changing CSS viewport units.
    const resize = () => {
      const room = viewport.height + viewport.offsetTop - element.getBoundingClientRect().top - 8;
      element.style.setProperty("--search-room", Math.max(0, Math.floor(room)) + "px");
    };
    resize();
    viewport.addEventListener("resize", resize);
    viewport.addEventListener("scroll", resize);
    return () => {
      viewport.removeEventListener("resize", resize);
      viewport.removeEventListener("scroll", resize);
    };
  }, []);

  const cached = readCached(term);
  const [response, setResponse] = useState<{ term: string; data: ExtendedProductSearch | null } | null>(
    cached ? { term, data: cached } : null,
  );

  const effective = cached ? { term, data: cached } : response;
  const pending = effective?.term !== term;
  const result = pending ? null : effective?.data ?? null;

  useEffect(() => {
    if (readCached(term)) return;
    let timed: ReturnType<typeof createTimedAbort> | null = null;
    const timer = setTimeout(async () => {
      timed = createTimedAbort(10_000);
      try {
        const { data } = await browserApi.GET("/api/v1/products", {
          params: { query: { q: term, sort: "relevance", pageSize: 6, includeFacets: false } },
          signal: timed.signal,
        });
        timed.cleanup();
        if (timed.isAbortedByCaller()) return;
        if (!data) throw new Error();
        const extended = data as ExtendedProductSearch;
        writeCached(term, extended);
        setResponse({ term, data: extended });
      } catch {
        timed?.cleanup();
        if (!timed?.isAbortedByCaller()) setResponse({ term, data: null });
      }
    }, /^\d{8,}$/.test(term) ? 45 : 130);
    return () => {
      clearTimeout(timer);
      timed?.abort();
    };
  }, [term]);

  const categories = result?.matchedCategories?.slice(0, 4) ?? [];
  const brands = result?.matchedBrands?.slice(0, 3) ?? [];
  const products = result?.items ?? [];
  const hasAnyHit = products.length > 0 || categories.length > 0 || brands.length > 0;
  const highlightQuery = result?.correctedQuery?.trim() || term;

  return (
    <div ref={panel} id="header-search-results" className="header-search__results" data-pending={pending ? "true" : undefined}>
      <div role="status" className="header-search__status">
        {pending && !hasAnyHit ? (
          "Шукаємо товари…"
        ) : !result ? (
          "Не вдалося завантажити підказки."
        ) : !hasAnyHit ? (
          "Товарів і категорій не знайдено."
        ) : result.correctedQuery ? (
          <>Показано результати за запитом «{result.correctedQuery}»</>
        ) : result.approximate ? (
          "Схожі товари"
        ) : pending ? (
          <span className="visually-hidden">Оновлюємо підказки…</span>
        ) : (
          <span className="visually-hidden">Знайдено товарів: {result.totalItems}</span>
        )}
      </div>

      {categories.length > 0 && (
        <div className="header-search__group">
          <p className="header-search__group-title">Категорії</p>
          <ul className="header-search__chips" aria-label="Категорії">
            {categories.map((cat) => (
              <li key={cat.slug}>
                <Link href={`/catalog/${cat.slug}`} prefetch={false} onClick={onSelect} className="header-search__chip">
                  <span>
                    <HighlightText text={cat.name} query={highlightQuery} />
                  </span>
                  {cat.parentName && <small>{cat.parentName}</small>}
                </Link>
              </li>
            ))}
          </ul>
        </div>
      )}

      {brands.length > 0 && (
        <div className="header-search__group">
          <p className="header-search__group-title">Бренди</p>
          <ul className="header-search__chips" aria-label="Бренди">
            {brands.map((brand) => (
              <li key={brand.slug ?? brand.name}>
                <Link
                  href={brand.slug ? `/brands/${brand.slug}` : `/catalog?brand=${encodeURIComponent(brand.name)}`}
                  prefetch={false}
                  onClick={onSelect}
                  className="header-search__chip"
                >
                  <span>
                    <HighlightText text={brand.name} query={highlightQuery} />
                  </span>
                </Link>
              </li>
            ))}
          </ul>
        </div>
      )}

      {products.length > 0 && (
        <ul className="header-search__products" aria-label="Підказки пошуку" aria-busy={pending}>
          {products.map((product) => (
            <li key={product.id}>
              <Link href={`/product/${product.slug}`} prefetch={false} onClick={onSelect} className="header-search__item">
                <span className="header-search__photo">
                  {product.imageUrl && <img src={thumb(product.imageUrl)} alt="" width={40} height={40} />}
                </span>
                <span className="header-search__info">
                  <span className="header-search__name">
                    <HighlightText text={product.name} query={highlightQuery} />
                  </span>
                  <span className="header-search__meta">
                    {product.internalCode && (
                      <span translate="no">Код <HighlightText text={product.internalCode} query={highlightQuery} /></span>
                    )}
                    {product.supplierSku && (
                      <span translate="no">
                        Арт. <HighlightText text={product.supplierSku} query={highlightQuery} />
                      </span>
                    )}
                    {product.brand && (
                      <span>
                        <HighlightText text={product.brand} query={highlightQuery} />
                      </span>
                    )}
                    <span className={product.inStock ? "header-search__stock--in" : "header-search__stock--out"}>
                      {product.inStock ? "У наявності" : "Немає"}
                    </span>
                  </span>
                </span>
                <span className="header-search__price">
                  {hasPrice(product.price) ? formatMoney(product.price) : PRICE_ON_REQUEST}
                </span>
              </Link>
            </li>
          ))}
        </ul>
      )}

      {(pending || (result && result.totalItems > 0)) && (
        <button type="submit" className="btn btn--graphite">
          {result && !pending && result.totalItems > 0
            ? `Показати всі результати (${result.totalItems.toLocaleString("uk-UA")})`
            : "Показати всі результати"}
        </button>
      )}
    </div>
  );
}
