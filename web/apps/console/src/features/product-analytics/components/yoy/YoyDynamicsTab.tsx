import { Button, CloseButton, Loader, SegmentedControl, Select, TextInput, Tooltip } from '@mantine/core'
import {
  IconChevronsDown,
  IconChevronsUp,
  IconDownload,
  IconRefresh,
  IconSearch,
  IconTrendingUp,
} from '@tabler/icons-react'
import { useCallback, useMemo, useRef, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { kyivDay } from '@/shared/lib/kyivTime'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { MetricLabel } from '@/shared/ui/MetricCard'
import {
  readBusiness,
  type YoyCategoryNode,
  type YoyMetric,
  type YoyProductMonthsResponse,
  type YoyProductRow,
  type YoyProductsResponse,
  type YoySortKey,
  type YoyTreeResponse,
  type YoyTrend,
  type YoyWindowMode,
} from '../../api/businessAnalytics'
import { YoyKpiStrip } from './YoyKpiStrip'
import { YoyTreeTable, type LoadedCategoryProducts, type LoadedProductMonths } from './YoyTreeTable'
import {
  buildYoyCsv,
  computeClientDelta,
  downloadYoyCsv,
  transformTreeForView,
  YOY_MONTH_OPTIONS,
  YOY_QUARTER_OPTIONS,
} from './yoyUtils'
import './yoy-dynamics.css'

const VALID_WINDOWS = new Set<string>(['ytd', 'full', 'quarter', 'months'])
const VALID_METRICS = new Set<string>(['net', 'profit', 'qty'])
const VALID_TRENDS = new Set<string>(['all', 'growing', 'falling', 'new', 'lost'])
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
  { value: 'growing', label: 'Ріст' },
  { value: 'falling', label: 'Падіння' },
  { value: 'new', label: 'Нові' },
  { value: 'lost', label: 'Зникли' },
]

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

const EMPTY_SET: ReadonlySet<string> = new Set()

export function YoyDynamicsTab({
  refreshNonce = 0,
  snapshotVersion = '',
}: {
  refreshNonce?: number
  snapshotVersion?: string
}) {
  const [params, setParams] = useSearchParams()

  const rawWindow = (params.get('window') ?? 'ytd').toLowerCase()
  const windowMode: YoyWindowMode = VALID_WINDOWS.has(rawWindow) ? (rawWindow as YoyWindowMode) : 'ytd'
  const quarter = params.get('quarter') ?? '1'
  const fromMonth = params.get('fromMonth') ?? '3'
  const toMonth = params.get('toMonth') ?? '5'
  const org = params.get('org') ?? ''
  const store = params.get('store') ?? ''
  const searchParam = params.get('search') ?? ''

  // Client-side instant view controls (0ms — zero refetch on change!)
  const rawMetric = (params.get('metric') ?? 'net').toLowerCase()
  const metric: YoyMetric = VALID_METRICS.has(rawMetric) ? (rawMetric as YoyMetric) : 'net'
  const rawTrend = (params.get('trend') ?? 'all').toLowerCase()
  const trend: YoyTrend = VALID_TRENDS.has(rawTrend) ? (rawTrend as YoyTrend) : 'all'
  const rawSort = (params.get('sort') ?? 'compare_desc').toLowerCase()
  const sort: YoySortKey = VALID_SORTS.has(rawSort) ? (rawSort as YoySortKey) : 'compare_desc'
  const requestedBaseYear = params.get('baseYear') ?? ''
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

  const searchBox = useDebouncedSearch(searchParam, (val) => updateParams({ search: val.trim() }), 300)

  // Server query ONLY includes params that change the underlying period/scope/search cube!
  const serverParams = useMemo(() => {
    const p = new URLSearchParams()
    p.set('window', windowMode)
    if (windowMode === 'quarter') p.set('quarter', quarter)
    if (windowMode === 'months') {
      p.set('fromMonth', fromMonth)
      p.set('toMonth', toMonth)
    }
    if (org) p.set('org', org)
    if (store) p.set('store', store)
    if (searchParam) p.set('search', searchParam)
    return p.toString()
  }, [fromMonth, org, quarter, searchParam, store, toMonth, windowMode])

  const todayKey = useMemo(() => kyivDay(new Date()), [])
  const productScopeKey = `${serverParams}|${refreshNonce}|${snapshotVersion}`
  const monthsScopeKey = `${org}|${store}|${refreshNonce}|${snapshotVersion}`
  const searchScopeKey = `${searchParam.trim()}|${refreshNonce}|${snapshotVersion}`

  const treeQuery = useApiQuery(
    `ba-yoy:${productScopeKey}|${todayKey}`,
    (signal) => readBusiness<YoyTreeResponse>('yoy', serverParams, signal),
    {
      keepPrevious: true,
      staleTime: 180_000,
    },
  )

  const treeData = treeQuery.status === 'error' || treeQuery.status === 'forbidden' ? undefined : treeQuery.data

  // Resolve effective year comparison pair (instant client-side switching across any 2 years!)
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

  // Client-side instant transform for metric, year pair, trend filter, and sorting
  const viewNodes = useMemo(
    () =>
      treeData
        ? transformTreeForView(treeData.nodes, { baseYear, compareYear, metric, trend, sort })
        : [],
    [baseYear, compareYear, metric, sort, treeData, trend],
  )

  // Roots with recomputed deltas BEFORE trend pruning (so KPI cards always reflect the full period)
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

  // Zero-effect scoped caches and derived expand state (preserves cache across window toggles!)
  const autoExpandedNodes = useMemo(
    () => (searchParam.trim() && treeData ? collectAutoExpandIds(treeData.nodes) : EMPTY_SET),
    [searchParam, treeData],
  )
  const [nodeToggleState, setNodeToggleState] = useState<{
    scope: string
    toggled: Set<string>
    overrideAll: Set<string> | null
  }>(() => ({ scope: '', toggled: new Set(), overrideAll: null }))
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

  const inflightProductsRef = useRef<Set<string>>(new Set())
  const inflightMonthsRef = useRef<Set<string>>(new Set())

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

  const expandedProducts: ReadonlySet<string> =
    expandedProductsState.scope === searchScopeKey ? expandedProductsState.keys : EMPTY_SET
  const highlightedNodeId = highlightState.scope === productScopeKey ? highlightState.id : null

  const productsCache = useMemo(() => {
    const prefix = `${productScopeKey}\0`
    const scoped = new Map<string, LoadedCategoryProducts>()
    for (const [k, v] of allProductsCache.entries()) {
      if (k.startsWith(prefix)) scoped.set(k.slice(prefix.length), v)
    }
    return scoped
  }, [allProductsCache, productScopeKey])

  const monthsCache = useMemo(() => {
    const prefix = `${monthsScopeKey}\0`
    const scoped = new Map<string, LoadedProductMonths>()
    for (const [k, v] of allMonthsCache.entries()) {
      if (k.startsWith(prefix)) scoped.set(k.slice(prefix.length), v)
    }
    return scoped
  }, [allMonthsCache, monthsScopeKey])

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

  const fetchCategoryProducts = useCallback(
    async (categoryId: string, pageNum: number, append: boolean) => {
      const cacheKey = `${productScopeKey}\0${categoryId}`
      const inflightKey = `${cacheKey}:${pageNum}`
      if (inflightProductsRef.current.has(inflightKey)) return
      inflightProductsRef.current.add(inflightKey)

      setAllProductsCache((prev) => {
        const next = new Map(prev)
        const existing = next.get(cacheKey)
        next.set(cacheKey, {
          rows: existing?.rows ?? [],
          total: existing?.total ?? 0,
          page: existing?.page ?? 0,
          totalPages: existing?.totalPages ?? 1,
          loading: true,
          error: null,
        })
        return next
      })

      const q = new URLSearchParams()
      q.set('category', categoryId)
      q.set('scope', 'direct')
      q.set('window', windowMode)
      if (windowMode === 'quarter') q.set('quarter', quarter)
      if (windowMode === 'months') {
        q.set('fromMonth', fromMonth)
        q.set('toMonth', toMonth)
      }
      if (org) q.set('org', org)
      if (store) q.set('store', store)
      if (baseYear) q.set('baseYear', baseYear)
      if (compareYear) q.set('compareYear', compareYear)
      q.set('page', String(pageNum))
      q.set('pageSize', '50')

      try {
        const res = await readBusiness<YoyProductsResponse>('yoy-products', q.toString())
        if (!res.data) {
          setAllProductsCache((prev) => {
            const next = new Map(prev)
            const existing = next.get(cacheKey)
            next.set(cacheKey, {
              rows: existing?.rows ?? [],
              total: existing?.total ?? 0,
              page: existing?.page ?? 0,
              totalPages: existing?.totalPages ?? 1,
              loading: false,
              error: 'Не вдалося завантажити товари категорії.',
            })
            return next
          })
          return
        }
        const payload = res.data
        setAllProductsCache((prev) => {
          const next = new Map(prev)
          const existing = next.get(cacheKey)
          const mergedRows = append && existing ? [...existing.rows, ...payload.rows] : payload.rows
          next.set(cacheKey, {
            rows: mergedRows,
            total: payload.total,
            page: payload.page,
            totalPages: payload.totalPages,
            loading: false,
            error: null,
          })
          return next
        })
      } catch {
        setAllProductsCache((prev) => {
          const next = new Map(prev)
          const existing = next.get(cacheKey)
          next.set(cacheKey, {
            rows: existing?.rows ?? [],
            total: existing?.total ?? 0,
            page: existing?.page ?? 0,
            totalPages: existing?.totalPages ?? 1,
            loading: false,
            error: 'Помилка мережі при завантаженні товарів.',
          })
          return next
        })
      } finally {
        inflightProductsRef.current.delete(inflightKey)
      }
    },
    [baseYear, compareYear, fromMonth, org, productScopeKey, quarter, store, toMonth, windowMode],
  )

  const handleToggleNode = useCallback(
    (node: YoyCategoryNode) => {
      const opening = !expandedNodes.has(node.id)
      toggleNodeId(node.id)
      // Leaf category: automatically fetch products on first expand
      if (opening && node.children.length === 0 && node.directSkuCount > 0 && !node.matchedProducts) {
        const cached = productsCache.get(node.id)
        if (!cached || (!cached.loading && cached.rows.length === 0)) {
          void fetchCategoryProducts(node.id, 1, false)
        }
      }
    },
    [expandedNodes, fetchCategoryProducts, productsCache, toggleNodeId],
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

  const fetchProductMonths = useCallback(
    async (product: YoyProductRow) => {
      const pKey = `${product.id}\0${product.unit}`
      const cacheKey = `${monthsScopeKey}\0${pKey}`
      if (inflightMonthsRef.current.has(cacheKey)) return
      inflightMonthsRef.current.add(cacheKey)

      setAllMonthsCache((prev) => {
        const next = new Map(prev)
        next.set(cacheKey, { data: prev.get(cacheKey)?.data, loading: true, error: null })
        return next
      })

      const q = new URLSearchParams()
      q.set('product', product.id)
      if (product.unit) q.set('unit', product.unit)
      if (org) q.set('org', org)
      if (store) q.set('store', store)
      if (baseYear) q.set('baseYear', baseYear)
      if (compareYear) q.set('compareYear', compareYear)

      try {
        const res = await readBusiness<YoyProductMonthsResponse>('yoy-product-months', q.toString())
        if (!res.data) {
          setAllMonthsCache((prev) => {
            const next = new Map(prev)
            next.set(cacheKey, { loading: false, error: 'Не вдалося завантажити помісячну історію товару.' })
            return next
          })
          return
        }
        setAllMonthsCache((prev) => {
          const next = new Map(prev)
          next.set(cacheKey, { data: res.data, loading: false, error: null })
          return next
        })
      } catch {
        setAllMonthsCache((prev) => {
          const next = new Map(prev)
          next.set(cacheKey, { loading: false, error: 'Помилка мережі при завантаженні помісячної історії.' })
          return next
        })
      } finally {
        inflightMonthsRef.current.delete(cacheKey)
      }
    },
    [baseYear, compareYear, monthsScopeKey, org, store],
  )

  const handleToggleProduct = useCallback(
    (product: YoyProductRow) => {
      const key = `${product.id}\0${product.unit}`
      const opening = !expandedProducts.has(key)
      setExpandedProductsState((prev) => {
        const base = prev.scope === searchScopeKey ? prev.keys : new Set<string>()
        const next = new Set(base)
        if (next.has(key)) next.delete(key)
        else next.add(key)
        return { scope: searchScopeKey, keys: next }
      })
      if (opening && !monthsCache.get(key)?.data) {
        void fetchProductMonths(product)
      }
    },
    [expandedProducts, fetchProductMonths, monthsCache, searchScopeKey],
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

  const handleExportCsv = useCallback(() => {
    if (!treeData) return
    const loadedMap = new Map<string, YoyProductRow[]>()
    for (const [cid, entry] of productsCache.entries()) {
      if (entry.rows.length > 0) {
        loadedMap.set(
          cid,
          entry.rows.map((p) => ({ ...p, delta: computeClientDelta(p.byYear, baseYear, compareYear, metric) })),
        )
      }
    }
    const csv = buildYoyCsv({
      years,
      baseYear,
      compareYear,
      metric,
      nodes: viewNodes,
      loadedProducts: loadedMap,
      grandByYear,
      grandDelta,
    })
    const stamp = treeData.asOf || kyivDay(new Date())
    downloadYoyCsv(`yoy-dynamics-${windowMode}-${stamp}.csv`, csv)
  }, [baseYear, compareYear, grandByYear, grandDelta, metric, productsCache, treeData, viewNodes, windowMode, years])

  const yearOptions = useMemo(() => [...years].reverse().map((y) => ({ value: y, label: y })), [years])
  const baseYearOptions = useMemo(
    () => yearOptions.filter((opt) => opt.value !== compareYear),
    [compareYear, yearOptions],
  )

  const hasFilters = Boolean(org || store || searchParam || trend !== 'all' || windowMode !== 'ytd')

  if (!treeData) {
    return (
      <section className="pa-card ba-report-feedback">
        <div role={treeQuery.isFetching ? 'status' : 'alert'}>
          {treeQuery.isFetching ? (
            <>
              <Loader size={16} />
              Будуємо дерево динаміки рік до року…
            </>
          ) : (
            <MetricLabel icon={IconTrendingUp}>
              {treeQuery.problem?.title ?? 'Не вдалося завантажити динаміку рік до року'}
            </MetricLabel>
          )}
        </div>
        {!treeQuery.isFetching ? (
          <Button variant="default" size="xs" leftSection={<IconRefresh size={15} />} onClick={treeQuery.reload}>
            Повторити завантаження
          </Button>
        ) : null}
      </section>
    )
  }

  return (
    <div className="yoy-workspace" aria-busy={treeQuery.isFetching || undefined}>
      {/* Compact filter & control panel */}
      <section className="pa-card yoy-toolbar">
        <div className="yoy-toolbar-row">
          <div className="yoy-field-group">
            <span className="yoy-field-label">Вікно в межах року</span>
            <SegmentedControl
              size="xs"
              value={windowMode}
              data={[
                { value: 'ytd', label: 'Співставні дати (YTD)' },
                { value: 'full', label: 'Повний рік' },
                { value: 'quarter', label: 'Квартал' },
                { value: 'months', label: 'Місяці' },
              ]}
              onChange={(v) => updateParams({ window: v })}
            />
          </div>

          {windowMode === 'quarter' ? (
            <Select
              size="xs"
              className="yoy-select-compact"
              label="Квартал"
              value={quarter}
              data={[...YOY_QUARTER_OPTIONS]}
              onChange={(v) => v && updateParams({ quarter: v })}
            />
          ) : null}

          {windowMode === 'months' ? (
            <div className="yoy-months-pair">
              <Select
                size="xs"
                className="yoy-select-month"
                label="Від місяця"
                value={fromMonth}
                data={[...YOY_MONTH_OPTIONS]}
                onChange={(v) => {
                  if (!v) return
                  const nextFrom = Number(v)
                  const curTo = Number(toMonth)
                  updateParams({ fromMonth: v, toMonth: nextFrom > curTo ? v : toMonth })
                }}
              />
              <Select
                size="xs"
                className="yoy-select-month"
                label="До місяця"
                value={toMonth}
                data={[...YOY_MONTH_OPTIONS]}
                onChange={(v) => {
                  if (!v) return
                  const nextTo = Number(v)
                  const curFrom = Number(fromMonth)
                  updateParams({ fromMonth: nextTo < curFrom ? v : fromMonth, toMonth: v })
                }}
              />
            </div>
          ) : null}

          {years.length >= 2 ? (
            <div className="yoy-years-pair">
              <Select
                size="xs"
                className="yoy-select-year"
                label="Базовий рік"
                value={baseYear}
                data={baseYearOptions}
                onChange={(v) => v && updateParams({ baseYear: v })}
              />
              <span className="yoy-years-arrow" aria-hidden="true">→</span>
              <Select
                size="xs"
                className="yoy-select-year"
                label="Порівнюємо"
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

          <div className="yoy-field-group">
            <span className="yoy-field-label">Показник</span>
            <SegmentedControl
              size="xs"
              value={metric}
              data={[
                { value: 'net', label: 'Оборот, ₴' },
                { value: 'qty', label: 'Кількість' },
                { value: 'profit', label: 'Прибуток, ₴' },
              ]}
              onChange={(v) => updateParams({ metric: v })}
            />
          </div>
        </div>

        <div className="yoy-toolbar-row yoy-toolbar-row--secondary">
          <TextInput
            className="yoy-search-input"
            size="xs"
            radius="xl"
            aria-label="Пошук групи, товару, артикулу чи бренду"
            placeholder="Пошук групи, товару, SKU або бренду…"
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

          <Select
            className="yoy-select-dim"
            size="xs"
            radius="xl"
            searchable
            clearable
            filter={smartOptionsFilter}
            aria-label="Організація"
            placeholder="Усі організації"
            nothingFoundMessage="Нічого не знайдено"
            value={org || null}
            data={treeData.options.org}
            onChange={(v) => updateParams({ org: v ?? '' })}
          />

          <Select
            className="yoy-select-dim"
            size="xs"
            radius="xl"
            searchable
            clearable
            filter={smartOptionsFilter}
            aria-label="Склад"
            placeholder="Усі склади"
            nothingFoundMessage="Нічого не знайдено"
            value={store || null}
            data={treeData.options.store}
            onChange={(v) => updateParams({ store: v ?? '' })}
          />

          <div className="yoy-trend-pills" role="group" aria-label="Фільтр за динамікою">
            {TREND_OPTIONS.map((opt) => (
              <button
                key={opt.value}
                type="button"
                className="yoy-trend-pill"
                data-active={trend === opt.value || undefined}
                data-tone={opt.value}
                onClick={() => updateParams({ trend: opt.value === 'all' ? '' : opt.value })}
              >
                {opt.label}
              </button>
            ))}
          </div>

          <div className="yoy-toolbar-actions">
            <Tooltip label="Розгорнути всі групи до підгруп" openDelay={250}>
              <Button
                size="compact-xs"
                variant="default"
                leftSection={<IconChevronsDown size={13} />}
                onClick={() => setExpandedOverride(collectExpandableGroupIds(viewNodes))}
              >
                Підгрупи
              </Button>
            </Tooltip>
            <Tooltip label="Згорнути дерево до верхніх груп" openDelay={250}>
              <Button
                size="compact-xs"
                variant="default"
                leftSection={<IconChevronsUp size={13} />}
                disabled={expandedNodes.size === 0 && expandedProducts.size === 0}
                onClick={() => {
                  setExpandedOverride(new Set())
                  setExpandedProductsState({ scope: searchScopeKey, keys: new Set() })
                }}
              >
                Згорнути
              </Button>
            </Tooltip>
            <Tooltip label="Експортувати поточне дерево та розкриті товари у CSV для Excel" openDelay={250}>
              <Button
                size="compact-xs"
                variant="default"
                leftSection={<IconDownload size={13} />}
                onClick={handleExportCsv}
              >
                CSV
              </Button>
            </Tooltip>
            {hasFilters ? (
              <Button
                size="compact-xs"
                variant="subtle"
                color="gray"
                onClick={() => {
                  searchBox.clear()
                  updateParams({
                    window: '',
                    quarter: '',
                    fromMonth: '',
                    toMonth: '',
                    org: '',
                    store: '',
                    search: '',
                    trend: '',
                  })
                }}
              >
                Скинути
              </Button>
            ) : null}
          </div>
        </div>

        <div className="yoy-toolbar-meta">
          <span>
            Період: <b>{treeData.windowLabel}</b> · Дані по <b>{treeData.asOf}</b>
          </span>
          {treeQuery.isFetching ? (
            <span className="yoy-inline-loader" role="status">
              <Loader size={12} />
              Оновлюємо…
            </span>
          ) : null}
          <span className="yoy-toolbar-hint">
            Клік на групу розкриває підгрупи · на підгрупу — товари · на товар — помісячну розбивку та графік
          </span>
        </div>
      </section>

      {/* Top 4 KPI summary cards */}
      <YoyKpiStrip
        compareYear={compareYear}
        baseYear={baseYear}
        metric={metric}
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
        onFocusGroup={handleFocusGroup}
        onSelectTrend={(nextTrend) => updateParams({ trend: nextTrend === trend ? '' : nextTrend })}
      />

      {/* Hierarchical YoY Tree Table */}
      <section className="pa-card yoy-table-card">
        <YoyTreeTable
          years={years}
          partialYear={treeData.partialYear}
          windowMode={windowMode}
          baseYear={baseYear}
          compareYear={compareYear}
          metric={metric}
          trend={trend}
          sort={sort}
          onSortChange={(nextSort) => updateParams({ sort: nextSort === 'compare_desc' ? '' : nextSort })}
          nodes={viewNodes}
          grandByYear={grandByYear}
          grandDelta={grandDelta}
          grandMixedUnits={treeData.summary.mixedUnits}
          grandUnit={treeData.summary.unit}
          expandedNodes={expandedNodes}
          expandedProducts={expandedProducts}
          highlightedNodeId={highlightedNodeId}
          searchActive={Boolean(searchParam.trim())}
          productsCache={productsCache}
          monthsCache={monthsCache}
          onToggleNode={handleToggleNode}
          onToggleDirectBucket={handleToggleDirectBucket}
          onLoadMoreProducts={handleLoadMoreProducts}
          onToggleProduct={handleToggleProduct}
        />
      </section>
    </div>
  )
}
