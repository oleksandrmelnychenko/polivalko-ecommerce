import Link from "next/link";
import { redirect } from "next/navigation";
import { itemListJsonLd, JsonLd } from "@/features/seo";
import { searchProducts, type ProductQuery } from "../api/server";
import { countActiveFilters, hrefFor, parseListingParams, toQuery, type Parsed, type SearchParams } from "../lib/listing-params";
import { FiltersPanel } from "./filters-panel";
import { ListingActiveFilters, ListingResetButton } from "./listing-active-filters";
import { ListingFilters } from "./listing-filters";
import { ListingNavigation } from "./listing-navigation";
import { ListingResults } from "./listing-results";

export async function CatalogListing({
  basePath,
  base,
  fixed = {},
  searchParams,
  emptyHint,
  listName,
  saleOnly = false,
  compact = saleOnly,
}: {
  basePath: string;
  base: ProductQuery;
  fixed?: Record<string, string>;
  searchParams: SearchParams | Promise<SearchParams>;
  emptyHint: string;
  compact?: boolean;
  listName?: string;
  saleOnly?: boolean;
}) {
  const lockBrand = Boolean(base.brandPage);
  const allowCategory = basePath === "/search";
  const p = parseListingParams(await searchParams, basePath, { saleOnly, lockBrand, allowCategory });
  const query = toQuery(base, p);
  const result = await searchProducts(query);
  const href = (patch: Partial<Parsed>) => hrefFor(basePath, fixed, p, patch);
  const resetHref = hrefFor(basePath, fixed, p, {
    category: undefined,
    brands: [],
    attrs: [],
    inStock: false,
    onSale: false,
    priceMin: undefined,
    priceMax: undefined,
    page: 1,
  });

  if (!result) {
    return (
      <div className="empty">
        <h2>Не вдалося завантажити товари за цими фільтрами</h2>
        <p>Перевірте параметри фільтрації або скиньте фільтри, щоб переглянути каталог.</p>
        <Link className="btn btn--quiet" href={resetHref}>
          Скинути фільтри
        </Link>
      </div>
    );
  }

  // A page past the end (an old link, fewer products now) opens the last page instead of an empty list
  // with a counter like «2353–10 з 10». A document request already got a real 307 from src/proxy.ts;
  // this covers client navigations, where inside Suspense the redirect happens in the browser.
  if (result.page > Math.max(result.totalPages, 1)) redirect(href({ page: Math.max(result.totalPages, 1) }));

  const activeCount = countActiveFilters(p, { saleOnly, lockBrand });
  const itemList =
    listName && result.items.length > 0
      ? itemListJsonLd(
          listName,
          result.items.map((item) => ({ name: item.name, path: `/product/${item.slug}`, image: item.imageUrl })),
          (result.page - 1) * result.pageSize,
        )
      : null;

  const matchedCategories = allowCategory && p.page === 1 ? (result.matchedCategories ?? []) : [];
  const matchedBrands = allowCategory && p.page === 1 ? (result.matchedBrands ?? []) : [];
  const initialBatch = {
    items: result.items,
    page: result.page,
    pageSize: result.pageSize,
    totalItems: result.totalItems,
    totalPages: result.totalPages,
    approximate: result.approximate,
    correctedQuery: result.correctedQuery,
  };

  return (
    <ListingNavigation basePath={basePath} fixed={fixed} parsed={p}>
      <div className="catalog">
        {itemList && <JsonLd data={itemList} />}
        <FiltersPanel compact={compact} saleOnly={saleOnly} lockBrand={lockBrand}>
          <ListingFilters
            facets={result.facets}
            basePath={basePath}
            fixed={fixed}
            saleOnly={saleOnly}
            lockBrand={lockBrand}
            allowCategory={allowCategory}
            compact={compact}
          />
        </FiltersPanel>
        <div className="catalog__main">
          {matchedCategories.length > 0 && (
            <nav aria-label="Знайдені категорії" className="search-matches">
              <span className="search-matches__label">Категорії</span>
              <ul className="chips chips--grey">
                {matchedCategories.slice(0, 6).map((cat) => (
                  <li key={cat.slug}>
                    <Link href={`/catalog/${cat.slug}`} prefetch={false}>
                      {cat.name}
                    </Link>
                  </li>
                ))}
              </ul>
            </nav>
          )}
          {matchedBrands.length > 0 && (
            <nav aria-label="Знайдені бренди" className="search-matches">
              <span className="search-matches__label">Бренди</span>
              <ul className="chips chips--grey">
                {matchedBrands.slice(0, 6).map((brand) => (
                  <li key={brand.slug ?? brand.name}>
                    <Link
                      href={brand.slug ? `/brands/${brand.slug}` : `/catalog?brand=${encodeURIComponent(brand.name)}`}
                      prefetch={false}
                    >
                      {brand.name}
                    </Link>
                  </li>
                ))}
              </ul>
            </nav>
          )}
          <ListingResults
            queryKey={href({})}
            initial={initialBatch}
            query={query}
            path={basePath}
            compact={compact}
          >
            <ListingActiveFilters
              saleOnly={saleOnly}
              lockBrand={lockBrand}
              categoryFacets={result.facets.categories}
            />

            {result.items.length === 0 && (
              <div className="empty">
                <h2>Товарів не знайдено</h2>
                <p>{activeCount > 0 ? "Спробуйте прибрати частину фільтрів." : emptyHint}</p>
                {activeCount > 0 && <ListingResetButton />}
              </div>
            )}
          </ListingResults>
        </div>
      </div>
    </ListingNavigation>
  );
}
