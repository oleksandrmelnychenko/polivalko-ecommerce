import type { components, paths } from '@polivalko/shared/api/schema'
import { api } from '@/shared/api/client'

type Schemas = components['schemas']
type Query = NonNullable<paths['/api/v1/console/product-analytics']['get']['parameters']['query']>

export type ProductAnalytics = Schemas['ProductAnalyticsDto']
export type AnalyticsSource = 'web' | 'dntrade'

export const PRODUCT_ANALYTICS_SORT_VALUES = [
  'net_desc',
  'net_asc',
  'units_desc',
  'units_asc',
  'name_asc',
  'name_desc',
  'sku_asc',
  'sku_desc',
  'stock_desc',
  'stock_asc',
  'cover_asc',
  'cover_desc',
  'trend_desc',
] as const

export type ProductAnalyticsSort = (typeof PRODUCT_ANALYTICS_SORT_VALUES)[number]

export type ProductAnalyticsQuery = Query & {
  sort?: ProductAnalyticsSort
}

export function getProductAnalytics(query: ProductAnalyticsQuery, signal?: AbortSignal) {
  return api.GET('/api/v1/console/product-analytics', {
    params: { query: query as Query },
    signal,
  })
}
