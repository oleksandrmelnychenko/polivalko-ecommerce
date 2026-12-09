"use client";

import Link from "@/shared/ui/idle-link";
import { categoryIcon } from "@polivalko/shared/ui/category-icon";
import type { MenuCategory } from "../lib/menu-category";

function CategorySymbol({ glyph: Glyph }: { glyph: ReturnType<typeof categoryIcon> }) {
  return <span className="menu-category-symbol" aria-hidden="true"><Glyph size={17} stroke={1.7} /></span>;
}

export function CategoryLinks({ categories, pathname }: { categories: MenuCategory[]; pathname: string }) {
  if (!categories.length) return null;
  return <ul className="menu-category-links">
    {categories.map(category => {
      const href = `/catalog/${category.slug}`;
      return <li key={category.id}>
        <Link href={href} aria-current={href === pathname ? "page" : undefined}>
          <CategorySymbol glyph={categoryIcon(category.name, true)} />
          {category.name}
        </Link>
        <CategoryLinks categories={category.children} pathname={pathname} />
      </li>;
    })}
  </ul>;
}
