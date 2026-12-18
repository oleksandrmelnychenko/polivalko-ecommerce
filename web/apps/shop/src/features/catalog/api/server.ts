import "server-only";
import { cache } from "react";
import { cacheLife, cacheTag } from "next/cache";
import { api } from "@polivalko/shared/api/server";
import type { operations } from "@polivalko/shared/api/schema";
import { loaded } from "@/shared/lib/api-result";
import type { ExtendedProductSearch } from "../lib/search-types";

async function _getCategoryTree() {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "categories");
  const { data } = await api.GET("/api/v1/categories");
  if (!data) throw new Error("API: не вдалося завантажити категорії");
  return data;
}

export const getCategoryTree = cache(_getCategoryTree);

async function _getCategory(slug: string) {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "categories", `category:${slug}`);
  const { data, response } = await api.GET("/api/v1/categories/{slug}", { params: { path: { slug } } });
  if (response.status === 404) return null;
  if (!data) throw new Error(`API: не вдалося завантажити категорію ${slug}`);
  return data;
}

export const getCategory = cache(_getCategory);

export type ProductQuery = {
  q?: string;
  category?: string;
  brand?: string | string[];
  /** Slug of a brand page: its products in any spelling of the brand. */
  brandPage?: string;
  inStock?: boolean;
  onSale?: boolean;
  priceMin?: number;
  priceMax?: number;
  f?: string[];
  sort?: string;
  page?: number;
  pageSize?: number;
  includeFacets?: boolean;
};

export const PAGE_SIZE = 24;

// The mode changes when the console saves it (invalidating the "catalog" / "storefront-mode" tags) or when a
// scheduled mode ends; revalidate after 20 seconds and expire within a minute.
async function storefrontMode() {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "storefront-mode");
  const { data } = await api.GET("/api/v1/catalog/storefront-mode");
  if (!data) throw new Error("Не вдалося завантажити режим вітрини");
  return data.mode + "/" + data.revision;
}

const currentMode = cache(() => storefrontMode());

const searchProductsByKey = cache(async (serializedQuery: string): Promise<ExtendedProductSearch | null> => {
  const query = JSON.parse(serializedQuery) as ProductQuery;
  return searchSortedProducts({ query, modeRevision: query.sort ? undefined : await currentMode() });
});

export async function searchProducts(query: ProductQuery): Promise<ExtendedProductSearch | null> {
  const sortedEntries = Object.entries(query)
    .filter(([, value]) => value !== undefined)
    .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0));
  return searchProductsByKey(JSON.stringify(Object.fromEntries(sortedEntries)));
}

/**
 * The total and the facets of a query, without its products. The order does not change either, so an explicit cheap
 * one spares the API the storefront mode and the seasonal ranking, the costliest part of a default listing.
 */
export async function summarizeProducts(query: Omit<ProductQuery, "sort" | "page" | "pageSize">) {
  return searchProducts({ ...query, sort: "price_asc", pageSize: 1 });
}

/** How many products are on sale now, by the query the menu uses to show «Акції»; null when the catalog did not answer. */
export async function countSaleProducts(): Promise<number | null> {
  return summarizeProducts({ onSale: true, includeFacets: false }).then((result) => result?.totalItems ?? null, () => null);
}

// Include the effective mode and revision in the cache key, including after a scheduled expiry.
async function searchSortedProducts({ query }: { query: ProductQuery; modeRevision?: string }): Promise<ExtendedProductSearch | null> {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "products", "stock");
  const paramsQuery = { pageSize: PAGE_SIZE, ...query } as unknown as NonNullable<
    operations["SearchProducts"]["parameters"]["query"]
  >;
  const { data, response } = await api.GET("/api/v1/products", {
    params: { query: paramsQuery },
  });
  if (response.status === 404 || response.status === 400) return null;
  if (!data) throw new Error("API: не вдалося завантажити товари");
  return data as ExtendedProductSearch;
}

export async function getBrandPages() {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "products", "brands");
  return loaded(await api.GET("/api/v1/catalog/brands"), "бренди") ?? [];
}

/** A brand with its own page; null when it has none (fewer than five products with a photo, or no such brand). */
async function _getBrandPage(slug: string) {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "products", "brands", `brand:${slug}`);
  const { data, response } = await api.GET("/api/v1/catalog/brands/{slug}", { params: { path: { slug } } });
  if (response.status === 404) return null;
  if (!data) throw new Error(`API: не вдалося завантажити бренд ${slug}`);
  return data;
}

export const getBrandPage = cache(_getBrandPage);

export async function getCollections() {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "collections", "stock");
  return loaded(await api.GET("/api/v1/collections"), "колекції") ?? [];
}

export async function getSitemap() {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "products", "categories");
  const data = loaded(await api.GET("/api/v1/catalog/sitemap"), "карту сайту");
  if (!data) throw new Error("API: не вдалося завантажити карту сайту");
  return data;
}

/** Products for the feed a shopping service fetches; it throws when the catalog does not answer. */
export async function getMerchantFeed() {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "products", "categories", "stock");
  const data = loaded(await api.GET("/api/v1/catalog/merchant-feed"), "товарний фід");
  if (!data) throw new Error("API: не вдалося завантажити товарний фід");
  return data;
}

export { resolveRedirect } from "@/features/seo/server";

export async function getBestsellers(take: number) {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "products", "bestsellers", "stock");
  return loaded(await api.GET("/api/v1/bestsellers", { params: { query: { take } } }), "хіти продажів");
}
