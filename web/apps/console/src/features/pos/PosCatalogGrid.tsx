import { ProductMeta } from '@/shared/ui/ProductCode'
import { memo, useEffect, useRef, useState } from 'react'
import { Button, Skeleton, Text } from '@mantine/core'
import { IconCategory, IconChevronDown, IconCheck, IconPackage, IconPlus, IconX } from '@tabler/icons-react'
import type { PosCategory, PosLookupItem } from './posApi'

type PosCatalogGridProps = {
  items: PosLookupItem[]
  total: number
  loading: boolean
  loadingMore: boolean
  hasMore: boolean
  inStockOnly: boolean
  onToggleInStockOnly: () => void
  categoryPath: PosCategory[]
  onOpenCategories?: () => void
  onSelectCategory: (categoryId: string | null) => void
  searchQuery: string
  activeId: string | null
  scanCode?: string
  error: boolean
  onRetry: () => void
  cartQtyByProductId: Record<string, number>
  onAddProduct: (item: PosLookupItem) => void
  onLoadMore: () => void
}

const moneyFormat = new Intl.NumberFormat('uk-UA', {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
})

const qtyFormat = new Intl.NumberFormat('uk-UA', {
  minimumFractionDigits: 0,
  maximumFractionDigits: 3,
})

function formatMoney(value: number): string {
  return moneyFormat.format(value)
}

function formatQty(value: number): string {
  return qtyFormat.format(value)
}

type PosProductTileProps = {
  item: PosLookupItem
  inCartQty: number
  active: boolean
  searching: boolean
  onAdd: (item: PosLookupItem) => void
}

function ProductPhoto({ src }: { src: string | null }) {
  const [status, setStatus] = useState<'loading' | 'ready' | 'failed'>('loading')
  if (!src || status === 'failed') {
    return <div className="pos-product-placeholder"><IconPackage size={26} stroke={1.4} /></div>
  }
  return (
    <img
      src={src}
      alt=""
      loading="lazy"
      decoding="async"
      className="pos-product-img"
      data-ready={status === 'ready' || undefined}
      onLoad={() => setStatus('ready')}
      onError={() => setStatus('failed')}
    />
  )
}

const PosProductTile = memo(function PosProductTile({ item, inCartQty, active, searching, onAdd }: PosProductTileProps) {
  const outOfStock = item.stock <= 0
  const tile = useRef<HTMLButtonElement>(null)
  useEffect(() => {
    if (active) tile.current?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
  }, [active])
  return (
    <button
      ref={tile}
      type="button"
      className="pos-product-tile"
      aria-current={active || undefined}
      data-in-cart={inCartQty > 0 || undefined}
      data-empty={outOfStock || undefined}
      onClick={() => onAdd(item)}
    >
      <div className="pos-product-stage">
        <ProductPhoto key={item.imageUrl} src={item.imageUrl} />
        {inCartQty > 0 ? (
          <span className="pos-product-cart-badge" title={`У чеку: ${formatQty(inCartQty)} ${item.unit}`}>
            ×{formatQty(inCartQty)}
          </span>
        ) : null}
        <span className="pos-product-stock-pill" data-empty={outOfStock || undefined}>
          <span className="pos-stock-dot" />
          {outOfStock ? 'Немає' : `${formatQty(item.stock)} ${item.unit}`}
        </span>
      </div>

      <div className="pos-product-body">
        <div className="pos-product-name" title={item.name}>
          {item.name}
        </div>
        <ProductMeta id={item.id} sku={item.sku} />
        {searching && item.barcode ? <span className="pos-product-barcode">Штрихкод {item.barcode}</span> : null}
      </div>

      <div className="pos-product-foot">
        <span className="pos-product-price">{formatMoney(item.price)} ₴</span>
        <span className="pos-product-add" aria-hidden="true">
          <IconPlus size={14} stroke={2.4} />
        </span>
      </div>
    </button>
  )
})

export const PosCatalogGrid = memo(function PosCatalogGrid({
  items,
  total,
  loading,
  loadingMore,
  hasMore,
  inStockOnly,
  onToggleInStockOnly,
  categoryPath,
  onSelectCategory,
  onOpenCategories,
  searchQuery,
  activeId,
  scanCode,
  error,
  onRetry,
  cartQtyByProductId,
  onAddProduct,
  onLoadMore,
}: PosCatalogGridProps) {
  return (
    <div className="pos-catalog-wrap" aria-busy={loading}>
      <div className="pos-catalog-toolbar">
        {scanCode ? (
          <strong className="pos-scan-choice">Оберіть товар · {scanCode}</strong>
        ) : (
          <>
            <div className="pos-catalog-crumbs" aria-label="Обрана категорія">
              {onOpenCategories ? (
                <button className="pos-category-trigger" type="button" onClick={onOpenCategories} aria-haspopup="dialog">
                  <IconCategory size={16} />
                  <span>{categoryPath.at(-1)?.name ?? 'Категорії'}</span>
                  <IconChevronDown size={14} />
                </button>
              ) : (
                <>
                  <button
                    type="button"
                    className="pos-crumb-btn"
                    data-current={categoryPath.length === 0 || undefined}
                    onClick={() => onSelectCategory(null)}
                  >
                    Усі товари
                  </button>
                  {categoryPath.map((cat, idx) => (
                    <span key={cat.id} className="pos-crumb-step">
                      <span className="pos-crumb-sep" aria-hidden="true">›</span>
                      <button
                        type="button"
                        className="pos-crumb-btn"
                        data-current={idx === categoryPath.length - 1 || undefined}
                        onClick={() => onSelectCategory(cat.id)}
                      >
                        {cat.name}
                      </button>
                    </span>
                  ))}
                  {categoryPath.length > 0 ? (
                    <button
                      type="button"
                      className="pos-crumb-clear"
                      aria-label="Скинути категорію"
                      onClick={() => onSelectCategory(null)}
                    >
                      <IconX size={12} />
                    </button>
                  ) : null}
                </>
              )}
              {loading && <Text size="xs" role="status" c="dimmed">Пошук…</Text>}
              {!loading && !error && <span className="pos-catalog-count" aria-live="polite">{total}</span>}
            </div>

            <button
              type="button"
              className="pos-stock-toggle"
              data-active={inStockOnly || undefined}
              aria-pressed={inStockOnly}
              onClick={onToggleInStockOnly}
            >
              {inStockOnly ? <IconCheck size={13} /> : null}
              <span>{onOpenCategories ? 'В наявності' : 'Лише в наявності'}</span>
            </button>
          </>
        )}
      </div>

      {error ? (
        <div className="pos-catalog-empty" role="alert">
          <strong>Не вдалося завантажити товари</strong>
          <Button size="xs" variant="light" onClick={onRetry}>Повторити</Button>
        </div>
      ) : loading && !items.length ? (
        <div className="pos-product-grid">
          {Array.from({ length: 12 }).map((_, i) => (
            <div key={i} className="pos-product-skeleton">
              <Skeleton height={106} radius="md" />
              <Skeleton height={14} mt={8} width="85%" />
              <Skeleton height={12} mt={4} width="45%" />
              <Skeleton height={18} mt={10} width="55%" />
            </div>
          ))}
        </div>
      ) : items.length === 0 ? (
        <div className="pos-catalog-empty">
          <IconPackage size={36} stroke={1.4} />
          <strong>Товарів не знайдено</strong>
          <Text size="sm" c="dimmed" mt={4}>
            {searchQuery.trim()
              ? `За запитом «${searchQuery.trim()}» нічого не знайдено${inStockOnly ? ' серед товарів у наявності' : ''}.`
              : inStockOnly
                ? 'У цій категорії зараз немає товарів у наявності на вибраному складі.'
                : 'У цій категорії поки немає товарів.'}
          </Text>
          {inStockOnly ? (
            <Button size="xs" variant="light" mt="sm" onClick={onToggleInStockOnly}>
              Показати всі товари
            </Button>
          ) : null}
        </div>
      ) : (
        <>
          <div
            className="pos-product-grid"
            role="group"
            aria-label={searchQuery || scanCode ? 'Результати пошуку товарів' : 'Товари'}
            data-search={Boolean(searchQuery || scanCode) || undefined}
            inert={loading}
          >
            {items.map((item) => (
              <PosProductTile
                key={item.id}
                item={item}
                active={activeId === item.id}
                searching={Boolean(searchQuery || scanCode)}
                inCartQty={cartQtyByProductId[item.id] ?? 0}
                onAdd={onAddProduct}
              />
            ))}
          </div>

          {!loading && hasMore ? (
            <div className="pos-catalog-more">
              <Button
                variant="default"
                size="xs"
                loading={loadingMore}
                onClick={onLoadMore}
              >
                Показати ще ({items.length} з {total})
              </Button>
            </div>
          ) : null}
        </>
      )}
    </div>
  )
})
