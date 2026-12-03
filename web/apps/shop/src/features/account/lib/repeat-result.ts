import type { Status } from "./form-status";

export function repeatQuantity(requested: number, available: number, inCart: number): number {
  return Math.max(0, Math.min(requested, available - inCart));
}

export function repeatStatus(added: number, total: number, missing: string[], reduced: string[], inCart: string[]): Status {
  if (added === 0 && inCart.length === 0) return { kind: "error", title: "Цих товарів зараз немає в наявності", text: "Подивіться схожі товари в каталозі." };
  const parts = [
    missing.length > 0 && `Немає в наявності: ${missing.join(", ")}.`,
    reduced.length > 0 && `Менше, ніж у замовленні, бо більше немає на складі: ${reduced.join(", ")}.`,
    inCart.length > 0 && `Уся доступна кількість уже в кошику: ${inCart.join(", ")}.`,
  ].filter(Boolean);
  if (parts.length === 0) return { kind: "ok", title: "Товари в кошику", text: "Перевірте кількість і оформлюйте замовлення." };
  return { kind: "info", title: added ? `Додали в кошик ${added} з ${total}` : "Кількість у кошику збережено", text: parts.join(" ") };
}
