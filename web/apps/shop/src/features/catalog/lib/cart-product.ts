import type { ProductListItem } from "@polivalko/shared/api/types";

export function toCartProduct(p: ProductListItem) {
  return { productId: p.id, name: p.name, slug: p.slug, sku: p.sku, internalCode: p.internalCode, price: p.price.value, byMetre: p.byMetre, oldPrice: p.oldPrice?.value, imageUrl: p.imageUrl ?? null };
}
