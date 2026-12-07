"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { useCallback, useEffect, useMemo, useState } from "react";
import { ArrowRightIcon, ChevronDownIcon, SearchIcon } from "@polivalko/shared/ui/icons";
import { createSearchIndex } from "@polivalko/shared/lib/searchEngine";
import { HighlightText } from "@/shared/ui/highlight-text";
import { GuideCover } from "./guide-cover";
import type { Article } from "./articles";

type Story = Pick<Article, "slug" | "title" | "category" | "intro" | "readingMinutes" | "image">;

export function BlogIndex({ items }: { items: Story[] }) {
  const router = useRouter();
  const searchParams = useSearchParams();
  const topics = useMemo(() => Array.from(new Set(items.map((story) => story.category))), [items]);

  const rawTopic = searchParams.get("topic") ?? "";
  const urlTopic = topics.includes(rawTopic) ? rawTopic : "";
  const urlQuery = (searchParams.get("q") ?? "").trim();

  const [query, setQuery] = useState(urlQuery);
  const [trackedUrlQuery, setTrackedUrlQuery] = useState(urlQuery);
  if (urlQuery !== trackedUrlQuery) {
    setTrackedUrlQuery(urlQuery);
    if (urlQuery !== query.trim()) setQuery(urlQuery);
  }

  const searchIndex = useMemo(
    () =>
      createSearchIndex(items, [
        { name: "title", weight: 9, value: (story) => story.title },
        { name: "category", weight: 5, value: (story) => story.category },
        { name: "intro", weight: 4, value: (story) => story.intro },
        { name: "slug", weight: 2, value: (story) => story.slug },
      ]),
    [items],
  );

  const syncUrl = useCallback(
    (nextQuery: string, nextTopic: string) => {
      const qs = new URLSearchParams();
      const normalized = nextQuery.trim();
      if (normalized) qs.set("q", normalized);
      if (nextTopic) qs.set("topic", nextTopic);
      const s = qs.toString();
      router.replace(s ? `/blog?${s}` : "/blog", { scroll: false });
    },
    [router],
  );

  const trimmed = query.trim();
  useEffect(() => {
    if (trimmed === urlQuery) return;
    const timer = setTimeout(() => syncUrl(trimmed, urlTopic), 250);
    return () => clearTimeout(timer);
  }, [trimmed, urlQuery, urlTopic, syncUrl]);
  const visible = useMemo(() => {
    const matched = trimmed ? searchIndex.search(trimmed).map((hit) => hit.item) : items;
    return urlTopic ? matched.filter((story) => story.category === urlTopic) : matched;
  }, [items, searchIndex, trimmed, urlTopic]);

  const filtered = Boolean(trimmed || urlTopic);

  return (
    <>
      <header className="guide-head">
        <h1>Практикуми <span>для саду й городу</span></h1>
        <dl>
          <div><dt>Матеріалів</dt><dd>{items.length}</dd></div>
          <div><dt>Рубрик</dt><dd>{topics.length}</dd></div>
        </dl>
      </header>
      <section className="guide-library" aria-label="Статті блогу">
        <div className="guide-tools">
          <label className="guide-search">
            <SearchIcon />
            <input
              aria-label="Пошук у блозі"
              type="search"
              placeholder="Пошук у блозі"
              value={query}
              onChange={(event) => setQuery(event.target.value)}
            />
          </label>
          <label className="guide-select">
            <select
              aria-label="Рубрика"
              value={urlTopic}
              onChange={(event) => syncUrl(query, event.target.value)}
            >
              <option value="">Усі рубрики</option>
              {topics.map((category) => (
                <option key={category} value={category}>
                  {category}
                </option>
              ))}
            </select>
            <ChevronDownIcon />
          </label>
          <span className="guide-count" role="status">Показано {visible.length} з {items.length}</span>
          {filtered && (
            <button
              type="button"
              onClick={() => {
                setQuery("");
                syncUrl("", "");
              }}
            >
              Скинути
            </button>
          )}
        </div>
        {visible.length ? (
          <ul className="guide-list">
            {visible.map((story) => (
              <li key={story.slug}>
                <Link href={`/blog/${story.slug}`} className="guide" aria-labelledby={story.slug}>
                  <GuideCover story={story} />
                  <div className="guide-body">
                    <span className="guide-topic">{story.category}</span>
                    <h2 id={story.slug}>
                      {trimmed ? <HighlightText text={story.title} query={trimmed} /> : story.title}
                    </h2>
                    <p>{trimmed ? <HighlightText text={story.intro} query={trimmed} /> : story.intro}</p>
                    <div className="guide-foot"><span>{story.readingMinutes} хв читання</span><span>Читати <ArrowRightIcon /></span></div>
                  </div>
                </Link>
              </li>
            ))}
          </ul>
        ) : <p className="guide-empty">Статей за цим запитом немає. Спробуйте інше слово або рубрику.</p>}
      </section>
    </>
  );
}
