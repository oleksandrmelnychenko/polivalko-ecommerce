"use client";

import { useEffect, useEffectEvent, useRef, useState, type ReactNode } from "react";
import { browserApi } from "@polivalko/shared/api/browser";
import type { operations } from "@polivalko/shared/api/schema";
import { countProducts } from "@polivalko/shared/lib/format";
import { createTimedAbort } from "@/shared/lib/abort-timeout";
import type { ProductQuery } from "../api/server";
import type { ExtendedProductSearch } from "../lib/search-types";
import { useListingNavigation } from "./listing-navigation";
import { ListingPager } from "./listing-pager";
import { ListingToolbar } from "./listing-toolbar";
import { ProductTiles } from "./product-tiles";

type Batch = Pick<
  ExtendedProductSearch,
  "items" | "page" | "pageSize" | "totalItems" | "totalPages" | "approximate" | "correctedQuery"
>;

export function ListingResults({ queryKey, initial, query, path, compact, children }: {
  queryKey: string;
  initial: Batch;
  query: ProductQuery;
  path: string;
  compact: boolean;
  children: ReactNode;
}) {
  const { pending } = useListingNavigation();
  const [trackedKey, setTrackedKey] = useState(queryKey);
  const [trackedInitial, setTrackedInitial] = useState(initial);
  const [result, setResult] = useState(initial);
  const [status, setStatus] = useState<"idle" | "loading" | "error">("idle");
  if (queryKey !== trackedKey || initial !== trackedInitial) {
    setTrackedKey(queryKey);
    setTrackedInitial(initial);
    setResult(initial);
    setStatus("idle");
  }
  const request = useRef<ReturnType<typeof createTimedAbort> | null>(null);
  const more = useRef<HTMLDivElement>(null);
  const hasMore = result.page < result.totalPages;
  const first = (initial.page - 1) * initial.pageSize + 1;

  async function loadMore() {
    if (pending || !hasMore || request.current) return;
    const page = result.page + 1;
    const timed = createTimedAbort(15000);
    request.current = timed;
    setStatus("loading");
    try {
      const paramsQuery = { ...query, page, includeFacets: false } as unknown as NonNullable<
        operations["SearchProducts"]["parameters"]["query"]
      >;
      const { data } = await browserApi.GET("/api/v1/products", {
        params: { query: paramsQuery },
        signal: timed.signal,
      });
      if (request.current !== timed) return;
      if (timed.isAbortedByCaller()) {
        setStatus("idle");
        return;
      }
      if (!data) throw new Error();
      const seen = new Set(result.items.map((product) => product.id));
      const appended = data.items.filter((product) => !seen.has(product.id));
      const items = [...result.items, ...appended];
      const nextPage = Math.max(result.page, Math.min(data.page, Math.max(data.totalPages, 1)));
      setResult({
        ...result,
        ...data,
        page: data.items.length === 0 ? Math.max(data.totalPages, result.page) : nextPage,
        items,
      });
      setStatus("idle");
    } catch {
      if (request.current === timed) setStatus(timed.isAbortedByCaller() ? "idle" : "error");
    } finally {
      timed.cleanup();
      if (request.current === timed) request.current = null;
    }
  }

  useEffect(() => {
    if (pending) request.current?.abort();
  }, [pending]);

  useEffect(() => () => {
    request.current?.abort();
    request.current = null;
  }, [queryKey, initial]);

  const loadOnScroll = useEffectEvent(loadMore);
  useEffect(() => {
    if (!more.current || pending || !hasMore || status !== "idle" || !("IntersectionObserver" in window)) return;
    const observer = new IntersectionObserver(
      ([entry]) => {
        if (entry.isIntersecting) void loadOnScroll();
      },
      { rootMargin: "0px 0px 320px" },
    );
    observer.observe(more.current);
    return () => observer.disconnect();
  }, [pending, hasMore, status, result.page]);

  const shownEnd = Math.min(result.totalItems, first + result.items.length - 1);
  const summary = result.approximate
    ? `Точних збігів немає, ось схожі: ${countProducts(result.totalItems)}`
    : result.items.length
      ? `Показано ${first}–${shownEnd} з ${result.totalItems.toLocaleString("uk-UA")}`
      : compact ? "" : "Товарів не знайдено";

  return (
    <div className="listing-stage" data-pending={pending ? "true" : undefined} aria-busy={pending}>
      <div className="listing-stage__progress" aria-hidden="true">
        <span className="listing-stage__progress-bar" />
      </div>
      <ListingToolbar summary={pending ? "Оновлюємо товари…" : summary} path={path} />
      {result.correctedQuery && result.items.length > 0 && (
        <p className="listing-corrected" role="status">
          Показано результати за запитом <strong>«{result.correctedQuery}»</strong>
        </p>
      )}
      <div className="listing-stage__body">
        {children}
        {result.items.length > 0 && <ProductTiles products={result.items} priority listing />}
        {hasMore && (
          <div ref={more} className="listing-more">
            {status === "error" && <p role="status">Не вдалося завантажити наступні товари.</p>}
            <button type="button" className="btn btn--quiet" disabled={status === "loading"} onClick={loadMore}>
              {status === "loading" ? "Завантажуємо товари…" : status === "error" ? "Спробувати ще раз" : "Показати ще"}
            </button>
          </div>
        )}
      </div>
      <ListingPager page={result.page} totalPages={result.totalPages} />
    </div>
  );
}
