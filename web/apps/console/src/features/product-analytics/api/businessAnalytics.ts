import { apiFetch } from '@/shared/api/client'
import { csrfHeader, forgetCsrf } from '@/shared/api/csrf'

export type Totals = {
  gross: number
  returns: number
  net: number
  profit: number | null
  coverage: number | null
  documents: number
}
export type Option = { value: string; label: string }
type Group = Totals & { id: string }
export type Paged<T> = { rows: T[]; total: number; page: number; pageSize?: number }
export type BusinessReport = {
  asOf: string
  start: string
  end: string
  summary: Omit<Totals, 'gross' | 'returns' | 'net'> & {
    gross: number | null
    returns: number | null
    net: number | null
  }
  previous: Totals | null
  months: { month: string; current: Totals | null; previous: Totals | null }[]
  heatmap: { category: string; months: (number | null)[]; years: number; indices: (number | null)[] }[]
  products: Paged<
    Group & { name: string; sku: string; unit: string; sold: number; returned: number; price: number | null }
  >
  contributions: { store: Group[]; category: Group[] }
  coverage: (Totals & { year: string; store: string; months: number; expected?: number; mismatches: number })[]
  diagnostics: Record<string, number>
  options: { org: Option[]; store: Option[]; category: Option[]; years: string[] }
}
export type Policy = {
  revision: number
  lead: number
  review: number
  safety: number
  confirmed: string
  deliveries: { day: string; qty: number }[]
}
export type Series = {
  kind: string
  org: string
  store: string
  product: string | null
  code?: string | null
  sku?: string | null
  category: string
  name: string
  unit: string
  model: string | null
  reason: string | null
  wape: number | null
  baselineWape?: number | null
  bias: number | null
  folds: number
  seasonFolds?: number
  staleWeeks?: number
  history: (number | null)[]
  weeks: { value: number; low: number; high: number }[]
  stockoutWeeks: number
  policy?: Policy | null
  purchase?: {
    order: number | null
    available: number | null
    incoming: number | null
    stockout: string | null
    reason: string | null
  }
}
export type Projection = Paged<Series> & {
  asOf: string; start: string; version: string
  options: Pick<BusinessReport['options'], 'org' | 'store' | 'category'>
  coverage?: { ready: number; regression: number; intermittent: number }
}
export type DocumentRow = {
  id: string
  day: string
  origin: string
  number: string
  selected: number
  recorded: number | null
  difference: number | null
  invalid: number
}
export type Run = { state: string; updated: string | null; error: string | null; version: string; policiesWritable: boolean }

export type YoyWindowMode = 'ytd' | 'full' | 'quarter' | 'months'
export type YoyMetric = 'net' | 'profit' | 'qty'
export type YoyTrend = 'all' | 'growing' | 'falling' | 'new' | 'lost'
export type YoyDeltaStatus = 'growing' | 'falling' | 'new' | 'lost' | 'flat'
export type YoySortKey =
  | 'compare_desc'
  | 'compare_asc'
  | 'base_desc'
  | 'delta_desc'
  | 'delta_asc'
  | 'delta_pct_desc'
  | 'delta_pct_asc'
  | 'name_asc'
  | 'name_desc'
  | 'total_desc'

export type YoyYearCell = {
  net: number
  gross: number
  returns: number
  profit: number | null
  coverage: number | null
  margin: number | null
  qty: number | null
  soldQty: number | null
  returnedQty: number | null
  avgPrice: number | null
  lines: number
}

export type YoyDelta = {
  netAbs: number | null
  netPct: number | null
  profitAbs: number | null
  profitPct: number | null
  qtyAbs: number | null
  qtyPct: number | null
  avgPriceAbs: number | null
  avgPricePct: number | null
  marginDiff: number | null
  status: YoyDeltaStatus
}

export type YoyOrigin = '' | 'accounting' | 'web'
export type YoyGroupBy = 'category' | 'brand'

export type YoyNodePairCounts = {
  new: number
  lost: number
  growing: number
  falling: number
  stockoutFalling: number
}

export type YoySummaryPairStats = {
  activeBase: number
  activeCompare: number
  newCount: number
  lostCount: number
  stockoutFallingCount: number
  priceUpQtyDownCount?: number
}

export type YoyProductRow = {
  id: string
  catalogId: string | null
  name: string
  sku: string
  brand: string
  unit: string
  category: string
  stock: number | null
  byYear: Record<string, YoyYearCell>
  delta: YoyDelta
}

export type YoyCategoryNode = {
  id: string
  name: string
  depth: number
  skuCount: number
  directSkuCount: number
  childCount: number
  unit: string
  mixedUnits: boolean
  byYear: Record<string, YoyYearCell>
  delta: YoyDelta
  skuPairCounts?: Record<string, YoyNodePairCounts>
  directByYear?: Record<string, YoyYearCell>
  directDelta?: YoyDelta
  directUnit?: string
  directMixedUnits?: boolean
  children: YoyCategoryNode[]
  matchedProducts?: YoyProductRow[]
  matchedProductsTotal?: number
}

export type YoyHighlightGroup = {
  id: string
  name: string
  deltaAbs: number
  deltaPct: number | null
  compareValue: number
}

export type YoyTreeResponse = {
  asOf: string
  window: YoyWindowMode
  windowLabel: string
  quarter: number | null
  fromMonth: number
  toMonth: number
  years: string[]
  partialYear: string | null
  unstartedYear?: string | null
  baseYear: string | null
  compareYear: string | null
  metric: YoyMetric
  trend: YoyTrend
  sort: YoySortKey
  groupBy?: YoyGroupBy
  search: string
  stockout?: boolean
  priceUpQtyDown?: boolean
  summary: {
    byYear: Record<string, YoyYearCell>
    delta: YoyDelta
    mixedUnits: boolean
    unit: string
    topGrowing: YoyHighlightGroup | null
    topFalling: YoyHighlightGroup | null
    activeSkusCompare: number
    activeSkusBase: number
    newSkusCount: number
    lostSkusCount: number
    stockoutFallingCount?: number
    priceUpQtyDownCount?: number
    skuCountByYear?: Record<string, number>
    skuPairStats?: Record<string, YoySummaryPairStats>
    totalGroups: number
  }
  nodes: YoyCategoryNode[]
  options: { org: Option[]; store: Option[]; brand?: Option[]; origin?: Option[]; years: string[] }
}

export type YoyProductsResponse = Paged<YoyProductRow> & {
  category: string
  categoryName: string
  scope: 'direct' | 'subtree'
  years: string[]
  baseYear: string | null
  compareYear: string | null
  window: YoyWindowMode
  quarter: number | null
  fromMonth: number
  toMonth: number
  totalPages: number
}

export type YoyProductMonthRow = {
  month: number
  label: string
  fullLabel: string
  byYear: Record<string, YoyYearCell>
  delta: YoyDelta
}

export type YoyProductMonthsResponse = {
  asOf: string
  product: {
    id: string
    catalogId: string | null
    name: string
    sku: string
    brand: string
    unit: string
    mixedUnits: boolean
    category: string
    categoryPath: string
    stock: number | null
  }
  years: string[]
  baseYear: string | null
  compareYear: string | null
  totalsByYear: Record<string, YoyYearCell>
  delta: YoyDelta
  months: YoyProductMonthRow[]
}

export type YoyCategoryMonthsResponse = {
  asOf: string
  category: {
    id: string
    name: string
    categoryPath: string
    scope: 'direct' | 'subtree'
    skuCount: number
    unit: string
    mixedUnits: boolean
  }
  years: string[]
  baseYear: string | null
  compareYear: string | null
  totalsByYear: Record<string, YoyYearCell>
  delta: YoyDelta
  months: YoyProductMonthRow[]
}

export { readBusiness } from '@/shared/api/readBusiness'

export async function writeBusiness(op: 'refresh' | 'policy', body?: object) {
  const send = async () =>
    apiFetch('/api/v1/console/business-analytics/' + op, {
      method: op === 'refresh' ? 'POST' : 'PUT',
      headers: { ...(await csrfHeader()), 'Content-Type': 'application/json' },
      body: body ? JSON.stringify(body) : undefined,
    })
  let response = await send()
  if (
    response.status === 400 &&
    (
      await response
        .clone()
        .json()
        .catch(() => null)
    )?.code === 'auth.csrf_invalid'
  ) {
    forgetCsrf()
    response = await send()
  }
  if (!response.ok) throw new Error((await response.json().catch(() => null))?.title ?? 'Не вдалося виконати операцію')
}
