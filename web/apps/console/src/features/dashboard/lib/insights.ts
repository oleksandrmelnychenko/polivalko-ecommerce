import type { CompareMode, Dashboard } from '../api/dashboardApi'

export const PERIODS = [7, 30, 90] as const
export type Period = (typeof PERIODS)[number]
export const DEFAULT_PERIOD: Period = 30
export type PeriodPreset = '7' | '30' | '90' | 'month' | 'year' | 'custom'

export type Metric = 'revenue' | 'orders'

const ISO_DAY_RE = /^\d{4}-\d{2}-\d{2}$/

export function kyivTodayIso(): string {
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date())
}

export function currentMonthRange(): { from: string; to: string } {
  const to = kyivTodayIso()
  return { from: `${to.slice(0, 7)}-01`, to }
}

export function currentYearRange(): { from: string; to: string } {
  const to = kyivTodayIso()
  return { from: `${to.slice(0, 4)}-01-01`, to }
}

export function shiftYearIso(iso: string, years: number): string {
  if (!ISO_DAY_RE.test(iso)) return iso
  const [y, m, d] = iso.split('-').map(Number)
  const targetYear = y + years
  const maxDay = new Date(Date.UTC(targetYear, m, 0)).getUTCDate()
  const clampedDay = Math.min(d, maxDay)
  return `${String(targetYear).padStart(4, '0')}-${String(m).padStart(2, '0')}-${String(clampedDay).padStart(2, '0')}`
}

export function addDaysIso(iso: string, deltaDays: number): string {
  if (!ISO_DAY_RE.test(iso)) return iso
  const ms = Date.parse(`${iso}T00:00:00Z`)
  if (!Number.isFinite(ms)) return iso
  return new Date(ms + deltaDays * 86_400_000).toISOString().slice(0, 10)
}

export function trailingEmptyDays(start: string, through: string, latest: string | null | undefined): number {
  if (!latest || !ISO_DAY_RE.test(start) || !ISO_DAY_RE.test(through) || !ISO_DAY_RE.test(latest)) return 0
  if (latest < start || latest >= through) return 0
  return Math.max(0, diffDaysInclusive(latest, through) - 1)
}

export function supplierBasketAccountKey(
  me: { id?: string | null; userName?: string | null; email?: string | null } | null | undefined,
): string {
  return me?.userName?.trim() || me?.email?.trim() || me?.id?.trim() || ''
}

export function alignPeriodToLatest(
  period: DashboardPeriodState,
  reportThrough: string,
  latest: string,
): { from: string; to: string; compareFrom?: string; compareTo?: string } {
  const isRolling = period.preset === '7' || period.preset === '30' || period.preset === '90'
  const from = isRolling
    ? addDaysIso(latest, -(period.days - 1))
    : period.from <= latest
      ? period.from
      : latest
  const to = latest
  if (period.compare !== 'custom') return { from, to }

  if (isRolling) {
    const shift = Math.max(0, diffDaysInclusive(latest, reportThrough) - 1)
    return {
      from,
      to,
      compareFrom: addDaysIso(period.compareFrom, -shift),
      compareTo: addDaysIso(period.compareTo, -shift),
    }
  }

  const span = diffDaysInclusive(from, to)
  const candidateTo = addDaysIso(period.compareFrom, span - 1)
  const compareTo = candidateTo < period.compareTo ? candidateTo : period.compareTo
  return {
    from,
    to,
    compareFrom: period.compareFrom,
    compareTo: compareTo < period.compareFrom ? period.compareFrom : compareTo,
  }
}

export type AlignedCompareResult<T extends { date: string }> = {
  aligned: (T | null)[]
  tableRows: { day: T | null; compare: T | null }[]
}

function exactYearShiftIso(iso: string, years: number): string {
  if (!ISO_DAY_RE.test(iso)) return iso
  const year = Number(iso.slice(0, 4)) + years
  return `${String(year).padStart(4, '0')}${iso.slice(4)}`
}

export function alignCompareDays<T extends { date: string }>(
  days: T[],
  compareDays: T[] | undefined,
  compareMode?: CompareMode,
): AlignedCompareResult<T> {
  if (!compareDays || compareDays.length === 0) {
    return {
      aligned: [],
      tableRows: days.map((day) => ({ day, compare: null })),
    }
  }

  if (compareMode === 'yoy') {
    const byDate = new Map<string, T>()
    for (const item of compareDays) byDate.set(item.date, item)
    const exactTargets = new Set(days.map((d) => exactYearShiftIso(d.date, -1)))
    const used = new Set<string>()

    const aligned = days.map((d) => {
      const exact = exactYearShiftIso(d.date, -1)
      const direct = byDate.get(exact)
      if (direct) {
        used.add(exact)
        return direct
      }
      if (d.date.endsWith('-02-29')) {
        const clamped = shiftYearIso(d.date, -1)
        if (!exactTargets.has(clamped)) {
          const fallback = byDate.get(clamped)
          if (fallback) {
            used.add(clamped)
            return fallback
          }
        }
      }
      return null
    })

    const keyedRows: { sortKey: string; day: T | null; compare: T | null }[] = days.map((day, idx) => ({
      sortKey: day.date,
      day,
      compare: aligned[idx] ?? null,
    }))
    for (const item of compareDays) {
      if (!used.has(item.date)) {
        keyedRows.push({
          sortKey: exactYearShiftIso(item.date, 1),
          day: null,
          compare: item,
        })
      }
    }
    keyedRows.sort((a, b) => (a.sortKey < b.sortKey ? -1 : a.sortKey > b.sortKey ? 1 : 0))
    return {
      aligned,
      tableRows: keyedRows.map(({ day, compare }) => ({ day, compare })),
    }
  }

  const aligned = days.map((_, i) => compareDays[i] ?? null)
  const totalRows = Math.max(days.length, compareDays.length)
  const tableRows = Array.from({ length: totalRows }, (_, i) => ({
    day: days[i] ?? null,
    compare: compareDays[i] ?? null,
  }))
  return { aligned, tableRows }
}

export function diffDaysInclusive(from: string, to: string): number {
  if (!ISO_DAY_RE.test(from) || !ISO_DAY_RE.test(to)) return DEFAULT_PERIOD
  const a = Date.parse(`${from}T00:00:00Z`)
  const b = Date.parse(`${to}T00:00:00Z`)
  if (!Number.isFinite(a) || !Number.isFinite(b) || b < a) return DEFAULT_PERIOD
  return Math.floor((b - a) / 86_400_000) + 1
}

export function nearestStockPeriod(days: number): Period {
  if (days <= 14) return 7
  if (days <= 55) return 30
  return 90
}

export function readPeriod(params: URLSearchParams): Period {
  return PERIODS.find((period) => String(period) === params.get('days')) ?? DEFAULT_PERIOD
}

export type DashboardPeriodState = {
  preset: PeriodPreset
  days: Period
  from: string
  to: string
  isCustomRange: boolean
  compare: CompareMode
  compareFrom: string
  compareTo: string
}

export function defaultCompareForPreset(preset: PeriodPreset, from: string, to: string): CompareMode {
  if (preset === 'year' || preset === 'month') return 'yoy'
  if (preset === 'custom' && diffDaysInclusive(from, to) > 45) return 'yoy'
  return 'previous'
}

export function readDashboardPeriod(params: URLSearchParams): DashboardPeriodState {
  const rawPreset = params.get('preset')
  const rawFrom = params.get('from') ?? ''
  const rawTo = params.get('to') ?? ''
  const rawCompare = params.get('compare')
  const days = readPeriod(params)
  const today = kyivTodayIso()

  let preset: PeriodPreset
  let from: string
  let to: string
  let isCustomRange = false

  if (rawPreset === 'month') {
    const r = currentMonthRange()
    preset = 'month'
    from = r.from
    to = r.to
    isCustomRange = true
  } else if (rawPreset === 'year') {
    const r = currentYearRange()
    preset = 'year'
    from = r.from
    to = r.to
    isCustomRange = true
  } else if (ISO_DAY_RE.test(rawFrom) && ISO_DAY_RE.test(rawTo) && rawFrom <= rawTo) {
    preset = 'custom'
    from = rawFrom
    to = rawTo
    isCustomRange = true
  } else {
    preset = String(days) as PeriodPreset
    const endMs = Date.parse(`${today}T00:00:00Z`)
    from = new Date(endMs - (days - 1) * 86_400_000).toISOString().slice(0, 10)
    to = today
  }

  const compare: CompareMode =
    rawCompare === 'previous' || rawCompare === 'yoy' || rawCompare === 'custom'
      ? rawCompare
      : defaultCompareForPreset(preset, from, to)

  const rawCmpFrom = params.get('compareFrom') ?? ''
  const rawCmpTo = params.get('compareTo') ?? ''
  const validCmp = ISO_DAY_RE.test(rawCmpFrom) && ISO_DAY_RE.test(rawCmpTo) && rawCmpFrom <= rawCmpTo
  const compareFrom = validCmp ? rawCmpFrom : shiftYearIso(from, -1)
  const compareTo = validCmp ? rawCmpTo : shiftYearIso(to, -1)

  return { preset, days, from, to, isCustomRange, compare, compareFrom, compareTo }
}

export function compareShortLabel(mode: CompareMode | undefined, compareStart?: string, compareThrough?: string): string {
  const rangeText = compareStart && compareThrough ? `${shortDayMonthYear(compareStart)}–${shortDayMonthYear(compareThrough)}` : ''
  if (mode === 'yoy') return rangeText ? `Минулий рік (${rangeText})` : 'Минулий рік'
  if (mode === 'custom') return rangeText ? `Обраний період (${rangeText})` : 'Обраний період'
  return rangeText ? `Попередній (${rangeText})` : 'Попередній період'
}

export function expectedCompareBounds(
  from: string,
  to: string,
  compare: CompareMode,
  compareFrom: string,
  compareTo: string,
): { start: string; through: string } {
  if (compare === 'yoy') return { start: shiftYearIso(from, -1), through: shiftYearIso(to, -1) }
  if (compare === 'custom') return { start: compareFrom, through: compareTo }
  const span = diffDaysInclusive(from, to)
  const endMs = Date.parse(`${from}T00:00:00Z`) - 86_400_000
  const startMs = endMs - (span - 1) * 86_400_000
  return {
    start: new Date(startMs).toISOString().slice(0, 10),
    through: new Date(endMs).toISOString().slice(0, 10),
  }
}

export function shortDayMonthYear(iso: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(iso)
  if (!m) return iso
  return `${m[3]}.${m[2]}.${m[1].slice(2)}`
}

export const share = (n: number, total: number) => (total ? `${Math.round((n / total) * 100)}%` : '')

export const numberFormat = new Intl.NumberFormat('uk-UA')
export const compact = new Intl.NumberFormat('uk-UA', { notation: 'compact', maximumFractionDigits: 2 })
export const shortDate = new Intl.DateTimeFormat('uk-UA', { day: 'numeric', month: 'short', timeZone: 'Europe/Kyiv' })
export const longDate = new Intl.DateTimeFormat('uk-UA', { weekday: 'short', day: 'numeric', month: 'long', year: 'numeric', timeZone: 'Europe/Kyiv' })
const bestDayDate = new Intl.DateTimeFormat('uk-UA', { day: 'numeric', month: 'long', timeZone: 'Europe/Kyiv' })

export const asDate = (day: string) => new Date(`${day}T12:00:00+03:00`)

// The axis is drawn in quarters of this maximum. These steps keep every quarter short enough for
// its label to state it exactly: a quarter of 2.5 or 5 thousand was printed as 1,3 тис. for 1 250.
export function niceMax(value: number) {
  if (value <= 0) return 1
  const pow = 10 ** Math.floor(Math.log10(value))
  return ([1, 2, 4, 6, 8, 10].find((m) => m * pow >= value) ?? 10) * pow
}

export function barPath(x: number, y: number, w: number, h: number) {
  const r = Math.min(4, w / 2, h)
  return `M${x},${y + h}V${y + r}Q${x},${y} ${x + r},${y}H${x + w - r}Q${x + w},${y} ${x + w},${y + r}V${y + h}Z`
}

export function bestDay(data: Dashboard) {
  const best = data.byDay.reduce<Dashboard['byDay'][number] | null>((b, d) => (Number(d.revenue.value) > Number(b?.revenue.value ?? 0) ? d : b), null)
  return best ? { date: bestDayDate.format(asDate(best.date)), revenue: best.revenue } : null
}

export type DeltaValue = { kind: 'flat'; label: string } | { kind: 'up' | 'down'; good: boolean; label: string }

export function delta(current: number, previous: number, inverse = false): DeltaValue {
  if (previous === 0) return { kind: 'flat', label: current === 0 ? '0%' : 'з нуля' }
  // Net turnover can be negative when returns exceed sales; the sign must follow the change, not the base.
  const change = ((current - previous) / Math.abs(previous)) * 100
  const rounded = Math.abs(change) < 10 ? Math.round(change * 10) / 10 : Math.round(change)
  if (rounded === 0) return { kind: 'flat', label: '0%' }
  const good = inverse ? rounded < 0 : rounded > 0
  return { kind: rounded > 0 ? 'up' : 'down', good, label: `${rounded > 0 ? '+' : '−'}${Math.abs(rounded).toLocaleString('uk-UA')}%` }
}
