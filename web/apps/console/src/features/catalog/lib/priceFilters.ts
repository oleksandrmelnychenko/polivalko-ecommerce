export type PricesStockFilter = 'all' | 'in' | 'low' | 'out'
export type PricesPriceFilter = 'all' | 'zero' | 'sale' | 'below_cost'
export type PricesSortKey =
  | ''
  | 'name_asc'
  | 'name_desc'
  | 'sku_asc'
  | 'sku_desc'
  | 'price_asc'
  | 'price_desc'
  | 'stock_asc'
  | 'stock_desc'
  | 'updated_desc'

export type PricesFilterState = {
  q: string
  categoryId: string
  brand: string
  stock: PricesStockFilter
  price: PricesPriceFilter
  sort: PricesSortKey
  page: number
  pageSize: number
}

export type FilterOption = { value: string; label: string }

export const PRICES_DEFAULT_PAGE_SIZE = 40
const VALID_PAGE_SIZES = new Set([20, 40, 60, 100])

export const PRICES_STOCK_OPTIONS: { value: PricesStockFilter; label: string }[] = [
  { value: 'all', label: 'Будь-який залишок' },
  { value: 'in', label: 'У наявності (> 0)' },
  { value: 'low', label: 'Закінчується (≤ 3)' },
  { value: 'out', label: 'Немає в наявності (0)' },
]

export const PRICES_PRICE_FILTER_OPTIONS: { value: PricesPriceFilter; label: string }[] = [
  { value: 'all', label: 'Усі ціни' },
  { value: 'zero', label: 'Ціна 0 ₴' },
  { value: 'sale', label: 'Зі знижкою' },
  { value: 'below_cost', label: 'Нижче собівартості' },
]

export const PRICES_SORT_OPTIONS: { value: PricesSortKey; label: string }[] = [
  { value: '', label: 'За замовчуванням' },
  { value: 'name_asc', label: 'Назва (А → Я)' },
  { value: 'name_desc', label: 'Назва (Я → А)' },
  { value: 'sku_asc', label: 'Артикул (А → Я)' },
  { value: 'price_asc', label: 'Ціна (спочатку дешевші)' },
  { value: 'price_desc', label: 'Ціна (спочатку дорожчі)' },
  { value: 'stock_desc', label: 'Залишок (більше → менше)' },
  { value: 'stock_asc', label: 'Залишок (менше → більше)' },
  { value: 'updated_desc', label: 'Нещодавно оновлені' },
]

const VALID_STOCKS = new Set<string>(['in', 'low', 'out'])
const VALID_PRICES = new Set<string>(['zero', 'sale', 'below_cost'])
const VALID_SORTS = new Set<string>([
  'name_asc',
  'name_desc',
  'sku_asc',
  'sku_desc',
  'price_asc',
  'price_desc',
  'stock_asc',
  'stock_desc',
  'updated_desc',
])
const GUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

export function readPricesFilterState(params: URLSearchParams): PricesFilterState {
  const rawCategory = params.get('categoryId')?.trim() ?? ''
  const rawStock = params.get('stock')?.trim().toLowerCase() ?? ''
  const rawPrice = params.get('price')?.trim().toLowerCase() ?? ''
  const rawSort = params.get('sort')?.trim().toLowerCase() ?? ''
  const rawPageSize = Number(params.get('pageSize'))
  return {
    q: params.get('q')?.trim() ?? '',
    categoryId: GUID_RE.test(rawCategory) ? rawCategory : '',
    brand: (params.get('brand')?.trim() ?? '').slice(0, 200),
    stock: VALID_STOCKS.has(rawStock) ? (rawStock as PricesStockFilter) : 'all',
    price: VALID_PRICES.has(rawPrice) ? (rawPrice as PricesPriceFilter) : 'all',
    sort: VALID_SORTS.has(rawSort) ? (rawSort as PricesSortKey) : '',
    page: Math.max(1, Number(params.get('page')) || 1),
    pageSize: VALID_PAGE_SIZES.has(rawPageSize) ? rawPageSize : PRICES_DEFAULT_PAGE_SIZE,
  }
}

export function countActivePriceFilters(state: Pick<PricesFilterState, 'categoryId' | 'brand' | 'stock' | 'price'>): number {
  return [
    state.categoryId,
    state.brand,
    state.stock !== 'all' ? state.stock : '',
    state.price !== 'all' ? state.price : '',
  ].filter(Boolean).length
}

export function hasActivePriceFilters(
  state: Pick<PricesFilterState, 'q' | 'categoryId' | 'brand' | 'stock' | 'price'> & { sort?: PricesSortKey },
): boolean {
  return Boolean(state.q || state.sort || countActivePriceFilters(state) > 0)
}

export function patchPricesSearchParams(
  current: URLSearchParams,
  patch: Record<string, string | number | null>,
): URLSearchParams {
  const next = new URLSearchParams(current)
  for (const [key, value] of Object.entries(patch)) {
    if (
      value === null ||
      value === '' ||
      (key === 'page' && value === 1) ||
      (key === 'stock' && value === 'all') ||
      (key === 'price' && value === 'all')
    ) {
      next.delete(key)
    } else {
      next.set(key, String(value))
    }
  }
  return next
}

export function resetPricesFilterParams(current: URLSearchParams): URLSearchParams {
  const next = new URLSearchParams()
  const pageSize = current.get('pageSize')
  if (pageSize) next.set('pageSize', pageSize)
  return next
}

export function withCurrentOption(options: FilterOption[], value: string, fallbackLabel: string): FilterOption[] {
  return value && !options.some((option) => option.value === value)
    ? [...options, { value, label: fallbackLabel }]
    : options
}
