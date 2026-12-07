import type { ProductSearch } from "@polivalko/shared/api/types";

export type CategoryFacet = {
  slug: string;
  name: string;
  count: number;
};

export type CategorySearchHit = {
  id: string;
  slug: string;
  name: string;
  path?: string | null;
  parentName?: string | null;
  productCount?: number;
  imageUrl?: string | null;
};

export type BrandSearchHit = {
  name: string;
  slug?: string | null;
  productCount?: number;
  logoUrl?: string | null;
};

export type ExtendedProductFacets = ProductSearch["facets"] & {
  onSaleCount?: number;
  categories?: CategoryFacet[];
};

export type ExtendedProductSearch = Omit<ProductSearch, "facets"> & {
  facets: ExtendedProductFacets;
  matchedCategories?: CategorySearchHit[];
  matchedBrands?: BrandSearchHit[];
  correctedQuery?: string | null;
};
