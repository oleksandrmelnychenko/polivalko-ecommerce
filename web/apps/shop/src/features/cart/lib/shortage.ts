import type { QuoteLine } from "@polivalko/shared/api/types";

export function shortageMessage({ quantity, byMetre, shortage }: Pick<QuoteLine, "quantity" | "byMetre" | "shortage">) {
  if (!shortage || shortage.missing <= 0 || shortage.missing > quantity) return null;
  const unit = byMetre ? "м" : "шт.";
  const free = quantity - shortage.missing;
  const available = free ? `У наявності ${free} ${byMetre ? "м" : "шт"}.` : "На складі зараз немає цього товару.";
  const missing = `${free ? "ще " : ""}${shortage.missing} ${unit}`;
  const note = shortage.requiresConfirmation
    ? `Можливість постачання ${missing} та терміни відправлення підтвердить менеджер.`
    : `Замовимо ${missing} у постачальника.`;
  return `${available} ${note}`;
}
