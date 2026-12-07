"use client";

import type { MouseEvent } from "react";
import Link from "next/link";
import { CloseIcon } from "@polivalko/shared/ui/icons";
import type { CategoryFacet } from "../lib/search-types";
import type { Parsed } from "../lib/listing-params";
import { CLEARED_FILTERS, useListingNavigation } from "./listing-navigation";

function isPlainLeftClick(event: MouseEvent<HTMLAnchorElement>) {
  return event.button === 0 && !event.metaKey && !event.ctrlKey && !event.shiftKey && !event.altKey;
}

function priceChip(min?: number, max?: number) {
  const money = (n: number) => n.toLocaleString("uk-UA");
  if (min && max) return `Ціна: ${money(min)}–${money(max)} ₴`;
  if (min) return `Ціна: від ${money(min)} ₴`;
  return `Ціна: до ${money(max ?? 0)} ₴`;
}

export function countActiveFilters(p: Parsed, options: { saleOnly?: boolean; lockBrand?: boolean } = {}): number {
  let count = 0;
  if (p.category) count += 1;
  if (p.inStock) count += 1;
  if (p.onSale && !options.saleOnly) count += 1;
  if (p.priceMin || p.priceMax) count += 1;
  if (!options.lockBrand) count += p.brands.length;
  count += p.attrs.length;
  return count;
}

type Chip = {
  key: string;
  label: string;
  patch: Partial<Parsed>;
};

export function ListingActiveFilters({
  saleOnly = false,
  lockBrand = false,
  categoryFacets,
}: {
  saleOnly?: boolean;
  lockBrand?: boolean;
  categoryFacets?: CategoryFacet[];
}) {
  const { selection, apply, clearAll, hrefForPatch } = useListingNavigation();
  const categoryNameBySlug = new Map(categoryFacets?.map((c) => [c.slug.toLowerCase(), c.name]) ?? []);

  const chips: Chip[] = [];
  if (selection.category) {
    const label = categoryNameBySlug.get(selection.category.toLowerCase()) ?? selection.category;
    chips.push({ key: `cat:${selection.category}`, label: `Категорія: ${label}`, patch: { category: undefined, page: 1 } });
  }
  if (selection.inStock) {
    chips.push({ key: "inStock", label: "Лише в наявності", patch: { inStock: false, page: 1 } });
  }
  if (selection.onSale && !saleOnly) {
    chips.push({ key: "onSale", label: "Зі знижкою", patch: { onSale: false, page: 1 } });
  }
  if (selection.priceMin || selection.priceMax) {
    chips.push({
      key: "price",
      label: priceChip(selection.priceMin, selection.priceMax),
      patch: { priceMin: undefined, priceMax: undefined, page: 1 },
    });
  }
  if (!lockBrand) {
    selection.brands.forEach((b) => {
      chips.push({
        key: `b:${b}`,
        label: b,
        patch: { brands: selection.brands.filter((x) => x.toLocaleLowerCase("uk") !== b.toLocaleLowerCase("uk")), page: 1 },
      });
    });
  }
  selection.attrs.forEach((a) => {
    const sep = a.indexOf(":");
    const name = sep > 0 ? a.slice(0, sep) : a;
    const val = sep > 0 ? a.slice(sep + 1) : "";
    chips.push({
      key: `f:${a}`,
      label: val ? `${name}: ${val}` : name,
      patch: { attrs: selection.attrs.filter((x) => x.toLocaleLowerCase("uk") !== a.toLocaleLowerCase("uk")), page: 1 },
    });
  });

  if (chips.length === 0) return null;

  return (
    <div className="active-filters">
      <ul aria-label="Вибрані фільтри">
        {chips.map((c) => (
          <li key={c.key}>
            <Link
              href={hrefForPatch(c.patch)}
              scroll={false}
              aria-label={`Прибрати фільтр «${c.label}»`}
              onClick={(event) => {
                if (!isPlainLeftClick(event)) return;
                event.preventDefault();
                apply(c.patch);
              }}
            >
              <span>{c.label}</span>
              <CloseIcon />
            </Link>
          </li>
        ))}
      </ul>
      {chips.length > 1 && (
        <Link
          className="active-filters__reset"
          href={hrefForPatch(CLEARED_FILTERS)}
          scroll={false}
          onClick={(event) => {
            if (!isPlainLeftClick(event)) return;
            event.preventDefault();
            clearAll();
          }}
        >
          Скинути все
        </Link>
      )}
    </div>
  );
}

export function ListingResetButton({ label = "Скинути фільтри" }: { label?: string }) {
  const { clearAll, hrefForPatch } = useListingNavigation();
  return (
    <Link
      className="btn btn--quiet"
      href={hrefForPatch(CLEARED_FILTERS)}
      scroll={false}
      onClick={(event) => {
        if (!isPlainLeftClick(event)) return;
        event.preventDefault();
        clearAll();
      }}
    >
      {label}
    </Link>
  );
}
