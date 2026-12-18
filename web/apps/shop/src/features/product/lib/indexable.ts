import type { ProductDetails } from "@polivalko/shared/api/types";

// The API measures the visible description with the same rule used for the sitemap.
export function isIndexableProduct(product: Pick<ProductDetails, "images" | "inStock" | "hasLongDescription">): boolean {
  return product.images.length > 0 || (product.inStock && product.hasLongDescription === true);
}
