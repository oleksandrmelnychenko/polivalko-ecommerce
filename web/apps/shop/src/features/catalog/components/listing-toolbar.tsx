"use client";

import { countProducts } from "@polivalko/shared/lib/format";
import { DropdownSelect } from "@/shared/ui/dropdown-select";
import { listingPageSizes, listingSorts } from "../lib/listing-params";
import { useListingNavigation } from "./listing-navigation";

export function ListingToolbar({ summary, path = "" }: { summary: string; path?: string }) {
  const sizes = listingPageSizes(path).map((n) => ({ value: n, label: countProducts(n) }));
  const sorts = listingSorts(path);
  const { pending, selection, apply } = useListingNavigation();

  return (
    <div className="toolbar" aria-busy={pending}>
      <p className="toolbar__count" aria-live="polite">
        {summary}
      </p>
      <div className="toolbar__controls">
        <DropdownSelect className="toolbar__sort" label="Сортування" value={selection.sort} options={sorts} onChange={(sort) => apply({ sort })} />
        <DropdownSelect className="toolbar__size" label="Показувати" value={selection.pageSize} options={sizes} onChange={(pageSize) => apply({ pageSize })} />
      </div>
    </div>
  );
}
