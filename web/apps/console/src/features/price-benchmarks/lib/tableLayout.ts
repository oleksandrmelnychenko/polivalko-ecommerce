import type {
  CatalogCategoryDto,
  ColumnLayoutItemDto,
  PriceBenchmarkRowDto,
  PriceBenchmarkSiteDto,
  TableColumnPin,
  TableGroupBy,
  WorkspaceTableConfigDto,
} from '../api/types'
import {
  computeMarginInfo,
  computeMarketStats,
  isDraftModified,
  parsePriceDraft,
  round1,
  type BenchmarkRowDraft,
} from './formulaEngine'

const ukCollator = new Intl.Collator('uk', { numeric: true, sensitivity: 'base' })
const ukCompare = (a: string, b: string) => ukCollator.compare(a, b)

export type BuiltinColumnKey =
  | 'product'
  | 'category_brand'
  | 'purchase_cost'
  | 'our_price'
  | 'market_summary'
  | 'recommended'
  | 'draft_price'

export type ResolvedColumn = {
  key: string
  kind: 'builtin' | 'site'
  builtinKey?: BuiltinColumnKey
  site?: PriceBenchmarkSiteDto
  label: string
  visible: boolean
  pinned: TableColumnPin
  width: number
  minWidth: number
  stickyLeft?: number
  stickyRight?: number
  shadowEdge?: 'left' | 'right'
}

export const SELECT_COL_WIDTH = 42

const BUILTIN_DEFAULTS: {
  key: BuiltinColumnKey
  label: string
  defaultVisible: boolean
  defaultPinned: TableColumnPin
  defaultWidth: number
  minWidth: number
}[] = [
  { key: 'product', label: 'Товар та залишок', defaultVisible: true, defaultPinned: 'left', defaultWidth: 300, minWidth: 240 },
  { key: 'category_brand', label: 'Категорія / Бренд', defaultVisible: false, defaultPinned: null, defaultWidth: 168, minWidth: 140 },
  { key: 'purchase_cost', label: 'Собівартість і маржа', defaultVisible: true, defaultPinned: null, defaultWidth: 152, minWidth: 132 },
  { key: 'our_price', label: 'Наша ціна', defaultVisible: true, defaultPinned: null, defaultWidth: 132, minWidth: 118 },
  { key: 'market_summary', label: 'Ринок (Мін / Сер / Макс)', defaultVisible: true, defaultPinned: null, defaultWidth: 196, minWidth: 176 },
  { key: 'recommended', label: 'За формулою', defaultVisible: true, defaultPinned: null, defaultWidth: 138, minWidth: 124 },
  { key: 'draft_price', label: 'Нова ціна та маржа', defaultVisible: true, defaultPinned: 'right', defaultWidth: 248, minWidth: 224 },
]

export const DEFAULT_TABLE_CONFIG: WorkspaceTableConfigDto = {
  columns: BUILTIN_DEFAULTS.map((col) => ({
    key: col.key,
    visible: col.defaultVisible,
    pinned: col.defaultPinned,
    width: col.defaultWidth,
  })),
  groupBy: 'category',
  density: 'comfortable',
  highlightThresholdPct: 5,
  showSparklines: true,
}

export function siteColumnKey(siteId: string): string {
  return `site:${siteId}`
}

export function parseSiteColumnId(key: string): string | null {
  return key.startsWith('site:') ? key.slice(5) : null
}

export function reconcileColumnLayout(
  saved: readonly ColumnLayoutItemDto[] | undefined | null,
  sites: readonly PriceBenchmarkSiteDto[],
  activeSiteIds: readonly string[],
): ColumnLayoutItemDto[] {
  const siteMap = new Map(sites.map((s) => [s.id, s]))
  const orderedSiteIds = activeSiteIds.filter((id) => siteMap.has(id))
  const validSiteKeys = new Set(orderedSiteIds.map(siteColumnKey))
  const builtinKeys = new Set<string>(BUILTIN_DEFAULTS.map((b) => b.key))

  const baseList: ColumnLayoutItemDto[] = []
  const seen = new Set<string>()

  for (const item of saved ?? []) {
    if (seen.has(item.key)) continue
    if (!builtinKeys.has(item.key) && !validSiteKeys.has(item.key)) continue
    seen.add(item.key)
    baseList.push({
      key: item.key,
      visible: item.visible ?? true,
      pinned: item.pinned === 'left' || item.pinned === 'right' ? item.pinned : null,
      width: item.width ?? null,
    })
  }

  // Ensure all built-ins exist
  for (const def of BUILTIN_DEFAULTS) {
    if (seen.has(def.key)) continue
    seen.add(def.key)
    if (def.key === 'draft_price' || def.key === 'recommended' || def.key === 'market_summary') {
      baseList.push({
        key: def.key,
        visible: def.defaultVisible,
        pinned: def.defaultPinned,
        width: def.defaultWidth,
      })
    } else {
      const insertIdx = baseList.findIndex((c) => c.key.startsWith('site:') || c.key === 'market_summary')
      const entry: ColumnLayoutItemDto = {
        key: def.key,
        visible: def.defaultVisible,
        pinned: def.defaultPinned,
        width: def.defaultWidth,
      }
      if (insertIdx === -1) baseList.push(entry)
      else baseList.splice(insertIdx, 0, entry)
    }
  }

  // Inject missing active site columns right after existing site columns or after 'our_price'
  for (const siteId of orderedSiteIds) {
    const key = siteColumnKey(siteId)
    if (seen.has(key)) continue
    seen.add(key)

    let lastSiteIdx = -1
    for (let i = baseList.length - 1; i >= 0; i--) {
      if (baseList[i]!.key.startsWith('site:')) {
        lastSiteIdx = i
        break
      }
    }
    const ourPriceIdx = baseList.findIndex((c) => c.key === 'our_price')
    const marketIdx = baseList.findIndex((c) => c.key === 'market_summary')
    const insertAt =
      lastSiteIdx >= 0
        ? lastSiteIdx + 1
        : ourPriceIdx >= 0
          ? ourPriceIdx + 1
          : marketIdx >= 0
            ? marketIdx
            : baseList.length

    baseList.splice(insertAt, 0, {
      key,
      visible: true,
      pinned: null,
      width: 184,
    })
  }

  return baseList
}

export function resolveTableColumns(
  layout: readonly ColumnLayoutItemDto[],
  sites: readonly PriceBenchmarkSiteDto[],
): ResolvedColumn[] {
  const siteMap = new Map(sites.map((s) => [s.id, s]))
  const builtinMap = new Map(BUILTIN_DEFAULTS.map((b) => [b.key, b]))

  const raw: ResolvedColumn[] = []
  for (const item of layout) {
    const siteId = parseSiteColumnId(item.key)
    if (siteId) {
      const site = siteMap.get(siteId)
      if (!site) continue
      raw.push({
        key: item.key,
        kind: 'site',
        site,
        label: site.name,
        visible: item.visible,
        pinned: item.pinned,
        width: Math.max(156, item.width ?? 184),
        minWidth: 156,
      })
      continue
    }
    const def = builtinMap.get(item.key as BuiltinColumnKey)
    if (!def) continue
    raw.push({
      key: item.key,
      kind: 'builtin',
      builtinKey: def.key,
      label: def.label,
      visible: item.visible,
      pinned: item.pinned,
      width: Math.max(def.minWidth, item.width ?? def.defaultWidth),
      minWidth: def.minWidth,
    })
  }

  // Order rendered columns so left-pinned stay on the left, unpinned in the middle, right-pinned on the right
  const leftCols = raw.filter((c) => c.pinned === 'left')
  const midCols = raw.filter((c) => c.pinned === null)
  const rightCols = raw.filter((c) => c.pinned === 'right')
  const ordered = [...leftCols, ...midCols, ...rightCols]

  let leftOffset = SELECT_COL_WIDTH
  let lastVisibleLeft: ResolvedColumn | null = null
  for (const col of ordered) {
    if (!col.visible || col.pinned !== 'left') continue
    col.stickyLeft = leftOffset
    leftOffset += col.width
    lastVisibleLeft = col
  }
  if (lastVisibleLeft) {
    lastVisibleLeft.shadowEdge = 'left'
  }

  let rightOffset = 0
  let firstVisibleRight: ResolvedColumn | null = null
  for (let i = ordered.length - 1; i >= 0; i--) {
    const col = ordered[i]!
    if (!col.visible || col.pinned !== 'right') continue
    col.stickyRight = rightOffset
    rightOffset += col.width
    firstVisibleRight = col
  }
  if (firstVisibleRight) {
    firstVisibleRight.shadowEdge = 'right'
  }

  return ordered
}

export type BenchmarkRowGroup = {
  key: string
  label: string
  sublabel: string | null
  rows: PriceBenchmarkRowDto[]
  totalCount: number
  linkedCount: number
  cheaperCount: number
  pricierCount: number
  avgMarginPct: number | null
  draftCount: number
}

export function groupBenchmarkRows(
  rows: readonly PriceBenchmarkRowDto[],
  groupBy: TableGroupBy,
  siteIds: readonly string[],
  ignoreOutOfStock: boolean,
  drafts: Readonly<Record<string, BenchmarkRowDraft>>,
  rowComparator?: (a: PriceBenchmarkRowDto, b: PriceBenchmarkRowDto) => number,
  precomputedEvaluations?: ReadonlyMap<string, { market: ReturnType<typeof computeMarketStats> }>,
): BenchmarkRowGroup[] {
  const sortRows = (list: PriceBenchmarkRowDto[]) =>
    rowComparator ? [...list].sort(rowComparator) : [...list]

  if (groupBy === 'none') {
    return [
      buildGroup(
        '__all__',
        'Усі товари',
        null,
        sortRows([...rows]),
        siteIds,
        ignoreOutOfStock,
        drafts,
        precomputedEvaluations,
      ),
    ]
  }

  const buckets = new Map<string, { label: string; sublabel: string | null; rows: PriceBenchmarkRowDto[] }>()
  for (const row of rows) {
    if (groupBy === 'category') {
      const key = row.categoryId || 'uncategorized'
      const label = row.categoryName || 'Без категорії'
      const sublabel = row.parentCategoryName || null
      const existing = buckets.get(key)
      if (existing) existing.rows.push(row)
      else buckets.set(key, { label, sublabel, rows: [row] })
    } else {
      const key = row.brandId ?? (row.brandName ? `brand:${row.brandName}` : '__no_brand__')
      const label = row.brandName || 'Без бренду'
      const existing = buckets.get(key)
      if (existing) existing.rows.push(row)
      else buckets.set(key, { label, sublabel: null, rows: [row] })
    }
  }

  return [...buckets.entries()]
    .sort((a, b) => ukCompare(a[1].label, b[1].label))
    .map(([key, bucket]) =>
      buildGroup(
        key,
        bucket.label,
        bucket.sublabel,
        sortRows(bucket.rows),
        siteIds,
        ignoreOutOfStock,
        drafts,
        precomputedEvaluations,
      ),
    )
}

function buildGroup(
  key: string,
  label: string,
  sublabel: string | null,
  rows: PriceBenchmarkRowDto[],
  siteIds: readonly string[],
  ignoreOutOfStock: boolean,
  drafts: Readonly<Record<string, BenchmarkRowDraft>>,
  precomputedEvaluations?: ReadonlyMap<string, { market: ReturnType<typeof computeMarketStats> }>,
): BenchmarkRowGroup {
  let linkedCount = 0
  let cheaperCount = 0
  let pricierCount = 0
  let draftCount = 0
  let marginSum = 0
  let marginCount = 0

  for (const row of rows) {
    const stats =
      precomputedEvaluations?.get(row.productId)?.market ??
      computeMarketStats(row, siteIds, ignoreOutOfStock)
    if (stats.totalLinked > 0) linkedCount++
    if (stats.position === 'cheaper' || stats.position === 'equal') cheaperCount++
    if (stats.position === 'pricier') pricierCount++

    const draft = drafts[row.productId]
    const modified = isDraftModified(row, draft)
    if (modified) draftCount++

    const effectiveOwnPrice = modified ? (parsePriceDraft(draft!.priceInput) ?? row.price) : row.price
    const margin = computeMarginInfo(effectiveOwnPrice, row.purchaseCost)
    if (margin) {
      marginSum += margin.marginPct
      marginCount++
    }
  }

  return {
    key,
    label,
    sublabel,
    rows,
    totalCount: rows.length,
    linkedCount,
    cheaperCount,
    pricierCount,
    avgMarginPct: marginCount > 0 ? round1(marginSum / marginCount) : null,
    draftCount,
  }
}

export type CategoryTreeOption = {
  value: string
  label: string
  name: string
  depth: number
  parentId: string | null
  path: string
}

export function buildCategoryOptions(categories: readonly CatalogCategoryDto[]): CategoryTreeOption[] {
  const byParent = new Map<string | null, CatalogCategoryDto[]>()
  const ids = new Set(categories.map((c) => c.id))

  for (const cat of categories) {
    const parentKey = cat.parentId && ids.has(cat.parentId) ? cat.parentId : null
    const list = byParent.get(parentKey) ?? []
    list.push(cat)
    byParent.set(parentKey, list)
  }

  const out: CategoryTreeOption[] = []
  const visited = new Set<string>()
  const walk = (parentId: string | null, depth: number, ancestors: readonly string[]) => {
    const children = (byParent.get(parentId) ?? []).slice().sort((a, b) => ukCompare(a.name, b.name))
    for (const child of children) {
      if (visited.has(child.id)) continue
      visited.add(child.id)
      const nextPath = [...ancestors, child.name]
      out.push({
        value: child.id,
        name: child.name,
        depth,
        parentId: child.parentId ?? null,
        path: nextPath.join(' / '),
        label: `${'· '.repeat(depth)}${child.name}${!child.isVisible ? ' (прихована)' : ''}`,
      })
      walk(child.id, depth + 1, nextPath)
    }
  }
  walk(null, 0, [])
  return out
}

export function buildCategoryFilterMeta(options: readonly CategoryTreeOption[]): Map<string, string[]> {
  return new Map(options.map((c) => [c.value, [c.name, c.path]]))
}
