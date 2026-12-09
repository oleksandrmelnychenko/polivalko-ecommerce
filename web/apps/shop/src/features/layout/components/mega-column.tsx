import { GridIcon } from "@polivalko/shared/ui/icons";
import { thumb } from "@/shared/lib/images";
import type { MenuCategory } from "../lib/menu-category";

export function containsCategory(category: MenuCategory, pathname: string): boolean {
  const prefix = `/catalog/${category.slug}`;
  return pathname === prefix || pathname.startsWith(`${prefix}/`) || category.children.some((child) => containsCategory(child, pathname));
}

export function CategoryPicture({ category }: { category: MenuCategory }) {
  return <span className="menu-category-picture" aria-hidden="true">
    {category.photo ? <img src={thumb(category.photo, 120)} alt="" width={38} height={38} loading="lazy" /> : <GridIcon />}
  </span>;
}
