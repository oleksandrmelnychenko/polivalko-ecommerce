"use client";

import { useEffect, useId, useMemo, useRef, useState, type FormEvent, type KeyboardEvent, type MutableRefObject, type ReactNode } from "react";
import { CircleCheckIcon, GridIcon, TagIcon, WalletIcon } from "@polivalko/shared/ui/icons";
import { formatMoney } from "@polivalko/shared/lib/format";
import { createSearchIndex } from "@polivalko/shared/lib/searchEngine";
import { HighlightText } from "@/shared/ui/highlight-text";
import { listingPageSizes, MAX_PRICE, parsePriceValue, priceOrder } from "../lib/listing-params";
import type { ExtendedProductFacets } from "../lib/search-types";
import { useListingNavigation } from "./listing-navigation";

const LIST_LIMIT = 6;
const SEARCH_FROM = 9;

function toggleCaseInsensitive(list: string[], value: string): string[] {
  const key = value.toLocaleLowerCase("uk");
  return list.some((x) => x.toLocaleLowerCase("uk") === key)
    ? list.filter((x) => x.toLocaleLowerCase("uk") !== key)
    : [...list, value];
}

type Option = { key: string; label: string; count?: number; checked: boolean; name: string; value: string; onToggle: () => void };

function FacetGroup({ title, options, icon }: { title: string; options: Option[]; icon?: ReactNode }) {
  const id = useId();
  const [query, setQuery] = useState("");
  const [expanded, setExpanded] = useState(false);
  const searchable = options.length >= SEARCH_FROM;
  const needle = searchable ? query.trim() : "";
  // Only prepare a facet when someone searches it. Reuse the index while typing.
  const searching = Boolean(needle);
  const index = useMemo(() => searching
    ? createSearchIndex(options, [{ name: "label", weight: 8, value: (o) => o.label }])
    : null, [options, searching]);
  const matching = useMemo(() => index ? index.search(needle).map((hit) => hit.item) : options, [index, needle, options]);
  const visible = expanded || needle ? matching : matching.filter((o, i) => i < LIST_LIMIT || o.checked);
  const hidden = matching.length - visible.length;

  return (
    <fieldset className="fw">
      <legend className="fw__title">{icon}{title}</legend>
      {searchable && (
        <div className="fw__search">
          <label className="visually-hidden" htmlFor={`${id}-q`}>
            Пошук у списку «{title}»
          </label>
          <input
            id={`${id}-q`}
            type="search"
            autoComplete="off"
            placeholder="Пошук у списку"
            value={query}
            onChange={(e) => setQuery(e.currentTarget.value)}
            onKeyDown={(e) => {
              if (e.key === "Enter") {
                e.preventDefault();
              } else if (e.key === "Escape" && query) {
                e.preventDefault();
                setQuery("");
              }
            }}
          />
          <svg aria-hidden="true" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2">
            <circle cx="11" cy="11" r="7" />
            <path d="M20 20l-4-4" />
          </svg>
        </div>
      )}
      <ul className="fw__list">
        {visible.map((o) => (
          <li key={o.key}>
            <label className="fcheck">
              <input type="checkbox" name={o.name} value={o.value} checked={o.checked} onChange={o.onToggle} />
              <span className="fcheck__box" aria-hidden="true" />
              <span className="fcheck__label">
                {needle ? <HighlightText text={o.label} query={needle} /> : o.label}
              </span>
              {o.count !== undefined && <span className="fcheck__count">{o.count}</span>}
            </label>
          </li>
        ))}
      </ul>
      {needle && matching.length === 0 && <p className="fw__empty">Збігів не знайдено</p>}
      {!needle && (hidden > 0 || expanded) && matching.length > LIST_LIMIT && (
        <button type="button" className="fw__more" aria-expanded={expanded} onClick={() => setExpanded((e) => !e)}>
          {expanded ? "Згорнути" : `Ще ${hidden}`}
        </button>
      )}
    </fieldset>
  );
}

function PriceSlider({ min, max, value, onValueChange, onValueCommit }: {
  min: number;
  max: number;
  value: [number, number];
  onValueChange: (values: number[]) => void;
  onValueCommit: (values: number[]) => void;
}) {
  const placeholder = useRef<HTMLDivElement>(null);
  const [Slider, setSlider] = useState<typeof import("@radix-ui/react-slider") | null>(null);

  useEffect(() => {
    const element = placeholder.current;
    if (!element) return;
    let cancelled = false;
    // Mobile filters start hidden. Keep numeric inputs usable even if the slider chunk fails.
    const load = () => {
      void import("@radix-ui/react-slider").then(module => {
        if (!cancelled) setSlider(module);
      }).catch(() => {});
    };
    if (element.offsetWidth || typeof ResizeObserver === "undefined") {
      load();
    } else {
      const observer = new ResizeObserver(([entry]) => {
        if (!entry.contentRect.width) return;
        observer.disconnect();
        load();
      });
      observer.observe(element);
      return () => {
        cancelled = true;
        observer.disconnect();
      };
    }
    return () => { cancelled = true; };
  }, []);

  if (!Slider) return <div ref={placeholder} className="price-slider" aria-hidden="true" />;
  return (
    <Slider.Root className="price-slider" min={min} max={max} value={value} onValueChange={onValueChange} onValueCommit={onValueCommit}>
      <Slider.Track className="price-slider__track"><Slider.Range className="price-slider__fill" /></Slider.Track>
      <Slider.Thumb className="price-slider__thumb" aria-label="Мінімальна ціна, грн" />
      <Slider.Thumb className="price-slider__thumb" aria-label="Максимальна ціна, грн" />
    </Slider.Root>
  );
}

function PriceFilter({
  facets,
  compact,
  applyPriceRef,
}: {
  facets: ExtendedProductFacets;
  compact: boolean;
  applyPriceRef: MutableRefObject<(() => void) | null>;
}) {
  const { selection, apply } = useListingNavigation();
  const minValue = selection.priceMin?.toString() ?? "";
  const maxValue = selection.priceMax?.toString() ?? "";
  const [priceMin, setPriceMin] = useState(minValue);
  const [priceMax, setPriceMax] = useState(maxValue);
  const [prevMin, setPrevMin] = useState(minValue);
  const [prevMax, setPrevMax] = useState(maxValue);

  if (minValue !== prevMin) {
    setPrevMin(minValue);
    setPriceMin(minValue);
  }
  if (maxValue !== prevMax) {
    setPrevMax(maxValue);
    setPriceMax(maxValue);
  }

  function applyPrice() {
    const [min, max] = priceOrder(parsePriceValue(priceMin), parsePriceValue(priceMax));
    setPriceMin(min ? String(min) : "");
    setPriceMax(max ? String(max) : "");
    if (min !== selection.priceMin || max !== selection.priceMax) apply({ priceMin: min, priceMax: max });
  }

  useEffect(() => {
    applyPriceRef.current = applyPrice;
    return () => {
      applyPriceRef.current = null;
    };
  });

  function applyOnEnter(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key !== "Enter") return;
    event.preventDefault();
    applyPrice();
  }

  const low = facets.priceMin && Number(facets.priceMin.value) > 0 ? Math.floor(Number(facets.priceMin.value)) : undefined;
  const high = facets.priceMax && Number(facets.priceMax.value) > 0 ? Math.ceil(Number(facets.priceMax.value)) : undefined;
  const priceId = useId();
  const hasRange = low !== undefined && high !== undefined && low < high;

  function sliderPrices([from, to]: number[]) {
    return { priceMin: from === low ? undefined : from, priceMax: to === high ? undefined : to };
  }

  const sliderMinThumb = hasRange ? Math.min(high, Math.max(low, parsePriceValue(priceMin) ?? low)) : 0;
  const sliderMaxThumb = hasRange ? Math.min(high, Math.max(low, parsePriceValue(priceMax) ?? high)) : 0;
  const sliderBounds: [number, number] =
    sliderMinThumb <= sliderMaxThumb ? [sliderMinThumb, sliderMaxThumb] : [sliderMaxThumb, sliderMinThumb];

  return (
    <fieldset className="fw">
      <legend className="fw__title">{compact && <WalletIcon />}Ціна, ₴</legend>
      <div className="range">
        <label className="visually-hidden" htmlFor={`${priceId}-min`}>
          Ціна від
        </label>
        <input
          id={`${priceId}-min`}
          name="priceMin"
          className="money"
          autoComplete="off"
          type="number"
          inputMode="decimal"
          step="any"
          min={0}
          max={MAX_PRICE}
          placeholder={low !== undefined ? `від ${low}` : "від"}
          value={priceMin}
          onChange={(event) => setPriceMin(event.currentTarget.value)}
          onBlur={applyPrice}
          onKeyDown={applyOnEnter}
        />
        <label className="visually-hidden" htmlFor={`${priceId}-max`}>
          Ціна до
        </label>
        <input
          id={`${priceId}-max`}
          name="priceMax"
          className="money"
          autoComplete="off"
          type="number"
          inputMode="decimal"
          step="any"
          min={0}
          max={MAX_PRICE}
          placeholder={high !== undefined ? `до ${high}` : "до"}
          value={priceMax}
          onChange={(event) => setPriceMax(event.currentTarget.value)}
          onBlur={applyPrice}
          onKeyDown={applyOnEnter}
        />
      </div>
      {hasRange && (
        <PriceSlider
          min={low}
          max={high}
          value={sliderBounds}
          onValueChange={(values) => {
            const bounds = sliderPrices(values);
            setPriceMin(bounds.priceMin?.toString() ?? "");
            setPriceMax(bounds.priceMax?.toString() ?? "");
          }}
          onValueCommit={(values) => apply(sliderPrices(values))}
        />
      )}
      {!compact && facets.priceMin && facets.priceMax && Number(facets.priceMax.value) > 0 && (
        <p className="fw__hint">
          У розділі від <span className="money">{formatMoney(facets.priceMin)}</span> до <span className="money">{formatMoney(facets.priceMax)}</span>
        </p>
      )}
    </fieldset>
  );
}

export function ListingFilters({
  facets,
  basePath,
  fixed,
  saleOnly = false,
  lockBrand = false,
  allowCategory = false,
  compact,
}: {
  // Only the facets cross into the client: the listed products would be serialized into the payload a second time.
  facets: ExtendedProductFacets;
  basePath: string;
  fixed: Record<string, string>;
  saleOnly?: boolean;
  lockBrand?: boolean;
  allowCategory?: boolean;
  compact: boolean;
}) {
  const { selection, pending, apply } = useListingNavigation();
  const applyPriceRef = useRef<(() => void) | null>(null);

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    applyPriceRef.current?.();
  }

  const showOnSale = !saleOnly && (selection.onSale || facets.onSaleCount === undefined || facets.onSaleCount > 0);
  const availability: Option[] = [
    {
      key: "inStock",
      label: "Лише в наявності",
      count: facets.inStockCount,
      checked: selection.inStock,
      name: "inStock",
      value: "true",
      onToggle: () => apply({ inStock: !selection.inStock }),
    },
    ...(showOnSale
      ? [
          {
            key: "onSale",
            label: "Зі знижкою",
            count: facets.onSaleCount,
            checked: selection.onSale,
            name: "onSale",
            value: "true",
            onToggle: () => apply({ onSale: !selection.onSale }),
          },
        ]
      : []),
  ];

  const selectedBrandsLower = new Set(selection.brands.map((b) => b.toLocaleLowerCase("uk")));
  const selectedAttrsLower = new Set(selection.attrs.map((a) => a.toLocaleLowerCase("uk")));
  const defaultPageSize = listingPageSizes(basePath)[0];
  const categoryOptions = allowCategory ? (facets.categories ?? []) : [];

  return (
    <form action={basePath} className="filters" aria-label="Фільтри" aria-busy={pending} onSubmit={submit}>
      {Object.entries(fixed).map(([k, v]) => (
        <input key={k} type="hidden" name={k} value={v} />
      ))}
      {selection.sort !== "recommended" && <input type="hidden" name="sort" value={selection.sort} />}
      {selection.pageSize !== defaultPageSize && <input type="hidden" name="pageSize" value={selection.pageSize} />}

      {categoryOptions.length > 0 && (
        <FacetGroup
          title="Категорія"
          icon={compact && <GridIcon />}
          options={categoryOptions.map((c) => {
            const checked = selection.category?.toLowerCase() === c.slug.toLowerCase();
            return {
              key: c.slug,
              label: c.name,
              count: c.count,
              checked,
              name: "category",
              value: c.slug,
              onToggle: () => apply({ category: checked ? undefined : c.slug }),
            };
          })}
        />
      )}

      <FacetGroup title="Наявність" options={availability} icon={compact && <CircleCheckIcon />} />

      <PriceFilter facets={facets} compact={compact} applyPriceRef={applyPriceRef} />

      {/* One brand is no choice: on a brand page, or in a section that sells one brand. */}
      {!lockBrand && facets.brands.length > 1 && (
        <FacetGroup
          title="Бренд"
          icon={compact && <TagIcon />}
          options={facets.brands.map((b) => ({
            key: b.name,
            label: b.name,
            count: b.count,
            checked: selectedBrandsLower.has(b.name.toLocaleLowerCase("uk")),
            name: "brand",
            value: b.name,
            onToggle: () => apply({ brands: toggleCaseInsensitive(selection.brands, b.name) }),
          }))}
        />
      )}

      {facets.attributes.map((attribute) => (
        <FacetGroup
          key={attribute.name}
          title={attribute.name}
          icon={compact && <GridIcon />}
          options={attribute.values.map((v) => {
            const value = `${attribute.name}:${v.value}`;
            return {
              key: value,
              label: v.value,
              count: v.count,
              checked: selectedAttrsLower.has(value.toLocaleLowerCase("uk")),
              name: "f",
              value,
              onToggle: () => apply({ attrs: toggleCaseInsensitive(selection.attrs, value) }),
            };
          })}
        />
      ))}

      <noscript>
        <button type="submit" className="btn btn--dark btn--small filters__submit">
          Показати товари
        </button>
      </noscript>
    </form>
  );
}
