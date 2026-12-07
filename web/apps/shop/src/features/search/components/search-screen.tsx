import Form from "next/form";
import { Suspense } from "react";
import { Breadcrumbs } from "@/shared/ui/breadcrumbs";
import { SearchIcon } from "@polivalko/shared/ui/icons";
import { CategoryCards, ListingSkeleton, type SearchParams } from "@/features/catalog";
import { CatalogListing, getCategoryTree } from "@/features/catalog/server";
import { first } from "@polivalko/shared/lib/format";

type SearchScreenProps = { searchParams: Promise<SearchParams> };

export function SearchScreen(props: SearchScreenProps) {
  return (
    <div className="container listing-page">
      <Breadcrumbs current="Пошук" />
      <Suspense fallback={<ListingSkeleton />}>
        <SearchResults {...props} />
      </Suspense>
    </div>
  );
}

async function SearchResults({ searchParams }: SearchScreenProps) {
  const sp = await searchParams;
  const q = first(sp.q)?.trim() ?? "";

  if (!q) {
    const categories = await getCategoryTree().catch(() => []);
    return (
      <>
        <header className="page-head">
          <h1>Пошук товарів</h1>
          <p>Введіть назву товару, категорію, бренд або артикул.</p>
        </header>
        <Form action="/search" role="search" className="search search-page__form">
          <SearchIcon />
          <input
            name="q"
            type="search"
            placeholder="Наприклад: шланг, секатор Fiskars, крапельна стрічка…"
            aria-label="Пошук у каталозі"
            autoComplete="off"
            enterKeyHint="search"
            required
          />
          <button type="submit" className="btn btn--graphite">
            Знайти
          </button>
        </Form>
        {categories.length > 0 && (
          <section aria-label="Розділи каталогу" className="search-page__categories">
            <CategoryCards categories={categories} />
          </section>
        )}
      </>
    );
  }

  return (
    <>
      <header className="page-head">
        <h1>Пошук: «{q}»</h1>
      </header>
      <CatalogListing
        compact
        basePath="/search"
        base={{ q }}
        fixed={{ q }}
        searchParams={sp}
        emptyHint="Перевірте написання, скоротіть запит або введіть артикул товару."
      />
    </>
  );
}
