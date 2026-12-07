"use client";

import { useId, useState, type ReactNode } from "react";
import { AdjustmentsIcon } from "@polivalko/shared/ui/icons";
import { countActiveFilters } from "./listing-active-filters";
import { useListingNavigation } from "./listing-navigation";

export function FiltersPanel({
  children,
  compact,
  saleOnly = false,
  lockBrand = false,
}: {
  children: ReactNode;
  compact: boolean;
  saleOnly?: boolean;
  lockBrand?: boolean;
}) {
  const { selection } = useListingNavigation();
  const active = countActiveFilters(selection, { saleOnly, lockBrand });
  const [open, setOpen] = useState(false);
  const id = useId();
  return (
    <div className="filters-panel" data-open={open}>
      <button type="button" className="btn btn--quiet btn--small filters-panel__toggle" aria-expanded={open} aria-controls={id} onClick={() => setOpen((o) => !o)}>
        {compact && <AdjustmentsIcon />}
        {open ? "Сховати фільтри" : active > 0 ? `Фільтри: ${active}` : "Фільтри"}
      </button>
      <div id={id} className="filters-panel__body">
        <p className="filters-panel__head">{compact && <AdjustmentsIcon />}Фільтри</p>
        {children}
      </div>
    </div>
  );
}
