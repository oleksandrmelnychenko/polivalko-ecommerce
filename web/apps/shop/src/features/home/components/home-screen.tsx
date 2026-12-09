import { connection } from "next/server";
import { formatMoney } from "@polivalko/shared/lib/format";
import { thumb } from "@/shared/lib/images";
import { Suspense } from "react";
import { preload } from "react-dom";
import { getBestsellers, getCategoryTree, searchProducts } from "@/features/catalog/server";
import type { ProductListItem } from "@polivalko/shared/api/types";
import { getSiteHome, SiteJsonLd, type SiteHome, type Banner } from "@/features/content/server";
import { homeBlocks, type HomeBlockKey } from "../lib/home-blocks";
import {
  bannerSlides,
  bannerCategorySlugs,
  categorySubsections,
  findCategory,
  firstHeroPhoto,
  bestsellerFeature,
  heroSlides,
  saleDeals,
  type HeroData,
  type HeroDeals,
  type HeroFeatured,
  type HeroSlide,
} from "../lib/hero-slides";
import { CollectionPairs } from "./collection-pair";
import { HeroSlider } from "./hero-slider";
import { LookSkeleton } from "./look-skeleton";
import { SectionsPair } from "./sections-pair";
import { ServicesLook } from "./services-look";
import { StoreVisit } from "./store-visit";
import { HomeFaq } from "./home-faq";
import { JournalPreview } from "@/features/journal/server";

export function HomeScreen() {
  return (
    <Suspense fallback={<HomeSkeleton />}>
      <HomeContent />
    </Suspense>
  );
}

function HomeSkeleton() {
  return (
    <>
      <div className="hero" aria-hidden="true" />
      <LookSkeleton />
    </>
  );
}

const HERO_SALE_LINK = /^\/sale(?:[/?#]|$)/;
const HERO_CATALOG_LINK = /^\/catalog\/?(?:[?#]|$)/;
const HERO_BESTSELLER_LINK = /^\/bestseller\/?(?:[?#]|$)/;

async function HomeContent() {
  await connection();
  const home = await getSiteHome().catch(() => null);
  const blocks = homeBlocks(home?.blocks);
  const banners = home?.banners ?? [];
  if (blocks.includes("hero")) preloadHeroPhoto(banners);
  return (
    <>
      <SiteJsonLd />
      {!blocks.includes("hero") && <h1 className="visually-hidden">Poli Valko: товари для саду, городу й дому</h1>}
      {blocks.map((block) => (
        <HomeBlock key={block} block={block} home={home} banners={banners} />
      ))}
      <JournalPreview />
      <HomeFaq />
    </>
  );
}

async function HomeHero({ banners }: { banners: Banner[] }) {
  const hasNonBestsellerBanner = banners.some((banner) => !HERO_BESTSELLER_LINK.test(banner.link?.trim() ?? ""));
  const needDeals = !hasNonBestsellerBanner || banners.some((banner) => HERO_SALE_LINK.test(banner.link?.trim() ?? ""));
  const needFeatured = !hasNonBestsellerBanner || banners.some((banner) => HERO_BESTSELLER_LINK.test(banner.link?.trim() ?? ""));
  const needStoreFeatured = !hasNonBestsellerBanner || banners.some((banner) => HERO_CATALOG_LINK.test(banner.link?.trim() ?? ""));
  const needCategories = bannerCategorySlugs(banners).length > 0;

  const [deals, featured, storeFeatured, categoryData] = await Promise.all([
    needDeals ? heroDeals() : Promise.resolve(undefined),
    needFeatured ? heroFeatured() : Promise.resolve(undefined),
    needStoreFeatured ? heroStoreFeatured() : Promise.resolve(undefined),
    needCategories
      ? getCategoryTree()
          .catch(() => [])
          .then((tree) => heroCategories(banners, tree))
      : Promise.resolve<Pick<HeroData, "categories" | "categoryFeatured">>({}),
  ]);

  const data: HeroData = { deals, featured, storeFeatured, ...categoryData };
  const fromBanners = bannerSlides(banners, data);
  const slides: HeroSlide[] = fromBanners.length ? fromBanners : heroSlides(data);
  return <HeroSlider slides={slides} />;
}

/** Starts the LCP photo download now instead of after the hero data (see firstHeroPhoto). */
function preloadHeroPhoto(banners: Banner[]) {
  const { image, mobileImage } = firstHeroPhoto(banners);
  const hint = (photo: typeof image, media?: string) =>
    preload(photo.src, { as: "image", fetchPriority: "high", imageSrcSet: photo.srcSet, imageSizes: photo.sizes, media });
  if (mobileImage) {
    hint(mobileImage, "(max-width: 40rem)");
    hint(image, "(min-width: 40.0625rem)");
  } else {
    hint(image);
  }
}

async function heroCategories(
  banners: Banner[],
  tree: Awaited<ReturnType<typeof getCategoryTree>>,
): Promise<Pick<HeroData, "categories" | "categoryFeatured">> {
  const slugs = bannerCategorySlugs(banners);
  if (!slugs.length) return {};
  const entries = await Promise.all(slugs.map(async (slug) => {
    const children = findCategory(tree, slug)?.children.slice(0, 3) ?? [];
    const products = await Promise.all(children.map(child => searchProducts({ category: child.slug, inStock: true, pageSize: 1, includeFacets: false }).catch(() => null)));
    return { slug, subsections: categorySubsections(children, products), featured: catalogFeature(products[0]?.items[0]) };
  }));
  return {
    categories: Object.fromEntries(entries.flatMap(item => item.subsections ? [[item.slug, item.subsections]] : [])),
    categoryFeatured: Object.fromEntries(entries.flatMap(item => item.featured ? [[item.slug, item.featured]] : [])),
  };
}

async function heroStoreFeatured(): Promise<HeroFeatured | undefined> {
  const result = await searchProducts({ category: "vse-dlia-vidpochynku", q: "меблів", inStock: true, pageSize: 1, includeFacets: false }).catch(() => null);
  return catalogFeature(result?.items[0]);
}

function catalogFeature(product: ProductListItem | undefined): HeroFeatured | undefined {
  if (!product) return undefined;
  return {
    href: `/product/${product.slug}`, name: product.name, brand: product.brand ?? null,
    image: product.imageUrl ? thumb(product.imageUrl, 250) : null,
    price: formatMoney(product.price), oldPrice: null, percent: null, note: "З нашого каталогу",
  };
}

async function heroDeals(): Promise<HeroDeals | undefined> {
  try {
    return saleDeals(await searchProducts({ onSale: true, inStock: true, sort: "price_asc", pageSize: 12, includeFacets: false }));
  } catch {
    return undefined;
  }
}

async function heroFeatured(): Promise<HeroFeatured | undefined> {
  try {
    // Share the exact cache key with CollectionPairs (take=5) instead of issuing a second bestsellers API call.
    return bestsellerFeature(await getBestsellers(5));
  } catch {
    return undefined;
  }
}

function HomeBlock({ block, home, banners }: { block: HomeBlockKey; home: SiteHome | null; banners: Banner[] }) {
  switch (block) {
    case "hero":
      return (
        <Suspense fallback={<div className="hero" aria-hidden="true" />}>
          <HomeHero banners={banners} />
        </Suspense>
      );
    case "offers":
      return null;
    case "collections":
      return (
        <Suspense fallback={<LookSkeleton />}>
          <CollectionPairs />
        </Suspense>
      );
    case "categories":
      return (
        <Suspense fallback={<LookSkeleton />}>
          <SectionsPair />
        </Suspense>
      );
    case "services":
      return (
        <Suspense fallback={<LookSkeleton />}>
          <ServicesLook />
        </Suspense>
      );
    case "visit":
      return (
        <Suspense fallback={null}>
          <StoreVisit visit={home?.visit} />
        </Suspense>
      );
  }
}
