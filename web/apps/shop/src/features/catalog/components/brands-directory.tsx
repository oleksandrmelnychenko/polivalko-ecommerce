"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { useCallback, useEffect, useMemo, useState } from "react";
import { ArrowRightIcon, ChevronDownIcon, SearchIcon } from "@polivalko/shared/ui/icons";
import { countProducts } from "@polivalko/shared/lib/format";
import { createSearchIndex, ukCompare } from "@polivalko/shared/lib/searchEngine";
import { HighlightText } from "@/shared/ui/highlight-text";

export type BrandDirectoryItem = {
  slug: string;
  name: string;
  productCount: number;
  logo?: string;
};

type BrandSort = "popular" | "name_asc" | "name_desc";

export function BrandsDirectory({ items }: { items: BrandDirectoryItem[] }) {
  const router = useRouter();
  const searchParams = useSearchParams();
  const rawSort = searchParams.get("sort");
  const sort: BrandSort = rawSort === "name_asc" || rawSort === "name_desc" ? rawSort : "popular";
  const urlQuery = (searchParams.get("q") ?? "").trim();

  const [query, setQuery] = useState(urlQuery);
  const [trackedUrlQuery, setTrackedUrlQuery] = useState(urlQuery);
  if (urlQuery !== trackedUrlQuery) {
    setTrackedUrlQuery(urlQuery);
    if (urlQuery !== query.trim()) setQuery(urlQuery);
  }

  const searchIndex = useMemo(
    () =>
      createSearchIndex(items, [
        { name: "name", weight: 9, value: (b) => b.name },
        { name: "slug", weight: 6, value: (b) => b.slug },
      ]),
    [items],
  );

  const syncUrl = useCallback(
    (nextQuery: string, nextSort: BrandSort) => {
      const qs = new URLSearchParams();
      const normalized = nextQuery.trim();
      if (normalized) qs.set("q", normalized);
      if (nextSort !== "popular") qs.set("sort", nextSort);
      const s = qs.toString();
      router.replace(s ? `/brands?${s}` : "/brands", { scroll: false });
    },
    [router],
  );

  const trimmed = query.trim();
  useEffect(() => {
    if (trimmed === urlQuery) return;
    const timer = setTimeout(() => syncUrl(trimmed, sort), 250);
    return () => clearTimeout(timer);
  }, [trimmed, urlQuery, sort, syncUrl]);
  const visible = useMemo(() => {
    const base = trimmed
      ? searchIndex.search(trimmed, {
          tieBreaker: (a, b) => b.productCount - a.productCount || ukCompare(a.name, b.name),
        }).map((hit) => hit.item)
      : [...items];

    if (trimmed && sort === "popular") return base;
    if (sort === "name_asc") return [...base].sort((a, b) => ukCompare(a.name, b.name));
    if (sort === "name_desc") return [...base].sort((a, b) => ukCompare(b.name, a.name));
    return [...base].sort((a, b) => b.productCount - a.productCount || ukCompare(a.name, b.name));
  }, [items, searchIndex, trimmed, sort]);

  const filtered = Boolean(trimmed || sort !== "popular");

  return (
    <>
      {items.length > 6 && (
        <div className="brands-tools">
          <label className="brands-search">
            <SearchIcon />
            <input
              type="search"
              aria-label="Пошук бренду"
              placeholder="Пошук бренду (укр. або лат.)…"
              value={query}
              autoComplete="off"
              onChange={(event) => setQuery(event.target.value)}
            />
          </label>
          <label className="brands-sort">
            <select
              aria-label="Сортування брендів"
              value={sort}
              onChange={(event) => syncUrl(query, event.target.value as BrandSort)}
            >
              <option value="popular">За кількістю товарів</option>
              <option value="name_asc">За алфавітом, А–Я</option>
              <option value="name_desc">За алфавітом, Я–А</option>
            </select>
            <ChevronDownIcon />
          </label>
          <span className="brands-count" role="status">
            Показано {visible.length} з {items.length}
          </span>
          {filtered && (
            <button
              type="button"
              className="brands-reset"
              onClick={() => {
                setQuery("");
                syncUrl("", "popular");
              }}
            >
              Скинути
            </button>
          )}
        </div>
      )}

      {items.length === 0 ? (
        <div className="empty">
          <h2>Сторінки брендів скоро з&apos;являться</h2>
          <p>Поки що усі товари доступні в загальному каталозі з фільтром за виробником.</p>
          <Link href="/catalog" className="btn btn--quiet">
            Перейти до каталогу
          </Link>
        </div>
      ) : visible.length === 0 ? (
        <div className="empty">
          <h2>Брендів не знайдено</h2>
          <p>Перевірте написання або скиньте пошуковий запит.</p>
          <button
            type="button"
            className="btn btn--quiet"
            onClick={() => {
              setQuery("");
              syncUrl("", "popular");
            }}
          >
            Показати всі бренди
          </button>
        </div>
      ) : (
        <ul className="brand-list">
          {visible.map((brand) => (
            <li key={brand.slug}>
              <Link href={`/brands/${brand.slug}`} prefetch={false}>
                <span className="brand-list__mark">
                  {brand.logo ? (
                    <img src={brand.logo} alt={brand.name} width={144} height={44} loading="lazy" decoding="async" />
                  ) : trimmed ? (
                    <HighlightText text={brand.name} query={trimmed} />
                  ) : (
                    brand.name
                  )}
                </span>
                <span className="brand-list__meta">
                  {countProducts(brand.productCount)}
                  <ArrowRightIcon aria-hidden="true" />
                </span>
              </Link>
            </li>
          ))}
        </ul>
      )}
    </>
  );
}
