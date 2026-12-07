"use client";

import { useLiveStock } from "@/shared/lib/live-stock";

/** «В наявності» (з необов'язковою приміткою терміну відправки) / «Немає в наявності»: значення зі сторінки, доки не надійде актуальна відповідь. */
export function LiveAvailability({
  as: Tag = "span",
  productId,
  packIds,
  inStock,
  deliveryNote,
  className,
  inClassName,
  outClassName,
}: {
  as?: "span" | "p";
  productId: string;
  packIds?: readonly string[] | null;
  inStock: boolean;
  deliveryNote?: string | null;
  className?: string;
  inClassName?: string;
  outClassName?: string;
}) {
  const live = useLiveStock(productId, packIds);
  const now = live ? live.inStock : inStock;
  const rawNote = live ? live.deliveryNote : live === undefined ? deliveryNote : null;
  const note = now && rawNote?.trim() ? rawNote.trim() : null;
  const classes = [className, now ? inClassName : outClassName].filter(Boolean).join(" ") || undefined;
  return (
    <Tag className={classes} data-available={now} aria-live="polite">
      {now ? (
        note ? (
          <span>
            В наявності<span className="availability-note"> · {note}</span>
          </span>
        ) : (
          "В наявності"
        )
      ) : (
        "Немає в наявності"
      )}
    </Tag>
  );
}
