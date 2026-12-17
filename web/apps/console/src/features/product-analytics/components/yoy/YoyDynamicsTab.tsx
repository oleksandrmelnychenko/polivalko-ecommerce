import { SupplierFilter } from '@/shared/ui/SupplierFilter'
import { Button, CloseButton, Loader, Menu, Popover, SegmentedControl, Select, TextInput, Tooltip } from '@mantine/core'
import {
  IconAdjustmentsHorizontal,
  IconAlertTriangle,
  IconChevronDown,
  IconChevronsDown,
  IconChevronsUp,
  IconDownload,
  IconFileSpreadsheet,
  IconRefresh,
  IconSearch,
  IconTrendingUp,
} from '@tabler/icons-react'
import { memo, useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { kyivDay } from '@/shared/lib/kyivTime'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { MetricLabel } from '@/shared/ui/MetricCard'
import {
  readBusiness,
  type YoyCategoryMonthsResponse,
  type YoyCategoryNode,
  type YoyGroupBy,
  type YoyMetric,
  type YoyOrigin,
  type YoyProductMonthsResponse,
  type YoyProductRow,
  type YoyProductsResponse,
  type YoySortKey,
  type YoyTreeResponse,
  type YoyTrend,
  type YoyWindowMode,
} from '../../api/businessAnalytics'
import { YoyContributionBridge } from './YoyContributionBridge'
import { YoyKpiStrip } from './YoyKpiStrip'
import { YoyMonthStrip } from './YoyMonthStrip'
import {
  YoyTreeTable,
  type LoadedCategoryMonths,
  type LoadedCategoryProducts,
  type LoadedProductMonths,
} from './YoyTreeTable'
import {
  buildYoyCsv,
  computeClientDelta,
  downloadYoyCsv,
  sanitizeMonthParam,
  sanitizeQuarterParam,
  transformTreeForView,
  YOY_QUARTER_OPTIONS,
  type MonthStripAction,
} from './yoyUtils'
import './yoy-dynamics.css'

const VALID_WINDOWS = new Set<string>(['ytd', 'full', 'quarter', 'months'])
const VALID_METRICS = new Set<string>(['net', 'profit', 'qty'])
const VALID_TRENDS = new Set<string>(['all', 'growing', 'falling', 'new', 'lost'])
const VALID_ORIGINS = new Set<string>(['accounting', 'web'])
const VALID_SORTS = new Set<string>([
  'compare_desc',
  'compare_asc',
  'base_desc',
  'delta_desc',
  'delta_asc',
  'delta_pct_desc',
  'delta_pct_asc',
  'name_asc',
  'name_desc',
  'total_desc',
])

const TREND_OPTIONS: { value: YoyTrend; label: string }[] = [
  { value: 'all', label: 'Усі' },
  { value: 'growing', label: 'Зростання' },
  { value: 'falling', label: 'Падіння' },
  { value: 'new', label: 'Нові' },
  { value: 'lost', label: 'Без продажів' },
]

const MAX_CLIENT_CACHE_ENTRIES = 48
const PRODUCT_PAGE_SIZE = 200
const EMPTY_SET: ReadonlySet<string> = new Set()

function setLruEntry<V>(prev: Map<string, V>, key: string, value: V, maxEntries = MAX_CLIENT_CACHE_ENTRIES): Map<string, V> {
  const next = new Map(prev)
  next.delete(key)
  next.set(key, value)
  while (next.size > maxEntries) {
    const oldest = next.keys().next().value
    if (oldest === undefined) break
    next.delete(oldest)
  }
  return next
}

function dedupeProductRows(existing: YoyProductRow[], incoming: YoyProductRow[]): YoyProductRow[] {
  const seen = new Set<string>()
  const merged: YoyProductRow[] = []
  for (const row of existing) {
    const k = `${row.id}\0${row.unit}`
    if (!seen.has(k)) {
      seen.add(k)
      merged.push(row)
    }
  }
  for (const row of incoming) {
    const k = `${row.id}\0${row.unit}`
    if (!seen.has(k)) {
      seen.add(k)
      merged.push(row)
    }
  }
  return merged
}

function collectAutoExpandIds(nodes: YoyCategoryNode[]): Set<string> {
  const ids = new Set<string>()
  const walk = (node: YoyCategoryNode): boolean => {
    let shouldOpen = Boolean(node.matchedProducts && node.matchedProducts.length > 0)
    for (const child of node.children) {
      if (walk(child)) shouldOpen = true
    }
    if (shouldOpen) ids.add(node.id)
    return shouldOpen
  }
  for (const root of nodes) walk(root)
  return ids
}

function collectExpandableGroupIds(nodes: YoyCategoryNode[]): Set<string> {
  const ids = new Set<string>()
  const walk = (node: YoyCategoryNode) => {
    if (node.children.length > 0) {
      ids.add(node.id)
      for (const child of node.children) walk(child)
    }
  }
  for (const root of nodes) walk(root)
  return ids
}

function collectVisibleExpandedProductCategories(
  nodes: YoyCategoryNode[],
  expandedNodes: ReadonlySet<string>,
  searchActive: boolean,
): string[] {
  const ids: string[] = []
  const walk = (node: YoyCategoryNode) => {
    if (!expandedNodes.has(node.id)) return
    const hasChildren = node.children.length > 0
    if (hasChildren) {
      for (const child of node.children) walk(child)
      if (node.directSkuCount > 0 && !(searchActive && node.matchedProducts) && expandedNodes.has(`direct:${node.id}`)) {
        ids.push(node.id)
      }
    } else if (node.directSkuCount > 0 && !(searchActive && node.matchedProducts)) {
      ids.push(node.id)
    }
  }
  for (const root of nodes) walk(root)
  return ids
}

function collectAllCategoryIdsWithDirectProducts(nodes: YoyCategoryNode[]): string[] {
  const ids: string[] = []
  const walk = (node: YoyCategoryNode) => {
    const truncatedInline = Boolean(
      node.matchedProducts && node.matchedProductsTotal && node.matchedProductsTotal > node.matchedProducts.length,
    )
    if (node.directSkuCount > 0 && (!node.matchedProducts || truncatedInline)) {
      ids.push(node.id)
    }
    for (const child of node.children) walk(child)
  }
  for (const root of nodes) walk(root)
  return ids
}

function collectMegaCategoryIds(nodes: YoyCategoryNode[]): Set<string> {
  const ids = new Set<string>()
  const walk = (node: YoyCategoryNode) => {
    if (node.directSkuCount > PRODUCT_PAGE_SIZE) ids.add(node.id)
    for (const child of node.children) walk(child)
  }
  for (const root of nodes) walk(root)
  return ids
}

const YoySearchInput = memo(function YoySearchInput({
  value,
  onCommit,
}: {
  value: string
  onCommit: (next: string) => void
}) {
  const searchBox = useDebouncedSearch(value, (val) => onCommit(val.trim()), 300)
  return (
    <TextInput
      className="yoy-search-input"
      size="xs"
      radius="xl"
      aria-label="Пошук категорії, товару, артикула чи бренду"
      placeholder="Пошук категорії, товару, артикула або бренду…"
      maxLength={120}
      leftSection={<IconSearch size={14} stroke={1.8} />}
      rightSection={
        searchBox.text ? (
          <CloseButton size="xs" aria-label="Очистити пошук" onClick={searchBox.clear} />
        ) : null
      }
      value={searchBox.text}
      onChange={(e) => searchBox.changeText(e.currentTarget.value)}
      onKeyDown={(e) => {
        if (e.key === 'Enter') searchBox.flush()
      }}
    />
  )
})

export function YoyDynamicsTab({
  refreshNonce = 0,
  sectionSelect,
}: {
  refreshNonce?: number
  sectionSelect?: ReactNode
}) {
  const [params, setParams] = useSearchParams()
  const [fullCsvLoading, setFullCsvLoading] = useState(false)
  const [csvError, setCsvError] = useState<string | null>(null)
  const [searchResetNonce, setSearchResetNonce] = useState(0)

  // Sanitized server-scope parameters (prevents malformed URLs from locking user on HTTP 400)
  const rawWindow = (params.get('window') ?? 'ytd').toLowerCase()
  const windowMode: YoyWindowMode = VALID_WINDOWS.has(rawWindow) ? (rawWindow as YoyWindowMode) : 'ytd'
  const quarter = sanitizeQuarterParam(params.get('quarter'), '1')
  const rawFromMonth = sanitizeMonthParam(params.get('fromMonth'), '3')
  const rawToMonth = sanitizeMonthParam(params.get('toMonth'), String(Math.max(Number(rawFromMonth), 5)))
  const fromMonth = Number(rawFromMonth) <= Number(rawToMonth) ? rawFromMonth : rawToMonth
  const toMonth = Number(rawFromMonth) <= Number(rawToMonth) ? rawToMonth : rawFromMonth
  const [filtersOpen, setFiltersOpen] = useState(false)
  const org = params.get('org') ?? ''
  const store = params.get('store') ?? ''
  const brand = params.get('brand') ?? ''
  const rawOrigin = (params.get('origin') ?? '').toLowerCase()
  const origin: YoyOrigin = VALID_ORIGINS.has(rawOrigin) ? (rawOrigin as YoyOrigin) : ''
  const groupBy: YoyGroupBy = params.get('groupBy') === 'brand' ? 'brand' : 'category'
  const stockoutOnly = params.get('stockout') === '1'
  const priceUpQtyDownOnly = params.get('priceUpQtyDown') === '1'
  const searchParam = params.get('search') ?? ''

  // Client-side instant view controls (0ms — zero refetch on change when stockout is off)
  const rawMetric = (params.get('metric') ?? 'net').toLowerCase()
  const metric: YoyMetric = VALID_METRICS.has(rawMetric) ? (rawMetric as YoyMetric) : 'net'
  const rawTrend = (params.get('trend') ?? 'all').toLowerCase()
  const trend: YoyTrend = VALID_TRENDS.has(rawTrend) ? (rawTrend as YoyTrend) : 'all'
  const rawSort = (params.get('sort') ?? 'compare_desc').toLowerCase()
  const sort: YoySortKey = VALID_SORTS.has(rawSort) ? (rawSort as YoySortKey) : 'compare_desc'
  const showMixColumns = params.get('mix') === '1'
  const requestedBaseYear = params.get('baseYear') ?? ''
  const supplier = params.get('supplier') ?? ''
  const requestedCompareYear = params.get('compareYear') ?? ''

  const updateParams = useCallback(
    (patch: Record<string, string>) => {
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev)
          for (const [k, v] of Object.entries(patch)) {
            if (v) next.set(k, v)
            else next.delete(k)
          }
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )

  const handleSearchCommit = useCallback(
    (val: string) => updateParams({ search: val }),
    [updateParams],
  )

  const handleMonthStripAction = useCallback(
    (action: MonthStripAction) => {
      if (action.kind === 'ytd') {
        updateParams({ window: '', quarter: '', fromMonth: '', toMonth: '' })
      } else if (action.kind === 'full') {
        updateParams({ window: 'full', quarter: '', fromMonth: '', toMonth: '' })
      } else {
        updateParams({
          window: 'months',
          fromMonth: String(action.fromMonth),
          toMonth: String(action.toMonth),
          quarter: '',
        })
      }
    },
    [updateParams],
  )

  // Server query includes period + dimension filters + search (+ year pair when stockout=1 filters by falling YoY)
  const serverParams = useMemo(() => {
    const p = new URLSearchParams()
    if (supplier) {
      p.set('supplier', supplier)
      if (requestedCompareYear) p.set('compareYear', requestedCompareYear)
    }
    p.set('window', windowMode)
    if (windowMode === 'quarter') p.set('quarter', quarter)
    if (windowMode === 'months') {
      p.set('fromMonth', fromMonth)
      p.set('toMonth', toMonth)
    }
    if (org) p.set('org', org)
    if (store) p.set('store', store)
    if (brand) p.set('brand', brand)
    if (origin) p.set('origin', origin)
    if (groupBy === 'brand') p.set('groupBy', 'brand')
    if (stockoutOnly) {
      p.set('stockout', '1')
      p.set('metric', metric)
      if (requestedBaseYear) p.set('baseYear', requestedBaseYear)
      if (requestedCompareYear) p.set('compareYear', requestedCompareYear)
    }
    if (priceUpQtyDownOnly) {
      p.set('priceUpQtyDown', '1')
      if (requestedBaseYear) p.set('baseYear', requestedBaseYear)
      if (requestedCompareYear) p.set('compareYear', requestedCompareYear)
    }
    if (searchParam) p.set('search', searchParam)
    return p.toString()
  }, [brand, fromMonth, groupBy, metric, org, origin, supplier, priceUpQtyDownOnly, quarter, requestedBaseYear, requestedCompareYear, searchParam, stockoutOnly, store, toMonth, windowMode])

  const todayKey = useMemo(() => kyivDay(new Date()), [])
  const productScopeKey = `${serverParams}|${refreshNonce}`
  const monthsScopeKey = supplier ? productScopeKey : `${org}|${store}|${brand}|${origin}|${refreshNonce}`
  const searchScopeKey = `${groupBy}|${searchParam.trim()}|${refreshNonce}`

  const treeQuery = useApiQuery(
    `ba-yoy:${productScopeKey}|${todayKey}`,
    (signal) => readBusiness<YoyTreeResponse>('yoy', serverParams, signal),
    {
      keepPrevious: false,
      staleTime: 180_000,
    },
  )

  const treeData = treeQuery.status === 'error' || treeQuery.status === 'forbidden' ? undefined : treeQuery.data

  const years = useMemo(() => treeData?.years ?? [], [treeData?.years])
  const compareYear = useMemo(() => {
    if (years.length === 0) return null
    if (requestedCompareYear && years.includes(requestedCompareYear)) return requestedCompareYear
    return treeData?.compareYear ?? years[years.length - 1]
  }, [requestedCompareYear, treeData?.compareYear, years])

  const baseYear = useMemo(() => {
    if (years.length < 2 || !compareYear) return null
    if (requestedBaseYear && years.includes(requestedBaseYear) && requestedBaseYear !== compareYear) {
      return requestedBaseYear
    }
    const idx = years.indexOf(compareYear)
    return idx > 0 ? years[idx - 1] : null
  }, [compareYear, requestedBaseYear, years])

  const rawAsOfMonth = treeData?.asOf ? Number(treeData.asOf.slice(5, 7)) : Number(todayKey.slice(5, 7))
  const asOfMonth = Number.isFinite(rawAsOfMonth) && rawAsOfMonth >= 1 && rawAsOfMonth <= 12 ? rawAsOfMonth : 12

  const viewNodes = useMemo(
    () =>
      treeData
        ? transformTreeForView(treeData.nodes, { baseYear, compareYear, metric, trend, sort })
        : [],
    [baseYear, compareYear, metric, sort, treeData, trend],
  )

  const kpiRoots = useMemo(
    () =>
      treeData
        ? transformTreeForView(treeData.nodes, { baseYear, compareYear, metric, trend: 'all', sort: 'compare_desc' })
        : [],
    [baseYear, compareYear, metric, treeData],
  )

  const grandByYear = useMemo(() => treeData?.summary.byYear ?? {}, [treeData?.summary.byYear])
  const grandDelta = useMemo(
    () => computeClientDelta(grandByYear, baseYear, compareYear, metric),
    [baseYear, compareYear, grandByYear, metric],
  )

  const autoExpandedNodes = useMemo(
    () => (searchParam.trim() && treeData ? collectAutoExpandIds(treeData.nodes) : EMPTY_SET),
    [searchParam, treeData],
  )

  const [nodeToggleState, setNodeToggleState] = useState<{
    scope: string
    toggled: Set<string>
    overrideAll: Set<string> | null
  }>(() => ({ scope: '', toggled: new Set(), overrideAll: null }))
  const [expandedCatChartsState, setExpandedCatChartsState] = useState<{ scope: string; ids: Set<string> }>(() => ({
    scope: '',
    ids: new Set(),
  }))
  const [expandedProductsState, setExpandedProductsState] = useState<{ scope: string; keys: Set<string> }>(() => ({
    scope: '',
    keys: new Set(),
  }))
  const [highlightState, setHighlightState] = useState<{ scope: string; id: string | null }>(() => ({
    scope: '',
    id: null,
  }))

  const [allProductsCache, setAllProductsCache] = useState<Map<string, LoadedCategoryProducts>>(() => new Map())
  const [allMonthsCache, setAllMonthsCache] = useState<Map<string, LoadedProductMonths>>(() => new Map())
  const [allCatMonthsCache, setAllCatMonthsCache] = useState<Map<string, LoadedCategoryMonths>>(() => new Map())

  const inflightProductsRef = useRef<Set<string>>(new Set())
  const inflightMonthsRef = useRef<Set<string>>(new Set())
  const inflightCatMonthsRef = useRef<Set<string>>(new Set())
  const expandedProductMetaRef = useRef<Map<string, YoyProductRow>>(new Map())

  const expandedNodes = useMemo(() => {
    if (nodeToggleState.scope !== searchScopeKey) return new Set(autoExpandedNodes)
    if (nodeToggleState.overrideAll !== null) return nodeToggleState.overrideAll
    const next = new Set(autoExpandedNodes)
    for (const id of nodeToggleState.toggled) {
      if (next.has(id)) next.delete(id)
      else next.add(id)
    }
    return next
  }, [autoExpandedNodes, nodeToggleState, searchScopeKey])

  const expandedCategoryCharts: ReadonlySet<string> =
    expandedCatChartsState.scope === searchScopeKey ? expandedCatChartsState.ids : EMPTY_SET
  const expandedProducts: ReadonlySet<string> =
    expandedProductsState.scope === searchScopeKey ? expandedProductsState.keys : EMPTY_SET
  const highlightedNodeId = highlightState.scope === productScopeKey ? highlightState.id : null

  const megaCategoryIds = useMemo(
    () => (treeData ? collectMegaCategoryIds(treeData.nodes) : EMPTY_SET),
    [treeData],
  )
  const viewFilterKey = `${baseYear ?? ''}|${compareYear ?? ''}|${metric}|${trend}|${sort}`
  const categoryCacheKey = useCallback(
    (categoryId: string) =>
      megaCategoryIds.has(categoryId)
        ? `${productScopeKey}|${viewFilterKey}\0${categoryId}`
        : `${productScopeKey}\0${categoryId}`,
    [megaCategoryIds, productScopeKey, viewFilterKey],
  )

  const productsCache = useMemo(() => {
    const stdPrefix = `${productScopeKey}\0`
    const megaPrefix = `${productScopeKey}|${viewFilterKey}\0`
    const scoped = new Map<string, LoadedCategoryProducts>()
    for (const [k, v] of allProductsCache.entries()) {
      if (k.startsWith(stdPrefix)) {
        const cid = k.slice(stdPrefix.length)
        if (!megaCategoryIds.has(cid)) scoped.set(cid, v)
      } else if (k.startsWith(megaPrefix)) {
        const cid = k.slice(megaPrefix.length)
        if (megaCategoryIds.has(cid)) scoped.set(cid, v)
      }
    }
    return scoped
  }, [allProductsCache, megaCategoryIds, productScopeKey, viewFilterKey])

  const monthsCache = useMemo(() => {
    const prefix = `${monthsScopeKey}\0`
    const scoped = new Map<string, LoadedProductMonths>()
    for (const [k, v] of allMonthsCache.entries()) {
      if (k.startsWith(prefix)) scoped.set(k.slice(prefix.length), v)
    }
    return scoped
  }, [allMonthsCache, monthsScopeKey])

  const categoryMonthsCache = useMemo(() => {
    const prefix = `${monthsScopeKey}\0`
    const scoped = new Map<string, LoadedCategoryMonths>()
    for (const [k, v] of allCatMonthsCache.entries()) {
      if (k.startsWith(prefix)) scoped.set(k.slice(prefix.length), v)
    }
    return scoped
  }, [allCatMonthsCache, monthsScopeKey])

  const setExpandedOverride = useCallback(
    (nextSet: Set<string>) => {
      setNodeToggleState({ scope: searchScopeKey, toggled: new Set(), overrideAll: nextSet })
    },
    [searchScopeKey],
  )

  const toggleNodeId = useCallback(
    (id: string) => {
      setNodeToggleState((prev) => {
        if (prev.scope !== searchScopeKey) {
          return { scope: searchScopeKey, toggled: new Set([id]), overrideAll: null }
        }
        if (prev.overrideAll !== null) {
          const next = new Set(prev.overrideAll)
          if (next.has(id)) next.delete(id)
          else next.add(id)
          return { scope: searchScopeKey, toggled: new Set(), overrideAll: next }
        }
        const nextToggled = new Set(prev.toggled)
        if (nextToggled.has(id)) nextToggled.delete(id)
        else nextToggled.add(id)
        return { scope: searchScopeKey, toggled: nextToggled, overrideAll: null }
      })
    },
    [searchScopeKey],
  )

  const buildProductsQuery = useCallback(
    (categoryId: string, pageNum: number, scope: 'direct' | 'subtree' = 'direct', useServerViewFilters = false) => {
      const q = new URLSearchParams()
      q.set('category', categoryId)
      q.set('scope', scope)
      if (supplier) q.set('supplier', supplier)
      q.set('window', windowMode)
      if (windowMode === 'quarter') q.set('quarter', quarter)
      if (windowMode === 'months') {
        q.set('fromMonth', fromMonth)
        q.set('toMonth', toMonth)
      }
      if (org) q.set('org', org)
      if (store) q.set('store', store)
      if (brand) q.set('brand', brand)
      if (origin) q.set('origin', origin)
      if (stockoutOnly) q.set('stockout', '1')
      if (priceUpQtyDownOnly) q.set('priceUpQtyDown', '1')
      if (searchParam.trim()) q.set('search', searchParam.trim())
      if (baseYear) q.set('baseYear', baseYear)
      if (compareYear) q.set('compareYear', compareYear)
      if (useServerViewFilters) {
        q.set('metric', metric)
        q.set('trend', trend)
        q.set('sort', sort)
      }
      q.set('page', String(pageNum))
      q.set('pageSize', String(PRODUCT_PAGE_SIZE))
      return q.toString()
    },
    [baseYear, brand, compareYear, fromMonth, metric, org, origin, supplier, priceUpQtyDownOnly, quarter, searchParam, sort, stockoutOnly, store, toMonth, trend, windowMode],
  )

  const fetchCategoryProducts = useCallback(
    async (categoryId: string, pageNum: number, append: boolean, signal?: AbortSignal, setPendingSync = true) => {
      const isMega = megaCategoryIds.has(categoryId)
      const cacheKey = categoryCacheKey(categoryId)
      const inflightKey = `${cacheKey}:${pageNum}`
      if (inflightProductsRef.current.has(inflightKey)) return
      inflightProductsRef.current.add(inflightKey)

      if (setPendingSync) {
        setAllProductsCache((prev) => {
          const existing = prev.get(cacheKey)
          return setLruEntry(prev, cacheKey, {
            rows: existing?.rows ?? [],
            total: existing?.total ?? 0,
            page: existing?.page ?? 0,
            totalPages: existing?.totalPages ?? 1,
            loading: true,
            error: null,
            serverFiltered: isMega,
          })
        })
      }

      try {
        const qs = buildProductsQuery(categoryId, pageNum, 'direct', isMega)
        const res = await readBusiness<YoyProductsResponse>('yoy-products', qs, signal)
        if (signal?.aborted) return
        if (!res.data) {
          setAllProductsCache((prev) => {
            const existing = prev.get(cacheKey)
            return setLruEntry(prev, cacheKey, {
              rows: existing?.rows ?? [],
              total: existing?.total ?? 0,
              page: existing?.page ?? 0,
              totalPages: existing?.totalPages ?? 1,
              loading: false,
              error: 'Не вдалося завантажити товари вибраного розділу.',
              serverFiltered: isMega,
            })
          })
          return
        }
        const payload = res.data
        setAllProductsCache((prev) => {
          const existing = prev.get(cacheKey)
          const mergedRows = append && existing ? dedupeProductRows(existing.rows, payload.rows) : payload.rows
          return setLruEntry(prev, cacheKey, {
            rows: mergedRows,
            total: payload.total,
            page: payload.page,
            totalPages: payload.totalPages,
            loading: false,
            error: null,
            serverFiltered: isMega || payload.total > PRODUCT_PAGE_SIZE,
          })
        })
      } catch {
        if (signal?.aborted) return
        setAllProductsCache((prev) => {
          const existing = prev.get(cacheKey)
          return setLruEntry(prev, cacheKey, {
            rows: existing?.rows ?? [],
            total: existing?.total ?? 0,
            page: existing?.page ?? 0,
            totalPages: existing?.totalPages ?? 1,
            loading: false,
            error: 'Помилка мережі під час завантаження товарів.',
            serverFiltered: isMega,
          })
        })
      } finally {
        inflightProductsRef.current.delete(inflightKey)
      }
    },
    [buildProductsQuery, categoryCacheKey, megaCategoryIds],
  )

  const fetchProductMonths = useCallback(
    async (productId: string, productUnit: string, signal?: AbortSignal, setPendingSync = true) => {
      const pKey = `${productId}\0${productUnit}`
      const cacheKey = `${monthsScopeKey}\0${pKey}`
      if (inflightMonthsRef.current.has(cacheKey)) return
      inflightMonthsRef.current.add(cacheKey)

      if (setPendingSync) {
        setAllMonthsCache((prev) =>
          setLruEntry(prev, cacheKey, { data: prev.get(cacheKey)?.data, loading: true, error: null }),
        )
      }

      const q = new URLSearchParams()
      q.set('product', productId)
      if (productUnit) q.set('unit', productUnit)
      if (org) q.set('org', org)
      if (store) q.set('store', store)
      if (brand) q.set('brand', brand)
      if (origin) q.set('origin', origin)
      if (supplier) {
        q.set('supplier', supplier)
        q.set('window', windowMode)
        if (windowMode === 'quarter') q.set('quarter', quarter)
        if (windowMode === 'months') {
          q.set('fromMonth', fromMonth)
          q.set('toMonth', toMonth)
        }
      }
      if (baseYear) q.set('baseYear', baseYear)
      if (compareYear) q.set('compareYear', compareYear)

      try {
        const res = await readBusiness<YoyProductMonthsResponse>('yoy-product-months', q.toString(), signal)
        if (signal?.aborted) return
        if (!res.data) {
          setAllMonthsCache((prev) =>
            setLruEntry(prev, cacheKey, {
              data: prev.get(cacheKey)?.data,
              loading: false,
              error: 'Не вдалося завантажити помісячну історію товару.',
            }),
          )
          return
        }
        setAllMonthsCache((prev) => setLruEntry(prev, cacheKey, { data: res.data, loading: false, error: null }))
      } catch {
        if (signal?.aborted) return
        setAllMonthsCache((prev) =>
          setLruEntry(prev, cacheKey, {
            data: prev.get(cacheKey)?.data,
            loading: false,
            error: 'Помилка мережі під час завантаження помісячної історії.',
          }),
        )
      } finally {
        inflightMonthsRef.current.delete(cacheKey)
      }
    },
    [baseYear, brand, compareYear, monthsScopeKey, org, origin, store, supplier, windowMode, quarter, fromMonth, toMonth],
  )

  const fetchCategoryMonths = useCallback(
    async (categoryId: string, signal?: AbortSignal, setPendingSync = true) => {
      const cacheKey = `${monthsScopeKey}\0${categoryId}`
      if (inflightCatMonthsRef.current.has(cacheKey)) return
      inflightCatMonthsRef.current.add(cacheKey)

      if (setPendingSync) {
        setAllCatMonthsCache((prev) =>
          setLruEntry(prev, cacheKey, { data: prev.get(cacheKey)?.data, loading: true, error: null }),
        )
      }

      const q = new URLSearchParams()
      q.set('category', categoryId)
      q.set('scope', 'subtree')
      if (org) q.set('org', org)
      if (store) q.set('store', store)
      if (brand) q.set('brand', brand)
      if (origin) q.set('origin', origin)
      if (supplier) {
        q.set('supplier', supplier)
        q.set('window', windowMode)
        if (windowMode === 'quarter') q.set('quarter', quarter)
        if (windowMode === 'months') {
          q.set('fromMonth', fromMonth)
          q.set('toMonth', toMonth)
        }
      }
      if (baseYear) q.set('baseYear', baseYear)
      if (compareYear) q.set('compareYear', compareYear)

      try {
        const res = await readBusiness<YoyCategoryMonthsResponse>('yoy-category-months', q.toString(), signal)
        if (signal?.aborted) return
        if (!res.data) {
          setAllCatMonthsCache((prev) =>
            setLruEntry(prev, cacheKey, {
              data: prev.get(cacheKey)?.data,
              loading: false,
              error: 'Не вдалося завантажити помісячну динаміку вибраного розділу.',
            }),
          )
          return
        }
        setAllCatMonthsCache((prev) => setLruEntry(prev, cacheKey, { data: res.data, loading: false, error: null }))
      } catch {
        if (signal?.aborted) return
        setAllCatMonthsCache((prev) =>
          setLruEntry(prev, cacheKey, {
            data: prev.get(cacheKey)?.data,
            loading: false,
            error: 'Помилка мережі під час завантаження помісячної динаміки.',
          }),
        )
      } finally {
        inflightCatMonthsRef.current.delete(cacheKey)
      }
    },
    [baseYear, brand, compareYear, monthsScopeKey, org, origin, store, supplier, windowMode, quarter, fromMonth, toMonth],
  )

  // Auto-refetch visible expanded leaf categories / direct buckets when scope changes (fixes stuck spinners!)
  useEffect(() => {
    if (!treeData || expandedNodes.size === 0) return undefined
    const missing = collectVisibleExpandedProductCategories(viewNodes, expandedNodes, Boolean(searchParam.trim())).filter(
      (cid) => !productsCache.has(cid),
    )
    if (missing.length === 0) return undefined
    const controller = new AbortController()
    void Promise.resolve().then(() => {
      if (controller.signal.aborted) return
      for (const cid of missing) {
        void fetchCategoryProducts(cid, 1, false, controller.signal, false)
      }
    })
    return () => controller.abort()
  }, [expandedNodes, fetchCategoryProducts, productsCache, searchParam, treeData, viewNodes])

  // Auto-refetch visible expanded product monthly panels and category charts when scope changes (fixes blank panels!)
  useEffect(() => {
    if (!treeData) return undefined
    const missingProducts = Array.from(expandedProducts).filter((pKey) => !monthsCache.has(pKey))
    const missingCats = Array.from(expandedCategoryCharts).filter((cid) => !categoryMonthsCache.has(cid))
    if (missingProducts.length === 0 && missingCats.length === 0) return undefined
    const controller = new AbortController()
    void Promise.resolve().then(() => {
      if (controller.signal.aborted) return
      for (const pKey of missingProducts) {
        const sep = pKey.indexOf('\0')
        const pid = sep >= 0 ? pKey.slice(0, sep) : pKey
        const unit = sep >= 0 ? pKey.slice(sep + 1) : ''
        void fetchProductMonths(pid, unit, controller.signal, false)
      }
      for (const cid of missingCats) {
        void fetchCategoryMonths(cid, controller.signal, false)
      }
    })
    return () => controller.abort()
  }, [categoryMonthsCache, expandedCategoryCharts, expandedProducts, fetchCategoryMonths, fetchProductMonths, monthsCache, treeData])

  const handleToggleNode = useCallback(
    (node: YoyCategoryNode) => {
      const opening = !expandedNodes.has(node.id)
      toggleNodeId(node.id)
      if (opening && node.children.length === 0 && node.directSkuCount > 0 && !node.matchedProducts) {
        const cached = productsCache.get(node.id)
        if (!cached || (!cached.loading && cached.rows.length === 0)) {
          void fetchCategoryProducts(node.id, 1, false)
        }
      }
    },
    [expandedNodes, fetchCategoryProducts, productsCache, toggleNodeId],
  )

  const handleToggleCategoryChart = useCallback(
    (node: YoyCategoryNode) => {
      const opening = !expandedCategoryCharts.has(node.id)
      setExpandedCatChartsState((prev) => {
        const base = prev.scope === searchScopeKey ? prev.ids : new Set<string>()
        const next = new Set(base)
        if (next.has(node.id)) next.delete(node.id)
        else next.add(node.id)
        return { scope: searchScopeKey, ids: next }
      })
      if (opening && !categoryMonthsCache.get(node.id)?.data) {
        void fetchCategoryMonths(node.id)
      }
    },
    [categoryMonthsCache, expandedCategoryCharts, fetchCategoryMonths, searchScopeKey],
  )

  const handleRetryCategoryChart = useCallback(
    (categoryId: string) => {
      void fetchCategoryMonths(categoryId)
    },
    [fetchCategoryMonths],
  )

  const handleToggleDirectBucket = useCallback(
    (categoryId: string) => {
      const key = `direct:${categoryId}`
      const opening = !expandedNodes.has(key)
      toggleNodeId(key)
      if (opening) {
        const cached = productsCache.get(categoryId)
        if (!cached || (!cached.loading && cached.rows.length === 0)) {
          void fetchCategoryProducts(categoryId, 1, false)
        }
      }
    },
    [expandedNodes, fetchCategoryProducts, productsCache, toggleNodeId],
  )

  const handleLoadMoreProducts = useCallback(
    (categoryId: string) => {
      const cached = productsCache.get(categoryId)
      if (!cached || cached.loading || cached.rows.length >= cached.total) return
      void fetchCategoryProducts(categoryId, cached.page + 1, true)
    },
    [fetchCategoryProducts, productsCache],
  )

  const handleRetryCategoryProducts = useCallback(
    (categoryId: string) => {
      void fetchCategoryProducts(categoryId, 1, false)
    },
    [fetchCategoryProducts],
  )

  const handleToggleProduct = useCallback(
    (product: YoyProductRow) => {
      const key = `${product.id}\0${product.unit}`
      expandedProductMetaRef.current.set(key, product)
      const opening = !expandedProducts.has(key)
      setExpandedProductsState((prev) => {
        const base = prev.scope === searchScopeKey ? prev.keys : new Set<string>()
        const next = new Set(base)
        if (next.has(key)) next.delete(key)
        else next.add(key)
        return { scope: searchScopeKey, keys: next }
      })
      if (opening && !monthsCache.get(key)?.data) {
        void fetchProductMonths(product.id, product.unit)
      }
    },
    [expandedProducts, fetchProductMonths, monthsCache, searchScopeKey],
  )

  const handleRetryProductMonths = useCallback(
    (product: YoyProductRow) => {
      void fetchProductMonths(product.id, product.unit)
    },
    [fetchProductMonths],
  )

  const handleFocusGroup = useCallback(
    (groupId: string) => {
      if (trend !== 'all') updateParams({ trend: '' })
      if (!expandedNodes.has(groupId)) toggleNodeId(groupId)
      const target = treeData?.nodes.find((n) => n.id === groupId)
      if (target && target.children.length === 0 && target.directSkuCount > 0 && !productsCache.get(groupId)?.rows.length) {
        void fetchCategoryProducts(groupId, 1, false)
      }
      setHighlightState({ scope: productScopeKey, id: groupId })
      requestAnimationFrame(() => {
        document.getElementById(`yoy-node-${groupId}`)?.scrollIntoView({ behavior: 'smooth', block: 'center' })
      })
    },
    [expandedNodes, fetchCategoryProducts, productScopeKey, productsCache, toggleNodeId, treeData?.nodes, trend, updateParams],
  )

  const handleExportCurrentCsv = useCallback(() => {
    if (!treeData) return
    const loadedMap = new Map<string, YoyProductRow[]>()
    for (const [cid, entry] of productsCache.entries()) {
      if (entry.rows.length > 0) loadedMap.set(cid, entry.rows)
    }
    const csv = buildYoyCsv({
      years,
      baseYear,
      compareYear,
      metric,
      trend,
      sort,
      nodes: viewNodes,
      loadedProducts: loadedMap,
      expandedNodes,
      grandByYear,
      grandDelta,
      grandMixedUnits: treeData.summary.mixedUnits,
      grandUnit: treeData.summary.unit,
      groupBy,
    })
    const stamp = treeData.asOf || kyivDay(new Date())
    downloadYoyCsv(`dynamika-rik-do-roku-${windowMode}-${stamp}.csv`, csv)
  }, [baseYear, compareYear, expandedNodes, grandByYear, grandDelta, groupBy, metric, productsCache, sort, treeData, trend, viewNodes, windowMode, years])

  const handleExportFullCsv = useCallback(async () => {
    if (!treeData || fullCsvLoading) return
    setFullCsvLoading(true)
    setCsvError(null)
    try {
      const loadedMap = new Map<string, YoyProductRow[]>()
      for (const [cid, entry] of productsCache.entries()) {
        if (entry.rows.length > 0 && entry.rows.length >= entry.total) {
          loadedMap.set(cid, entry.rows)
        }
      }
      const catIds = collectAllCategoryIdsWithDirectProducts(viewNodes).filter((cid) => !loadedMap.has(cid))
      let failedCount = 0
      for (let i = 0; i < catIds.length; i += 6) {
        const batch = catIds.slice(i, i + 6)
        const results = await Promise.all(
          batch.map(async (cid) => {
            try {
              const first = await readBusiness<YoyProductsResponse>(
                'yoy-products',
                buildProductsQuery(cid, 1, 'direct', true),
              )
              if (!first.data) {
                failedCount += 1
                return [cid, [] as YoyProductRow[]] as const
              }
              let rows = first.data.rows
              const totalPages = Math.min(first.data.totalPages, 15)
              for (let p = 2; p <= totalPages; p += 1) {
                const next = await readBusiness<YoyProductsResponse>(
                  'yoy-products',
                  buildProductsQuery(cid, p, 'direct', true),
                )
                if (next.data) rows = dedupeProductRows(rows, next.data.rows)
                else failedCount += 1
              }
              return [cid, rows] as const
            } catch {
              failedCount += 1
              return [cid, [] as YoyProductRow[]] as const
            }
          }),
        )
        for (const [cid, rows] of results) {
          loadedMap.set(cid, rows)
        }
      }
      if (failedCount > 0) {
        setCsvError(`Не вдалося експортувати всі дані (помилок мережі: ${failedCount}) — спробуйте ще раз.`)
        return
      }
      // For full export under truncated search, prefer fetched full product lists over capped matchedProducts
      const exportNodes = viewNodes.map(function stripTruncated(n): YoyCategoryNode {
        const truncated = Boolean(n.matchedProducts && n.matchedProductsTotal && n.matchedProductsTotal > n.matchedProducts.length)
        return {
          ...n,
          ...(truncated ? { matchedProducts: undefined } : {}),
          children: n.children.map(stripTruncated),
        }
      })
      const csv = buildYoyCsv({
        years,
        baseYear,
        compareYear,
        metric,
        trend,
        sort,
        nodes: exportNodes,
        loadedProducts: loadedMap,
        includeCollapsedProducts: true,
        grandByYear,
        grandDelta,
        grandMixedUnits: treeData.summary.mixedUnits,
        grandUnit: treeData.summary.unit,
        groupBy,
      })
      const stamp = treeData.asOf || kyivDay(new Date())
      downloadYoyCsv(`dynamika-rik-do-roku-povnyi-${windowMode}-${stamp}.csv`, csv)
    } catch {
      setCsvError('Не вдалося сформувати повний файл експорту — перевірте з’єднання й спробуйте ще раз.')
    } finally {
      setFullCsvLoading(false)
    }
  }, [baseYear, buildProductsQuery, compareYear, fullCsvLoading, grandByYear, grandDelta, groupBy, metric, productsCache, sort, treeData, trend, viewNodes, windowMode, years])

  const yearOptions = useMemo(() => [...years].reverse().map((y) => ({ value: y, label: y })), [years])
  const baseYearOptions = useMemo(
    () => yearOptions.filter((opt) => opt.value !== compareYear),
    [compareYear, yearOptions],
  )

  const hasFilters = Boolean(
    supplier ||
      org ||
      store ||
      brand ||
      origin ||
      groupBy !== 'category' ||
      stockoutOnly ||
      priceUpQtyDownOnly ||
      searchParam ||
      trend !== 'all' ||
      windowMode !== 'ytd' ||
      requestedBaseYear ||
      requestedCompareYear ||
      sort !== 'compare_desc',
  )

  const resetAllFilters = useCallback(() => {
    setCsvError(null)
    setSearchResetNonce((n) => n + 1)
    updateParams({
      supplier: '',
      window: '',
      quarter: '',
      fromMonth: '',
      toMonth: '',
      baseYear: '',
      compareYear: '',
      org: '',
      store: '',
      brand: '',
      origin: '',
      groupBy: '',
      stockout: '',
      priceUpQtyDown: '',
      mix: '',
      search: '',
      trend: '',
      sort: '',
    })
  }, [updateParams])

  const pairKey = baseYear && compareYear ? `${baseYear}|${compareYear}` : null
  const pairStat = pairKey ? treeData?.summary.skuPairStats?.[pairKey] : undefined
  const liveStockoutFalling = pairStat?.stockoutFallingCount ?? treeData?.summary.stockoutFallingCount ?? 0
  const livePriceUpQtyDown = pairStat?.priceUpQtyDownCount ?? treeData?.summary.priceUpQtyDownCount ?? 0
  const liveLostCount = pairStat?.lostCount ?? treeData?.summary.lostSkusCount ?? 0
  const demandScopeParams = useMemo(() => ({ org: org || undefined, store: store || undefined }), [org, store])

  const activePreset =
    stockoutOnly && !priceUpQtyDownOnly
      ? 'stockout'
      : priceUpQtyDownOnly && !stockoutOnly
        ? 'price_up_qty_down'
        : trend === 'lost' && sort === 'base_desc' && !stockoutOnly && !priceUpQtyDownOnly
          ? 'lost_top'
          : trend === 'growing' && sort === 'delta_desc' && !stockoutOnly && !priceUpQtyDownOnly
            ? 'top_growth'
            : trend === 'falling' && sort === 'delta_asc' && !stockoutOnly && !priceUpQtyDownOnly
              ? 'top_decline'
              : null

  const applyPreset = useCallback(
    (preset: 'top_growth' | 'top_decline' | 'stockout' | 'price_up_qty_down' | 'lost_top') => {
      if (activePreset === preset) {
        updateParams({ trend: '', sort: '', stockout: '', priceUpQtyDown: '' })
        return
      }
      if (preset === 'top_growth') {
        updateParams({ trend: 'growing', sort: 'delta_desc', stockout: '', priceUpQtyDown: '' })
      } else if (preset === 'top_decline') {
        updateParams({ trend: 'falling', sort: 'delta_asc', stockout: '', priceUpQtyDown: '' })
      } else if (preset === 'stockout') {
        updateParams({ stockout: '1', sort: 'delta_asc', trend: '', priceUpQtyDown: '' })
      } else if (preset === 'price_up_qty_down') {
        updateParams({ priceUpQtyDown: '1', mix: '1', sort: 'compare_desc', trend: '', stockout: '' })
      } else if (preset === 'lost_top') {
        updateParams({ trend: 'lost', sort: 'base_desc', stockout: '', priceUpQtyDown: '' })
      }
    },
    [activePreset, updateParams],
  )

  if (!treeData) {
    return (
      <div className="yoy-workspace">
        {sectionSelect ? <div className="ba-toolbar">{sectionSelect}</div> : null}
        <section className="pa-card ba-report-feedback">
        <div role={treeQuery.isFetching ? 'status' : 'alert'}>
          {treeQuery.isFetching ? (
            <>
              <Loader size={16} />
              Формуємо звіт динаміки рік до року…
            </>
          ) : (
            <MetricLabel icon={IconTrendingUp}>
              {treeQuery.problem?.title ?? 'Не вдалося завантажити динаміку рік до року'}
            </MetricLabel>
          )}
        </div>
        {!treeQuery.isFetching ? (
          <div className="yoy-error-actions">
            {hasFilters ? (
              <Button variant="subtle" color="gray" size="xs" onClick={resetAllFilters}>
                Скинути фільтри
              </Button>
            ) : null}
            <Button variant="default" size="xs" leftSection={<IconRefresh size={15} />} onClick={treeQuery.reload}>
              Повторити завантаження
            </Button>
          </div>
        ) : null}
        </section>
      </div>
    )
  }

  const asOf = treeData.asOf || todayKey
  const closingMonth = windowMode === 'quarter' ? Number(quarter) * 3
    : windowMode === 'months' ? Number(toMonth) : windowMode === 'ytd' ? asOfMonth : 12
  const closingDate = new Date(Date.UTC(Number(compareYear || asOf.slice(0, 4)), closingMonth, 0))
  if (windowMode === 'ytd') closingDate.setUTCDate(Math.min(closingDate.getUTCDate(), Number(asOf.slice(8, 10))))
  const through = closingDate.toISOString().slice(0, 10)
  const brandOptions = treeData.options.brand ?? []
  const originOptions = treeData.options.origin ?? []
  const activePopoverFilters =
    (windowMode !== 'ytd' ? 1 : 0) +
    (groupBy === 'brand' ? 1 : 0) +
    (org ? 1 : 0) +
    (store ? 1 : 0) +
    (supplier ? 1 : 0) +
    (brand ? 1 : 0) +
    (origin ? 1 : 0) +
    (trend !== 'all' ? 1 : 0) +
    (stockoutOnly ? 1 : 0) +
    (priceUpQtyDownOnly ? 1 : 0)

  return (
    <div className="yoy-workspace" aria-busy={treeQuery.isFetching || undefined}>
      {/* Compact 1-row toolbar + Filters popover */}
      <section className="pa-card yoy-toolbar">
        <div className="yoy-toolbar-compact">
          {sectionSelect}
          <YoySearchInput key={searchResetNonce} value={searchParam} onCommit={handleSearchCommit} />

          {years.length >= 2 ? (
            <div className="yoy-years-pair yoy-years-pair--inline">
              <Select
                size="xs"
                radius="xl"
                className="yoy-select-year"
                aria-label="Базовий рік"
                placeholder="Немає"
                value={baseYear}
                data={baseYearOptions}
                disabled={baseYearOptions.length === 0}
                onChange={(v) => updateParams({ baseYear: v ?? '' })}
              />
              <span className="yoy-years-arrow" aria-hidden="true">→</span>
              <Select
                size="xs"
                radius="xl"
                className="yoy-select-year"
                aria-label="Порівнюваний рік"
                value={compareYear}
                data={yearOptions}
                onChange={(v) => {
                  if (!v) return
                  const nextBase = baseYear === v ? '' : baseYear ?? ''
                  updateParams({ compareYear: v, baseYear: nextBase })
                }}
              />
            </div>
          ) : null}

          <SegmentedControl
            size="xs"
            aria-label="Показник"
            value={metric}
            data={[
              { value: 'net', label: 'Оборот, ₴' },
              { value: 'qty', label: 'Кількість' },
              { value: 'profit', label: 'Прибуток, ₴' },
            ]}
            onChange={(v) => updateParams({ metric: v })}
          />

          <Popover
            opened={filtersOpen}
            onChange={setFiltersOpen}
            width={520}
            position="bottom-start"
            shadow="md"
            withinPortal
            trapFocus={false}
            closeOnClickOutside
            middlewares={{ shift: { crossAxis: true, padding: 8 } }}
          >
            <Popover.Target>
              <Button
                className="app-filter-popover-btn"
                size="xs"
                radius="xl"
                variant={filtersOpen || activePopoverFilters > 0 ? 'filled' : 'default'}
                aria-expanded={filtersOpen}
                leftSection={<IconAdjustmentsHorizontal size={14} stroke={1.7} />}
                rightSection={activePopoverFilters > 0 ? <span className="app-filter-toggle-count">{activePopoverFilters}</span> : null}
                onClick={() => setFiltersOpen((v) => !v)}
              >
                Фільтри
              </Button>
            </Popover.Target>
            <Popover.Dropdown className="app-filter-popover-dropdown yoy-filters-popover">
              <div className="yoy-filters-popover-head">
                <span className="yoy-filters-popover-title">Фільтри звіту · {treeData.windowLabel}</span>
                {hasFilters ? (
                  <Button size="compact-xs" variant="subtle" onClick={resetAllFilters}>
                    Очистити
                  </Button>
                ) : null}
              </div>

              <div className="yoy-filters-popover-body">
                <div className="yoy-filters-popover-row">
                  <div className="yoy-field-group">
                    <span className="yoy-field-label">Період у межах року</span>
                    <SegmentedControl
                      size="xs"
                      value={windowMode}
                      data={[
                        { value: 'ytd', label: 'Зіставні дати' },
                        { value: 'full', label: 'Повний рік' },
                        { value: 'quarter', label: 'Квартал' },
                        { value: 'months', label: 'Місяці' },
                      ]}
                      onChange={(v) => {
                        if (v === 'ytd') updateParams({ window: '', quarter: '', fromMonth: '', toMonth: '' })
                        else if (v === 'full') updateParams({ window: 'full', quarter: '', fromMonth: '', toMonth: '' })
                        else if (v === 'quarter') updateParams({ window: 'quarter', quarter, fromMonth: '', toMonth: '' })
                        else if (v === 'months') updateParams({ window: 'months', fromMonth, toMonth, quarter: '' })
                      }}
                    />
                  </div>

                  {windowMode === 'quarter' ? (
                    <Select
                      size="xs"
                      radius="xl"
                      className="yoy-select-compact"
                      label="Квартал"
                      comboboxProps={{ withinPortal: false }}
                      value={quarter}
                      data={[...YOY_QUARTER_OPTIONS]}
                      onChange={(v) => v && updateParams({ quarter: v })}
                    />
                  ) : null}

                  <div className="yoy-field-group">
                    <span className="yoy-field-label">Групування</span>
                    <SegmentedControl
                      size="xs"
                      value={groupBy}
                      data={[
                        { value: 'category', label: 'Категорії' },
                        { value: 'brand', label: 'Бренди' },
                      ]}
                      onChange={(v) => updateParams({ groupBy: v === 'brand' ? 'brand' : '' })}
                    />
                  </div>
                </div>

                <YoyMonthStrip
                  windowMode={windowMode}
                  fromMonth={Number(fromMonth)}
                  toMonth={Number(toMonth)}
                  quarter={Number(quarter)}
                  asOfMonth={asOfMonth}
                  latestYear={years.length > 0 ? years[years.length - 1] : null}
                  onAction={handleMonthStripAction}
                />

                <div className="yoy-filters-popover-grid">
                  <Select
                    size="xs"
                    radius="xl"
                    searchable
                    clearable
                    filter={smartOptionsFilter}
                    comboboxProps={{ withinPortal: false }}
                    label="Організація"
                    placeholder="Усі"
                    nothingFoundMessage="Нічого не знайдено"
                    value={org || null}
                    data={treeData.options.org}
                    onChange={(v) => updateParams({ org: v ?? '' })}
                  />

                  <Select
                    size="xs"
                    radius="xl"
                    searchable
                    clearable
                    filter={smartOptionsFilter}
                    comboboxProps={{ withinPortal: false }}
                    label="Склад"
                    placeholder="Усі"
                    nothingFoundMessage="Нічого не знайдено"
                    value={store || null}
                    data={treeData.options.store}
                    onChange={(v) => updateParams({ store: v ?? '' })}
                  />

                  <SupplierFilter withinPortal={false} through={through < asOf ? through : asOf} />

                  {brandOptions.length > 0 ? (
                    <Select
                      size="xs"
                      radius="xl"
                      searchable
                      clearable
                      filter={smartOptionsFilter}
                      comboboxProps={{ withinPortal: false }}
                      label="Бренд"
                      placeholder="Усі"
                      nothingFoundMessage="Нічого не знайдено"
                      value={brand || null}
                      data={brandOptions}
                      onChange={(v) => updateParams({ brand: v ?? '' })}
                    />
                  ) : null}

                  {originOptions.length > 1 ? (
                    <Select
                      size="xs"
                      radius="xl"
                      clearable
                      comboboxProps={{ withinPortal: false }}
                      label="Канал продажів"
                      placeholder="Усі"
                      value={origin || null}
                      data={originOptions}
                      onChange={(v) => updateParams({ origin: v ?? '' })}
                    />
                  ) : null}
                </div>

                <div className="yoy-field-group">
                  <span className="yoy-field-label">Динаміка</span>
                  <div className="yoy-trend-pills" role="group" aria-label="Фільтр за динамікою">
                    {TREND_OPTIONS.map((opt) => (
                      <button
                        key={opt.value}
                        type="button"
                        className="yoy-trend-pill"
                        aria-pressed={trend === opt.value}
                        data-active={trend === opt.value || undefined}
                        data-tone={opt.value}
                        onClick={() => updateParams({ trend: opt.value === 'all' ? '' : opt.value })}
                      >
                        {opt.label}
                      </button>
                    ))}
                  </div>
                </div>

                {baseYear && compareYear ? (
                  <div className="yoy-field-group">
                    <span className="yoy-field-label">Швидкі фільтри</span>
                    <div className="yoy-presets-row" role="group" aria-label="Швидкі фільтри">
                      <button
                        type="button"
                        className="yoy-preset-chip"
                        aria-pressed={activePreset === 'top_growth'}
                        data-active={activePreset === 'top_growth' || undefined}
                        onClick={() => applyPreset('top_growth')}
                      >
                        Найбільший приріст
                      </button>
                      <button
                        type="button"
                        className="yoy-preset-chip"
                        aria-pressed={activePreset === 'top_decline'}
                        data-active={activePreset === 'top_decline' || undefined}
                        onClick={() => applyPreset('top_decline')}
                      >
                        Найбільше падіння
                      </button>
                      <button
                        type="button"
                        className="yoy-preset-chip yoy-preset-chip--warn"
                        aria-pressed={activePreset === 'stockout'}
                        data-active={activePreset === 'stockout' || undefined}
                        title="Позиції зі зниженням продажів, яких зараз немає на складі (залишок = 0)"
                        onClick={() => applyPreset('stockout')}
                      >
                        <IconAlertTriangle size={12} aria-hidden="true" />
                        <span>Падіння без залишку{liveStockoutFalling > 0 ? ` (${liveStockoutFalling})` : ''}</span>
                      </button>
                      <button
                        type="button"
                        className="yoy-preset-chip"
                        aria-pressed={activePreset === 'price_up_qty_down'}
                        data-active={activePreset === 'price_up_qty_down' || undefined}
                        title="Позиції, де середня ціна зросла понад 1%, а продана кількість зменшилась"
                        onClick={() => applyPreset('price_up_qty_down')}
                      >
                        <span>Ціна зросла, кількість зменшилась{livePriceUpQtyDown > 0 ? ` (${livePriceUpQtyDown})` : ''}</span>
                      </button>
                      <button
                        type="button"
                        className="yoy-preset-chip"
                        aria-pressed={activePreset === 'lost_top'}
                        data-active={activePreset === 'lost_top' || undefined}
                        title="Позиції, які продавались у базовому році, але не продавались у порівнюваному"
                        onClick={() => applyPreset('lost_top')}
                      >
                        <span>Без продажів у {compareYear}{liveLostCount > 0 ? ` (${liveLostCount})` : ''}</span>
                      </button>
                    </div>
                  </div>
                ) : null}
              </div>
            </Popover.Dropdown>
          </Popover>

          <div className="yoy-toolbar-actions">
            {treeQuery.isFetching ? (
              <span className="yoy-inline-loader" role="status">
                <Loader size={12} />
              </span>
            ) : null}
            <Tooltip label="Показати в таблиці колонки «Валова маржа» та «Ціна і кількість»" openDelay={250}>
              <button
                type="button"
                className="yoy-trend-pill"
                aria-pressed={showMixColumns}
                data-active={showMixColumns || undefined}
                onClick={() => updateParams({ mix: showMixColumns ? '' : '1' })}
              >
                Маржа і ціна
              </button>
            </Tooltip>
            <Tooltip label={groupBy === 'brand' ? 'Розгорнути всі бренди до категорій' : 'Розгорнути всі категорії до підкатегорій'} openDelay={250}>
              <Button
                size="compact-xs"
                variant="default"
                leftSection={<IconChevronsDown size={13} />}
                onClick={() => setExpandedOverride(collectExpandableGroupIds(viewNodes))}
              >
                {groupBy === 'brand' ? 'Категорії' : 'Підкатегорії'}
              </Button>
            </Tooltip>
            <Tooltip label="Згорнути дерево та всі помісячні панелі" openDelay={250}>
              <Button
                size="compact-xs"
                variant="default"
                leftSection={<IconChevronsUp size={13} />}
                disabled={expandedNodes.size === 0 && expandedProducts.size === 0 && expandedCategoryCharts.size === 0}
                onClick={() => {
                  setExpandedOverride(new Set())
                  setExpandedProductsState({ scope: searchScopeKey, keys: new Set() })
                  setExpandedCatChartsState({ scope: searchScopeKey, ids: new Set() })
                }}
              >
                Згорнути
              </Button>
            </Tooltip>

            <Menu shadow="md" width={260} position="bottom-end">
              <Menu.Target>
                <Button
                  size="compact-xs"
                  variant="default"
                  loading={fullCsvLoading}
                  leftSection={<IconDownload size={13} />}
                  rightSection={<IconChevronDown size={12} />}
                >
                  Експорт
                </Button>
              </Menu.Target>
              <Menu.Dropdown>
                <Menu.Item leftSection={<IconDownload size={14} />} onClick={handleExportCurrentCsv}>
                  Те, що на екрані ({groupBy === 'brand' ? 'бренди' : 'категорії'} та відкриті товари)
                </Menu.Item>
                <Menu.Item leftSection={<IconFileSpreadsheet size={14} />} onClick={() => void handleExportFullCsv()}>
                  Повний звіт (усі {groupBy === 'brand' ? 'бренди' : 'категорії'} та всі товари)
                </Menu.Item>
              </Menu.Dropdown>
            </Menu>

            {hasFilters ? (
              <Button size="compact-xs" variant="subtle" color="gray" onClick={resetAllFilters}>
                Скинути
              </Button>
            ) : null}
          </div>
        </div>
        {csvError ? (
          <div className="yoy-toolbar-meta">
            <span className="yoy-csv-error" role="alert">
              {csvError}
            </span>
          </div>
        ) : null}
      </section>

      {/* Top 4 KPI summary cards */}
      <YoyKpiStrip
        compareYear={compareYear}
        baseYear={baseYear}
        metric={metric}
        groupBy={groupBy}
        trend={trend}
        stockoutOnly={stockoutOnly}
        windowLabel={treeData.windowLabel}
        grandByYear={grandByYear}
        grandDelta={grandDelta}
        grandMixedUnits={treeData.summary.mixedUnits}
        grandUnit={treeData.summary.unit}
        roots={kpiRoots}
        activeSkusCompare={treeData.summary.activeSkusCompare}
        activeSkusBase={treeData.summary.activeSkusBase}
        newSkusCount={treeData.summary.newSkusCount}
        lostSkusCount={treeData.summary.lostSkusCount}
        stockoutFallingCount={treeData.summary.stockoutFallingCount ?? 0}
        skuCountByYear={treeData.summary.skuCountByYear}
        skuPairStats={treeData.summary.skuPairStats}
        onFocusGroup={handleFocusGroup}
        onSelectTrend={(nextTrend) => updateParams({ trend: nextTrend === trend ? '' : nextTrend })}
        onToggleStockout={() => updateParams({ stockout: stockoutOnly ? '' : '1', priceUpQtyDown: '' })}
      />

      {/* Contribution Bridge: top growing & top falling groups/brands */}
      <YoyContributionBridge
        baseYear={baseYear}
        compareYear={compareYear}
        metric={metric}
        groupBy={groupBy}
        grandByYear={grandByYear}
        grandMixedUnits={treeData.summary.mixedUnits}
        grandUnit={treeData.summary.unit}
        roots={kpiRoots}
        onFocusGroup={handleFocusGroup}
      />

      {/* Hierarchical YoY Tree Table */}
      <section className="pa-card yoy-table-card">
        <YoyTreeTable
          years={years}
          partialYear={treeData.partialYear}
          unstartedYear={treeData.unstartedYear}
          windowMode={windowMode}
          windowLabel={treeData.windowLabel}
          fromMonth={treeData.fromMonth}
          toMonth={treeData.toMonth}
          asOfMonth={asOfMonth}
          baseYear={baseYear}
          compareYear={compareYear}
          metric={metric}
          groupBy={groupBy}
          trend={trend}
          sort={sort}
          showMixColumns={showMixColumns}
          demandScopeParams={demandScopeParams}
          onSortChange={(nextSort) => updateParams({ sort: nextSort === 'compare_desc' ? '' : nextSort })}
          nodes={viewNodes}
          grandByYear={grandByYear}
          grandDelta={grandDelta}
          grandMixedUnits={treeData.summary.mixedUnits}
          grandUnit={treeData.summary.unit}
          expandedNodes={expandedNodes}
          expandedCategoryCharts={expandedCategoryCharts}
          expandedProducts={expandedProducts}
          highlightedNodeId={highlightedNodeId}
          searchActive={Boolean(searchParam.trim())}
          productsCache={productsCache}
          monthsCache={monthsCache}
          categoryMonthsCache={categoryMonthsCache}
          onToggleNode={handleToggleNode}
          onToggleCategoryChart={handleToggleCategoryChart}
          onRetryCategoryChart={handleRetryCategoryChart}
          onToggleDirectBucket={handleToggleDirectBucket}
          onLoadMoreProducts={handleLoadMoreProducts}
          onRetryCategoryProducts={handleRetryCategoryProducts}
          onToggleProduct={handleToggleProduct}
          onRetryProductMonths={handleRetryProductMonths}
        />
      </section>
    </div>
  )
}
