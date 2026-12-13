import { cacheLife } from "next/cache";
import type { ProductDetails } from "@polivalko/shared/api/types";
import { computeOfferValidFrom, computePriceValidUntil, JsonLd } from "@/features/seo";
import { hasPrice } from "@/shared/lib/price";
import { productJsonLd, type ProductJsonLdOptions } from "../lib/json-ld";

async function cachedOfferDates(): Promise<{ validFrom: string; priceValidUntil: string }> {
  "use cache";
  cacheLife("days");
  const now = new Date();
  return {
    validFrom: computeOfferValidFrom(now),
    priceValidUntil: computePriceValidUntil(now),
  };
}

export async function ProductJsonLd({
  product,
  aggregateRating,
  reviews,
}: {
  product: ProductDetails;
  aggregateRating?: ProductJsonLdOptions["aggregateRating"];
  reviews?: ProductJsonLdOptions["reviews"];
}) {
  // Products without a price have no offer and only get breadcrumb markup.
  if (!hasPrice(product.price)) return null;
  const offerDates = await cachedOfferDates();
  return <JsonLd data={productJsonLd(product, { ...offerDates, aggregateRating, reviews })} />;
}
