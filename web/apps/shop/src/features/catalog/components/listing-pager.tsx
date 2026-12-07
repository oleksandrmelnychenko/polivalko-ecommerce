"use client";

import type { MouseEvent } from "react";
import Link from "@/shared/ui/idle-link";
import { pagerCells } from "../lib/pager-cells";
import { useListingNavigation } from "./listing-navigation";

function isPlainLeftClick(event: MouseEvent<HTMLAnchorElement>) {
  return event.button === 0 && !event.metaKey && !event.ctrlKey && !event.shiftKey && !event.altKey;
}

export function ListingPager({ page, totalPages }: { page: number; totalPages: number }) {
  const { apply, hrefForPatch } = useListingNavigation();
  if (totalPages <= 1) return null;

  return (
    <nav className="pager" aria-label="Сторінки">
      {pagerCells(page, totalPages).map((cell, index) =>
        cell.kind === "gap" ? (
          <span key={`gap-${index}`} aria-hidden="true" data-show={cell.show}>
            …
          </span>
        ) : cell.current ? (
          <span key={cell.page} aria-current="page">
            {cell.page}
          </span>
        ) : (
          // The wide-screen extras exist to reach distant pages; prefetching them would render pages nobody asked for.
          <Link
            key={cell.page}
            href={hrefForPatch({ page: cell.page })}
            aria-label={`Сторінка ${cell.page}`}
            data-show={cell.show}
            prefetch={cell.show === "wide" ? false : undefined}
            onClick={(event) => {
              if (!isPlainLeftClick(event)) return;
              event.preventDefault();
              apply({ page: cell.page }, { resetPage: false, scroll: true });
            }}
          >
            {cell.page}
          </Link>
        ),
      )}
    </nav>
  );
}
