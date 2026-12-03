import "server-only";
import { redirectMissingPath } from "@/features/seo/server";
import { getProduct } from "./server";

/**
 * Resolves the product or ends the request with a real 308 or 404.
 * Call it before any Suspense boundary: once streaming starts the status is already 200.
 */
export async function requireProduct(slug: string) {
  const product = await getProduct(slug);
  if (product) return product;
  return redirectMissingPath(`/product/${slug}`);
}
