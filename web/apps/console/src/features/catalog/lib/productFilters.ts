import { cleanProductName } from '@/shared/lib/cleanProductName'
import type { DataTableSortingState } from '@/shared/ui/data-table/types'
import { DEFAULT_PAGE_SIZE, normalizePageSize } from '@/shared/ui/paginator/pageSize'
import {
  PRODUCT_AVAILABILITY_MODE_OPTIONS,
  type ProductAvailabilityMode,
  type ProductFill,
  type ProductSort,
  type ProductsQuery,
} from '../api/catalogApi'

export const FILTER_KEYS = [
  'q',
  'categoryId',
  'stock',
  'visible',
  'availabilityMode',
  'price',
  'brand',
  'labelId',
  'fill',
  'edited',
  'newDays',
  'hiddenWithStock',
  'archived',
] as const

export type FilterKey = (typeof FILTER_KEYS)[number]
export type ParamKey = FilterKey | 'sort' | 'page' | 'pageSize'

export type ProductsState = Record<FilterKey, string> & {
  sort: ProductSort | ''
  page: number
  pageSize: number
}

export type ProductsTab = 'all' | 'not_edited' | 'fill' | 'new' | 'hidden' | 'out'

export const NEW_PRODUCT_DAYS = 30

export const STOCK_OPTIONS = [
  { value: 'in', label: 'Є в наявності' },
  { value: 'low', label: 'Закінчується (до 3)' },
  { value: 'out', label: 'Немає' },
]

export const VISIBLE_OPTIONS = [
  { value: 'true', label: 'Показуються' },
  { value: 'false', label: 'Приховані' },
]

export const EDITED_OPTIONS = [
  { value: 'false', label: 'Не редагувались' },
  { value: 'true', label: 'Відредаговані' },
]

export const PRICE_OPTIONS = [
  { value: 'zero', label: 'Без ціни (0 ₴)' },
  { value: 'sale', label: 'Зі знижкою' },
  { value: 'below_cost', label: 'Нижче собівартості' },
]

export const FILL_OPTIONS: { value: ProductFill; label: string }[] = [
  { value: 'any-missing', label: 'Чогось бракує' },
  { value: 'missing-photo', label: 'Немає фото' },
  { value: 'missing-description', label: 'Немає опису' },
  { value: 'short-description', label: 'Короткий опис' },
  { value: 'missing-attributes', label: 'Немає характеристик' },
  { value: 'missing-brand', label: 'Немає бренду' },
]

export const PRODUCT_SORT_VALUES: readonly ProductSort[] = [
  'relevance',
  'name_asc',
  'name_desc',
  'code_asc',
  'code_desc',
  'sku_asc',
  'sku_desc',
  'price_asc',
  'price_desc',
  'stock_asc',
  'stock_desc',
  'total_stock_asc',
  'total_stock_desc',
  'updated_desc',
  'updated_asc',
  'edited_desc',
  'edited_asc',
  'created_desc',
  'created_asc',
  'category_asc',
  'category_desc',
  'visible_asc',
  'visible_desc',
]

export const PRODUCT_SORT_OPTIONS: { value: ProductSort; label: string }[] = [
  { value: 'name_asc', label: 'Назва (А → Я)' },
  { value: 'name_desc', label: 'Назва (Я → А)' },
  { value: 'code_asc', label: 'Код (А → Я)' },
  { value: 'code_desc', label: 'Код (Я → А)' },
  { value: 'sku_asc', label: 'Артикул (А → Я)' },
  { value: 'sku_desc', label: 'Артикул (Я → А)' },
  { value: 'price_desc', label: 'Спочатку дорожчі' },
  { value: 'price_asc', label: 'Спочатку дешевші' },
  { value: 'stock_desc', label: 'Більший залишок' },
  { value: 'stock_asc', label: 'Менший залишок' },
  { value: 'updated_desc', label: 'Нещодавно змінені' },
  { value: 'updated_asc', label: 'Давно змінені' },
  { value: 'edited_desc', label: 'Останні відредаговані' },
  { value: 'edited_asc', label: 'Спочатку невідредаговані' },
  { value: 'category_asc', label: 'Категорія (А → Я)' },
]

const STOCKS = STOCK_OPTIONS.map((option) => option.value)
const VISIBLE = VISIBLE_OPTIONS.map((option) => option.value)
const EDITED = EDITED_OPTIONS.map((option) => option.value)
const PRICES = PRICE_OPTIONS.map((option) => option.value)
const AVAILABILITY_MODES: string[] = PRODUCT_AVAILABILITY_MODE_OPTIONS.map((option) => option.value)
const FILLS: string[] = FILL_OPTIONS.map((option) => option.value)
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const MAX_NEW_DAYS = 3650

function readDays(value: string): string {
  const days = Number(value)
  return Number.isInteger(days) && days > 0 && days <= MAX_NEW_DAYS ? String(days) : ''
}

export function readProductsState(params: URLSearchParams): ProductsState {
  const value = (key: FilterKey) => params.get(key)?.trim() ?? ''
  const rawSort = params.get('sort')?.trim() ?? ''
  const sort = (PRODUCT_SORT_VALUES as readonly string[]).includes(rawSort) ? (rawSort as ProductSort) : ''
  return {
    q: value('q'),
    categoryId: GUID.test(value('categoryId')) ? value('categoryId') : '',
    stock: STOCKS.includes(value('stock')) ? value('stock') : '',
    visible: VISIBLE.includes(value('visible')) ? value('visible') : '',
    availabilityMode: AVAILABILITY_MODES.includes(value('availabilityMode')) ? value('availabilityMode') : '',
    price: PRICES.includes(value('price')) ? value('price') : '',
    brand: value('brand').slice(0, 200),
    labelId: GUID.test(value('labelId')) ? value('labelId') : '',
    fill: FILLS.includes(value('fill')) ? value('fill') : '',
    edited: EDITED.includes(value('edited')) ? value('edited') : '',
    newDays: readDays(value('newDays')),
    hiddenWithStock: value('hiddenWithStock') === 'true' ? 'true' : '',
    archived: value('archived') === 'true' ? 'true' : '',
    sort,
    page: Math.max(Number(params.get('page')) || 1, 1),
    pageSize: normalizePageSize(params.get('pageSize') ?? DEFAULT_PAGE_SIZE),
  }
}

export function hasActiveFilters(state: ProductsState): boolean {
  return FILTER_KEYS.some((key) => state[key] !== '') || state.sort !== ''
}

export function activeFilterCount(state: ProductsState): number {
  return [state.categoryId, state.brand, state.labelId, state.fill, state.edited, state.stock, state.visible, state.availabilityMode, state.price].filter(Boolean).length
}

export function activeTab(state: ProductsState): ProductsTab {
  if (state.hiddenWithStock) return 'hidden'
  if (state.newDays) return 'new'
  if (state.edited === 'false') return 'not_edited'
  if (state.fill) return 'fill'
  if (state.stock === 'out') return 'out'
  return 'all'
}

export function tabPatch(state: ProductsState, tab: ProductsTab): Partial<Record<FilterKey, string | null>> {
  return {
    edited: tab === 'not_edited' ? 'false' : state.edited === 'false' ? null : state.edited,
    fill: tab === 'fill' ? 'any-missing' : null,
    newDays: tab === 'new' ? String(NEW_PRODUCT_DAYS) : null,
    hiddenWithStock: tab === 'hidden' ? 'true' : null,
    stock: tab === 'out' ? 'out' : state.stock === 'out' ? null : state.stock,
  }
}

export function productSortToSorting(sort: ProductSort | ''): DataTableSortingState {
  switch (sort) {
    case 'name_asc':
      return [{ id: 'name', desc: false }]
    case 'name_desc':
      return [{ id: 'name', desc: true }]
    case 'code_asc':
      return [{ id: 'code', desc: false }]
    case 'code_desc':
      return [{ id: 'code', desc: true }]
    case 'sku_asc':
      return [{ id: 'sku', desc: false }]
    case 'sku_desc':
      return [{ id: 'sku', desc: true }]
    case 'price_asc':
      return [{ id: 'price', desc: false }]
    case 'price_desc':
      return [{ id: 'price', desc: true }]
    case 'stock_asc':
      return [{ id: 'stock', desc: false }]
    case 'stock_desc':
      return [{ id: 'stock', desc: true }]
    case 'category_asc':
      return [{ id: 'category', desc: false }]
    case 'category_desc':
      return [{ id: 'category', desc: true }]
    case 'visible_asc':
      return [{ id: 'visible', desc: false }]
    case 'visible_desc':
      return [{ id: 'visible', desc: true }]
    case 'updated_asc':
      return [{ id: 'updated', desc: false }]
    case 'updated_desc':
      return [{ id: 'updated', desc: true }]
    case 'edited_asc':
      return [{ id: 'edited', desc: false }]
    case 'edited_desc':
      return [{ id: 'edited', desc: true }]
    default:
      return []
  }
}

export function sortingToProductSort(sorting: DataTableSortingState): ProductSort | null {
  const first = sorting[0]
  if (!first) return null
  switch (first.id) {
    case 'name':
      return first.desc ? 'name_desc' : 'name_asc'
    case 'code':
      return first.desc ? 'code_desc' : 'code_asc'
    case 'sku':
      return first.desc ? 'sku_desc' : 'sku_asc'
    case 'price':
      return first.desc ? 'price_desc' : 'price_asc'
    case 'stock':
      return first.desc ? 'stock_desc' : 'stock_asc'
    case 'category':
      return first.desc ? 'category_desc' : 'category_asc'
    case 'visible':
      return first.desc ? 'visible_desc' : 'visible_asc'
    case 'updated':
      return first.desc ? 'updated_desc' : 'updated_asc'
    case 'edited':
      return first.desc ? 'edited_desc' : 'edited_asc'
    default:
      return null
  }
}

export function toProductsQuery(state: ProductsState): ProductsQuery {
  return {
    q: state.q || undefined,
    categoryId: state.categoryId || undefined,
    visible: state.visible === '' ? undefined : state.visible === 'true',
    availabilityMode: (state.availabilityMode || undefined) as ProductAvailabilityMode | undefined,
    price: (state.price || undefined) as ProductsQuery['price'],
    stock: state.stock || undefined,
    brand: state.brand || undefined,
    labelId: state.labelId || undefined,
    fill: (state.fill || undefined) as ProductFill | undefined,
    edited: state.edited === '' ? undefined : state.edited === 'true',
    newDays: state.newDays ? Number(state.newDays) : undefined,
    hiddenWithStock: state.hiddenWithStock ? true : undefined,
    archived: state.archived ? true : undefined,
    sort: state.sort || undefined,
    page: state.page,
    pageSize: state.pageSize,
  }
}

export function productHref(id: string): string {
  return `/catalog/products/${encodeURIComponent(id)}`
}

export function productName(product: { displayName: string | null; name: string }): string {
  return cleanProductName(product.displayName ?? '') || cleanProductName(product.name)
}
