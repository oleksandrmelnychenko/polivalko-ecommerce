import { memo } from 'react'
import { Button, Skeleton, Text } from '@mantine/core'
import { IconCheck, IconPackage, IconPlus, IconX } from '@tabler/icons-react'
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
  onSelectCategory: (categoryId: string | null) => void
  searchQuery: string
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
  searchQuery,
  cartQtyByProductId,
  onAddProduct,
  onLoadMore,
}: PosCatalogGridProps) {
  return (
    <div className="pos-catalog-wrap">
      <div className="pos-catalog-toolbar">
        <div className="pos-catalog-crumbs" aria-label="Обрана категорія">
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
          <span className="pos-catalog-count">{total}</span>
        </div>

        <button
          type="button"
          className="pos-stock-toggle"
          data-active={inStockOnly || undefined}
          aria-pressed={inStockOnly}
          onClick={onToggleInStockOnly}
        >
          {inStockOnly ? <IconCheck size={13} /> : null}
          <span>Лише в наявності</span>
        </button>
      </div>

      {loading && items.length === 0 ? (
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
          <div className="pos-product-grid" data-loading={loading || undefined}>
            {items.map((item) => {
              const inCartQty = cartQtyByProductId[item.id] ?? 0
              const outOfStock = item.stock <= 0
              return (
                <button
                  key={item.id}
                  type="button"
                  className="pos-product-tile"
                  data-in-cart={inCartQty > 0 || undefined}
                  data-empty={outOfStock || undefined}
                  onClick={() => onAddProduct(item)}
                >
                  <div className="pos-product-stage">
                    {item.imageUrl ? (
                      <img src={item.imageUrl} alt="" loading="lazy" className="pos-product-img" />
                    ) : (
                      <div className="pos-product-placeholder">
                        <IconPackage size={26} stroke={1.4} />
                      </div>
                    )}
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
                    <div className="pos-product-sku">{item.sku}</div>
                  </div>

                  <div className="pos-product-foot">
                    <span className="pos-product-price">{formatMoney(item.price)} ₴</span>
                    <span className="pos-product-add" aria-hidden="true">
                      <IconPlus size={14} stroke={2.4} />
                    </span>
                  </div>
                </button>
              )
            })}
          </div>

          {hasMore ? (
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
