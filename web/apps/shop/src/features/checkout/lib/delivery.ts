import type { Warehouse } from "@polivalko/shared/api/types";

export const deliveryTitle: Record<string, string> = {
  nova_poshta: "Нова пошта",
  nova_poshta_courier: "Кур’єр Нової пошти",
  pickup: "Самовивіз",
};

export const deliveryHint: Record<string, string> = {
  nova_poshta: "Відділення або поштомат",
  nova_poshta_courier: "Доставка на адресу",
  pickup: "Безкоштовно",
};

export function deliveryPoint(warehouses: Warehouse[], ref: string, restriction?: string) {
  const options = restriction === "pickup_only" ? [] : restriction === "no_postomat"
    ? warehouses.filter((w) => w.type?.toLowerCase() === "branch")
    : warehouses;
  const selected = options.find((w) => w.ref === ref);
  return { options, ref: selected?.ref ?? "", postomat: selected?.type?.toLowerCase() === "postomat" };
}

export function codBalance(amount: string, postomat: boolean) {
  return postomat ? "Решту " + amount + " сплатіть до отримання посилки в поштоматі" : amount + " при отриманні";
}
