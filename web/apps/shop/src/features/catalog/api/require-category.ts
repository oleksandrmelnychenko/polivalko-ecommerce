import "server-only";
import { getCategory } from "./server";
import { redirectMissingPath } from "@/features/seo/server";

/**
 * Resolves the category or ends the request with a real 308 or 404.
 * Call it before any Suspense boundary: once streaming starts the status is already 200.
 */
export async function requireCategory(slug: string) {
  const category = await getCategory(slug);
  if (category) return category;
  return redirectMissingPath(`/catalog/${slug}`);
}
