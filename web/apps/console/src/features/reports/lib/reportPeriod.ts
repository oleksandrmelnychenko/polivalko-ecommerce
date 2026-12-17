import { formatPrice } from '@polivalko/shared/lib/format'
import { kyivDay, shiftDay } from '@/shared/lib/kyivTime'

export const REPORT_PRESETS = ['today', 'yesterday', 'week', 'last_week', 'last_7d', 'last_30d', 'day', 'custom'] as const
export type ReportPreset = (typeof REPORT_PRESETS)[number]

export const REPORT_COMPARES = ['previous_period', 'previous_week', 'previous_year', 'none'] as const
export type ReportCompare = (typeof REPORT_COMPARES)[number]

export const REPORT_CHANNELS = ['all', 'online', 'pos', 'wholesale'] as const
export type ReportChannel = (typeof REPORT_CHANNELS)[number]

export const DEFAULT_PRESET: ReportPreset = 'today'
export const DEFAULT_COMPARE: ReportCompare = 'previous_period'
export const DEFAULT_CHANNEL: ReportChannel = 'all'

export type ReportQueryState = {
  preset: ReportPreset
  date?: string
  from?: string
  to?: string
  compare: ReportCompare
  channel: ReportChannel
  supplier?: string
}

export type DeltaResult =
  | { kind: 'flat'; good: true; percentLabel: string; diff: number }
  | { kind: 'up' | 'down'; good: boolean; percentLabel: string; diff: number }

const ISO_DAY = /^\d{4}-\d{2}-\d{2}$/
const MIN_REPORT_DAY = '2020-01-01'

export const numberFormat = new Intl.NumberFormat('uk-UA')
const decimalFormat = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 })
const percentShareFormat = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 1 })
const shortDayFormat = new Intl.DateTimeFormat('uk-UA', { day: 'numeric', month: 'short', timeZone: 'Europe/Kyiv' })
const weekdayShortFormat = new Intl.DateTimeFormat('uk-UA', { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'Europe/Kyiv' })
const fullDayFormat = new Intl.DateTimeFormat('uk-UA', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'Europe/Kyiv' })
const fullWeekdayDayFormat = new Intl.DateTimeFormat('uk-UA', { weekday: 'short', day: 'numeric', month: 'long', year: 'numeric', timeZone: 'Europe/Kyiv' })

export function isValidIsoDay(value: string | null | undefined): value is string {
  if (!value || !ISO_DAY.test(value)) return false
  const [year, month, day] = value.split('-').map(Number)
  const check = new Date(Date.UTC(year, month - 1, day))
  return check.getUTCFullYear() === year && check.getUTCMonth() === month - 1 && check.getUTCDate() === day
}

export function clampIsoDay(day: string, today: string): string {
  if (day < MIN_REPORT_DAY) return MIN_REPORT_DAY
  if (day > today) return today
  return day
}

export function parseReportParams(params: URLSearchParams, today = kyivDay(new Date())): ReportQueryState {
  const rawPreset = params.get('preset')
  const rawDate = params.get('date')
  const rawFrom = params.get('from')
  const rawTo = params.get('to')
  const rawCompare = params.get('compare')
  const supplier = params.get('supplier')?.trim()
  const rawChannel = params.get('channel')

  const validDate = isValidIsoDay(rawDate) ? clampIsoDay(rawDate, today) : undefined
  const validFrom = isValidIsoDay(rawFrom) ? clampIsoDay(rawFrom, today) : undefined
  const validTo = isValidIsoDay(rawTo) ? clampIsoDay(rawTo, today) : undefined

  let preset: ReportPreset
  if (rawPreset && (REPORT_PRESETS as readonly string[]).includes(rawPreset)) {
    preset = rawPreset as ReportPreset
  } else if (validDate) {
    preset = 'day'
  } else if (validFrom && validTo) {
    preset = 'custom'
  } else {
    preset = DEFAULT_PRESET
  }

  const compare: ReportCompare =
    rawCompare && (REPORT_COMPARES as readonly string[]).includes(rawCompare)
      ? (rawCompare as ReportCompare)
      : DEFAULT_COMPARE

  const channel: ReportChannel =
    rawChannel && (REPORT_CHANNELS as readonly string[]).includes(rawChannel)
      ? (rawChannel as ReportChannel)
      : DEFAULT_CHANNEL

  if (preset === 'day') {
    return {
      preset: 'day',
      date: validDate ?? today,
      compare,
      channel,
      ...(supplier && { supplier }),
    }
  }

  if (preset === 'custom') {
    const fallbackStart = shiftDay(today, -6)
    const a = validFrom ?? validTo ?? fallbackStart
    const b = validTo ?? validFrom ?? today
    const from = a <= b ? a : b
    const to = a <= b ? b : a
    return {
      preset: 'custom',
      from,
      to,
      compare,
      channel,
      ...(supplier && { supplier }),
    }
  }

  return { preset, compare, channel, ...(supplier && { supplier }) }
}

export function buildReportSearchParams(state: ReportQueryState): URLSearchParams {
  const next = new URLSearchParams()
  if (state.preset !== DEFAULT_PRESET) next.set('preset', state.preset)
  if (state.preset === 'day' && state.date) next.set('date', state.date)
  if (state.preset === 'custom') {
    if (state.from) next.set('from', state.from)
    if (state.to) next.set('to', state.to)
  }
  if (state.compare !== DEFAULT_COMPARE) next.set('compare', state.compare)
  if (state.supplier) next.set('supplier', state.supplier)
  if (state.channel !== DEFAULT_CHANNEL) next.set('channel', state.channel)
  return next
}

export function isSingleDayState(state: ReportQueryState): boolean {
  if (state.preset === 'today' || state.preset === 'yesterday' || state.preset === 'day') return true
  if (state.preset === 'custom' && state.from && state.to && state.from === state.to) return true
  return false
}

export function resolveActiveDay(state: ReportQueryState, today = kyivDay(new Date())): string {
  if (state.preset === 'yesterday') return shiftDay(today, -1)
  if (state.preset === 'day' && state.date) return state.date
  if (state.preset === 'custom' && state.from && state.to && state.from === state.to) return state.from
  return today
}

export function stepReportDay(
  currentDay: string,
  deltaDays: number,
  today = kyivDay(new Date()),
): Pick<ReportQueryState, 'preset' | 'date'> {
  const shifted = clampIsoDay(shiftDay(currentDay, deltaDays), today)
  const yesterday = shiftDay(today, -1)
  if (shifted === today) return { preset: 'today', date: undefined }
  if (shifted === yesterday) return { preset: 'yesterday', date: undefined }
  return { preset: 'day', date: shifted }
}

export function pickSingleDay(
  day: string,
  today = kyivDay(new Date()),
): Pick<ReportQueryState, 'preset' | 'date'> {
  const clamped = clampIsoDay(day, today)
  const yesterday = shiftDay(today, -1)
  if (clamped === today) return { preset: 'today', date: undefined }
  if (clamped === yesterday) return { preset: 'yesterday', date: undefined }
  return { preset: 'day', date: clamped }
}

export type ResolvedOptimisticPeriod = {
  from: string
  to: string
  compareFrom: string | null
  compareTo: string | null
}

function parseUtcDayMs(isoDay: string): number {
  const [year, month, day] = isoDay.split('-').map(Number)
  return Date.UTC(year, month - 1, day)
}

function daysBetweenInclusive(from: string, to: string): number {
  return Math.max(1, Math.round((parseUtcDayMs(to) - parseUtcDayMs(from)) / 86_400_000) + 1)
}

export function startOfKyivWeek(isoDay: string): string {
  const [year, month, day] = isoDay.split('-').map(Number)
  const dow = new Date(Date.UTC(year, month - 1, day)).getUTCDay()
  const daysSinceMonday = (dow + 6) % 7
  return shiftDay(isoDay, -daysSinceMonday)
}

function shiftYearsClamped(isoDay: string, deltaYears: number): string {
  const [year, month, day] = isoDay.split('-').map(Number)
  const targetYear = year + deltaYears
  const lastDayOfMonth = new Date(Date.UTC(targetYear, month, 0)).getUTCDate()
  const clampedDay = Math.min(day, lastDayOfMonth)
  return `${String(targetYear).padStart(4, '0')}-${String(month).padStart(2, '0')}-${String(clampedDay).padStart(2, '0')}`
}

export function resolveOptimisticPeriod(
  state: ReportQueryState,
  today = kyivDay(new Date()),
): ResolvedOptimisticPeriod {
  let from = today
  let to = today

  switch (state.preset) {
    case 'today':
      from = today
      to = today
      break
    case 'yesterday': {
      const y = shiftDay(today, -1)
      from = y
      to = y
      break
    }
    case 'week':
      from = startOfKyivWeek(today)
      to = today
      break
    case 'last_week': {
      const thisMonday = startOfKyivWeek(today)
      from = shiftDay(thisMonday, -7)
      to = shiftDay(thisMonday, -1)
      break
    }
    case 'last_7d':
      from = shiftDay(today, -6)
      to = today
      break
    case 'last_30d':
      from = shiftDay(today, -29)
      to = today
      break
    case 'day': {
      const d = state.date ? clampIsoDay(state.date, today) : today
      from = d
      to = d
      break
    }
    case 'custom': {
      const a = state.from ? clampIsoDay(state.from, today) : shiftDay(today, -6)
      const b = state.to ? clampIsoDay(state.to, today) : today
      from = a <= b ? a : b
      to = a <= b ? b : a
      break
    }
  }

  const days = daysBetweenInclusive(from, to)
  let compareFrom: string | null = null
  let compareTo: string | null = null

  switch (state.compare) {
    case 'previous_period':
      compareFrom = shiftDay(from, -days)
      compareTo = shiftDay(from, -1)
      break
    case 'previous_week':
      compareFrom = shiftDay(from, -7)
      compareTo = shiftDay(to, -7)
      break
    case 'previous_year': {
      const yearAgoFrom = shiftYearsClamped(from, -1)
      const yearAgoTo = shiftDay(yearAgoFrom, days - 1)
      const dayBeforeFrom = shiftDay(from, -1)
      compareFrom = yearAgoFrom
      compareTo = yearAgoTo >= from ? dayBeforeFrom : yearAgoTo
      break
    }
    case 'none':
      compareFrom = null
      compareTo = null
      break
  }

  return { from, to, compareFrom, compareTo }
}

export function resolveCustomRangeDefault(
  state: ReportQueryState,
  reportRange: { from: string; to: string } | null | undefined,
  today = kyivDay(new Date()),
): { from: string; to: string } {
  if (state.from && state.to && state.from !== state.to) {
    return state.from <= state.to ? { from: state.from, to: state.to } : { from: state.to, to: state.from }
  }
  if (!isSingleDayState(state) && reportRange && reportRange.from !== reportRange.to) {
    return { from: reportRange.from, to: reportRange.to }
  }
  return { from: shiftDay(today, -6), to: today }
}

export function comparisonLabel(compare: ReportCompare): string {
  switch (compare) {
    case 'previous_period':
      return 'Попередній період'
    case 'previous_week':
      return 'Тиждень тому'
    case 'previous_year':
      return 'Рік тому'
    case 'none':
      return 'Без порівняння'
  }
}

export function comparisonShortLabel(compare: string, singleDay = false): string {
  switch (compare) {
    case 'previous_period':
      return singleDay ? 'Попередній день' : 'Попередній період'
    case 'previous_week':
      return 'Тиждень тому'
    case 'previous_year':
      return 'Рік тому'
    case 'none':
      return 'Без порівняння'
    default:
      return singleDay ? 'Попередній день' : 'Попередній період'
  }
}

export function presetLabel(preset: ReportPreset): string {
  switch (preset) {
    case 'today':
      return 'Сьогодні'
    case 'yesterday':
      return 'Вчора'
    case 'week':
      return 'Цей тиждень'
    case 'last_week':
      return 'Минулий тиждень'
    case 'last_7d':
      return '7 днів'
    case 'last_30d':
      return 'Останні 30 днів'
    case 'day':
      return 'Обрати день'
    case 'custom':
      return 'Свій період'
  }
}

export function channelLabel(channel: string): string {
  switch (channel) {
    case 'all':
      return 'Усі канали'
    case 'online':
      return 'Інтернет-магазин'
    case 'pos':
      return 'Каса магазину'
    case 'wholesale':
      return 'Накладні (опт)'
    default:
      return 'Інший канал'
  }
}

export function paymentMethodBucketLabel(method: string): string {
  switch (method) {
    case 'cash':
      return 'Готівка'
    case 'card_pos':
      return 'Картка (термінал)'
    case 'online_card':
      return 'Карткою онлайн'
    case 'bank_transfer':
      return 'На рахунок (IBAN)'
    case 'cod':
      return 'Післяплата'
    case 'pay_on_pickup':
      return 'Оплата під час самовивозу'
    case 'other':
      return 'Не вказано / неоплачено'
    default:
      return 'Інший спосіб'
  }
}

export function computeDelta(
  current: number,
  previous: number | null | undefined,
  inverse = false,
): DeltaResult | null {
  if (previous == null) return null
  const diff = current - previous
  if (previous === 0) {
    if (current === 0) return { kind: 'flat', good: true, percentLabel: '0%', diff: 0 }
    const up = current > 0
    return {
      kind: up ? 'up' : 'down',
      good: inverse ? !up : up,
      percentLabel: 'з нуля',
      diff,
    }
  }
  const change = (diff / Math.abs(previous)) * 100
  const rounded = Math.abs(change) < 10 ? Math.round(change * 10) / 10 : Math.round(change)
  if (rounded === 0) return { kind: 'flat', good: true, percentLabel: '0%', diff }
  const good = inverse ? rounded < 0 : rounded > 0
  return {
    kind: rounded > 0 ? 'up' : 'down',
    good,
    percentLabel: `${rounded > 0 ? '+' : '−'}${Math.abs(rounded).toLocaleString('uk-UA')}%`,
    diff,
  }
}

export function formatSignedMoney(diff: number): string {
  if (Math.abs(diff) < 0.005) return '0 ₴'
  const sign = diff > 0 ? '+' : '−'
  return `${sign}${formatPrice(Math.abs(diff))}`
}

export function formatSignedCount(diff: number): string {
  if (diff === 0) return '0'
  const sign = diff > 0 ? '+' : '−'
  return `${sign}${decimalFormat.format(Math.abs(diff))}`
}

export function formatShare(percent: number): string {
  return `${percentShareFormat.format(percent)}%`
}

export function asKyivNoon(isoDay: string): Date {
  return new Date(`${isoDay}T12:00:00Z`)
}

export function formatDayShort(isoDay: string): string {
  return shortDayFormat.format(asKyivNoon(isoDay))
}

export function formatDayWithWeekday(isoDay: string): string {
  return weekdayShortFormat.format(asKyivNoon(isoDay))
}

export function formatDayFull(isoDay: string): string {
  return fullDayFormat.format(asKyivNoon(isoDay))
}

export function formatDayLong(isoDay: string): string {
  return fullWeekdayDayFormat.format(asKyivNoon(isoDay))
}

export function formatPeriodCaption(from: string, to: string): string {
  return from === to ? formatDayFull(from) : `${formatDayShort(from)} — ${formatDayFull(to)}`
}

export function formatHourLabel(hour: number): string {
  return `${String(hour).padStart(2, '0')}:00`
}
