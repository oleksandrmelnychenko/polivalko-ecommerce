"use client";

import { createContext, useCallback, useContext, useEffect, useMemo, useOptimistic, useRef, useTransition, type ReactNode } from "react";
import { useRouter } from "next/navigation";
import { hrefFor, priceOrder, type Parsed } from "../lib/listing-params";

export const CLEARED_FILTERS: Partial<Parsed> = {
  category: undefined,
  brands: [],
  attrs: [],
  inStock: false,
  onSale: false,
  priceMin: undefined,
  priceMax: undefined,
  page: 1,
};

type ApplyOptions = {
  resetPage?: boolean;
  scroll?: boolean;
};

type ListingState = {
  basePath: string;
  fixed: Record<string, string>;
  selection: Parsed;
  pending: boolean;
  apply: (patch: Partial<Parsed>, options?: ApplyOptions) => void;
  clearAll: () => void;
  hrefForPatch: (patch: Partial<Parsed>) => string;
};

const Navigation = createContext<ListingState | null>(null);

export function ListingNavigation({ basePath, fixed, parsed, children }: {
  basePath: string;
  fixed: Record<string, string>;
  parsed: Parsed;
  children: ReactNode;
}) {
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const [selection, setSelection] = useOptimistic(parsed);
  const latestRef = useRef<Parsed>(parsed);

  useEffect(() => {
    latestRef.current = parsed;
  }, [parsed]);

  const apply = useCallback(
    (patch: Partial<Parsed>, options?: ApplyOptions) => {
      const current = latestRef.current;
      const merged: Parsed = {
        ...current,
        ...patch,
        page: options?.resetPage === false ? (patch.page ?? current.page) : 1,
      };
      const [priceMin, priceMax] = priceOrder(merged.priceMin, merged.priceMax);
      const next: Parsed = { ...merged, priceMin, priceMax };
      const href = hrefFor(basePath, fixed, next, {});
      if (href === hrefFor(basePath, fixed, current, {})) return;
      latestRef.current = next;
      startTransition(() => {
        setSelection(next);
        router.push(href, { scroll: options?.scroll ?? false });
      });
    },
    [basePath, fixed, router, setSelection],
  );

  const clearAll = useCallback(() => apply(CLEARED_FILTERS), [apply]);

  const hrefForPatch = useCallback(
    (patch: Partial<Parsed>) => hrefFor(basePath, fixed, selection, patch),
    [basePath, fixed, selection],
  );

  const value = useMemo<ListingState>(
    () => ({ basePath, fixed, selection, pending, apply, clearAll, hrefForPatch }),
    [basePath, fixed, selection, pending, apply, clearAll, hrefForPatch],
  );

  return (
    <Navigation.Provider value={value}>
      {children}
    </Navigation.Provider>
  );
}

export function useListingNavigation() {
  const navigation = useContext(Navigation);
  if (!navigation) throw new Error("ListingNavigation provider is missing");
  return navigation;
}
