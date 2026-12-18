"use client";

import { useEffect, useState } from "react";
import { browserApi } from "@polivalko/shared/api/browser";
import type { ProductListItem } from "@polivalko/shared/api/types";
import { formatPrice } from "@polivalko/shared/lib/format";
import { thumb } from "@/shared/lib/images";
import { useCart } from "./cart-provider";
import "./cart-suggestions.css";

export function CartSuggestions() {
  const { lines, add, saving } = useCart();
  const products = lines.map(x => x.productId).sort().join(",");
  const [suggestions, setSuggestions] = useState<ProductListItem[]>([]);

  useEffect(() => {
    const controller = new AbortController();
    if (products) {
      void browserApi.GET("/api/v1/products/cart-suggestions/list", {
        params: { query: { products } }, signal: controller.signal, cache: "no-store",
      }).then(({ data }) => {
        if (!controller.signal.aborted) setSuggestions(data ?? []);
      }).catch(() => { if (!controller.signal.aborted) setSuggestions([]); });
    }
    return () => controller.abort();
  }, [products]);

  const picks = suggestions.filter(p => p.inStock && !lines.some(x => x.productId === p.id));
  if (!picks.length || !products) return null;
  return (
    <section className="cart-suggestions" aria-label="Додайте до посилки">
      <h3>Додайте до посилки</h3>
      <div>
        {picks.map(p => (
          <article key={p.id}>
            {p.imageUrl && <img alt="" width={48} height={48} loading="lazy" src={thumb(p.imageUrl)} />}
            <div>
              <p title={p.name}>{p.name}</p>
              <strong>{formatPrice(p.price.value)}{p.byMetre && " / м"}</strong>
            </div>
            <button type="button" className="btn btn--quiet" disabled={saving} aria-label={`Додати ${p.name}`}
              onClick={() => add({ productId: p.id, name: p.name, slug: p.slug, sku: p.sku, internalCode: p.internalCode,
                price: p.price.value, oldPrice: p.oldPrice?.value, byMetre: p.byMetre, imageUrl: p.imageUrl ?? null }, 1, false)}>
              Додати
            </button>
          </article>
        ))}
      </div>
    </section>
  );
}
