import type { Money } from "../api/types";

const wholePrice = new Intl.NumberFormat("uk-UA", { maximumFractionDigits: 2 });
const fractionalPrice = new Intl.NumberFormat("uk-UA", { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export function formatPrice(value: string | number): string {
  const n = Number(value);
  return `${(Number.isInteger(n) ? wholePrice : fractionalPrice).format(n)} ₴`;
}

export function formatMoney(money: Money): string {
  return formatPrice(money.value);
}

export function plural(n: number, one: string, few: string, many: string): string {
  const mod10 = n % 10;
  const mod100 = n % 100;
  if (mod10 === 1 && mod100 !== 11) return one;
  if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) return few;
  return many;
}

export function countProducts(n: number): string {
  return `${n.toLocaleString("uk-UA")} ${plural(n, "товар", "товари", "товарів")}`;
}

export function first(value: string | string[] | undefined): string | undefined {
  return Array.isArray(value) ? value[0] : value;
}

export function plainText(html: string | null | undefined): string[] {
  if (!html) return [];
  return html
    .replace(/<\/(p|div|li|h\d)>/gi, "\n")
    .replace(/<br\s*\/?>/gi, "\n")
    .replace(/<[^>]+>/g, "")
    .replace(/&nbsp;/g, " ")
    .replace(/&quot;/g, '"')
    .replace(/&#39;/g, "'")
    .replace(/&lt;/g, "<")
    .replace(/&gt;/g, ">")
    .replace(/&amp;/g, "&")
    .split("\n")
    .map((line) => line.trim())
    .filter(Boolean);
}

const kyivYear = new Intl.DateTimeFormat("en-CA", { year: "numeric", timeZone: "Europe/Kyiv" });
const dateOptions = {
  day: "numeric",
  month: "long",
  hour: "2-digit",
  minute: "2-digit",
  timeZone: "Europe/Kyiv",
} as const;
const shortDate = new Intl.DateTimeFormat("uk-UA", dateOptions);
const fullDate = new Intl.DateTimeFormat("uk-UA", { ...dateOptions, year: "numeric" });

export function formatDateTime(iso: string): string {
  const date = new Date(iso);
  const sameYear = kyivYear.format(date) === kyivYear.format(new Date());
  return (sameYear ? shortDate : fullDate).format(date);
}
