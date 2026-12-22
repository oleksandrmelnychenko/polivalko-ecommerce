import type { CsrfHeaders } from '@/shared/api/csrf'

export type PromotionCategoryRule = {
  categoryId: string
  includeSubcategories: boolean
}

export type PromotionsMode = 'hybrid' | 'curated_only' | 'auto_only'

export type PromotionsSettings = {
  mode: PromotionsMode
  requireDiscount: boolean
  categories: PromotionCategoryRule[]
  productIds: string[]
  excludedProductIds: string[]
}

export type PromotionProductSummary = {
  id: string
  sku: string
  name: string
  categoryId: string | null
  categoryName: string | null
  price: number
  oldPrice: number | null
  lastPurchasePrice: number | null
  discountPct: number | null
  markupPct: number | null
  marginPct: number | null
  saleUntil: string | null
  isVisible: boolean
  stock: number
  source: 'category' | 'product' | 'auto'
  hasDiscount: boolean
}

export type PromotionRefProduct = {
  id: string
  sku: string
  name: string
  price: number
  oldPrice: number | null
}

export type PromotionStats = {
  totalOnSale: number
  discountedCount: number
  withoutDiscountCount: number
  curatedCategoryCount: number
  curatedProductCount: number
  excludedProductCount: number
}

export type PromotionCategoryFacet = {
  id: string
  name: string
  count: number
}

export type PromotionsOverview = {
  settings: PromotionsSettings
  stats: PromotionStats
  page: number
  pageSize: number
  totalItems: number
  items: PromotionProductSummary[]
  selectedProducts: PromotionRefProduct[]
  excludedProducts: PromotionRefProduct[]
  categories: PromotionCategoryFacet[]
}

export type BulkDiscountRequest = {
  categories?: PromotionCategoryRule[]
  productIds?: string[]
  excludedProductIds?: string[]
  discountPercent: number
  baseMode?: 'current' | 'compare_or_current'
  floorMode?: 'none' | 'markup' | 'margin'
  floorPercent?: number | null
  floorAction?: 'clamp' | 'skip'
  missingCostAction?: 'skip'
  rounding?: 'none' | 'int' | '5' | '10' | '9'
  saleUntil?: string | null
  onlyVisible?: boolean
  onlyInStock?: boolean
  /** Exact selected preview prices for server-side confirmation on apply. */
  customPrices?: Record<string, number>
}

export type BulkDiscountPreviewItem = {
  productId: string
  sku: string
  name: string
  categoryName: string | null
  currentPrice: number
  currentOldPrice: number | null
  lastPurchasePrice: number | null
  proposedPrice: number
  proposedOldPrice: number | null
  effectiveDiscountPct: number | null
  resultMarkupPct: number | null
  resultMarginPct: number | null
  status: 'apply' | 'clamped' | 'skipped_floor' | 'skipped_no_cost' | 'skipped_zero_price' | 'skipped_unchanged'
  warning: string | null
}

export type BulkDiscountPreview = {
  totalMatched: number
  willApplyFull: number
  willClampToFloor: number
  willSkipFloor: number
  willSkipNoCost: number
  willSkipZeroPrice: number
  willSkipUnchanged: number
  willApplyTotal: number
  truncated: boolean
  items: BulkDiscountPreviewItem[]
}

export type BulkDiscountApplyResult = {
  updated: number
  clamped: number
  skipped: number
}

export type BulkDiscountRevertRequest = {
  categories?: PromotionCategoryRule[]
  productIds?: string[]
  excludedProductIds?: string[]
  allDiscounted?: boolean
}

export type BulkDiscountRevertResult = {
  reverted: number
}

async function requestJson<T>(url: string, init?: RequestInit): Promise<{ data?: T; error?: unknown; status: number }> {
  const response = await fetch(url, {
    credentials: 'include',
    ...init,
    headers: {
      Accept: 'application/json',
      ...(init?.body ? { 'Content-Type': 'application/json' } : {}),
      ...(init?.headers ?? {}),
    },
  })
  const text = await response.text()
  let parsed: unknown = undefined
  if (text) {
    try {
      parsed = JSON.parse(text)
    } catch {
      parsed = text
    }
  }
  if (!response.ok) {
    return { error: parsed, status: response.status }
  }
  return { data: parsed as T, status: response.status }
}

export function getPromotionsOverview(params: { search?: string; filter?: string; categoryId?: string; page?: number; pageSize?: number }) {
  const qs = new URLSearchParams()
  if (params.search?.trim()) qs.set('search', params.search.trim())
  if (params.filter && params.filter !== 'all') qs.set('filter', params.filter)
  if (params.categoryId) qs.set('categoryId', params.categoryId)
  if (params.page && params.page > 1) qs.set('page', String(params.page))
  if (params.pageSize) qs.set('pageSize', String(params.pageSize))
  const suffix = qs.toString() ? `?${qs.toString()}` : ''
  return requestJson<PromotionsOverview>(`/api/v1/console/catalog/promotions${suffix}`)
}

export function savePromotionsSettings(headers: CsrfHeaders, body: PromotionsSettings) {
  return requestJson<PromotionsSettings>('/api/v1/console/catalog/promotions', {
    method: 'PUT',
    headers,
    body: JSON.stringify(body),
  })
}

export function previewBulkDiscount(headers: CsrfHeaders, body: BulkDiscountRequest) {
  return requestJson<BulkDiscountPreview>('/api/v1/console/catalog/promotions/discount-preview', {
    method: 'POST',
    headers,
    body: JSON.stringify(body),
  })
}

export function applyBulkDiscount(headers: CsrfHeaders, body: BulkDiscountRequest) {
  return requestJson<BulkDiscountApplyResult>('/api/v1/console/catalog/promotions/discount-apply', {
    method: 'POST',
    headers,
    body: JSON.stringify(body),
  })
}

export function revertBulkDiscount(headers: CsrfHeaders, body: BulkDiscountRevertRequest) {
  return requestJson<BulkDiscountRevertResult>('/api/v1/console/catalog/promotions/discount-revert', {
    method: 'POST',
    headers,
    body: JSON.stringify(body),
  })
}
