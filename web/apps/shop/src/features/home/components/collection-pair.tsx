import { connection } from "next/server";
import Link from "@/shared/ui/idle-link";
import { formatMoney } from "@polivalko/shared/lib/format";
import { thumb } from "@/shared/lib/images";
import { hasPrice, PRICE_ON_REQUEST } from "@/shared/lib/price";
import type { CategoryNode } from "@polivalko/shared/api/types";
import { ProductTiles } from "@/features/catalog";
import { getBestsellers, getCategoryTree, getCollections, searchProducts } from "@/features/catalog/server";
import { CategoryFeature } from "./category-feature";
import { HomeSection } from "./home-section";

function flattenCategories(categories: CategoryNode[]): CategoryNode[] {
  return categories.flatMap(category => [category, ...flattenCategories(category.children)]);
}

export async function CollectionPairs() {
  await connection();
  const [bestsellers, categories, result, collections] = await Promise.all([
    getBestsellers(5).catch(() => null),
    getCategoryTree().catch(() => []),
    searchProducts({ inStock: true, pageSize: 48, includeFacets: false }).catch(() => null),
    getCollections().catch(() => []),
  ]);
  const popular = bestsellers?.items.map(item => item.product) ?? [];
  const ranked = result?.items ?? [];
  const recommended = ranked.filter(product => product.inStock).slice(0, 5);
  const curated = collections.filter(collection => collection.items.length > 0);
  if (!curated.length && recommended.length < 5) {
    for (const product of popular) {
      if (product.inStock && !recommended.some(item => item.id === product.id)) recommended.push(product);
      if (recommended.length === 5) break;
    }
  }
  const byId = new Map(flattenCategories(categories).map(category => [category.id, category]));
  const shown = new Set((curated.length ? curated.flatMap(collection => collection.items) : recommended).map(product => product.id));
  const remaining = ranked.filter(product => !shown.has(product.id));
  const sections = [...new Set(remaining.map(product => product.categoryId))].flatMap(id => {
    const category = byId.get(id);
    const items = remaining.filter(product => product.categoryId === id).slice(0, 3);
    return category && items.length ? [{ category, items }] : [];
  }).slice(0, 2);

  return <>
    {popular.length > 0 && <section className="mobile-bestsellers container" aria-labelledby="mobile-bestsellers-title"><header><h2 id="mobile-bestsellers-title">Популярні товари</h2><Link href="/catalog">Усі ›</Link></header><ul>{popular.slice(0, 5).map((product) => <li key={product.id}><Link href={`/product/${product.slug}`}>{product.imageUrl ? <img src={thumb(product.imageUrl, 250)} alt={product.name} width={150} height={150} loading="lazy" decoding="async" /> : <small className="mobile-bestsellers__no-photo">Фото відсутнє</small>}<span>{product.name}</span><strong>{hasPrice(product.price) ? formatMoney(product.price) : PRICE_ON_REQUEST}</strong></Link></li>)}</ul></section>}
    {curated.map(collection => (
      <HomeSection key={collection.code} id={`collection-${collection.code}`} title={collection.title} className="home-recommendations home-curated" more={{ href: "/catalog", label: "Увесь каталог" }}>
        <ProductTiles products={collection.items} />
      </HomeSection>
    ))}
    {!curated.length && recommended.length > 0 && <HomeSection id="collection-title" title="Рекомендуємо зараз" className="home-recommendations" more={{ href: "/catalog", label: "Увесь каталог" }}>
      <ProductTiles products={recommended} />
    </HomeSection>}
    {sections.map(({ category, items }, i) => <CategoryFeature key={category.id} category={category} products={items} reverse={i % 2 === 1} />)}
  </>;
}
