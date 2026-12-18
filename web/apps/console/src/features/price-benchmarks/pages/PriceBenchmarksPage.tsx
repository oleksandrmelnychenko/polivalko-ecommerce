import { ProductCode } from '@/shared/ui/ProductCode'
import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  Checkbox,
  FocusTrap,
  Group,
  Menu,
  Popover,
  Stack,
  Select,
  Skeleton,
  Switch,
  Text,
  TextInput,
  Tooltip,
} from '@mantine/core'
import {
  IconAdjustmentsHorizontal,
  IconAlertTriangle,
  IconArrowDown,
  IconArrowDownToArc,
  IconArrowsSort,
  IconArrowUp,
  IconCheck,
  IconChevronDown,
  IconChevronRight,
  IconDeviceFloppy,
  IconLayoutColumns,
  IconPackage,
  IconPlus,
  IconRadar,
  IconRefresh,
  IconRotate2,
  IconScale,
  IconSearch,
  IconShieldCheck,
  IconSparkles,
  IconWand,
  IconWorld,
  IconX,
} from '@tabler/icons-react'
import { Fragment, lazy, Suspense, useCallback, useDeferredValue, useMemo, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { compareSortableValues, createSearchIndex, ukCompare, type SearchField } from '@polivalko/shared/lib/searchEngine'
import { usePermissions } from '@/features/auth'
import { NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { LeaveGuard } from '@/shared/ui/LeaveGuard'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import { notifyError, notifyInfo, notifySuccess } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import {
  deleteBenchmarkWorkspace,
  deleteCompetitorLink,
  getBenchmarkMatrix,
  getBenchmarkSites,
  getBenchmarkWorkspaces,
  getCatalogBrands,
  getCatalogCategories,
  refreshBenchmarkPrices,
  saveBenchmarkWorkspace,
  upsertCompetitorLink,
} from '../api/priceBenchmarksApi'
import type {
  CompetitorCellDto,
  PriceBenchmarkRowDto,
  UpsertPriceBenchmarkWorkspaceRequest,
  WorkspaceFormulaDto,
  WorkspaceTableConfigDto,
} from '../api/types'
import {
  BenchmarkKpiStrip,
  type BenchmarkKpiMetrics,
  type KpiQuickFilter,
} from '../components/BenchmarkKpiStrip'
import { CompetitorCellView } from '../components/CompetitorCellView'
import { FormulaConstructorPanel } from '../components/FormulaConstructorPanel'
import { MarketRangeSummary } from '../components/PriceSparkline'

const ApplyPricesModal = lazy(() =>
  import('../components/ApplyPricesModal').then((m) => ({ default: m.ApplyPricesModal })),
)
const BulkMatcherModal = lazy(() =>
  import('../components/BulkMatcherModal').then((m) => ({ default: m.BulkMatcherModal })),
)
const SitesManagerModal = lazy(() =>
  import('../components/SitesManagerModal').then((m) => ({ default: m.SitesManagerModal })),
)
const TableConstructorDrawer = lazy(() =>
  import('../components/TableConstructorDrawer').then((m) => ({ default: m.TableConstructorDrawer })),
)
const WorkspaceEditorModal = lazy(() =>
  import('../components/WorkspaceEditorModal').then((m) => ({ default: m.WorkspaceEditorModal })),
)

const EMPTY_DRAFTS: Readonly<Record<string, BenchmarkRowDraft>> = {}
import {
  DEFAULT_FORMULA,
  computeMarginInfo,
  computeMarketStats,
  evaluateRowFormula,
  formatMoneyCompact,
  formatPriceDraft,
  isDraftModified,
  isDraftRowValid,
  parsePriceDraft,
  round1,
  round2,
  toFinitePositive,
  type BenchmarkRowDraft,
} from '../lib/formulaEngine'
import {
  DEFAULT_TABLE_CONFIG,
  SELECT_COL_WIDTH,
  buildCategoryOptions,
  groupBenchmarkRows,
  reconcileColumnLayout,
  resolveTableColumns,
} from '../lib/tableLayout'
import './price-benchmarks.css'

const qtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 })
const intFmt = new Intl.NumberFormat('uk-UA')

type BenchmarkSortKey =
  | 'name'
  | 'stock'
  | 'category_brand'
  | 'purchase_cost'
  | 'margin'
  | 'our_price'
  | 'market_min'
  | 'diff_pct'
  | 'recommended'
  | 'draft_price'
  | `site:${string}`

type BenchmarkSortState = {
  key: BenchmarkSortKey
  dir: 'asc' | 'desc'
}

const MATRIX_SORT_OPTIONS = [
  { value: 'category_brand:asc', label: 'Категорія або бренд · А → Я' },
  { value: 'category_brand:desc', label: 'Категорія або бренд · Я → А' },
  { value: 'draft_price:asc', label: 'Нова ціна · зростання' },
  { value: 'draft_price:desc', label: 'Нова ціна · спадання' },
  { value: 'name:asc', label: 'Назва: А → Я' },
  { value: 'name:desc', label: 'Назва: Я → А' },
  { value: 'stock:desc', label: 'Залишок: більше спочатку' },
  { value: 'stock:asc', label: 'Залишок: менше спочатку' },
  { value: 'purchase_cost:desc', label: 'Собівартість: спадання' },
  { value: 'purchase_cost:asc', label: 'Собівартість: зростання' },
  { value: 'margin:asc', label: 'Маржа %: найнижча спочатку' },
  { value: 'margin:desc', label: 'Маржа %: найвища спочатку' },
  { value: 'our_price:desc', label: 'Наша ціна: спадання' },
  { value: 'our_price:asc', label: 'Наша ціна: зростання' },
  { value: 'market_min:asc', label: 'Мін. ціна ринку: зростання' },
  { value: 'market_min:desc', label: 'Мін. ціна ринку: спадання' },
  { value: 'diff_pct:desc', label: 'Різниця з ринком %: дорожчі спочатку' },
  { value: 'diff_pct:asc', label: 'Різниця з ринком %: дешевші спочатку' },
  { value: 'recommended:desc', label: 'Рекомендована ціна: спадання' },
  { value: 'recommended:asc', label: 'Рекомендована ціна: зростання' },
]

export function PriceBenchmarksPage() {
  const { can } = usePermissions()
  const canMutate = can(PermissionKeys.Catalog.RunImport)

  const [searchParams, setSearchParams] = useSearchParams()
  const urlWorkspaceId = searchParams.get('workspace')

  // Load workspaces, sites, categories, brands
  const workspacesQuery = useApiQuery('pb-workspaces', () => getBenchmarkWorkspaces(), { staleTime: 60_000 })
  const sitesQuery = useApiQuery('pb-sites', () => getBenchmarkSites(), { staleTime: 60_000 })
  const categoriesQuery = useApiQuery('catalog-categories', () => getCatalogCategories(), { staleTime: 180_000 })
  const brandsQuery = useApiQuery('catalog-brands', () => getCatalogBrands(), { staleTime: 180_000 })

  const workspaces = useMemo(() => workspacesQuery.data?.items ?? [], [workspacesQuery.data])
  const allSites = useMemo(() => sitesQuery.data?.items ?? [], [sitesQuery.data])
  const categories = useMemo(() => categoriesQuery.data ?? [], [categoriesQuery.data])
  const brands = useMemo(() => brandsQuery.data ?? [], [brandsQuery.data])

  // Start loading the matrix immediately when ?workspace=<id> is in the URL instead of waiting for workspacesQuery.
  const activeWorkspaceId = useMemo(() => {
    if (urlWorkspaceId && (workspaces.length === 0 || workspaces.some((w) => w.id === urlWorkspaceId))) {
      return urlWorkspaceId
    }
    return workspaces[0]?.id ?? null
  }, [urlWorkspaceId, workspaces])

  const matrixQuery = useApiQuery(
    `pb-matrix:${activeWorkspaceId ?? 'none'}`,
    () => getBenchmarkMatrix(activeWorkspaceId!),
    { enabled: Boolean(activeWorkspaceId), keepPrevious: true, staleTime: 60_000 },
  )

  const matrix = matrixQuery.data
  const serverWorkspace = matrix?.workspace ?? null
  const matrixSites = useMemo(
    () => (matrix?.sites && matrix.sites.length > 0 ? matrix.sites : allSites),
    [allSites, matrix?.sites],
  )

  // Local editable overrides per workspace (formula & tableConfig) so user can tweak live before saving
  const [formulaOverrides, setFormulaOverrides] = useState<Record<string, WorkspaceFormulaDto>>({})
  const [configOverrides, setConfigOverrides] = useState<Record<string, WorkspaceTableConfigDto>>({})

  const activeFormula: WorkspaceFormulaDto = useMemo(() => {
    if (activeWorkspaceId && formulaOverrides[activeWorkspaceId]) {
      return formulaOverrides[activeWorkspaceId]!
    }
    return serverWorkspace?.formula ?? DEFAULT_FORMULA
  }, [activeWorkspaceId, formulaOverrides, serverWorkspace?.formula])

  const activeSiteIds = useMemo(
    () => serverWorkspace?.siteIds ?? [],
    [serverWorkspace?.siteIds],
  )

  const activeTableConfig: WorkspaceTableConfigDto = useMemo(() => {
    const raw =
      (activeWorkspaceId ? configOverrides[activeWorkspaceId] : undefined) ??
      serverWorkspace?.tableConfig ??
      DEFAULT_TABLE_CONFIG
    return {
      ...raw,
      columns: reconcileColumnLayout(raw.columns, matrixSites, activeSiteIds),
    }
  }, [activeSiteIds, activeWorkspaceId, configOverrides, matrixSites, serverWorkspace?.tableConfig])

  const formulaDirty = Boolean(activeWorkspaceId && formulaOverrides[activeWorkspaceId])
  const configDirty = Boolean(activeWorkspaceId && configOverrides[activeWorkspaceId])

  function setFormula(next: WorkspaceFormulaDto) {
    if (!activeWorkspaceId) return
    setFormulaOverrides((prev) => ({ ...prev, [activeWorkspaceId]: next }))
  }

  function setTableConfig(next: WorkspaceTableConfigDto) {
    if (!activeWorkspaceId) return
    setConfigOverrides((prev) => ({ ...prev, [activeWorkspaceId]: next }))
  }

  // Row selection, price drafts, filters, sorting, collapsed groups
  const [selectedIds, setSelectedIds] = useState<Set<string>>(() => new Set())
  const [drafts, setDrafts] = useState<Record<string, BenchmarkRowDraft>>({})
  const [searchText, setSearchText] = useState('')
  const [onlyLinkedFilter, setOnlyLinkedFilter] = useState(false)
  const [kpiFilter, setKpiFilter] = useState<KpiQuickFilter>('all')
  const [sortState, setSortState] = useState<BenchmarkSortState | null>(null)
  const filterCount = Number(onlyLinkedFilter) + Number(kpiFilter !== 'all') + Number(Boolean(sortState))
  const sortOptions = useMemo(() => [
    ...MATRIX_SORT_OPTIONS,
    ...matrixSites.flatMap(site => [
      { value: `site:${site.id}:asc`, label: site.name + ' · зростання' },
      { value: `site:${site.id}:desc`, label: site.name + ' · спадання' },
    ]),
  ], [matrixSites])
  const [collapsedGroups, setCollapsedGroups] = useState<Set<string>>(() => new Set())
  const [seenWorkspaceId, setSeenWorkspaceId] = useState<string | null>(activeWorkspaceId)

  if (seenWorkspaceId !== activeWorkspaceId) {
    setSeenWorkspaceId(activeWorkspaceId)
    setSelectedIds(new Set())
    setSearchText('')
    setOnlyLinkedFilter(false)
    setKpiFilter('all')
    setSortState(null)
    setCollapsedGroups(new Set())
  }

  // Cell/action loading states & modals
  const [busyCells, setBusyCells] = useState<Set<string>>(() => new Set())
  const [refreshingAll, setRefreshingAll] = useState(false)
  const [savingWorkspaceMeta, setSavingWorkspaceMeta] = useState(false)
  const [deletingWorkspace, setDeletingWorkspace] = useState(false)
  const [workspaceModalError, setWorkspaceModalError] = useState<string | null>(null)

  const [constructorOpen, setConstructorOpen] = useState(false)
  const [workspaceModalMode, setWorkspaceModalMode] = useState<'closed' | 'create' | 'edit'>('closed')
  const [sitesModalOpen, setSitesModalOpen] = useState(false)
  const [bulkModalOpen, setBulkModalOpen] = useState(false)
  const [applyModalOpen, setApplyModalOpen] = useState(false)

  const allRows = useMemo(() => matrix?.rows ?? [], [matrix?.rows])

  // Precompute per-row formula evaluation and market stats
  const rowEvaluations = useMemo(() => {
    const map = new Map<
      string,
      {
        market: ReturnType<typeof computeMarketStats>
        evalResult: ReturnType<typeof evaluateRowFormula>
        curMargin: ReturnType<typeof computeMarginInfo>
      }
    >()
    for (const row of allRows) {
      map.set(row.productId, {
        market: computeMarketStats(row, activeSiteIds, activeFormula.ignoreOutOfStockCompetitors),
        evalResult: evaluateRowFormula(row, activeFormula, activeSiteIds),
        curMargin: computeMarginInfo(
          row.price,
          row.purchaseCost,
          activeFormula.minMarginPercent,
          activeFormula.minMarkupFixed,
        ),
      })
    }
    return map
  }, [activeFormula, activeSiteIds, allRows])

  const searchIndex = useMemo(
    () =>
      createSearchIndex<PriceBenchmarkRowDto>(allRows, [
        { name: 'sku', weight: 10, isCode: true, value: (row) => row.sku },
        { name: 'name', weight: 9, value: (row) => row.name },
        {
          name: 'competitorSku',
          weight: 8,
          isCode: true,
          value: (row) => Object.values(row.links ?? {}).map((link) => link?.externalSku),
        },
        { name: 'brand', weight: 6, value: (row) => row.brandName },
        {
          name: 'competitorTitle',
          weight: 6,
          value: (row) => Object.values(row.links ?? {}).map((link) => link?.externalTitle),
        },
        { name: 'category', weight: 5, value: (row) => row.categoryName },
        { name: 'parentCategory', weight: 4, value: (row) => row.parentCategoryName },
      ] satisfies readonly SearchField<PriceBenchmarkRowDto>[]),
    [allRows],
  )

  const dirtyRows = useMemo(
    () => allRows.filter((row) => isDraftModified(row, drafts[row.productId])),
    [allRows, drafts],
  )

  const validDirtyRows = useMemo(
    () => dirtyRows.filter((row) => isDraftRowValid(drafts[row.productId]!)),
    [dirtyRows, drafts],
  )

  const invalidDirtyCount = dirtyRows.length - validDirtyRows.length

  // Live KPI metrics across all rows in workspace
  const kpiMetrics = useMemo<BenchmarkKpiMetrics>(() => {
    let linkedProducts = 0
    let cheaperCount = 0
    let pricierCount = 0
    let severePricierCount = 0
    let marginWarningCount = 0
    let currentMarginSum = 0
    let projectedMarginSum = 0
    let marginItemsCount = 0
    let projectedMarginDeltaUah = 0

    for (const row of allRows) {
      const info = rowEvaluations.get(row.productId)
      const market = info?.market
      if (market && market.totalLinked > 0) linkedProducts++
      if (market && (market.position === 'cheaper' || market.position === 'equal')) cheaperCount++
      if (market && market.position === 'pricier') {
        pricierCount++
        if ((market.diffVsMinPct ?? 0) > activeTableConfig.highlightThresholdPct) {
          severePricierCount++
        }
      }

      const draft = drafts[row.productId]
      const modified = isDraftModified(row, draft)
      const effectivePrice =
        modified && draft ? (parsePriceDraft(draft.priceInput) ?? row.price) : row.price

      const curMargin = info?.curMargin ?? null
      const projMargin = modified
        ? computeMarginInfo(
            effectivePrice,
            row.purchaseCost,
            activeFormula.minMarginPercent,
            activeFormula.minMarkupFixed,
          )
        : curMargin

      if (projMargin?.hasWarning) {
        marginWarningCount++
      }
      if (curMargin && projMargin) {
        currentMarginSum += curMargin.marginPct
        projectedMarginSum += projMargin.marginPct
        marginItemsCount++
        if (modified) {
          projectedMarginDeltaUah += round2(projMargin.marginUah - curMargin.marginUah)
        }
      }
    }

    return {
      totalProducts: allRows.length,
      linkedProducts,
      cheaperCount,
      pricierCount,
      severePricierCount,
      marginWarningCount,
      dirtyCount: dirtyRows.length,
      currentAvgMarginPct: marginItemsCount > 0 ? round1(currentMarginSum / marginItemsCount) : null,
      projectedAvgMarginPct: marginItemsCount > 0 ? round1(projectedMarginSum / marginItemsCount) : null,
      projectedMarginDeltaUah: round2(projectedMarginDeltaUah),
    }
  }, [
    activeFormula.minMarginPercent,
    activeFormula.minMarkupFixed,
    activeTableConfig.highlightThresholdPct,
    allRows,
    dirtyRows.length,
    drafts,
    rowEvaluations,
  ])

  const deferredSearchText = useDeferredValue(searchText)
  const filterDrafts = kpiFilter === 'dirty' || kpiFilter === 'margin_warn' ? drafts : EMPTY_DRAFTS
  const sortDrafts = sortState?.key === 'draft_price' ? drafts : EMPTY_DRAFTS

  // Filtered rows for display
  const filteredRows = useMemo(() => {
    const baseFiltered = allRows.filter((row) => {
      const info = rowEvaluations.get(row.productId)
      const market = info?.market
      const draft = filterDrafts[row.productId]
      const modified = isDraftModified(row, draft)

      if (onlyLinkedFilter && (!market || market.totalLinked === 0)) return false

      if (kpiFilter === 'linked' && (!market || market.totalLinked === 0)) return false
      if (kpiFilter === 'cheaper' && (!market || (market.position !== 'cheaper' && market.position !== 'equal'))) {
        return false
      }
      if (kpiFilter === 'pricier' && (!market || market.position !== 'pricier')) return false
      if (kpiFilter === 'dirty' && !modified) return false
      if (kpiFilter === 'margin_warn') {
        const effectivePrice =
          modified && draft ? (parsePriceDraft(draft.priceInput) ?? row.price) : row.price
        const m = computeMarginInfo(
          effectivePrice,
          row.purchaseCost,
          activeFormula.minMarginPercent,
          activeFormula.minMarkupFixed,
        )
        if (!m?.hasWarning) return false
      }

      return true
    })

    if (!deferredSearchText.trim()) return baseFiltered
    const allowedIds = new Set(baseFiltered.map((r) => r.productId))
    return searchIndex
      .search(deferredSearchText)
      .filter((hit) => allowedIds.has(hit.item.productId))
      .map((hit) => hit.item)
  }, [
    activeFormula.minMarginPercent,
    activeFormula.minMarkupFixed,
    allRows,
    deferredSearchText,
    filterDrafts,
    kpiFilter,
    onlyLinkedFilter,
    rowEvaluations,
    searchIndex,
  ])

  const rowComparator = useMemo(() => {
    if (!sortState) return undefined
    const { key, dir } = sortState
    const factor = dir === 'desc' ? -1 : 1

    const getSortValue = (row: PriceBenchmarkRowDto): string | number | null => {
      const info = rowEvaluations.get(row.productId)
      const draft = sortDrafts[row.productId]
      const modified = isDraftModified(row, draft)

      if (key.startsWith('site:')) {
        const siteId = key.slice(5)
        const cell = row.links?.[siteId]
        return toFinitePositive(cell?.manualPriceOverride ?? cell?.price)
      }

      switch (key) {
        case 'name':
          return row.name
        case 'stock':
          return row.availableStock
        case 'category_brand':
          return `${row.categoryName ?? ''} ${row.brandName ?? ''}`.trim()
        case 'purchase_cost':
          return toFinitePositive(row.purchaseCost)
        case 'margin': {
          const margin = computeMarginInfo(
            row.price,
            row.purchaseCost,
            activeFormula.minMarginPercent,
            activeFormula.minMarkupFixed,
          )
          return margin ? margin.marginPct : null
        }
        case 'our_price':
          return row.price
        case 'market_min':
          return info?.market.min ?? null
        case 'diff_pct':
          return info?.market.diffVsMinPct ?? null
        case 'recommended':
          return info?.evalResult.recommendedPrice ?? toFinitePositive(row.recommendedPrice)
        case 'draft_price':
          return modified && draft ? (parsePriceDraft(draft.priceInput) ?? row.price) : row.price
        default:
          return row.name
      }
    }

    return (a: PriceBenchmarkRowDto, b: PriceBenchmarkRowDto) => {
      const av = getSortValue(a)
      const bv = getSortValue(b)
      const aEmpty = av === null || av === undefined || av === '' || (typeof av === 'number' && Number.isNaN(av))
      const bEmpty = bv === null || bv === undefined || bv === '' || (typeof bv === 'number' && Number.isNaN(bv))
      if (aEmpty && bEmpty) return ukCompare(a.name, b.name)
      if (aEmpty) return 1
      if (bEmpty) return -1
      return compareSortableValues(av, bv) * factor || ukCompare(a.name, b.name)
    }
  }, [activeFormula.minMarginPercent, activeFormula.minMarkupFixed, rowEvaluations, sortDrafts, sortState])

  const resolvedColumns = useMemo(
    () => resolveTableColumns(activeTableConfig.columns, matrixSites),
    [activeTableConfig.columns, matrixSites],
  )
  const visibleColumns = useMemo(
    () => resolvedColumns.filter((c) => c.visible),
    [resolvedColumns],
  )

  const showsCurrentMargin = visibleColumns.some(col => col.builtinKey === 'purchase_cost')
  const rowGroups = useMemo(
    () =>
      groupBenchmarkRows(
        filteredRows,
        activeTableConfig.groupBy,
        activeSiteIds,
        activeFormula.ignoreOutOfStockCompetitors,
        drafts,
        rowComparator,
        rowEvaluations,
      ),
    [
      activeFormula.ignoreOutOfStockCompetitors,
      activeSiteIds,
      activeTableConfig.groupBy,
      drafts,
      filteredRows,
      rowComparator,
      rowEvaluations,
    ],
  )

  function toggleSort(key: BenchmarkSortKey, defaultDir: 'asc' | 'desc' = 'asc') {
    setSortState((prev) =>
      prev?.key === key
        ? { key, dir: prev.dir === 'asc' ? 'desc' : 'asc' }
        : { key, dir: defaultDir },
    )
  }

  const visibleSelectedCount = useMemo(
    () => filteredRows.reduce((acc, r) => acc + (selectedIds.has(r.productId) ? 1 : 0), 0),
    [filteredRows, selectedIds],
  )
  const allVisibleSelected = filteredRows.length > 0 && visibleSelectedCount === filteredRows.length

  const formulaApplicableCount = useMemo(() => {
    const targets =
      visibleSelectedCount > 0
        ? filteredRows.filter((r) => selectedIds.has(r.productId))
        : filteredRows
    return targets.reduce((acc, r) => {
      const rec = rowEvaluations.get(r.productId)?.evalResult.recommendedPrice ?? r.recommendedPrice
      return acc + (rec !== null && rec > 0 ? 1 : 0)
    }, 0)
  }, [filteredRows, rowEvaluations, selectedIds, visibleSelectedCount])

  function selectWorkspace(nextId: string | null) {
    if (!nextId) return
    const nextParams = new URLSearchParams(searchParams)
    nextParams.set('workspace', nextId)
    setSelectedIds(new Set())
    setSearchText('')
    setOnlyLinkedFilter(false)
    setKpiFilter('all')
    setSortState(null)
    setCollapsedGroups(new Set())
    setSearchParams(nextParams, { replace: true })
  }

  function toggleSelectAllVisible() {
    if (allVisibleSelected) {
      setSelectedIds(new Set())
    } else {
      setSelectedIds(new Set(filteredRows.map((r) => r.productId)))
    }
  }

  function toggleRowSelected(productId: string) {
    setSelectedIds((prev) => {
      const next = new Set(prev)
      if (next.has(productId)) next.delete(productId)
      else next.add(productId)
      return next
    })
  }

  function toggleGroupCollapsed(groupKey: string) {
    setCollapsedGroups((prev) => {
      const next = new Set(prev)
      if (next.has(groupKey)) next.delete(groupKey)
      else next.add(groupKey)
      return next
    })
  }

  // Draft editing helpers
  function ensureDraft(row: PriceBenchmarkRowDto, current: Record<string, BenchmarkRowDraft>): BenchmarkRowDraft {
    return (
      current[row.productId] ?? {
        priceInput: formatPriceDraft(row.price),
        oldPriceMode: 'unchanged',
        oldPriceInput: row.oldPrice ? formatPriceDraft(row.oldPrice) : '',
      }
    )
  }

  function updateRowPriceDraft(row: PriceBenchmarkRowDto, value: string) {
    setDrafts((prev) => {
      const base = ensureDraft(row, prev)
      const candidate: BenchmarkRowDraft = { ...base, priceInput: value }
      if (!isDraftModified(row, candidate)) {
        const rest = { ...prev }
        delete rest[row.productId]
        return rest
      }
      return { ...prev, [row.productId]: candidate }
    })
  }

  function updateRowOldPriceDraft(row: PriceBenchmarkRowDto, value: string) {
    setDrafts((prev) => {
      const base = ensureDraft(row, prev)
      const trimmed = value.trim()
      const candidate: BenchmarkRowDraft = trimmed
        ? { ...base, oldPriceMode: 'set', oldPriceInput: value }
        : { ...base, oldPriceMode: 'unchanged', oldPriceInput: '' }
      if (!isDraftModified(row, candidate)) {
        const rest = { ...prev }
        delete rest[row.productId]
        return rest
      }
      return { ...prev, [row.productId]: candidate }
    })
  }

  function toggleClearRowOldPrice(row: PriceBenchmarkRowDto) {
    setDrafts((prev) => {
      const base = ensureDraft(row, prev)
      const candidate: BenchmarkRowDraft =
        base.oldPriceMode === 'clear'
          ? { ...base, oldPriceMode: 'unchanged', oldPriceInput: row.oldPrice ? formatPriceDraft(row.oldPrice) : '' }
          : { ...base, oldPriceMode: 'clear', oldPriceInput: '' }
      if (!isDraftModified(row, candidate)) {
        const rest = { ...prev }
        delete rest[row.productId]
        return rest
      }
      return { ...prev, [row.productId]: candidate }
    })
  }

  function copyPriceIntoDraft(row: PriceBenchmarkRowDto, newPrice: number, newOldPrice?: number | null) {
    setDrafts((prev) => {
      const currentOld = toFinitePositive(row.oldPrice)
      let oldPriceMode: BenchmarkRowDraft['oldPriceMode'] = 'unchanged'
      let oldPriceInput = ''

      if (newOldPrice !== undefined) {
        if (newOldPrice === null) {
          oldPriceMode = currentOld !== null ? 'clear' : 'unchanged'
        } else if (newOldPrice > newPrice + 0.009) {
          oldPriceMode = 'set'
          oldPriceInput = formatPriceDraft(newOldPrice)
        }
      }

      const candidate: BenchmarkRowDraft = {
        priceInput: formatPriceDraft(newPrice),
        oldPriceMode,
        oldPriceInput,
      }
      if (!isDraftModified(row, candidate)) {
        const rest = { ...prev }
        delete rest[row.productId]
        return rest
      }
      return { ...prev, [row.productId]: candidate }
    })
  }

  function resetRowDraft(productId: string) {
    setDrafts((prev) => {
      const rest = { ...prev }
      delete rest[productId]
      return rest
    })
  }

  function handleFillDraftFromFormula() {
    const targets =
      visibleSelectedCount > 0
        ? filteredRows.filter((r) => selectedIds.has(r.productId))
        : filteredRows
    let filled = 0
    setDrafts((prev) => {
      const next = { ...prev }
      for (const row of targets) {
        const evalRes = rowEvaluations.get(row.productId)?.evalResult
        const recPrice = evalRes?.recommendedPrice ?? toFinitePositive(row.recommendedPrice)
        if (recPrice === null) continue
        const recOld = evalRes ? evalRes.recommendedOldPrice : toFinitePositive(row.recommendedOldPrice)
        const currentOld = toFinitePositive(row.oldPrice)

        let oldPriceMode: BenchmarkRowDraft['oldPriceMode'] = 'unchanged'
        let oldPriceInput = ''
        if (recOld === null) {
          oldPriceMode = currentOld !== null ? 'clear' : 'unchanged'
        } else if (recOld > recPrice + 0.009) {
          oldPriceMode = 'set'
          oldPriceInput = formatPriceDraft(recOld)
        }

        const candidate: BenchmarkRowDraft = {
          priceInput: formatPriceDraft(recPrice),
          oldPriceMode,
          oldPriceInput,
        }
        if (isDraftModified(row, candidate)) {
          next[row.productId] = candidate
          filled++
        } else {
          delete next[row.productId]
        }
      }
      return next
    })
    notifyInfo(`Заповнено чернетку за формулою: ${intFmt.format(filled)} товарів. Перевірте й натисніть «Застосувати ціни».`)
  }

  // Persist formula / table layout / siteIds to active workspace
  async function persistCurrentWorkspace(patch?: {
    siteIds?: string[]
    formula?: WorkspaceFormulaDto
    tableConfig?: WorkspaceTableConfigDto
    silentMessage?: string
  }) {
    if (!serverWorkspace) return
    setSavingWorkspaceMeta(true)
    try {
      const nextSiteIds = patch?.siteIds ?? serverWorkspace.siteIds
      const nextFormula = patch?.formula ?? activeFormula
      const nextConfig = patch?.tableConfig ?? activeTableConfig
      const payload: UpsertPriceBenchmarkWorkspaceRequest = {
        name: serverWorkspace.name,
        description: serverWorkspace.description,
        scope: serverWorkspace.scope,
        siteIds: nextSiteIds,
        tableConfig: {
          ...nextConfig,
          columns: reconcileColumnLayout(nextConfig.columns, matrixSites, nextSiteIds),
        },
        formula: nextFormula,
      }
      const res = await saveBenchmarkWorkspace(serverWorkspace.id, payload)
      if (!res.response.ok || !res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося зберегти налаштування таблиці.'))
        return
      }
      setFormulaOverrides((prev) => {
        const copy = { ...prev }
        delete copy[serverWorkspace.id]
        return copy
      })
      setConfigOverrides((prev) => {
        const copy = { ...prev }
        delete copy[serverWorkspace.id]
        return copy
      })
      workspacesQuery.reload()
      matrixQuery.reload()
      notifySuccess(patch?.silentMessage ?? 'Налаштування таблиці та правила збережено')
    } catch {
      notifyError(NETWORK_ERROR)
    } finally {
      setSavingWorkspaceMeta(false)
    }
  }

  async function handleWorkspaceModalSubmit(
    workspaceId: string | null,
    payload: UpsertPriceBenchmarkWorkspaceRequest,
  ) {
    setSavingWorkspaceMeta(true)
    setWorkspaceModalError(null)
    try {
      const res = await saveBenchmarkWorkspace(workspaceId, payload)
      if (!res.response.ok || !res.data) {
        setWorkspaceModalError(problemMessage(res.error, 'Не вдалося зберегти таблицю звірки.'))
        return
      }
      notifySuccess(workspaceId ? `Таблицю «${res.data.name}» оновлено` : `Таблицю «${res.data.name}» створено`)
      setWorkspaceModalMode('closed')
      workspacesQuery.reload()
      if (!workspaceId) {
        selectWorkspace(res.data.id)
      } else {
        matrixQuery.reload()
      }
    } catch {
      setWorkspaceModalError(NETWORK_ERROR)
    } finally {
      setSavingWorkspaceMeta(false)
    }
  }

  async function handleDeleteWorkspace(workspaceId: string) {
    setDeletingWorkspace(true)
    setWorkspaceModalError(null)
    try {
      const res = await deleteBenchmarkWorkspace(workspaceId)
      if (!res.response.ok) {
        setWorkspaceModalError(problemMessage(res.error, 'Не вдалося видалити таблицю.'))
        return
      }
      notifySuccess('Таблицю звірки видалено')
      setWorkspaceModalMode('closed')
      const nextRemaining = workspaces.filter((w) => w.id !== workspaceId)[0]?.id ?? null
      const nextParams = new URLSearchParams(searchParams)
      if (nextRemaining) nextParams.set('workspace', nextRemaining)
      else nextParams.delete('workspace')
      setSelectedIds(new Set())
      setSearchText('')
      setOnlyLinkedFilter(false)
      setKpiFilter('all')
      setSortState(null)
      setCollapsedGroups(new Set())
      setSearchParams(nextParams, { replace: true })
      workspacesQuery.reload()
    } catch {
      setWorkspaceModalError(NETWORK_ERROR)
    } finally {
      setDeletingWorkspace(false)
    }
  }

  // Quick one-click onboarding workspace creator
  async function handleQuickCreateOnboardingWorkspace(presetName: string, categoryId: string | null) {
    setSavingWorkspaceMeta(true)
    try {
      const enabledIds = allSites.filter((s) => s.isEnabled).map((s) => s.id)
      const res = await saveBenchmarkWorkspace(null, {
        name: presetName,
        description: 'Автоматично створена робоча таблиця моніторингу конкурентів',
        scope: {
          categoryId,
          includeSubcategories: true,
          brandIds: [],
          onlyInStock: false,
          onlyVisible: true,
          search: null,
          includedProductIds: [],
          excludedProductIds: [],
        },
        siteIds: enabledIds,
        tableConfig: {
          ...DEFAULT_TABLE_CONFIG,
          columns: reconcileColumnLayout(DEFAULT_TABLE_CONFIG.columns, allSites, enabledIds),
        },
        formula: DEFAULT_FORMULA,
      })
      if (!res.response.ok || !res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося створити таблицю звірки.'))
        return
      }
      notifySuccess(`Таблицю «${res.data.name}» створено`)
      workspacesQuery.reload()
      selectWorkspace(res.data.id)
    } catch {
      notifyError(NETWORK_ERROR)
    } finally {
      setSavingWorkspaceMeta(false)
    }
  }

  // Optimistic matrix cell updater
  const patchMatrixCell = useCallback(
    (productId: string, siteId: string, cell: CompetitorCellDto | null) => {
      if (!matrix) return
      matrixQuery.setData({
        ...matrix,
        rows: matrix.rows.map((r) => {
          if (r.productId !== productId) return r
          const nextLinks = { ...r.links }
          if (cell) nextLinks[siteId] = cell
          else delete nextLinks[siteId]
          return { ...r, links: nextLinks }
        }),
      })
    },
    [matrix, matrixQuery],
  )

  async function handleSaveCellLink(params: {
    productId: string
    siteId: string
    productUrl: string
    parseNow: boolean
    manualPriceOverride: number | null
  }): Promise<boolean> {
    const key = `${params.productId}:${params.siteId}`
    setBusyCells((prev) => new Set(prev).add(key))
    try {
      const res = await upsertCompetitorLink(params)
      if (!res.response.ok || !res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося зберегти посилання конкурента.'))
        return false
      }
      patchMatrixCell(params.productId, params.siteId, res.data)
      if (res.data.lastError && res.data.manualPriceOverride === null) {
        notifyInfo(`Посилання збережено, але автооновлення повернуло помилку: ${res.data.lastError}`)
      } else {
        notifySuccess('Ціну конкурента оновлено')
      }
      return true
    } catch {
      notifyError(NETWORK_ERROR)
      return false
    } finally {
      setBusyCells((prev) => {
        const next = new Set(prev)
        next.delete(key)
        return next
      })
    }
  }

  async function handleRefreshSingleCell(linkId: string, productId: string, siteId: string) {
    const key = `${productId}:${siteId}`
    setBusyCells((prev) => new Set(prev).add(key))
    try {
      const res = await refreshBenchmarkPrices({ linkIds: [linkId] })
      if (!res.response.ok || !res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося оновити ціну.'))
        return
      }
      const updated = res.data.updatedCells?.[0]
      if (updated) {
        patchMatrixCell(productId, siteId, updated)
      } else {
        matrixQuery.reload()
      }
      if (res.data.failed > 0) {
        notifyInfo(updated?.lastError || 'Сайт повернув помилку під час оновлення.')
      } else {
        notifySuccess('Ціну з сайту оновлено')
      }
    } catch {
      notifyError(NETWORK_ERROR)
    } finally {
      setBusyCells((prev) => {
        const next = new Set(prev)
        next.delete(key)
        return next
      })
    }
  }

  async function handleDeleteCellLink(linkId: string, productId: string, siteId: string) {
    const key = `${productId}:${siteId}`
    setBusyCells((prev) => new Set(prev).add(key))
    try {
      const res = await deleteCompetitorLink(linkId)
      if (!res.response.ok) {
        notifyError(problemMessage(res.error, 'Не вдалося відв’язати посилання.'))
        return
      }
      patchMatrixCell(productId, siteId, null)
      notifyInfo('Посилання відв’язано')
    } catch {
      notifyError(NETWORK_ERROR)
    } finally {
      setBusyCells((prev) => {
        const next = new Set(prev)
        next.delete(key)
        return next
      })
    }
  }

  async function handleRefreshScope(opts?: { siteId?: string }) {
    if (!activeWorkspaceId || refreshingAll) return
    setRefreshingAll(true)
    try {
      const productIds =
        !opts?.siteId && visibleSelectedCount > 0
          ? filteredRows.filter((r) => selectedIds.has(r.productId)).map((r) => r.productId)
          : null

      const res = await refreshBenchmarkPrices({
        workspaceId: activeWorkspaceId,
        productIds,
        siteIds: opts?.siteId ? [opts.siteId] : null,
      })
      if (!res.response.ok || !res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося оновити ціни конкурентів.'))
        return
      }
      matrixQuery.reload()
      sitesQuery.reload()
      notifySuccess(
        `Оновлено ціни: успішно ${res.data.succeeded} із ${res.data.total}${res.data.failed > 0 ? ` (помилок: ${res.data.failed})` : ''}`,
      )
    } catch {
      notifyError(NETWORK_ERROR)
    } finally {
      setRefreshingAll(false)
    }
  }

  const unattachedSites = useMemo(
    () => allSites.filter((s) => !activeSiteIds.includes(s.id)),
    [activeSiteIds, allSites],
  )

  const categoryOptions = useMemo(() => buildCategoryOptions(categories), [categories])
  const irrigationCategory = useMemo(
    () =>
      categoryOptions.find((c) => /все для поливу/i.test(c.name)) ??
      categoryOptions.find((c) => /полив/i.test(c.name)) ??
      null,
    [categoryOptions],
  )

  if (workspacesQuery.status === 'forbidden') {
    return <PageState kind="forbidden" />
  }

  if (workspacesQuery.isLoading) {
    return (
      <ListPage className="pb-page">
        <PageHeader title="Звірка цін" />
        <PageState kind="loading" />
      </ListPage>
    )
  }

  if (workspacesQuery.status === 'error') {
    return (
      <ListPage className="pb-page">
        <PageHeader title="Звірка цін" />
        <PageState
          kind="error"
          title="Не вдалося завантажити таблиці звірки цін"
          onRetry={workspacesQuery.reload}
        />
      </ListPage>
    )
  }

  // Empty onboarding state when no saved workspaces exist yet
  if (workspaces.length === 0) {
    return (
      <ListPage className="pb-page">
        <PageHeader
          title="Звірка цін"
          actions={
            canMutate ? (
              <>
                <Button
                  variant="default"
                  leftSection={<IconWorld size={16} />}
                  onClick={() => setSitesModalOpen(true)}
                >
                  Сайти конкурентів ({allSites.length})
                </Button>
                <Button
                  color="brand"
                  leftSection={<IconPlus size={16} />}
                  onClick={() => setWorkspaceModalMode('create')}
                >
                  Нова таблиця звірки
                </Button>
              </>
            ) : null
          }
        />

        <div className="pb-onboarding-card">
          <div className="pb-onboarding-badge">
            <IconScale size={24} stroke={1.8} />
          </div>
          <h2>Звірка цін і маржі</h2>
          <p>
            Порівнюйте ціни Poli-Valko з конкурентами в одній таблиці, контролюйте собівартість за прибутковими накладними, налаштовуйте формули округлення й оновлюйте ціни масово.
          </p>

          {canMutate ? (
            <div className="pb-onboarding-actions">
              <Button
                size="md"
                color="brand"
                leftSection={<IconSparkles size={18} />}
                loading={savingWorkspaceMeta}
                onClick={() =>
                  void handleQuickCreateOnboardingWorkspace(
                    irrigationCategory?.name ?? 'Все для поливу',
                    irrigationCategory?.value ?? null,
                  )
                }
              >
                Створити таблицю «{irrigationCategory?.name ?? 'Все для поливу'}»
              </Button>
              <Button
                size="md"
                variant="default"
                leftSection={<IconPlus size={18} />}
                onClick={() => setWorkspaceModalMode('create')}
              >
                Налаштувати власну вибірку
              </Button>
              <Button
                size="md"
                variant="subtle"
                color="gray"
                leftSection={<IconWorld size={18} />}
                onClick={() => setSitesModalOpen(true)}
              >
                Додати сайти конкурентів ({allSites.length})
              </Button>
            </div>
          ) : (
            <Text size="sm" c="dimmed">
              Збережених таблиць звірки ще немає. Зверніться до відповідального за каталог, щоб створити першу таблицю.
            </Text>
          )}

          {canMutate && categoryOptions.filter((c) => c.depth === 0).length > 0 ? (
            <div className="pb-onboarding-presets">
              <span>Швидкий старт за розділом каталогу:</span>
              <div className="pb-preset-chips-wrap">
                {categoryOptions
                  .filter((c) => c.depth === 0)
                  .slice(0, 6)
                  .map((cat) => (
                    <button
                      key={cat.value}
                      type="button"
                      className="pb-preset-chip"
                      onClick={() => void handleQuickCreateOnboardingWorkspace(cat.name, cat.value)}
                    >
                      {cat.name}
                    </button>
                  ))}
              </div>
            </div>
          ) : null}
        </div>

        <Suspense fallback={null}>
          {workspaceModalMode !== 'closed' ? (
            <WorkspaceEditorModal
              key="create-empty"
              opened
              workspace={null}
              categories={categories}
              brands={brands}
              sites={allSites}
              saving={savingWorkspaceMeta}
              deleting={false}
              error={workspaceModalError}
              onClose={() => setWorkspaceModalMode('closed')}
              onSubmit={(id, payload) => void handleWorkspaceModalSubmit(id, payload)}
              onOpenSitesManager={() => setSitesModalOpen(true)}
            />
          ) : null}

          {sitesModalOpen ? (
            <SitesManagerModal
              key={`sites-${allSites.length}`}
              opened
              sites={allSites}
              canEdit={canMutate}
              hasActiveWorkspace={false}
              onClose={() => setSitesModalOpen(false)}
              onSitesChanged={() => {
                sitesQuery.reload()
              }}
            />
          ) : null}
        </Suspense>
      </ListPage>
    )
  }

  return (
    <ListPage className="pb-page">
      <LeaveGuard
        when={dirtyRows.length > 0 || formulaDirty || configDirty}
        message="Зміни цін або налаштувань звірки не збережено. Піти зі сторінки без збереження?"
      />
      <PageHeader
        title="Звірка цін"
        actions={
          <>
            {canMutate && (formulaDirty || configDirty) ? (
              <Tooltip label="Зберегти вигляд таблиці і формулу розрахунку">
                <Button
                  variant="light"
                  color="brand"
                  aria-label="Зберегти вигляд і формулу"
                  leftSection={<IconDeviceFloppy size={16} />}
                  loading={savingWorkspaceMeta}
                  onClick={() => void persistCurrentWorkspace()}
                >
                  Зберегти вигляд
                </Button>
              </Tooltip>
            ) : null}

            {canMutate ? (
              <Tooltip
                label={
                  visibleSelectedCount > 0
                    ? `Оновити ціни конкурентів із сайтів для обраних товарів (${visibleSelectedCount})`
                    : 'Оновити ціни конкурентів із сайтів'
                }
              >
                <Button
                  variant="default"
                  aria-label={
                    visibleSelectedCount > 0
                      ? `Оновити ціни з сайтів (${visibleSelectedCount})`
                      : 'Оновити ціни з сайтів'
                  }
                  leftSection={<IconRefresh size={16} />}
                  loading={refreshingAll}
                  onClick={() => void handleRefreshScope()}
                >
                  {visibleSelectedCount > 0 ? `Оновити (${visibleSelectedCount})` : 'Оновити ціни'}
                </Button>
              </Tooltip>
            ) : null}

            {canMutate ? (
              <Tooltip label="Застосувати змінені ціни до каталогу">
                <Button
                  color="brand"
                  aria-label={
                    validDirtyRows.length > 0
                      ? `Застосувати ціни (${validDirtyRows.length})`
                      : 'Застосувати ціни'
                  }
                  leftSection={<IconCheck size={16} />}
                  disabled={validDirtyRows.length === 0 || invalidDirtyCount > 0}
                  onClick={() => setApplyModalOpen(true)}
                >
                  {validDirtyRows.length > 0 ? `Застосувати (${validDirtyRows.length})` : 'Застосувати ціни'}
                </Button>
              </Tooltip>
            ) : null}
          </>
        }
      />

      {/* Interactive Market Position & Margin KPI Strip */}
      <BenchmarkKpiStrip
        metrics={kpiMetrics}
        activeFilter={kpiFilter}
        onSelectFilter={setKpiFilter}
      />

      {invalidDirtyCount > 0 ? (
        <Alert color="red" icon={<IconAlertTriangle size={16} />}>
          У чернетці є <b>{invalidDirtyCount}</b> рядків із некоректною ціною (або стара ціна нижча за нову чи дорівнює їй). Виправте підсвічені поля перед збереженням.
        </Alert>
      ) : null}

      {/* Unified Workbench Card: Toolbar + Formula Constructor + Sticky Matrix */}
      <ListPageBody>
        <div
          className={`pb-matrix-card is-density-${activeTableConfig.density}`}
          data-fetching={matrixQuery.isFetching || undefined}
        >
          {/* Saved Workspaces & Workbench Toolbar */}
          <div className="pb-workbench-bar">
            <Select
              size="xs"
              className="pb-workspace-switcher"
              aria-label="Збережена таблиця звірки"
              placeholder="Оберіть таблицю"
              searchable
              filter={smartOptionsFilter}
              allowDeselect={false}
              value={activeWorkspaceId}
              data={workspaces.map((w) => ({ value: w.id, label: w.name }))}
              onChange={selectWorkspace}
            />
            <TextInput
              size="xs"
              className="pb-workbench-search"
              leftSection={<IconSearch size={14} />}
              aria-label="Пошук у таблиці"
              placeholder="Назва, код або артикул"
              value={searchText}
              onChange={(e) => setSearchText(e.currentTarget.value)}
              rightSection={searchText && (
                <ActionIcon size="xs" variant="subtle" color="gray" aria-label="Очистити пошук" onClick={() => setSearchText('')}>
                  <IconX size={12} />
                </ActionIcon>
              )}
            />

            <Popover width="min(300px, calc(100vw - 24px))" position="bottom-end" shadow="md" trapFocus>
              <Popover.Target>
                <Button size="xs" variant={filterCount ? 'filled' : 'default'} leftSection={<IconAdjustmentsHorizontal size={15} />}>
                  Фільтри{filterCount > 0 && ` · ${filterCount}`}
                </Button>
              </Popover.Target>
              <Popover.Dropdown>
                <FocusTrap.InitialFocus />
                <Stack gap="sm">
                  <Select
                    size="xs"
                    label="Сортування"
                    clearable
                    searchable
                    comboboxProps={{ withinPortal: false }}
                    filter={smartOptionsFilter}
                    aria-label="Сортування рядків таблиці"
                    placeholder="За замовчуванням"
                    value={sortState ? `${sortState.key}:${sortState.dir}` : null}
                    data={sortOptions}
                    onChange={(val) => {
                      if (!val) return setSortState(null)
                      const idx = val.lastIndexOf(':')
                      setSortState({
                        key: val.slice(0, idx) as BenchmarkSortKey,
                        dir: val.slice(idx + 1) === 'desc' ? 'desc' : 'asc',
                      })
                    }}
                  />
                  <Switch
                    size="xs"
                    label="Лише з прив’язками"
                    checked={onlyLinkedFilter}
                    onChange={(e) => setOnlyLinkedFilter(e.currentTarget.checked)}
                  />
                  <Button
                    variant="default"
                    size="compact-sm"
                    disabled={!filterCount}
                    onClick={() => { setSortState(null); setOnlyLinkedFilter(false); setKpiFilter('all') }}
                  >
                    Скинути фільтри й сортування
                  </Button>
                </Stack>
              </Popover.Dropdown>
            </Popover>

            {canMutate && (
              <Button
                size="xs"
                variant="default"
                leftSection={<IconRadar size={15} />}
                disabled={allSites.length === 0}
                onClick={() => setBulkModalOpen(true)}
              >
                Прайс або категорія
              </Button>
            )}

            <Menu position="bottom-end" shadow="md" withinPortal>
              <Menu.Target>
                <Button size="xs" className="pb-table-menu" variant="default" rightSection={<IconChevronDown size={14} />}>
                  Таблиця{configDirty && ' •'}
                </Button>
              </Menu.Target>
              <Menu.Dropdown>
                <Menu.Item leftSection={<IconLayoutColumns size={15} />} onClick={() => setConstructorOpen(true)}>
                  Конструктор таблиці
                </Menu.Item>
                <Menu.Item leftSection={<IconWorld size={15} />} onClick={() => setSitesModalOpen(true)}>
                  Сайти конкурентів ({allSites.length})
                </Menu.Item>
                {canMutate && (
                  <>
                    <Menu.Divider />
                    <Menu.Item
                      disabled={!serverWorkspace}
                      leftSection={<IconAdjustmentsHorizontal size={15} />}
                      onClick={() => { setWorkspaceModalError(null); setWorkspaceModalMode('edit') }}
                    >
                      Налаштування таблиці
                    </Menu.Item>
                    <Menu.Item
                      leftSection={<IconPlus size={15} />}
                      onClick={() => { setWorkspaceModalError(null); setWorkspaceModalMode('create') }}
                    >
                      Нова таблиця
                    </Menu.Item>
                  </>
                )}
              </Menu.Dropdown>
            </Menu>
          </div>

          {/* Visual Formula & Rule Constructor */}
          <FormulaConstructorPanel
            formula={activeFormula}
            sites={matrixSites}
            canEdit={canMutate}
            formulaDirty={formulaDirty}
            savingFormula={savingWorkspaceMeta}
            selectedCount={visibleSelectedCount}
            applicableCount={formulaApplicableCount}
            dirtyRowsCount={dirtyRows.length}
            onChange={setFormula}
            onSaveFormula={() =>
              void persistCurrentWorkspace({
                formula: activeFormula,
                silentMessage: 'Формулу ціноутворення збережено у таблицю',
              })
            }
            onFillDraftFromFormula={handleFillDraftFromFormula}
            onResetDrafts={() => setDrafts({})}
          />

          <div className="pb-matrix-scroll">
            <table className="pb-matrix-table" aria-label="Таблиця звірки цін">
              <thead>
                <tr>
                  <th
                    className="pb-th pb-th-select is-sticky-left"
                    style={{ width: SELECT_COL_WIDTH, minWidth: SELECT_COL_WIDTH, left: 0 }}
                  >
                    <Checkbox
                      size="xs"
                      aria-label="Вибрати всі відфільтровані товари"
                      checked={allVisibleSelected}
                      indeterminate={visibleSelectedCount > 0 && !allVisibleSelected}
                      onChange={toggleSelectAllVisible}
                    />
                  </th>

                  {visibleColumns.map((col) => {
                    const stickyStyle: React.CSSProperties = {
                      width: col.width,
                      minWidth: col.minWidth,
                    }
                    const classes = ['pb-th']
                    if (col.pinned === 'left' && col.stickyLeft !== undefined) {
                      stickyStyle.left = col.stickyLeft
                      classes.push('is-sticky-left')
                    } else if (col.pinned === 'right' && col.stickyRight !== undefined) {
                      stickyStyle.right = col.stickyRight
                      classes.push('is-sticky-right')
                    }
                    if (col.shadowEdge === 'left') classes.push('has-shadow-left')
                    if (col.shadowEdge === 'right') classes.push('has-shadow-right')
                    if (col.builtinKey && col.builtinKey !== 'product' && col.builtinKey !== 'category_brand') {
                      classes.push('is-num')
                    }

                    if (col.kind === 'site' && col.site) {
                      const site = col.site
                      const siteSortKey: BenchmarkSortKey = `site:${site.id}`
                      const isSiteSorted = sortState?.key === siteSortKey
                      const SiteSortIcon = isSiteSorted
                        ? sortState.dir === 'asc'
                          ? IconArrowUp
                          : IconArrowDown
                        : IconArrowsSort
                      return (
                        <th
                          key={col.key}
                          className={classes.join(' ')}
                          style={stickyStyle}
                          aria-sort={isSiteSorted ? (sortState.dir === 'asc' ? 'ascending' : 'descending') : 'none'}
                        >
                          <div className="pb-site-th-inner">
                            <button
                              type="button"
                              className="pb-th-sort-btn pb-site-th-title"
                              onClick={() => toggleSort(siteSortKey, 'asc')}
                              title={`Сортувати за ціною «${site.name}»`}
                            >
                              <span
                                className="pb-site-dot"
                                style={{ backgroundColor: site.color || '#00a046' }}
                              />
                              <span className="pb-site-th-name" title={`${site.name} (${site.domain})`}>
                                {site.name}
                              </span>
                              <SiteSortIcon
                                size={12}
                                stroke={1.8}
                                aria-hidden="true"
                                style={{ opacity: isSiteSorted ? 1 : 0.4 }}
                              />
                            </button>
                            {canMutate ? (
                              <Tooltip label={`Оновити всі ціни з ${site.name}`}>
                                <ActionIcon
                                  size={20}
                                  variant="subtle"
                                  color="gray"
                                  loading={refreshingAll}
                                  aria-label={`Оновити ціни з ${site.name}`}
                                  onClick={() => void handleRefreshScope({ siteId: site.id })}
                                >
                                  <IconRefresh size={12} />
                                </ActionIcon>
                              </Tooltip>
                            ) : null}
                          </div>
                          <div className="pb-site-th-domain">{site.domain}</div>
                        </th>
                      )
                    }

                    const primarySort: { key: BenchmarkSortKey; label?: string; defaultDir: 'asc' | 'desc' } | null =
                      col.builtinKey === 'product'
                        ? { key: 'name', label: 'Товар', defaultDir: 'asc' }
                        : col.builtinKey === 'category_brand'
                          ? { key: 'category_brand', defaultDir: 'asc' }
                          : col.builtinKey === 'purchase_cost'
                            ? { key: 'purchase_cost', label: 'Собівартість', defaultDir: 'desc' }
                            : col.builtinKey === 'our_price'
                              ? { key: 'our_price', defaultDir: 'desc' }
                              : col.builtinKey === 'market_summary'
                                ? { key: 'market_min', defaultDir: 'asc' }
                                : col.builtinKey === 'recommended'
                                  ? { key: 'recommended', defaultDir: 'desc' }
                                  : col.builtinKey === 'draft_price'
                                    ? { key: 'draft_price', defaultDir: 'desc' }
                                    : null

                    const secondarySort: { key: BenchmarkSortKey; label: string; defaultDir: 'asc' | 'desc' } | null =
                      col.builtinKey === 'product'
                        ? { key: 'stock', label: 'Залишок', defaultDir: 'desc' }
                        : col.builtinKey === 'purchase_cost'
                          ? { key: 'margin', label: 'Маржа %', defaultDir: 'asc' }
                          : col.builtinKey === 'market_summary'
                            ? { key: 'diff_pct', label: 'Різниця %', defaultDir: 'desc' }
                            : null

                    const isPrimarySorted = primarySort != null && sortState?.key === primarySort.key
                    const isSecondarySorted = secondarySort != null && sortState?.key === secondarySort.key
                    const PrimaryIcon = isPrimarySorted
                      ? sortState.dir === 'asc'
                        ? IconArrowUp
                        : IconArrowDown
                      : IconArrowsSort
                    const SecondaryIcon = isSecondarySorted
                      ? sortState.dir === 'asc'
                        ? IconArrowUp
                        : IconArrowDown
                      : IconArrowsSort

                    // Built-in header; on 'our_price' also offer inline '+ Сайт' quick button if user wants to add a site column fast!
                    return (
                      <th
                        key={col.key}
                        className={classes.join(' ')}
                        style={stickyStyle}
                        aria-sort={
                          isPrimarySorted || isSecondarySorted
                            ? sortState?.dir === 'asc'
                              ? 'ascending'
                              : 'descending'
                            : 'none'
                        }
                      >
                        <div className="pb-builtin-th-inner">
                          {primarySort ? (
                            <button
                              type="button"
                              className="pb-th-sort-btn"
                              onClick={() => toggleSort(primarySort.key, primarySort.defaultDir)}
                            >
                              <span>{primarySort.label ?? col.label}</span>
                              <PrimaryIcon
                                size={13}
                                stroke={1.8}
                                aria-hidden="true"
                                style={{ opacity: isPrimarySorted ? 1 : 0.4 }}
                              />
                            </button>
                          ) : (
                            <span>{col.label}</span>
                          )}
                          {secondarySort ? (
                            <button
                              type="button"
                              className={`pb-th-sort-sub${isSecondarySorted ? ' is-active' : ''}`}
                              onClick={() => toggleSort(secondarySort.key, secondarySort.defaultDir)}
                              title={`Сортувати за: ${secondarySort.label}`}
                            >
                              <span>{secondarySort.label}</span>
                              <SecondaryIcon
                                size={11}
                                stroke={1.8}
                                aria-hidden="true"
                                style={{ opacity: isSecondarySorted ? 1 : 0.5 }}
                              />
                            </button>
                          ) : null}
                          {col.builtinKey === 'our_price' && canMutate ? (
                            unattachedSites.length > 0 ? (
                              <Menu position="bottom-start" shadow="md" withinPortal>
                                <Menu.Target>
                                  <Tooltip label="Додати колонку сайту конкурента">
                                    <ActionIcon
                                      size={20}
                                      variant="light"
                                      color="brand"
                                      radius="xl"
                                      aria-label="Додати сайт у таблицю"
                                    >
                                      <IconPlus size={12} />
                                    </ActionIcon>
                                  </Tooltip>
                                </Menu.Target>
                                <Menu.Dropdown>
                                  <Menu.Label>Підключити наявний сайт</Menu.Label>
                                  {unattachedSites.map((s) => (
                                    <Menu.Item
                                      key={s.id}
                                      leftSection={
                                        <span
                                          className="pb-site-dot"
                                          style={{ backgroundColor: s.color || '#00a046' }}
                                        />
                                      }
                                      onClick={() =>
                                        void persistCurrentWorkspace({
                                          siteIds: [...activeSiteIds, s.id],
                                          silentMessage: `Колонку «${s.name}» додано в таблицю`,
                                        })
                                      }
                                    >
                                      {s.name} ({s.domain})
                                    </Menu.Item>
                                  ))}
                                  <Menu.Divider />
                                  <Menu.Item
                                    leftSection={<IconPlus size={14} />}
                                    onClick={() => setSitesModalOpen(true)}
                                  >
                                    Створити новий сайт...
                                  </Menu.Item>
                                </Menu.Dropdown>
                              </Menu>
                            ) : (
                              <Tooltip label="Додати сайт конкурента (+ колонка)">
                                <ActionIcon
                                  size={20}
                                  variant="light"
                                  color="brand"
                                  radius="xl"
                                  aria-label="Додати новий сайт"
                                  onClick={() => setSitesModalOpen(true)}
                                >
                                  <IconPlus size={12} />
                                </ActionIcon>
                              </Tooltip>
                            )
                          ) : null}
                        </div>
                      </th>
                    )
                  })}
                </tr>
              </thead>

              <tbody>
                {matrixQuery.isLoading ? (
                  Array.from({ length: 8 }).map((_, idx) => (
                    <tr key={idx}>
                      <td colSpan={visibleColumns.length + 1} className="pb-td">
                        <Skeleton height={32} radius="sm" />
                      </td>
                    </tr>
                  ))
                ) : matrixQuery.status === 'error' ? (
                  <tr>
                    <td colSpan={visibleColumns.length + 1} className="pb-empty-cell">
                      <StackGapError onRetry={matrixQuery.reload} />
                    </td>
                  </tr>
                ) : filteredRows.length === 0 ? (
                  <tr>
                    <td colSpan={visibleColumns.length + 1} className="pb-empty-cell">
                      <Text size="sm" c="dimmed" fw={500}>
                        За обраними фільтрами товарів не знайдено.
                      </Text>
                      {kpiFilter !== 'all' || searchText || onlyLinkedFilter ? (
                        <Button
                          mt={8}
                          size="xs"
                          variant="default"
                          onClick={() => {
                            setKpiFilter('all')
                            setSearchText('')
                            setOnlyLinkedFilter(false)
                          }}
                        >
                          Скинути швидкі фільтри
                        </Button>
                      ) : null}
                    </td>
                  </tr>
                ) : (
                  rowGroups.map((group) => {
                    const showGroupHeader = activeTableConfig.groupBy !== 'none'
                    const isCollapsed = showGroupHeader && collapsedGroups.has(group.key)

                    return (
                      <Fragment key={group.key}>
                        {showGroupHeader ? (
                          <tr className="pb-group-row" onClick={() => toggleGroupCollapsed(group.key)}>
                            <td colSpan={visibleColumns.length + 1} className="pb-group-td">
                              <div className="pb-group-bar">
                                <span className="pb-group-chevron">
                                  {isCollapsed ? <IconChevronRight size={15} /> : <IconChevronDown size={15} />}
                                </span>
                                <strong className="pb-group-title">
                                  {group.sublabel ? `${group.sublabel} / ` : ''}
                                  {group.label}
                                </strong>
                                <Badge size="xs" variant="light" color="gray">
                                  {group.totalCount} тов.
                                </Badge>
                                <span className="pb-group-stat">
                                  Прив’язано: <b>{group.linkedCount}</b>
                                </span>
                                {group.cheaperCount > 0 ? (
                                  <span className="pb-group-stat is-good">
                                    Дешевші: <b>{group.cheaperCount}</b>
                                  </span>
                                ) : null}
                                {group.pricierCount > 0 ? (
                                  <span className="pb-group-stat is-warn">
                                    Дорожчі: <b>{group.pricierCount}</b>
                                  </span>
                                ) : null}
                                {group.avgMarginPct !== null ? (
                                  <span className="pb-group-stat">
                                    Сер. маржа: <b>{group.avgMarginPct}%</b>
                                  </span>
                                ) : null}
                                {group.draftCount > 0 ? (
                                  <Badge size="xs" color="brand" variant="filled">
                                    Змін: {group.draftCount}
                                  </Badge>
                                ) : null}
                              </div>
                            </td>
                          </tr>
                        ) : null}

                        {!isCollapsed
                          ? group.rows.map((row) => {
                              const info = rowEvaluations.get(row.productId)!
                              const market = info.market
                              const evalRes = info.evalResult
                              const draft = drafts[row.productId]
                              const modified = isDraftModified(row, draft)
                              const draftValid = !modified || !draft || isDraftRowValid(draft)
                              const selected = selectedIds.has(row.productId)

                              const priceInputVal = draft ? draft.priceInput : formatPriceDraft(row.price)
                              const parsedDraftPrice = parsePriceDraft(priceInputVal)
                              const effectiveNewPrice = modified ? parsedDraftPrice : row.price

                              const curMargin = computeMarginInfo(
                                row.price,
                                row.purchaseCost,
                                activeFormula.minMarginPercent,
                                activeFormula.minMarkupFixed,
                              )
                              const newMargin = computeMarginInfo(
                                effectiveNewPrice,
                                row.purchaseCost,
                                activeFormula.minMarginPercent,
                                activeFormula.minMarkupFixed,
                              )

                              const recPrice =
                                evalRes.recommendedPrice ?? toFinitePositive(row.recommendedPrice)
                              const recOldPrice = evalRes.recommendedPrice
                                ? evalRes.recommendedOldPrice
                                : toFinitePositive(row.recommendedOldPrice)

                              return (
                                <tr
                                  key={row.productId}
                                  className={[
                                    'pb-row',
                                    selected ? 'is-selected' : '',
                                    modified ? 'is-dirty' : '',
                                    !draftValid ? 'is-invalid' : '',
                                  ]
                                    .filter(Boolean)
                                    .join(' ')}
                                >
                                  <td
                                    className="pb-td pb-td-select is-sticky-left"
                                    style={{ width: SELECT_COL_WIDTH, left: 0 }}
                                  >
                                    <Checkbox
                                      size="xs"
                                      aria-label={`Вибрати ${row.name}`}
                                      checked={selected}
                                      onChange={() => toggleRowSelected(row.productId)}
                                    />
                                  </td>

                                  {visibleColumns.map((col) => {
                                    const cellStyle: React.CSSProperties = { width: col.width }
                                    const tdClasses = ['pb-td']
                                    if (col.pinned === 'left' && col.stickyLeft !== undefined) {
                                      cellStyle.left = col.stickyLeft
                                      tdClasses.push('is-sticky-left')
                                    } else if (col.pinned === 'right' && col.stickyRight !== undefined) {
                                      cellStyle.right = col.stickyRight
                                      tdClasses.push('is-sticky-right')
                                    }
                                    if (col.shadowEdge === 'left') tdClasses.push('has-shadow-left')
                                    if (col.shadowEdge === 'right') tdClasses.push('has-shadow-right')

                                    if (col.kind === 'site' && col.site) {
                                      const cell = row.links?.[col.site.id]
                                      const cellBusy = busyCells.has(`${row.productId}:${col.site.id}`)
                                      return (
                                        <td key={col.key} className={tdClasses.join(' ')} style={cellStyle}>
                                          <CompetitorCellView
                                            row={row}
                                            site={col.site}
                                            cell={cell}
                                            canEdit={canMutate}
                                            highlightThresholdPct={activeTableConfig.highlightThresholdPct}
                                            showSparklines={activeTableConfig.showSparklines}
                                            busy={cellBusy}
                                            onSaveLink={handleSaveCellLink}
                                            onRefreshCell={(linkId) =>
                                              handleRefreshSingleCell(linkId, row.productId, col.site!.id)
                                            }
                                            onDeleteLink={handleDeleteCellLink}
                                          />
                                        </td>
                                      )
                                    }

                                    switch (col.builtinKey) {
                                      case 'product':
                                        return (
                                          <td key={col.key} className={tdClasses.join(' ')} style={cellStyle}>
                                            <div className="pb-prod-cell">
                                              {row.imageUrl ? (
                                                <img
                                                  src={row.imageUrl}
                                                  alt=""
                                                  className="pb-prod-thumb"
                                                  loading="lazy"
                                                />
                                              ) : (
                                                <span className="pb-prod-thumb is-placeholder" aria-hidden="true">
                                                  <IconPackage size={13} />
                                                </span>
                                              )}
                                              <div className="pb-prod-meta">
                                                <Link
                                                  to={`/catalog/products/${encodeURIComponent(row.productId)}`}
                                                  className="pb-prod-link"
                                                  title={row.name}
                                                >
                                                  {row.name}
                                                </Link>
                                                <div className="pb-prod-sub">
                                                  <ProductCode id={row.productId} /><span className="pb-sku-code">Арт. {row.sku}</span>
                                                  <span
                                                    className={`pb-stock-pill ${row.availableStock > 0 ? 'is-in' : 'is-out'}`}
                                                  >
                                                    {row.availableStock > 0
                                                      ? `${qtyFmt.format(row.availableStock)} шт`
                                                      : '0 шт'}
                                                  </span>
                                                  {!row.isVisible ? (
                                                    <span className="pb-hidden-tag">Прихований</span>
                                                  ) : null}
                                                </div>
                                              </div>
                                            </div>
                                          </td>
                                        )

                                      case 'category_brand':
                                        return (
                                          <td key={col.key} className={tdClasses.join(' ')} style={cellStyle}>
                                            <div className="pb-cat-cell">
                                              <span className="pb-cat-name" title={row.categoryName}>
                                                {row.categoryName}
                                              </span>
                                              {row.brandName ? (
                                                <span className="pb-cat-brand">{row.brandName}</span>
                                              ) : null}
                                            </div>
                                          </td>
                                        )

                                      case 'purchase_cost':
                                        return (
                                          <td
                                            key={col.key}
                                            className={`${tdClasses.join(' ')} is-num`}
                                            style={cellStyle}
                                          >
                                            {row.purchaseCost !== null && row.purchaseCost > 0 ? (
                                              <Tooltip
                                                label={`Останнє надходження: ${row.supplierName || 'Постачальник не вказаний'}${row.purchaseDate ? ` · ${row.purchaseDate}` : ''}`}
                                              >
                                                <div className="pb-cost-cell">
                                                  <span className="app-money">
                                                    {formatMoneyCompact(row.purchaseCost)}
                                                  </span>
                                                  {curMargin ? (
                                                    <span
                                                      className={`pb-margin-sub ${curMargin.hasWarning ? 'is-danger' : ''}`}
                                                    >
                                                      {formatMoneyCompact(curMargin.marginUah)} ({curMargin.marginPct}%)
                                                    </span>
                                                  ) : null}
                                                </div>
                                              </Tooltip>
                                            ) : (
                                              <span className="pb-muted-dash" title="Немає прибуткових накладних">
                                                —
                                              </span>
                                            )}
                                          </td>
                                        )

                                      case 'our_price':
                                        return (
                                          <td
                                            key={col.key}
                                            className={`${tdClasses.join(' ')} is-num`}
                                            style={cellStyle}
                                          >
                                            <div className="pb-our-price-cell">
                                              <strong className="app-money pb-our-price-val">
                                                {formatMoneyCompact(row.price)}
                                              </strong>
                                              {row.oldPrice && row.oldPrice > row.price ? (
                                                <s className="pb-comp-old">{formatMoneyCompact(row.oldPrice)}</s>
                                              ) : null}
                                            </div>
                                          </td>
                                        )

                                      case 'market_summary':
                                        return (
                                          <td
                                            key={col.key}
                                            className={`${tdClasses.join(' ')} is-num`}
                                            style={cellStyle}
                                          >
                                            <MarketRangeSummary
                                              ourPrice={row.price}
                                              stats={market}
                                              highlightThresholdPct={activeTableConfig.highlightThresholdPct}
                                            />
                                          </td>
                                        )

                                      case 'recommended':
                                        return (
                                          <td
                                            key={col.key}
                                            className={`${tdClasses.join(' ')} is-num`}
                                            style={cellStyle}
                                          >
                                            {recPrice !== null ? (
                                              <div className="pb-rec-cell">
                                                <Group gap={4} justify="flex-end" wrap="nowrap">
                                                  {evalRes.clampedByMargin ? (
                                                    <Tooltip label="Спрацював захист мінімальної маржі від собівартості">
                                                      <span className="pb-guard-shield">
                                                        <IconShieldCheck size={13} />
                                                      </span>
                                                    </Tooltip>
                                                  ) : null}
                                                  <button
                                                    type="button"
                                                    className="pb-rec-apply-btn"
                                                    disabled={!canMutate}
                                                    title={
                                                      canMutate
                                                        ? 'Натисніть, щоб перенести у «Нову ціну»'
                                                        : undefined
                                                    }
                                                    onClick={() =>
                                                      copyPriceIntoDraft(row, recPrice, recOldPrice)
                                                    }
                                                  >
                                                    {formatMoneyCompact(recPrice)}
                                                  </button>
                                                </Group>
                                                {recOldPrice && recOldPrice > recPrice ? (
                                                  <s className="pb-comp-old">
                                                    {formatMoneyCompact(recOldPrice)}
                                                  </s>
                                                ) : null}
                                              </div>
                                            ) : (
                                              <Tooltip label={evalRes.reason ?? 'Недостатньо даних для формули'}>
                                                <span className="pb-muted-dash">—</span>
                                              </Tooltip>
                                            )}
                                          </td>
                                        )

                                      case 'draft_price':
                                      default:
                                        return (
                                          <td
                                            key={col.key}
                                            className={`${tdClasses.join(' ')} is-num`}
                                            style={cellStyle}
                                          >
                                            <div className="pb-draft-cell">
                                              <div className="pb-draft-inputs">
                                                <TextInput
                                                  size="xs"
                                                  className="pb-price-input"
                                                  inputMode="decimal"
                                                  disabled={!canMutate}
                                                  error={modified && (parsedDraftPrice === null || parsedDraftPrice <= 0)}
                                                  aria-label={`Нова ціна для ${row.sku}`}
                                                  value={priceInputVal}
                                                  onChange={(e) =>
                                                    updateRowPriceDraft(row, e.currentTarget.value)
                                                  }
                                                />

                                                {draft?.oldPriceMode === 'clear' ? (
                                                  <Tooltip label="Перекреслену ціну буде очищено (натисніть, щоб скасувати)">
                                                    <button
                                                      type="button"
                                                      className="pb-clear-old-pill"
                                                      onClick={() => toggleClearRowOldPrice(row)}
                                                    >
                                                      без старої ×
                                                    </button>
                                                  </Tooltip>
                                                ) : (
                                                  <TextInput
                                                    size="xs"
                                                    className="pb-old-price-input"
                                                    inputMode="decimal"
                                                    disabled={!canMutate}
                                                    placeholder={
                                                      row.oldPrice
                                                        ? formatPriceDraft(row.oldPrice)
                                                        : 'Стара ₴'
                                                    }
                                                    error={
                                                      draft?.oldPriceMode === 'set' &&
                                                      !draftValid
                                                    }
                                                    aria-label={`Стара ціна для ${row.sku}`}
                                                    value={draft?.oldPriceMode === 'set' ? draft.oldPriceInput : ''}
                                                    onChange={(e) =>
                                                      updateRowOldPriceDraft(row, e.currentTarget.value)
                                                    }
                                                  />
                                                )}
                                              </div>

                                              <div className="pb-draft-footer">
                                                {newMargin && (modified || !showsCurrentMargin || newMargin.hasWarning || newMargin.belowCost) ? (
                                                  <Tooltip
                                                    label={
                                                      newMargin.belowCost
                                                        ? `Нижче собівартості (${formatMoneyCompact(row.purchaseCost)})!`
                                                        : `Маржа: ${formatMoneyCompact(newMargin.marginUah)} · Націнка: ${newMargin.markupPct}%`
                                                    }
                                                  >
                                                    <span
                                                      className={`pb-draft-margin-badge ${newMargin.belowCost ? 'is-below-cost' : newMargin.hasWarning ? 'is-warn' : 'is-ok'}`}
                                                    >
                                                      {newMargin.marginPct}% ({formatMoneyCompact(newMargin.marginUah)})
                                                    </span>
                                                  </Tooltip>
                                                ) : null}

                                                {canMutate ? (
                                                  <div className="pb-draft-quick-btns">
                                                    {recPrice !== null ? (
                                                      <Tooltip label={`Підставити за формулою (${formatMoneyCompact(recPrice)})`}>
                                                        <ActionIcon
                                                          size={20}
                                                          variant="subtle"
                                                          color="brand"
                                                          aria-label="Підставити за формулою"
                                                          onClick={() =>
                                                            copyPriceIntoDraft(row, recPrice, recOldPrice)
                                                          }
                                                        >
                                                          <IconWand size={12} />
                                                        </ActionIcon>
                                                      </Tooltip>
                                                    ) : null}

                                                    {market.min !== null ? (
                                                      <Tooltip label={`Підставити мін. ціну ринку (${formatMoneyCompact(market.min)})`}>
                                                        <ActionIcon
                                                          size={20}
                                                          variant="subtle"
                                                          color="gray"
                                                          aria-label="Підставити мінімальну ціну конкурента"
                                                          onClick={() => copyPriceIntoDraft(row, market.min!)}
                                                        >
                                                          <IconArrowDownToArc size={12} />
                                                        </ActionIcon>
                                                      </Tooltip>
                                                    ) : null}

                                                    {row.oldPrice !== null || draft?.oldPriceMode === 'set' ? (
                                                      <Tooltip label="Прибрати перекреслену стару ціну">
                                                        <ActionIcon
                                                          size={20}
                                                          variant={draft?.oldPriceMode === 'clear' ? 'filled' : 'subtle'}
                                                          color={draft?.oldPriceMode === 'clear' ? 'orange' : 'gray'}
                                                          aria-label="Очистити стару ціну"
                                                          onClick={() => toggleClearRowOldPrice(row)}
                                                        >
                                                          <IconX size={12} />
                                                        </ActionIcon>
                                                      </Tooltip>
                                                    ) : null}

                                                    {modified ? (
                                                      <Tooltip label="Скинути зміни в цьому рядку">
                                                        <ActionIcon
                                                          size={20}
                                                          variant="subtle"
                                                          color="gray"
                                                          aria-label="Скинути рядок"
                                                          onClick={() => resetRowDraft(row.productId)}
                                                        >
                                                          <IconRotate2 size={12} />
                                                        </ActionIcon>
                                                      </Tooltip>
                                                    ) : null}
                                                  </div>
                                                ) : null}
                                              </div>
                                            </div>
                                          </td>
                                        )
                                    }
                                  })}
                                </tr>
                              )
                            })
                          : null}
                      </Fragment>
                    )
                  })
                )}
              </tbody>
            </table>
          </div>
        </div>
      </ListPageBody>

      <Suspense fallback={null}>
        {/* Advanced Table Constructor Drawer */}
        {constructorOpen ? (
          <TableConstructorDrawer
            opened
            tableConfig={activeTableConfig}
            sites={matrixSites}
            activeSiteIds={activeSiteIds}
            canEdit={canMutate}
            configDirty={configDirty}
            saving={savingWorkspaceMeta}
            onClose={() => setConstructorOpen(false)}
            onChange={setTableConfig}
            onSave={() =>
              void persistCurrentWorkspace({
                tableConfig: activeTableConfig,
                silentMessage: 'Вигляд і колонки таблиці збережено',
              })
            }
          />
        ) : null}

        {/* Create / Edit Saved Workspace Modal */}
        {workspaceModalMode !== 'closed' ? (
          <WorkspaceEditorModal
            key={workspaceModalMode === 'edit' ? (serverWorkspace?.id ?? 'edit') : 'create'}
            opened
            workspace={workspaceModalMode === 'edit' ? serverWorkspace : null}
            categories={categories}
            brands={brands}
            sites={allSites}
            saving={savingWorkspaceMeta}
            deleting={deletingWorkspace}
            error={workspaceModalError}
            onClose={() => setWorkspaceModalMode('closed')}
            onSubmit={(id, payload) => void handleWorkspaceModalSubmit(id, payload)}
            onDelete={
              workspaceModalMode === 'edit' && workspaces.length > 1
                ? (id) => void handleDeleteWorkspace(id)
                : undefined
            }
            onOpenSitesManager={() => {
              setWorkspaceModalMode('closed')
              setSitesModalOpen(true)
            }}
          />
        ) : null}

        {/* Competitor Sites & Parser Selector Tester Modal */}
        {sitesModalOpen ? (
          <SitesManagerModal
            key={`sites-modal-${allSites.length}`}
            opened
            sites={allSites}
            canEdit={canMutate}
            hasActiveWorkspace={Boolean(serverWorkspace)}
            onClose={() => setSitesModalOpen(false)}
            onSitesChanged={(createdAndAttachSiteId) => {
              sitesQuery.reload()
              if (createdAndAttachSiteId && serverWorkspace && !activeSiteIds.includes(createdAndAttachSiteId)) {
                void persistCurrentWorkspace({
                  siteIds: [...activeSiteIds, createdAndAttachSiteId],
                  silentMessage: 'Новий сайт додано в таблицю звірки',
                })
              } else {
                matrixQuery.reload()
              }
            }}
          />
        ) : null}

        {/* Bulk Category / YML Feed Scanner & Auto-Matcher Modal */}
        {bulkModalOpen ? (
          <BulkMatcherModal
            key={`bulk-${activeWorkspaceId ?? 'none'}`}
            opened
            workspaceId={activeWorkspaceId}
            defaultCategoryId={serverWorkspace?.scope.categoryId ?? null}
            sites={allSites}
            categories={categories}
            onClose={() => setBulkModalOpen(false)}
            onLinksSaved={() => {
              matrixQuery.reload()
              sitesQuery.reload()
            }}
          />
        ) : null}

        {/* Review & Batch Apply Prices Modal */}
        {applyModalOpen ? (
          <ApplyPricesModal
            key={`apply-${validDirtyRows.length}`}
            opened
            rows={validDirtyRows}
            drafts={drafts}
            formula={activeFormula}
            onClose={() => setApplyModalOpen(false)}
            onAppliedSuccess={(appliedIds) => {
              setDrafts((prev) => {
                const next = { ...prev }
                for (const id of appliedIds) delete next[id]
                return next
              })
              setSelectedIds(new Set())
              matrixQuery.reload()
            }}
            onRefreshMatrix={() => matrixQuery.reload()}
          />
        ) : null}
      </Suspense>
    </ListPage>
  )
}

function StackGapError({ onRetry }: { onRetry: () => void }) {
  return (
    <div style={{ display: 'inline-flex', flexDirection: 'column', alignItems: 'center', gap: 8 }}>
      <Text size="sm" c="red.7" fw={600}>
        Не вдалося завантажити таблицю звірки цін.
      </Text>
      <Button size="xs" variant="default" onClick={onRetry}>
        Спробувати ще раз
      </Button>
    </div>
  )
}
