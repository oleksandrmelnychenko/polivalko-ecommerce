import { first } from "@polivalko/shared/lib/format";
import type { ProductQuery } from "../api/server";

export type SearchParams = Record<string, string | string[] | undefined>;

export const SORTS = [
  { value: "recommended", label: "Рекомендовані" },
  { value: "seasonal", label: "Спочатку сезонні" },
  { value: "name_asc", label: "За назвою, від А до Я" },
  { value: "name_desc", label: "За назвою, від Я до А" },
  { value: "price_asc", label: "Спочатку дешевші" },
  { value: "price_desc", label: "Спочатку дорожчі" },
];

export const SEARCH_SORTS = [
  { value: "recommended", label: "За відповідністю" },
  { value: "seasonal", label: "Спочатку сезонні" },
  { value: "name_asc", label: "За назвою, від А до Я" },
  { value: "name_desc", label: "За назвою, від Я до А" },
  { value: "price_asc", label: "Спочатку дешевші" },
  { value: "price_desc", label: "Спочатку дорожчі" },
];

export function listingSorts(path: string) {
  return path === "/search" ? SEARCH_SORTS : SORTS;
}

export const PAGE_SIZES = [24, 48, 96];
export function listingPageSizes(path: string) {
  return path === "/sale" ? [20, ...PAGE_SIZES] : PAGE_SIZES;
}

const MAX_PAGE = 100_000;
export const MAX_PRICE = 1_000_000_000;
const MAX_BRANDS = 50;
const MAX_ATTR_NAMES = 20;
const MAX_ATTR_VALUES_PER_NAME = 50;

const TRACKING_PARAM_PREFIXES = ["utm_", "mtm_", "pk_"];
const TRACKING_PARAM_EXACT = new Set([
  "fbclid",
  "gclid",
  "gbraid",
  "wbraid",
  "dclid",
  "yclid",
  "msclkid",
  "ttclid",
  "srsltid",
  "_gl",
  "_ga",
  "ref",
]);

function isTrackingParam(key: string): boolean {
  const lower = key.toLowerCase();
  return TRACKING_PARAM_EXACT.has(lower) || TRACKING_PARAM_PREFIXES.some((prefix) => lower.startsWith(prefix));
}

export function parsePage(value: string | string[] | undefined): number {
  const raw = first(value)?.trim();
  if (!raw) return 1;
  const page = Number(raw);
  return Number.isInteger(page) && page >= 1 && page <= MAX_PAGE ? page : 1;
}

export function parsePriceValue(raw: string | undefined): number | undefined {
  if (!raw) return undefined;
  const cleaned = raw.trim().replace(/\s+/g, "").replace(",", ".");
  if (!cleaned) return undefined;
  const n = Number(cleaned);
  if (!Number.isFinite(n) || n <= 0 || n > MAX_PRICE) return undefined;
  const rounded = Math.round(n * 100) / 100;
  return rounded > 0 ? rounded : undefined;
}

export function priceOrder(min: number | undefined, max: number | undefined): [number | undefined, number | undefined] {
  return min !== undefined && max !== undefined && min > max ? [max, min] : [min, max];
}

export type ParseListingOptions = {
  saleOnly?: boolean;
  lockBrand?: boolean;
  allowCategory?: boolean;
};

function sanitizeBrands(raw: string | string[] | undefined): string[] {
  const parts = (Array.isArray(raw) ? raw : raw ? [raw] : [])
    .flatMap((x) => x.split(","))
    .map((x) => x.trim())
    .filter(Boolean);
  const seen = new Set<string>();
  const brands: string[] = [];
  for (const part of parts) {
    const key = part.toLocaleLowerCase("uk");
    if (seen.has(key)) continue;
    seen.add(key);
    brands.push(part);
    if (brands.length >= MAX_BRANDS) break;
  }
  return brands;
}

function sanitizeAttrs(raw: string | string[] | undefined): string[] {
  const entries = Array.isArray(raw) ? raw : raw ? [raw] : [];
  const byName = new Map<string, Set<string>>();
  const attrs: string[] = [];

  for (const entry of entries) {
    const sep = entry.indexOf(":");
    if (sep <= 0 || sep >= entry.length - 1) continue;
    const name = entry.slice(0, sep).trim();
    const val = entry.slice(sep + 1).trim();
    if (!name || !val) continue;

    const nameKey = name.toLocaleLowerCase("uk");
    let vals = byName.get(nameKey);
    if (!vals) {
      if (byName.size >= MAX_ATTR_NAMES) continue;
      vals = new Set<string>();
      byName.set(nameKey, vals);
    }
    const valKey = val.toLocaleLowerCase("uk");
    if (vals.has(valKey) || vals.size >= MAX_ATTR_VALUES_PER_NAME) continue;
    vals.add(valKey);
    attrs.push(`${name}:${val}`);
  }

  return attrs;
}

export function parseListingParams(sp: SearchParams, path = "", options: ParseListingOptions = {}) {
  const sizes = listingPageSizes(path);
  const saleOnly = options.saleOnly ?? path === "/sale";
  const lockBrand = options.lockBrand ?? (path.startsWith("/brands/") || /^\/catalog\/[^/]+\/[^/]+$/.test(path));
  const allowCategory = options.allowCategory ?? path === "/search";

  const [priceMin, priceMax] = priceOrder(parsePriceValue(first(sp.priceMin)), parsePriceValue(first(sp.priceMax)));
  const rawSort = first(sp.sort)?.trim();
  const sort =
    rawSort === "relevance"
      ? "recommended"
      : SORTS.some((s) => s.value === rawSort)
        ? rawSort!
        : "recommended";
  const category = allowCategory ? first(sp.category)?.trim().toLowerCase() || undefined : undefined;

  return {
    category,
    brands: lockBrand ? [] : sanitizeBrands(sp.brand),
    attrs: sanitizeAttrs(sp.f),
    inStock: first(sp.inStock) === "true",
    onSale: saleOnly ? false : first(sp.onSale) === "true",
    priceMin,
    priceMax,
    sort,
    page: parsePage(sp.page),
    pageSize: sizes.includes(Number(first(sp.pageSize))) ? Number(first(sp.pageSize)) : sizes[0],
  };
}

export type Parsed = ReturnType<typeof parseListingParams>;

export function countActiveFilters(p: Parsed, options: { saleOnly?: boolean; lockBrand?: boolean } = {}): number {
  let count = 0;
  if (p.category) count += 1;
  if (p.inStock) count += 1;
  if (p.onSale && !options.saleOnly) count += 1;
  if (p.priceMin || p.priceMax) count += 1;
  if (!options.lockBrand) count += p.brands.length;
  count += p.attrs.length;
  return count;
}

export function toQuery(base: ProductQuery, p: Parsed): ProductQuery {
  const [priceMin, priceMax] = priceOrder(p.priceMin, p.priceMax);
  return {
    ...base,
    category: base.category ?? p.category ?? undefined,
    brand: base.brandPage ? undefined : p.brands.length ? p.brands : undefined,
    f: p.attrs.length ? p.attrs : undefined,
    inStock: p.inStock || undefined,
    onSale: p.onSale || base.onSale || undefined,
    priceMin,
    priceMax,
    sort: p.sort === "recommended" ? (base.q?.trim() ? "relevance" : undefined) : p.sort,
    page: p.page,
    pageSize: p.pageSize,
  };
}

export function hrefFor(basePath: string, fixed: Record<string, string>, p: Parsed, patch: Partial<Parsed>) {
  const next = { ...p, ...patch };
  const [priceMin, priceMax] = priceOrder(next.priceMin, next.priceMax);
  const qs = new URLSearchParams(fixed);
  if (next.category && basePath === "/search") qs.set("category", next.category);
  if (!basePath.startsWith("/brands/") && !/^\/catalog\/[^/]+\/[^/]+$/.test(basePath)) {
    next.brands.forEach((b) => qs.append("brand", b));
  }
  next.attrs.forEach((a) => qs.append("f", a));
  if (next.inStock) qs.set("inStock", "true");
  if (next.onSale && basePath !== "/sale") qs.set("onSale", "true");
  if (priceMin) qs.set("priceMin", String(priceMin));
  if (priceMax) qs.set("priceMax", String(priceMax));
  if (next.sort !== "recommended") qs.set("sort", next.sort);
  if (next.pageSize !== listingPageSizes(basePath)[0]) qs.set("pageSize", String(next.pageSize));
  if (next.page > 1) qs.set("page", String(next.page));
  const s = qs.toString();
  return s ? `${basePath}?${s}` : basePath;
}

export function listingIndexState(sp: SearchParams, path = "") {
  const parsed = parseListingParams(sp, path);
  const hasNormalizedFilters = hrefFor(path, {}, parsed, { page: 1 }) !== path;
  let hasNonPageQueryParam = false;
  for (const [key, raw] of Object.entries(sp)) {
    if (key === "page" || isTrackingParam(key)) continue;
    const values = (Array.isArray(raw) ? raw : raw !== undefined ? [raw] : []).map((v) => v.trim()).filter(Boolean);
    if (values.length > 0) {
      hasNonPageQueryParam = true;
      break;
    }
  }
  return { page: parsed.page, filtered: hasNormalizedFilters || hasNonPageQueryParam };
}
