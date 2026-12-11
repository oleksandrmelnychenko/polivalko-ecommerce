import type {
  YoyCategoryNode,
  YoyDelta,
  YoyDeltaStatus,
  YoyMetric,
  YoyProductRow,
  YoySortKey,
  YoyTrend,
  YoyYearCell,
} from '../../api/businessAnalytics'

export const YOY_MONTH_OPTIONS = [
  { value: '1', label: 'Січень' },
  { value: '2', label: 'Лютий' },
  { value: '3', label: 'Березень' },
  { value: '4', label: 'Квітень' },
  { value: '5', label: 'Травень' },
  { value: '6', label: 'Червень' },
  { value: '7', label: 'Липень' },
  { value: '8', label: 'Серпень' },
  { value: '9', label: 'Вересень' },
  { value: '10', label: 'Жовтень' },
  { value: '11', label: 'Листопад' },
  { value: '12', label: 'Грудень' },
] as const

export const YOY_QUARTER_OPTIONS = [
  { value: '1', label: 'Q1 · Січ–Бер' },
  { value: '2', label: 'Q2 · Кві–Чер' },
  { value: '3', label: 'Q3 · Лип–Вер' },
  { value: '4', label: 'Q4 · Жов–Гру' },
] as const

export const UNKNOWN_CATEGORY_ID = 'unknown'

const moneyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 0 })
const moneyExactFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 0, maximumFractionDigits: 2 })
const qtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 })
const pctFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 1, maximumFractionDigits: 1 })
const ukCollator = new Intl.Collator('uk-UA', { numeric: true, sensitivity: 'base' })

export function metricValueFromCell(cell: YoyYearCell | undefined, metric: YoyMetric): number | null {
  if (!cell) return null
  const val = cell[metric]
  return typeof val === 'number' && Number.isFinite(val) ? val : null
}

export function metricValueOrZero(byYear: Record<string, YoyYearCell>, year: string | null, metric: YoyMetric): number {
  if (!year) return 0
  return metricValueFromCell(byYear[year], metric) ?? 0
}

export function computeClientDelta(
  byYear: Record<string, YoyYearCell>,
  baseYear: string | null,
  compareYear: string | null,
  metric: YoyMetric,
): YoyDelta {
  const pair = (field: YoyMetric): { abs: number | null; pct: number | null; c: number | null; b: number | null } => {
    if (!compareYear) return { abs: null, pct: null, c: null, b: null }
    const curV = metricValueFromCell(byYear[compareYear], field)
    const baseV = baseYear ? metricValueFromCell(byYear[baseYear], field) : null
    if (curV === null && baseV === null) return { abs: null, pct: null, c: null, b: null }
    const c = curV ?? 0
    const b = baseV ?? 0
    if (!baseYear) return { abs: null, pct: null, c, b }
    const diff = c - b
    const pct = b > 0 ? Math.round((diff / b) * 10000) / 10000 : null
    return { abs: diff, pct, c, b }
  }

  const netP = pair('net')
  const profP = pair('profit')
  const qtyP = pair('qty')
  const active =
    metric === 'profit' && (profP.c !== null || profP.b !== null)
      ? profP
      : metric === 'qty' && (qtyP.c !== null || qtyP.b !== null)
        ? qtyP
        : netP

  let status: YoyDeltaStatus = 'flat'
  if (baseYear && active.c !== null && active.b !== null) {
    if (active.b <= 0 && active.c > 0) status = 'new'
    else if (active.b > 0 && active.c <= 0) status = 'lost'
    else if (active.abs !== null && active.abs > 0) status = 'growing'
    else if (active.abs !== null && active.abs < 0) status = 'falling'
  }

  return {
    netAbs: netP.abs,
    netPct: netP.pct,
    profitAbs: profP.abs,
    profitPct: profP.pct,
    qtyAbs: qtyP.abs,
    qtyPct: qtyP.pct,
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

export function sortYoyItems<T extends { id: string; name: string; byYear: Record<string, YoyYearCell>; delta: YoyDelta }>(
  items: T[],
  sortKey: YoySortKey,
  metric: YoyMetric,
  baseYear: string | null,
  compareYear: string | null,
): T[] {
  const copy = [...items]
  const totalFor = (byYear: Record<string, YoyYearCell>) =>
    Object.values(byYear).reduce((acc, cell) => acc + (metricValueFromCell(cell, metric) ?? 0), 0)

  copy.sort((a, b) => {
    if (sortKey === 'name_asc') return ukCollator.compare(a.name, b.name) || a.id.localeCompare(b.id)
    if (sortKey === 'name_desc') return ukCollator.compare(b.name, a.name) || b.id.localeCompare(a.id)

    if (sortKey === 'compare_asc') {
      return (
        metricValueOrZero(a.byYear, compareYear, metric) - metricValueOrZero(b.byYear, compareYear, metric) ||
        ukCollator.compare(a.name, b.name)
      )
    }
    if (sortKey === 'base_desc') {
      return (
        metricValueOrZero(b.byYear, baseYear, metric) - metricValueOrZero(a.byYear, baseYear, metric) ||
        metricValueOrZero(b.byYear, compareYear, metric) - metricValueOrZero(a.byYear, compareYear, metric) ||
        ukCollator.compare(a.name, b.name)
      )
    }
    if (sortKey === 'total_desc') {
      return totalFor(b.byYear) - totalFor(a.byYear) || ukCollator.compare(a.name, b.name)
    }
    if (sortKey === 'delta_desc' || sortKey === 'delta_asc') {
      const da = deltaForMetric(a.delta, metric).abs
      const db = deltaForMetric(b.delta, metric).abs
      if (da === null && db === null) return ukCollator.compare(a.name, b.name)
      if (da === null) return 1
      if (db === null) return -1
      const diff = sortKey === 'delta_desc' ? db - da : da - db
      return diff || ukCollator.compare(a.name, b.name)
    }
    if (sortKey === 'delta_pct_desc' || sortKey === 'delta_pct_asc') {
      const pa = deltaForMetric(a.delta, metric).pct
      const pb = deltaForMetric(b.delta, metric).pct
      if (pa === null && pb === null) {
        const da = deltaForMetric(a.delta, metric).abs ?? 0
        const db = deltaForMetric(b.delta, metric).abs ?? 0
        return (sortKey === 'delta_pct_desc' ? db - da : da - db) || ukCollator.compare(a.name, b.name)
      }
      if (pa === null) return 1
      if (pb === null) return -1
      const diff = sortKey === 'delta_pct_desc' ? pb - pa : pa - pb
      return diff || ukCollator.compare(a.name, b.name)
    }
    // compare_desc (default)
    return (
      metricValueOrZero(b.byYear, compareYear, metric) - metricValueOrZero(a.byYear, compareYear, metric) ||
      totalFor(b.byYear) - totalFor(a.byYear) ||
      ukCollator.compare(a.name, b.name)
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

  const visit = (node: YoyCategoryNode): YoyCategoryNode | null => {
    const delta = computeClientDelta(node.byYear, baseYear, compareYear, metric)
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
    const hasMatchingProducts = Boolean(matchedProducts && matchedProducts.length > 0)
    if (trend !== 'all' && !selfMatches && sortedChildren.length === 0 && !hasMatchingProducts) {
      return null
    }

    return {
      ...node,
      delta,
      children: sortedChildren,
      ...(matchedProducts !== undefined ? { matchedProducts } : {}),
    }
  }

  const visited: YoyCategoryNode[] = []
  for (const root of nodes) {
    const mapped = visit(root)
    if (mapped) visited.push(mapped)
  }
  const known = visited.filter((n) => n.id !== UNKNOWN_CATEGORY_ID)
  const unknown = visited.filter((n) => n.id === UNKNOWN_CATEGORY_ID)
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
  return unit ? `${signed} ${unit}` : signed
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
    const u = opts?.unit ? ` ${opts.unit}` : ''
    return `${sign}${qtyFmt.format(abs)}${u}`
  }
  return `${sign}${moneyFmt.format(Math.round(abs))} ₴`
}

export function formatDeltaPct(pct: number | null | undefined, status: YoyDeltaStatus): string {
  if (status === 'new') return 'Новий'
  if (status === 'lost') return 'Зник'
  if (pct === null || pct === undefined || !Number.isFinite(pct)) return '—'
  const val = pct * 100
  if (Math.abs(val) < 0.05) return '0,0%'
  const sign = val > 0 ? '+' : '−'
  return `${sign}${pctFmt.format(Math.abs(val))}%`
}

export function formatSharePct(part: number | null | undefined, total: number | null | undefined): string {
  if (part === null || part === undefined || total === null || total === undefined || total <= 0) return '—'
  const pct = (part / total) * 100
  if (!Number.isFinite(pct) || pct <= 0) return '0%'
  if (pct < 0.1) return '<0,1%'
  return `${pctFmt.format(pct)}%`
}

function escapeCsvCell(raw: string | number | null | undefined): string {
  if (raw === null || raw === undefined) return ''
  let text = String(raw)
  // Guard against spreadsheet formula injection on leading =, +, -, @
  if (/^[=+\-@\t\r]/.test(text) && !/^-\d+(\.\d+)?$/.test(text)) {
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
  nodes: YoyCategoryNode[]
  loadedProducts: ReadonlyMap<string, YoyProductRow[]>
  grandByYear: Record<string, YoyYearCell>
  grandDelta: YoyDelta
}): string {
  const { years, baseYear, compareYear, metric, nodes, loadedProducts, grandByYear, grandDelta } = params
  const metricHeader = metric === 'profit' ? 'Валовий прибуток (₴)' : metric === 'qty' ? 'Кількість' : 'Чистий оборот (₴)'
  const deltaHeader = baseYear && compareYear ? `Зміна ${baseYear}->${compareYear}` : 'Зміна'
  const pctHeader = baseYear && compareYear ? `Зміна % (${baseYear}->${compareYear})` : 'Зміна %'

  const header = ['Тип', 'Шлях / Група', 'Артикул', 'Назва', 'Од.', 'Залишок', ...years.map((y) => `${y} · ${metricHeader}`), deltaHeader, pctHeader, 'Статус']
  const lines: string[] = [header.map(escapeCsvCell).join(',')]

  const formatRawNum = (v: number | null | undefined) =>
    v === null || v === undefined || !Number.isFinite(v) ? '' : String(Math.round(v * 100) / 100)

  const pushRow = (
    kind: string,
    path: string,
    sku: string,
    name: string,
    unit: string,
    stock: number | null,
    byYear: Record<string, YoyYearCell>,
    delta: YoyDelta,
    mixedUnits = false,
  ) => {
    const d = deltaForMetric(delta, metric)
    const yearVals = years.map((y) => (metric === 'qty' && mixedUnits ? '' : formatRawNum(metricValueFromCell(byYear[y], metric))))
    const pctText = d.pct !== null ? `${Math.round(d.pct * 1000) / 10}%` : ''
    lines.push(
      [
        kind,
        path,
        sku,
        name,
        unit,
        stock === null ? '' : formatRawNum(stock),
        ...yearVals,
        metric === 'qty' && mixedUnits ? '' : formatRawNum(d.abs),
        pctText,
        delta.status,
      ]
        .map(escapeCsvCell)
        .join(','),
    )
  }

  pushRow('Разом', 'Усі групи', '', 'Разом', '', null, grandByYear, grandDelta, true)

  const walk = (node: YoyCategoryNode, ancestors: string[]) => {
    const path = [...ancestors, node.name].join(' / ')
    pushRow(
      node.depth === 0 ? 'Група' : 'Підгрупа',
      path,
      '',
      node.name,
      node.mixedUnits ? 'різні' : node.unit,
      null,
      node.byYear,
      node.delta,
      node.mixedUnits,
    )
    for (const child of node.children) {
      walk(child, [...ancestors, node.name])
    }
    const products = node.matchedProducts ?? loadedProducts.get(node.id) ?? []
    for (const p of products) {
      pushRow('Товар', path, p.sku, p.name, p.unit, p.stock, p.byYear, p.delta, false)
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
