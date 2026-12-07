import type { components, paths } from '@polivalko/shared/api/schema'
import { api } from '@/shared/api/client'

export type ShopActivityQuery = NonNullable<paths['/api/v1/console/orders/activity']['get']['parameters']['query']>
export type ShopActivityResponse = components['schemas']['ConsoleShopActivityResponse']
export type ShopActivityItem = components['schemas']['ConsoleShopActivityItem']
export type ShopActivitySummary = components['schemas']['ConsoleShopActivitySummary']
export type ShopActivityTopProduct = components['schemas']['ConsoleShopActivityTopProduct']
export type OpenCartRow = components['schemas']['ConsoleOpenCart']
export type OpenCartsQuery = {
  page: number
  pageSize?: number
  q?: string
}

export function getShopActivity(query: ShopActivityQuery, signal?: AbortSignal) {
  return api.GET('/api/v1/console/orders/activity', { params: { query }, cache: 'no-store', signal })
}

export function getOpenCarts(query: number | OpenCartsQuery, signal?: AbortSignal) {
  const paramsQuery = typeof query === 'number' ? { page: query } : query
  return api.GET('/api/v1/console/orders/open-carts', {
    params: { query: paramsQuery as NonNullable<paths['/api/v1/console/orders/open-carts']['get']['parameters']['query']> },
    cache: 'no-store',
    signal,
  })
}
