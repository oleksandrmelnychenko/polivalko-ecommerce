import "server-only";
import { cache } from "react";
import { cacheLife, cacheTag } from "next/cache";
import { api } from "@polivalko/shared/api/server";

async function _getProduct(slug: string) {
  "use cache";
  cacheLife({ stale: 0, revalidate: 20, expire: 50 });
  cacheTag("catalog", "products", "stock", `product:${slug}`);
  const { data, response } = await api.GET("/api/v1/products/{slug}", { params: { path: { slug } } });
  if (response.status === 404) return null;
  if (!data) throw new Error(`API: не вдалося завантажити товар ${slug}`);
  return data;
}

export const getProduct = cache(_getProduct);
