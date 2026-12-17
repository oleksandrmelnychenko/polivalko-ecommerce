import type {
  YoyCategoryNode,
  YoyDelta,
  YoyDeltaStatus,
  YoyMetric,
  YoyNodePairCounts,
  YoyProductRow,
  YoySortKey,
  YoyTrend,
  YoyYearCell,
} from '../../api/businessAnalytics'

export const YOY_MONTH_OPTIONS = [
  { value: '1', label: 'Січень', short: 'Січ' },
  { value: '2', label: 'Лютий', short: 'Лют' },
  { value: '3', label: 'Березень', short: 'Бер' },
  { value: '4', label: 'Квітень', short: 'Кві' },
  { value: '5', label: 'Травень', short: 'Тра' },
  { value: '6', label: 'Червень', short: 'Чер' },
  { value: '7', label: 'Липень', short: 'Лип' },
  { value: '8', label: 'Серпень', short: 'Сер' },
  { value: '9', label: 'Вересень', short: 'Вер' },
  { value: '10', label: 'Жовтень', short: 'Жов' },
  { value: '11', label: 'Листопад', short: 'Лис' },
  { value: '12', label: 'Грудень', short: 'Гру' },
] as const

export type MonthStripAction =
  | { kind: 'months'; fromMonth: number; toMonth: number }
  | { kind: 'full' }
  | { kind: 'ytd' }

export function resolveMonthStripSelection(params: {
  anchorMonth: number
  endMonth: number
  shiftKey: boolean
  windowMode: 'ytd' | 'full' | 'quarter' | 'months'
  activeFromMonth: number
  activeToMonth: number
}): MonthStripAction {
  const { anchorMonth, endMonth, shiftKey, windowMode, activeFromMonth, activeToMonth } = params
  if (shiftKey && windowMode === 'months') {
    const lo = Math.min(activeFromMonth, endMonth)
    const hi = Math.max(activeFromMonth, endMonth)
    if (lo === 1 && hi === 12) return { kind: 'full' }
    return { kind: 'months', fromMonth: lo, toMonth: hi }
  }
  const lo = Math.min(anchorMonth, endMonth)
  const hi = Math.max(anchorMonth, endMonth)
  if (lo === 1 && hi === 12) return { kind: 'full' }
  if (lo === hi && windowMode === 'months' && activeFromMonth === lo && activeToMonth === hi) {
    return { kind: 'ytd' }
  }
  return { kind: 'months', fromMonth: lo, toMonth: hi }
}

export const YOY_QUARTER_OPTIONS = [
  { value: '1', label: 'I кв. · Січ–Бер' },
  { value: '2', label: 'II кв. · Кві–Чер' },
  { value: '3', label: 'III кв. · Лип–Вер' },
  { value: '4', label: 'IV кв. · Жов–Гру' },
] as const

export const UNKNOWN_CATEGORY_ID = 'unknown'
export const NO_BRAND_ID = 'brand:__none__'

export function isOtherBucketId(id: string): boolean {
  return id === UNKNOWN_CATEGORY_ID || id === NO_BRAND_ID
}

const UNIT_CODE_MAP: Record<string, string> = {
  '2009': 'шт',
  '796': 'шт',
  '2454': 'шт',
  '0301': 'кг',
  '301': 'кг',
  '0304': 'г',
  '304': 'г',
  '0305': 'мг',
  '305': 'мг',
  '0306': 'т',
  '306': 'т',
  '0138': 'л',
  '138': 'л',
  '0166': 'л',
  '166': 'л',
  '112': 'л',
  '0168': 'мл',
  '168': 'мл',
  '0003': 'мм',
  '3': 'мм',
  '0004': 'см',
  '4': 'см',
  '0006': 'м',
  '6': 'м',
  '0008': 'км',
  '8': 'км',
  '0055': 'м²',
  '55': 'м²',
  '0113': 'м³',
  '113': 'м³',
  '2006': 'уп',
  '2007': 'компл',
  '2008': 'пара',
  '2010': 'рул',
  '2011': 'набір',
  '2012': 'пачка',
  '2013': 'міш',
  '2014': 'короб',
  '2015': 'бухт',
  '2016': 'лист',
  '2017': 'банка',
  '2018': 'флак',
  '2019': 'каністр',
  '2020': 'відро',
}

const STATUS_LABELS_UK: Record<YoyDeltaStatus, string> = {
  growing: 'Зростання',
  falling: 'Падіння',
  new: 'Нова позиція',
  lost: 'Без продажів',
  flat: 'Без змін',
}

const moneyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 0 })
const moneyExactFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 0, maximumFractionDigits: 2 })
const qtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 })
const pctFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 1, maximumFractionDigits: 1 })
const ukCollator = new Intl.Collator('uk-UA', { numeric: true, sensitivity: 'base' })

export function formatYoyUnit(unit: string | null | undefined): string {
  const cleaned = (unit ?? '').trim().replace(/\.+$/, '')
  if (!cleaned) return ''
  const lower = cleaned.toLowerCase()
  const stripped = lower.replace(/^0+(?=\d)/, '')
  return UNIT_CODE_MAP[lower] ?? UNIT_CODE_MAP[stripped] ?? cleaned
}

export function sanitizeQuarterParam(raw: string | null, fallback = '1'): string {
  if (!raw || !/^[1-4]$/.test(raw.trim())) return fallback
  return raw.trim()
}

export function sanitizeMonthParam(raw: string | null, fallback: string): string {
  if (!raw || !/^\d{1,2}$/.test(raw.trim())) return fallback
  const n = Number(raw.trim())
  return n >= 1 && n <= 12 ? String(n) : fallback
}

export function metricValueFromCell(cell: YoyYearCell | undefined, metric: YoyMetric): number | null {
  if (!cell) return null
  const val = cell[metric]
  return typeof val === 'number' && Number.isFinite(val) ? val : null
}

export function metricValueOrZero(byYear: Record<string, YoyYearCell>, year: string | null, metric: YoyMetric): number {
  if (!year) return 0
  return metricValueFromCell(byYear[year], metric) ?? 0
}

export function cellHasActivity(cell: YoyYearCell | undefined): boolean {
  return Boolean(cell && (cell.gross > 0 || cell.lines > 0))
}

export function computeClientDelta(
  byYear: Record<string, YoyYearCell>,
  baseYear: string | null,
  compareYear: string | null,
  metric: YoyMetric,
): YoyDelta {
  const curCell = compareYear ? byYear[compareYear] : undefined
  const baseCell = baseYear ? byYear[baseYear] : undefined

  const pair = (field: YoyMetric): { abs: number | null; pct: number | null } => {
    if (!compareYear || !baseYear) return { abs: null, pct: null }
    // Distinguish "no activity cell" (0) from "activity exists, metric unknown (e.g. missing COGS / mixed units)" (null)
    if (curCell !== undefined && metricValueFromCell(curCell, field) === null) return { abs: null, pct: null }
    if (baseCell !== undefined && metricValueFromCell(baseCell, field) === null) return { abs: null, pct: null }
    const curV = metricValueFromCell(curCell, field)
    const baseV = metricValueFromCell(baseCell, field)
    if (curV === null && baseV === null) return { abs: null, pct: null }
    const c = curV ?? 0
    const b = baseV ?? 0
    const diff = c - b
    const pct = b > 0 ? Math.round((diff / b) * 10000) / 10000 : null
    return { abs: diff, pct }
  }

  const netP = pair('net')
  const profP = pair('profit')
  const qtyP = pair('qty')

  const curPrice = curCell?.avgPrice ?? null
  const basePrice = baseCell?.avgPrice ?? null
  const avgPriceAbs =
    baseYear && curPrice !== null && basePrice !== null && basePrice > 0
      ? Math.round((curPrice - basePrice) * 100) / 100
      : null
  const avgPricePct =
    avgPriceAbs !== null && basePrice !== null && basePrice > 0
      ? Math.round((avgPriceAbs / basePrice) * 10000) / 10000
      : null

  const curMargin = curCell?.margin ?? null
  const baseMargin = baseCell?.margin ?? null
  const marginDiff =
    baseYear && curMargin !== null && baseMargin !== null
      ? Math.round((curMargin - baseMargin) * 10000) / 10000
      : null

  const activeAbs = metric === 'profit' ? profP.abs : metric === 'qty' ? qtyP.abs : netP.abs
  const hasBase = cellHasActivity(baseCell)
  const hasCur = cellHasActivity(curCell)

  let status: YoyDeltaStatus = 'flat'
  if (baseYear && (hasBase || hasCur)) {
    if (!hasBase && hasCur) status = 'new'
    else if (hasBase && !hasCur) status = 'lost'
    else if (activeAbs !== null && activeAbs > 0) status = 'growing'
    else if (activeAbs !== null && activeAbs < 0) status = 'falling'
  }

  return {
    netAbs: netP.abs,
    netPct: netP.pct,
    profitAbs: profP.abs,
    profitPct: profP.pct,
    qtyAbs: qtyP.abs,
    qtyPct: qtyP.pct,
    avgPriceAbs,
    avgPricePct,
    marginDiff,
    status,
  }
}

export function deltaForMetric(delta: YoyDelta, metric: YoyMetric): { abs: number | null; pct: number | null } {
  if (metric === 'profit') return { abs: delta.profitAbs, pct: delta.profitPct }
  if (metric === 'qty') return { abs: delta.qtyAbs, pct: delta.qtyPct }
  return { abs: delta.netAbs, pct: delta.netPct }
}

export function matchesTrendFilter(status: YoyDeltaStatus, trend: YoyTrend): boolean {
  if (trend === 'all') return true
  if (trend === 'growing') return status === 'growing' || status === 'new'
  if (trend === 'falling') return status === 'falling' || status === 'lost'
  return status === trend
}

export function pairCountsMatchTrend(counts: YoyNodePairCounts | undefined, trend: YoyTrend): boolean {
  if (!counts || trend === 'all') return false
  if (trend === 'new') return counts.new > 0
  if (trend === 'lost') return counts.lost > 0
  if (trend === 'growing') return counts.new + counts.growing > 0
  if (trend === 'falling') return counts.lost + counts.falling > 0
  return false
}

export function sortYoyItems<
  T extends { id: string; name: string; unit?: string; byYear: Record<string, YoyYearCell>; delta: YoyDelta },
>(
  items: T[],
  sortKey: YoySortKey,
  metric: YoyMetric,
  baseYear: string | null,
  compareYear: string | null,
): T[] {
  const copy = [...items]
  const totalFor = (byYear: Record<string, YoyYearCell>) =>
    Object.values(byYear).reduce((acc, cell) => acc + (metricValueFromCell(cell, metric) ?? 0), 0)
  const tie = (a: T, b: T) =>
    ukCollator.compare(a.name, b.name) || a.id.localeCompare(b.id) || (a.unit ?? '').localeCompare(b.unit ?? '')

  copy.sort((a, b) => {
    if (sortKey === 'name_asc') return tie(a, b)
    if (sortKey === 'name_desc') return tie(b, a)

    if (sortKey === 'compare_asc') {
      return metricValueOrZero(a.byYear, compareYear, metric) - metricValueOrZero(b.byYear, compareYear, metric) || tie(a, b)
    }
    if (sortKey === 'base_desc') {
      return (
        metricValueOrZero(b.byYear, baseYear, metric) - metricValueOrZero(a.byYear, baseYear, metric) ||
        metricValueOrZero(b.byYear, compareYear, metric) - metricValueOrZero(a.byYear, compareYear, metric) ||
        tie(a, b)
      )
    }
    if (sortKey === 'total_desc') {
      return totalFor(b.byYear) - totalFor(a.byYear) || tie(a, b)
    }
    if (sortKey === 'delta_desc' || sortKey === 'delta_asc') {
      const da = deltaForMetric(a.delta, metric).abs
      const db = deltaForMetric(b.delta, metric).abs
      if (da === null && db === null) return tie(a, b)
      if (da === null) return 1
      if (db === null) return -1
      const diff = sortKey === 'delta_desc' ? db - da : da - db
      return diff || tie(a, b)
    }
    if (sortKey === 'delta_pct_desc' || sortKey === 'delta_pct_asc') {
      const pa = deltaForMetric(a.delta, metric).pct
      const pb = deltaForMetric(b.delta, metric).pct
      if (pa === null && pb === null) {
        const da = deltaForMetric(a.delta, metric).abs ?? 0
        const db = deltaForMetric(b.delta, metric).abs ?? 0
        return (sortKey === 'delta_pct_desc' ? db - da : da - db) || tie(a, b)
      }
      if (pa === null) return 1
      if (pb === null) return -1
      const diff = sortKey === 'delta_pct_desc' ? pb - pa : pa - pb
      return diff || tie(a, b)
    }
    // compare_desc (default)
    return (
      metricValueOrZero(b.byYear, compareYear, metric) - metricValueOrZero(a.byYear, compareYear, metric) ||
      totalFor(b.byYear) - totalFor(a.byYear) ||
      tie(a, b)
    )
  })
  return copy
}

export function transformTreeForView(
  nodes: YoyCategoryNode[],
  opts: {
    baseYear: string | null
    compareYear: string | null
    metric: YoyMetric
    trend: YoyTrend
    sort: YoySortKey
  },
): YoyCategoryNode[] {
  const { baseYear, compareYear, metric, trend, sort } = opts
  const pairKey = baseYear && compareYear ? `${baseYear}|${compareYear}` : null

  const visit = (node: YoyCategoryNode): YoyCategoryNode | null => {
    const delta = computeClientDelta(node.byYear, baseYear, compareYear, metric)
    const directDelta = node.directByYear
      ? computeClientDelta(node.directByYear, baseYear, compareYear, metric)
      : node.directDelta

    const children: YoyCategoryNode[] = []
    for (const child of node.children) {
      const mapped = visit(child)
      if (mapped) children.push(mapped)
    }
    const sortedChildren = sortYoyItems(children, sort, metric, baseYear, compareYear)

    let matchedProducts = node.matchedProducts
    if (matchedProducts) {
      const recomputed = matchedProducts.map((p) => ({
        ...p,
        delta: computeClientDelta(p.byYear, baseYear, compareYear, metric),
      }))
      const filtered = trend === 'all' ? recomputed : recomputed.filter((p) => matchesTrendFilter(p.delta.status, trend))
      matchedProducts = sortYoyItems(filtered, sort, metric, baseYear, compareYear)
    }

    const selfMatches = matchesTrendFilter(delta.status, trend)
    const hasMatchingPairSkus = Boolean(pairKey && pairCountsMatchTrend(node.skuPairCounts?.[pairKey], trend))
    const hasMatchingProducts = Boolean(matchedProducts && matchedProducts.length > 0)
    if (trend !== 'all' && !selfMatches && !hasMatchingPairSkus && sortedChildren.length === 0 && !hasMatchingProducts) {
      return null
    }

    return {
      ...node,
      delta,
      ...(directDelta !== undefined ? { directDelta } : {}),
      children: sortedChildren,
      ...(matchedProducts !== undefined ? { matchedProducts } : {}),
    }
  }

  const visited: YoyCategoryNode[] = []
  for (const root of nodes) {
    const mapped = visit(root)
    if (mapped) visited.push(mapped)
  }
  const known = visited.filter((n) => !isOtherBucketId(n.id))
  const unknown = visited.filter((n) => isOtherBucketId(n.id))
  return [...sortYoyItems(known, sort, metric, baseYear, compareYear), ...unknown]
}

export function formatMoneyShort(value: number | null | undefined): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—'
  const abs = Math.abs(value)
  const formatted = moneyFmt.format(Math.round(abs))
  return value < 0 ? `−${formatted}` : formatted
}

export function formatMoneyExact(value: number | null | undefined): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—'
  const abs = Math.abs(value)
  const formatted = moneyExactFmt.format(abs)
  return value < 0 ? `−${formatted}` : formatted
}

export function formatQtyValue(value: number | null | undefined, unit?: string): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—'
  const abs = Math.abs(value)
  const formatted = qtyFmt.format(abs)
  const signed = value < 0 ? `−${formatted}` : formatted
  const cleanUnit = formatYoyUnit(unit)
  return cleanUnit ? `${signed} ${cleanUnit}` : signed
}

export function formatMetricValue(
  cell: YoyYearCell | undefined,
  metric: YoyMetric,
  opts?: { unit?: string; mixedUnits?: boolean; withCurrency?: boolean },
): string {
  if (metric === 'qty' && opts?.mixedUnits) return 'різні од.'
  const val = metricValueFromCell(cell, metric)
  if (val === null) return '—'
  if (metric === 'qty') return formatQtyValue(val, opts?.unit)
  const text = formatMoneyShort(val)
  return opts?.withCurrency ? `${text} ₴` : text
}

export function formatDeltaAbs(
  value: number | null | undefined,
  metric: YoyMetric,
  opts?: { unit?: string; mixedUnits?: boolean },
): string {
  if (metric === 'qty' && opts?.mixedUnits) return '—'
  if (value === null || value === undefined || !Number.isFinite(value)) return '—'
  if (value === 0) return metric === 'qty' ? '0' : '0 ₴'
  const sign = value > 0 ? '+' : '−'
  const abs = Math.abs(value)
  if (metric === 'qty') {
    const cleanUnit = formatYoyUnit(opts?.unit)
    const u = cleanUnit ? ` ${cleanUnit}` : ''
    return `${sign}${qtyFmt.format(abs)}${u}`
  }
  return `${sign}${moneyFmt.format(Math.round(abs))} ₴`
}

export function formatDeltaPct(pct: number | null | undefined, status: YoyDeltaStatus): string {
  if (status === 'new') return 'Нова позиція'
  if (status === 'lost') return 'Без продажів'
  if (pct === null || pct === undefined || !Number.isFinite(pct)) return '—'
  const val = pct * 100
  if (Math.abs(val) < 0.05) return '0,0%'
  const sign = val > 0 ? '+' : '−'
  return `${sign}${pctFmt.format(Math.abs(val))}%`
}

export function formatSignedPct(pct: number | null | undefined): string {
  if (pct === null || pct === undefined || !Number.isFinite(pct)) return '—'
  const val = pct * 100
  if (Math.abs(val) < 0.05) return '0,0%'
  const sign = val > 0 ? '+' : '−'
  return `${sign}${pctFmt.format(Math.abs(val))}%`
}

export function formatMarginPp(diff: number | null | undefined): string {
  if (diff === null || diff === undefined || !Number.isFinite(diff)) return '—'
  const pp = diff * 100
  if (Math.abs(pp) < 0.05) return '0,0 п.п.'
  const sign = pp > 0 ? '+' : '−'
  return `${sign}${pctFmt.format(Math.abs(pp))} п.п.`
}

export function formatSharePct(part: number | null | undefined, total: number | null | undefined): string {
  if (part === null || part === undefined || total === null || total === undefined || !Number.isFinite(part) || total <= 0) {
    return '—'
  }
  const pct = (part / total) * 100
  if (!Number.isFinite(pct)) return '—'
  if (Math.abs(pct) < 0.05) return '0%'
  if (pct > 0 && pct < 0.1) return '<0,1%'
  if (pct < 0 && pct > -0.1) return '>−0,1%'
  const formatted = pctFmt.format(Math.abs(pct))
  return pct < 0 ? `−${formatted}%` : `${formatted}%`
}

export function escapeCsvCell(raw: string | number | null | undefined): string {
  if (raw === null || raw === undefined) return ''
  let text = String(raw)
  const trimmedStart = text.trimStart()
  // Guard against spreadsheet formula injection even after leading whitespace, while allowing safe negative numbers/percents
  const isSafeNegativeNumber = /^-?\d+([.,]\d+)?%?$/.test(trimmedStart)
  if (/^[=+\-@\t\r]/.test(trimmedStart) && !isSafeNegativeNumber) {
    text = `'${text}`
  }
  if (/[",;\n\r]/.test(text)) {
    return `"${text.replace(/"/g, '""')}"`
  }
  return text
}

export function buildYoyCsv(params: {
  years: string[]
  baseYear: string | null
  compareYear: string | null
  metric: YoyMetric
  trend?: YoyTrend
  sort?: YoySortKey
  nodes: YoyCategoryNode[]
  loadedProducts: ReadonlyMap<string, YoyProductRow[]>
  expandedNodes?: ReadonlySet<string>
  includeCollapsedProducts?: boolean
  grandByYear: Record<string, YoyYearCell>
  grandDelta: YoyDelta
  grandMixedUnits?: boolean
  grandUnit?: string
  groupBy?: 'category' | 'brand'
}): string {
  const {
    years,
    baseYear,
    compareYear,
    metric,
    trend = 'all',
    sort = 'compare_desc',
    nodes,
    loadedProducts,
    expandedNodes,
    includeCollapsedProducts = false,
    grandByYear,
    grandDelta,
    grandMixedUnits = true,
    grandUnit = '',
    groupBy = 'category',
  } = params
  const metricHeader = metric === 'profit' ? 'Валовий прибуток, грн' : metric === 'qty' ? 'Кількість' : 'Чистий обсяг продажів, грн'
  const deltaHeader = baseYear && compareYear ? `Зміна ${baseYear}→${compareYear}` : 'Зміна'
  const pctHeader = baseYear && compareYear ? `Зміна, % (${baseYear}→${compareYear})` : 'Зміна, %'
  const byBrand = groupBy === 'brand'

  const header = [
    'Тип',
    byBrand ? 'Бренд / Шлях' : 'Категорія / Шлях',
    'Артикул',
    'Бренд',
    'Назва',
    'Од.',
    'Залишок',
    ...years.map((y) => `${y} · ${metricHeader}`),
    deltaHeader,
    pctHeader,
    'Середня ціна, грн',
    'Зміна ціни, %',
    'Валова маржа, %',
    'Статус',
  ]
  const sep = ';'
  const lines: string[] = [header.map(escapeCsvCell).join(sep)]

  const formatRawNum = (v: number | null | undefined) =>
    v === null || v === undefined || !Number.isFinite(v) ? '' : String(Math.round(v * 100) / 100)

  const formatRawPct = (v: number | null | undefined) =>
    v === null || v === undefined || !Number.isFinite(v) ? '' : `${Math.round(v * 1000) / 10}%`

  const pushRow = (
    kind: string,
    path: string,
    sku: string,
    brand: string,
    name: string,
    unit: string,
    stock: number | null,
    byYear: Record<string, YoyYearCell>,
    delta: YoyDelta,
    mixedUnits = false,
  ) => {
    const d = deltaForMetric(delta, metric)
    const yearVals = years.map((y) => (metric === 'qty' && mixedUnits ? '' : formatRawNum(metricValueFromCell(byYear[y], metric))))
    const compareCell = compareYear ? byYear[compareYear] : undefined
    const cleanUnit = mixedUnits ? 'різні' : formatYoyUnit(unit)
    lines.push(
      [
        kind,
        path,
        sku,
        brand,
        name,
        cleanUnit,
        stock === null ? '' : formatRawNum(stock),
        ...yearVals,
        metric === 'qty' && mixedUnits ? '' : formatRawNum(d.abs),
        metric === 'qty' && mixedUnits ? '' : formatRawPct(d.pct),
        mixedUnits ? '' : formatRawNum(compareCell?.avgPrice),
        mixedUnits ? '' : formatRawPct(delta.avgPricePct),
        formatRawPct(compareCell?.margin),
        STATUS_LABELS_UK[delta.status] ?? delta.status,
      ]
        .map(escapeCsvCell)
        .join(sep),
    )
  }

  pushRow('Разом', byBrand ? 'Усі бренди' : 'Усі категорії', '', '', 'Разом', grandUnit, null, grandByYear, grandDelta, grandMixedUnits)

  const walk = (node: YoyCategoryNode, ancestors: string[]) => {
    const path = [...ancestors, node.name].join(' / ')
    pushRow(
      node.depth === 0 ? (byBrand ? 'Бренд' : 'Категорія') : byBrand ? 'Категорія' : 'Підкатегорія',
      path,
      '',
      '',
      node.name,
      node.unit,
      null,
      node.byYear,
      node.delta,
      node.mixedUnits,
    )
    for (const child of node.children) {
      walk(child, [...ancestors, node.name])
    }
    const isExpanded =
      includeCollapsedProducts ||
      !expandedNodes ||
      expandedNodes.has(node.id) ||
      expandedNodes.has(`direct:${node.id}`)
    if (!isExpanded && !node.matchedProducts) return

    const rawProducts = node.matchedProducts ?? loadedProducts.get(node.id) ?? []
    if (rawProducts.length === 0) return

    const recomputed = rawProducts.map((p) => ({
      ...p,
      delta: computeClientDelta(p.byYear, baseYear, compareYear, metric),
    }))
    const filtered = trend === 'all' ? recomputed : recomputed.filter((p) => matchesTrendFilter(p.delta.status, trend))
    const ordered = sortYoyItems(filtered, sort, metric, baseYear, compareYear)
    for (const p of ordered) {
      pushRow('Товар', path, p.sku, p.brand, p.name, p.unit, p.stock, p.byYear, p.delta, false)
    }
  }

  for (const root of nodes) walk(root, [])
  return '\uFEFF' + lines.join('\r\n')
}

export function downloadYoyCsv(filename: string, csvContent: string) {
  const blob = new Blob([csvContent], { type: 'text/csv;charset=utf-8;' })
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = filename
  document.body.appendChild(link)
  link.click()
  document.body.removeChild(link)
  URL.revokeObjectURL(url)
}
