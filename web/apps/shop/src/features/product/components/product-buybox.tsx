import Link from "next/link";
import { ProductConsentSlot } from "@/features/analytics";
import { BuyForm } from "@/features/cart";
import { canBuy, hasPrice, PRICE_ON_REQUEST } from "@/shared/lib/price";
import { LiveAvailability } from "@/shared/ui/live-availability";
import { FavoriteButton } from "@/features/favorites";
import { CompareButton } from "@/features/compare";
import type { ProductDetails } from "@polivalko/shared/api/types";
import { formatMoney } from "@polivalko/shared/lib/format";
import { brandHref } from "../lib/brand-href";
import { ProductVariants } from "./product-variants";
import { CopySkuTag } from "./copy-sku-tag";
import { ChevronRightIcon } from "@polivalko/shared/ui/icons";

export function ProductBuybox({ product, discount }: { product: ProductDetails; discount: number | null }) {
  const cartProduct = {
    productId: product.id,
    name: product.name,
    slug: product.slug,
    sku: product.sku,
    internalCode: product.internalCode,
    price: product.price.value, byMetre: product.byMetre, oldPrice: product.oldPrice?.value,
    imageUrl: product.images[0]?.url ?? null,
  };
  const priced = hasPrice(product.price);
  const buyable = canBuy(product);
  const tools = (
    <div className="buybox__tools">
      <FavoriteButton productId={product.id} name={product.name} variant="box" />
      <CompareButton product={{ id: product.id, name: product.name, slug: product.slug, sku: product.sku, price: product.price, inStock: product.inStock, brand: product.brand, imageUrl: product.images[0]?.url }} />
    </div>
  );

  return (
    <div className="buybox">
      {(product.internalCode || product.brand) && (
        <div className="buybox__meta">
          {product.internalCode && <CopySkuTag key={product.internalCode} sku={product.internalCode} label="Код товару" />}
          {product.brand && (
            <Link href={brandHref(product)} className="product-meta-tag" title={`Усі товари бренду ${product.brand}`}>
              Бренд <strong translate="no">{product.brand}</strong><ChevronRightIcon />
            </Link>
          )}
        </div>
      )}
      <h1>{product.name}</h1>
      <div className="buybox__card">
        <div className="buybox__price-row">
          {discount && product.oldPrice && (
            <p className="buybox__was">
              <s className="price-old">
                <span className="visually-hidden">Попередня ціна </span>
                <span className="money">{formatMoney(product.oldPrice)}</span>
              </s>
              <span className="product-discount-chip">Акція −{discount}%</span>
            </p>
          )}

          <p className="buybox__price">
            {priced ? (
              <strong className={discount ? "price-sale" : undefined}><span className="money">{formatMoney(product.price)}{product.byMetre && " / м"}</span></strong>
            ) : (
              <strong className="price-ask">{PRICE_ON_REQUEST}</strong>
            )}
          </p>
        </div>
        <LiveAvailability as="p" productId={product.id} inStock={product.inStock} deliveryNote={product.deliveryNote} className="stock" inClassName="stock--in" outClassName="stock--out" />
        {product.variants.length > 1 && <ProductVariants variants={product.variants} />}
        {product.bundle && product.bundle.length > 0 && (
          <section className="bundle-list">
            <h3>Склад набору</h3>
            <ul>{product.bundle.map((part, i) => (
              <li key={i}><span>{part.name}</span><strong>× {part.units}</strong></li>
            ))}</ul>
            {product.bundleSavings && <strong>Вигода {formatMoney(product.bundleSavings)}</strong>}
          </section>
        )}
        {priced ? <BuyForm product={cartProduct} inStock={buyable} actionsClassName="buybox__actions" aside={tools} /> : tools}
        <ProductConsentSlot />
      </div>
    </div>
  );
}
