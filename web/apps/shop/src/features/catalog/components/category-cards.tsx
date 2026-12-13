import Link from "@/shared/ui/idle-link";
import { thumb } from "@/shared/lib/images";
import { ArrowRightIcon, ChevronDownIcon, GridIcon } from "@polivalko/shared/ui/icons";
import { categoryPhotoUrl } from "../lib/category-photo";

type CategoryCardItem = { id: string; slug: string; name: string; imageUrl?: string | null; children?: { id: string; slug: string; name: string }[] };

export function CategoryCards({ categories, nested = false }: { categories: CategoryCardItem[]; nested?: boolean }) {
  return (
    <ul className="ctiles">
      {categories.map((category, index) => (
        <CategoryCard key={category.id} category={category} priority={!nested && index < 4} heading={nested ? "h3" : "h2"} />
      ))}
    </ul>
  );
}

function CategoryCard({ category, priority, heading: Heading }: { category: CategoryCardItem; priority: boolean; heading: "h2" | "h3" }) {
  const photo = categoryPhotoUrl(category);
  // Drawn 36–52 px: a 120 px crop (~5 KB) instead of the 360 px and wider srcset of a full photo (40–56 KB each).
  const image = photo ? { src: thumb(photo, 120) } : null;
  const children = category.children ?? [];
  const href = `/catalog/${category.slug}`;

  return (
    <li className="ctile">
      <Heading className="ctile__name">
        <Link href={href} className="ctile__link">
          <span className="ctile__photo" aria-hidden={!image || undefined}>
            {image ? <img {...image} alt={category.name} width={96} height={96} loading={priority ? "eager" : "lazy"} decoding="async" /> : <GridIcon />}
          </span>
          <span>{category.name}</span>
          {children.length === 0 && <ArrowRightIcon className="ctile__go" />}
        </Link>
      </Heading>
      {children.length > 0 && (
        <details className="ctile__children">
          <summary aria-label={"Підрозділи категорії «" + category.name + "»"}><ChevronDownIcon /></summary>
          <ul className="ctile__subs">
            {children.map((child) => (
              <li key={child.id}><Link href={`/catalog/${child.slug}`}>{child.name}</Link></li>
            ))}
          </ul>
        </details>
      )}
    </li>
  );
}
