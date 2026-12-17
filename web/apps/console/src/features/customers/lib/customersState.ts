import type { DataTableSortingState } from '@/shared/ui/data-table/types'
import { DEFAULT_PAGE_SIZE, normalizePageSize } from '@/shared/ui/paginator/pageSize'

export type CustomerSort =
  | 'lastOrder'
  | 'last_order_asc'
  | 'totalSpent'
  | 'spent_asc'
  | 'orders'
  | 'orders_asc'
  | 'name_asc'
  | 'name_desc'
export type CustomersParam = 'q' | 'sort' | 'page' | 'pageSize'

export type CustomersState = {
  q: string
  sort: CustomerSort
  page: number
  pageSize: number
}

export const DEFAULT_SORT: CustomerSort = 'lastOrder'

export const sortLabel: Record<CustomerSort, string> = {
  lastOrder: 'Останнє замовлення (новіші)',
  last_order_asc: 'Останнє замовлення (давніші)',
  totalSpent: 'Сума покупок (більше → менше)',
  spent_asc: 'Сума покупок (менше → більше)',
  orders: 'Кількість замовлень (більше → менше)',
  orders_asc: 'Кількість замовлень (менше → більше)',
  name_asc: 'Ім’я (А → Я)',
  name_desc: 'Ім’я (Я → А)',
}

const SORTS = Object.keys(sortLabel) as CustomerSort[]
const STAFF_SORTS: CustomerSort[] = ['lastOrder', 'last_order_asc', 'name_asc', 'name_desc']

export function customerSortOptions(showTotals: boolean) {
  return (showTotals ? SORTS : STAFF_SORTS).map(value => ({ value, label: sortLabel[value] }))
}

const SORT_ALIASES: Record<string, CustomerSort> = {
  last_order_desc: 'lastOrder',
  spent_desc: 'totalSpent',
  orders_desc: 'orders',
}

export const PARAM_DEFAULTS: Partial<Record<CustomersParam, string>> = { sort: DEFAULT_SORT, page: '1', pageSize: String(DEFAULT_PAGE_SIZE) }

export function normalizeCustomerSort(raw: string | null | undefined): CustomerSort {
  if (!raw) return DEFAULT_SORT
  const trimmed = raw.trim()
  if (isCustomerSort(trimmed)) return trimmed
  const aliased = SORT_ALIASES[trimmed.toLowerCase()]
  return aliased ?? DEFAULT_SORT
}

export function readCustomersState(params: URLSearchParams, showTotals: boolean): CustomersState {
  const sort = normalizeCustomerSort(params.get('sort'))
  return {
    q: params.get('q') ?? '',
    sort: showTotals || STAFF_SORTS.includes(sort) ? sort : DEFAULT_SORT,
    page: Math.max(Number(params.get('page')) || 1, 1),
    pageSize: normalizePageSize(params.get('pageSize') ?? DEFAULT_PAGE_SIZE),
  }
}

export function toCustomersQuery(state: CustomersState) {
  return {
    q: state.q.trim() || undefined,
    sort: state.sort === DEFAULT_SORT ? undefined : state.sort,
    page: state.page,
    pageSize: state.pageSize,
  }
}

export function isCustomerSort(value: string | null | undefined): value is CustomerSort {
  return Boolean(value) && SORTS.includes(value as CustomerSort)
}

export function sortToSorting(sort: CustomerSort): DataTableSortingState {
  switch (sort) {
    case 'last_order_asc':
      return [{ id: 'lastOrder', desc: false }]
    case 'totalSpent':
      return [{ id: 'totalSpent', desc: true }]
    case 'spent_asc':
      return [{ id: 'totalSpent', desc: false }]
    case 'orders':
      return [{ id: 'orders', desc: true }]
    case 'orders_asc':
      return [{ id: 'orders', desc: false }]
    case 'name_asc':
      return [{ id: 'customer', desc: false }]
    case 'name_desc':
      return [{ id: 'customer', desc: true }]
    case 'lastOrder':
    default:
      return [{ id: 'lastOrder', desc: true }]
  }
}

export function sortingToSort(sorting: DataTableSortingState): CustomerSort {
  const first = sorting[0]
  if (!first) return DEFAULT_SORT
  switch (first.id) {
    case 'totalSpent':
      return first.desc ? 'totalSpent' : 'spent_asc'
    case 'orders':
      return first.desc ? 'orders' : 'orders_asc'
    case 'customer':
      return first.desc ? 'name_desc' : 'name_asc'
    case 'lastOrder':
      return first.desc ? 'lastOrder' : 'last_order_asc'
    default:
      return DEFAULT_SORT
  }
}

export function ordersOfCustomerHref(phone: string): string {
  return `/sales/orders?q=${encodeURIComponent(phone)}`
}
