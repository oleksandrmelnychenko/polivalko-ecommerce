import { MAX_CART_LINES, MAX_QUANTITY } from "@/shared/lib/quantity";
import type { Quote, Order } from "@polivalko/shared/api/types";
import type { Status } from "./form-status";

export function repeatQuantity(requested: number, available: number, inCart: number): number {
  return Math.max(0, Math.min(requested, available - inCart));
}

export function planRepeat(items: Quote["items"], original: Order["items"], quantities: ReadonlyMap<string, number>) {
  const names = new Map(original.map(line => [line.productId, line.name]));
  const additions = [];
  const missing: string[] = [];
  const reduced: string[] = [];
  const inCart: string[] = [];
  const noRoom: string[] = [];
  let slots = MAX_CART_LINES - quantities.size;
  for (const line of items) {
    const name = names.get(line.productId) ?? line.name;
    if (line.issue === "unavailable" || !line.inStock) {
      missing.push(name);
      continue;
    }
    const quantity = repeatQuantity(line.quantity, MAX_QUANTITY, quantities.get(line.productId) ?? 0);
    if (!quantity) {
      inCart.push(name);
      continue;
    }
    if (!quantities.has(line.productId)) {
      if (slots <= 0) {
        noRoom.push(name);
        continue;
      }
      slots--;
    }
    if (quantity < line.quantity) reduced.push(name);
    additions.push({
      productId: line.productId, name: line.name, slug: line.slug, sku: line.sku, internalCode: line.internalCode,
      price: line.unitPrice.value, imageUrl: line.imageUrl ?? null, quantity,
    });
  }
  return { additions, status: repeatStatus(additions.length, items.length, missing, reduced, inCart, noRoom) };
}

export function repeatStatus(added: number, total: number, missing: string[], reduced: string[], inCart: string[], noRoom: string[] = []): Status {
  if (added === 0 && inCart.length === 0 && noRoom.length === 0) return { kind: "error", title: "Цих товарів зараз немає в наявності", text: "Подивіться схожі товари в каталозі." };
  const parts = [
    noRoom.length > 0 && `У кошику максимум ${MAX_CART_LINES} різних товарів. Не додано: ${noRoom.join(", ")}.`,
    missing.length > 0 && `Немає в наявності: ${missing.join(", ")}.`,
    reduced.length > 0 && `Додано частково через ліміт кількості в кошику: ${reduced.join(", ")}.`,
    inCart.length > 0 && `Уся доступна кількість уже в кошику: ${inCart.join(", ")}.`,
  ].filter(Boolean);
  if (parts.length === 0) return { kind: "ok", title: "Товари в кошику", text: "Перевірте кількість та оформлюйте замовлення." };
  return { kind: "info", title: added ? `Додали до кошика ${added} з ${total}` : "Кількість у кошику збережено", text: parts.join(" ") };
}
