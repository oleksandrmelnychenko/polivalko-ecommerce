"use client";

import Link from "next/link";
import type { ProductDetails } from "@polivalko/shared/api/types";
import { useLiveStock } from "@/shared/lib/live-stock";

const EMPTY_GUID = "00000000-0000-0000-0000-000000000000";

function VariantItem({ variant }: { variant: ProductDetails["variants"][number] }) {
  const validId = variant.id && variant.id !== EMPTY_GUID ? variant.id : null;
  const live = useLiveStock(variant.isCurrent ? null : validId);
  const inStock = live ? live.inStock : variant.inStock;

  if (variant.isCurrent) {
    return (
      <li>
        <span aria-current="true">{variant.label}</span>
      </li>
    );
  }

  return (
    <li>
      <Link href={`/product/${variant.slug}`} className={inStock ? undefined : "is-out"}>
        {variant.label}
        {!inStock && <span className="visually-hidden"> (немає в наявності)</span>}
      </Link>
    </li>
  );
}

export function ProductVariants({ variants }: { variants: ProductDetails["variants"] }) {
  return (
    <nav aria-label="Варіанти товару">
      <ul className="variants">
        {variants.map((v) => (
          <VariantItem key={v.slug} variant={v} />
        ))}
      </ul>
    </nav>
  );
}
