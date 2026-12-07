import type { Metadata } from "next";
import { categoryPhotoUrl, listingIndexState } from "@/features/catalog";
import { CategoryScreen, getCategory, requireCategory } from "@/features/catalog/server";
import { seoMetadata } from "@/features/seo";
import { CategoryServiceLink } from "@/features/services/server";

function listingState(sp: Record<string, string | string[] | undefined>, slug: string) {
  const { page, filtered } = listingIndexState(sp, `/catalog/${slug}`);
  return { page: filtered ? 1 : page, filtered };
}

export async function generateMetadata({ params, searchParams }: PageProps<"/catalog/[slug]">): Promise<Metadata> {
  const [{ slug }, sp] = await Promise.all([params, searchParams]);
  const category = await getCategory(slug);
  if (!category) return { title: "Сторінку не знайдено", robots: null }; // Next.js adds noindex to the 404 itself
  const { page, filtered } = listingState(sp, slug);
  return seoMetadata({
    title: page > 1 ? `${category.name}, сторінка ${page}` : category.seoTitle || category.name,
    description: category.seoDescription,
    path: page > 1 ? `/catalog/${slug}?page=${page}` : `/catalog/${slug}`,
    images: [categoryPhotoUrl(category)],
    noIndex: filtered,
  });
}

// The category is looked up before anything streams, so a missing one answers a real 404 and an old address 308.
// "blocking": an unknown slug waits for this render instead of getting the prebuilt shell with status 200.
// The lookup is cached ("use cache"), so the wait is short; the product listing still streams behind Suspense.
export const unstable_paramMatching = { slug: "blocking" };
export const instant = false;

export default async function CategoryPage({ params, searchParams }: PageProps<"/catalog/[slug]">) {
  const { slug } = await params;
  const category = await requireCategory(slug);
  return (
    <CategoryScreen
      category={category}
      searchParams={searchParams}
      after={<CategoryServiceLink slug={category.slug} ancestors={category.breadcrumbs} />}
    />
  );
}
