"use client";

import { CircleCheckIcon } from "@polivalko/shared/ui/icons";
import { useCartActions } from "./cart-provider";

export function InCartButton({ name, quantity, byMetre, className }: { name: string; quantity: number; byMetre?: boolean; className: string }) {
  const { open } = useCartActions();
  return (
    <button type="button" className={className + " cart-purchase cart-purchase--selected"} onClick={open}
      aria-label={`Відкрити кошик: ${name}, ${quantity} ${byMetre ? "м" : "шт."}`}>
      <CircleCheckIcon /><span>У кошику · {quantity}{byMetre && " м"}</span>
    </button>
  );
}
