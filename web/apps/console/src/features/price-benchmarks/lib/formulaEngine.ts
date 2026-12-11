import type {
  CompetitorCellDto,
  FormulaBaseSource,
  FormulaOldPriceRule,
  FormulaRoundingMode,
  PriceBenchmarkRowDto,
  WorkspaceFormulaDto,
} from '../api/types'

export type MarketPosition = 'cheaper' | 'equal' | 'pricier' | 'unlinked'

export type MarketStats = {
  totalLinked: number
  validPriceCount: number
  inStockCount: number
  min: number | null
  max: number | null
  avg: number | null
  median: number | null
  cheapestSiteId: string | null
  pricierSiteId: string | null
  /** Positive means our current price is higher than market min; negative means we are cheaper */
  diffVsMinPct: number | null
  /** Positive means our current price is higher than market avg; negative means we are cheaper */
  diffVsAvgPct: number | null
  position: MarketPosition
  /** 0..1 position of our price across [min(marketMin, ourPrice), max(marketMax, ourPrice)] */
  visualRatio: number | null
}

export type MarginInfo = {
  marginUah: number
  marginPct: number
  markupPct: number
  belowCost: boolean
  belowMinMargin: boolean
  hasWarning: boolean
}

export type FormulaEvaluation = {
  recommendedPrice: number | null
  recommendedOldPrice: number | null
  baseValue: number | null
  minFloor: number | null
  clampedByMargin: boolean
  clampedByMaxStep: boolean
  reason: string | null
}

export type BenchmarkRowDraft = {
  priceInput: string
  oldPriceMode: 'unchanged' | 'set' | 'clear'
  oldPriceInput: string
}

export const DEFAULT_FORMULA: WorkspaceFormulaDto = {
  baseSource: 'min_competitor',
  specificSiteId: null,
  ignoreOutOfStockCompetitors: true,
  adjustmentPercent: 0,
  adjustmentFixed: 0,
  minMarginPercent: 15,
  minMarkupFixed: null,
  maxChangePercent: null,
  roundingMode: 'int',
  oldPriceRule: 'previous_when_lowered',
}

export const BASE_SOURCE_OPTIONS: { value: FormulaBaseSource; label: string }[] = [
  { value: 'min_competitor', label: 'Мін. ціна конкурентів' },
  { value: 'avg_competitor', label: 'Середня конкурентів' },
  { value: 'median_competitor', label: 'Медіана конкурентів' },
  { value: 'max_competitor', label: 'Макс. конкурентів' },
  { value: 'specific_site', label: 'Конкретний сайт' },
  { value: 'purchase_cost', label: 'Закупівельна ціна' },
  { value: 'current_price', label: 'Поточна наша ціна' },
]

export const ROUNDING_MODE_OPTIONS: { value: FormulaRoundingMode; label: string }[] = [
  { value: 'none', label: 'Без округлення' },
  { value: 'int', label: 'До 1 грн' },
  { value: '5', label: 'До 5 грн' },
  { value: '10', label: 'До 10 грн' },
  { value: '9', label: 'До ...9 грн' },
  { value: '99', label: 'До ...9,90 грн' },
]

export const OLD_PRICE_RULE_OPTIONS: { value: FormulaOldPriceRule; label: string }[] = [
  { value: 'unchanged', label: 'Не змінювати' },
  { value: 'clear', label: 'Очистити стару ціну' },
  { value: 'previous_when_lowered', label: 'Попередню ціну під час зниження' },
  { value: 'max_market', label: 'Макс. ціна ринку' },
]

export function round2(value: number): number {
  return Math.round((value + Number.EPSILON) * 100) / 100
}

export function round1(value: number): number {
  return Math.round((value + Number.EPSILON) * 10) / 10
}

export function toFinitePositive(value: unknown): number | null {
  if (value === null || value === undefined || value === '') return null
  const num = typeof value === 'number' ? value : Number(String(value).replace(',', '.'))
  if (!Number.isFinite(num) || num <= 0) return null
  return round2(num)
}

export function parsePriceDraft(raw: string): number | null {
  const normalized = raw.trim().replace(/\s+/g, '').replace(',', '.')
  if (!normalized) return null
  if (!/^\d{1,10}(\.\d{1,2})?$/.test(normalized)) return null
  const num = Number(normalized)
  return Number.isFinite(num) && num >= 0 ? round2(num) : null
}

export function parseSignedNumberInput(raw: string): number | null {
  const normalized = raw.trim().replace(/\s+/g, '').replace(',', '.')
  if (!normalized || normalized === '-' || normalized === '+') return null
  if (!/^[+-]?\d{1,10}(\.\d{1,2})?$/.test(normalized)) return null
  const num = Number(normalized)
  return Number.isFinite(num) ? round2(num) : null
}

export function formatPriceDraft(value: number | null | undefined): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return ''
  const clean = round2(value)
  return Number.isInteger(clean) ? String(clean) : clean.toFixed(2)
}

const uahIntFormat = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 0 })
const uahDecFormat = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
const signedPctFmt = new Intl.NumberFormat('uk-UA', {
  minimumFractionDigits: 0,
  maximumFractionDigits: 1,
  signDisplay: 'always',
})

export function formatMoneyCompact(value: number | null | undefined): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—'
  const clean = round2(value)
  const formatted = Number.isInteger(clean) ? uahIntFormat.format(clean) : uahDecFormat.format(clean)
  return `${formatted} ₴`
}

export function formatSignedPercent(value: number | null | undefined): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '0%'
  if (Math.abs(value) < 0.05) return '0%'
  return `${signedPctFmt.format(value)}%`
}

export function effectiveCompetitorPrice(
  cell: Pick<CompetitorCellDto, 'price' | 'manualPriceOverride'> | null | undefined,
): number | null {
  if (!cell) return null
  const manual = toFinitePositive(cell.manualPriceOverride)
  if (manual !== null) return manual
  return toFinitePositive(cell.price)
}

export function computeCompetitorDiffPct(ourPrice: number, competitorPrice: number | null): number | null {
  if (!Number.isFinite(ourPrice) || ourPrice <= 0 || competitorPrice === null || competitorPrice <= 0) return null
  return round1(((ourPrice - competitorPrice) / competitorPrice) * 100)
}

export function computeMarketStats(
  row: Pick<PriceBenchmarkRowDto, 'price' | 'links'>,
  siteIds: readonly string[],
  ignoreOutOfStock = true,
): MarketStats {
  const keys = siteIds.length > 0 ? siteIds : Object.keys(row.links ?? {})
  let totalLinked = 0
  let inStockCount = 0
  const entries: { siteId: string; price: number }[] = []

  for (const siteId of keys) {
    const cell = row.links?.[siteId]
    if (!cell) continue
    totalLinked++
    const hasManualOverride = toFinitePositive(cell.manualPriceOverride) !== null
    if (cell.inStock !== false) {
      inStockCount++
    }
    if (ignoreOutOfStock && cell.inStock === false && !hasManualOverride) {
      continue
    }
    const eff = effectiveCompetitorPrice(cell)
    if (eff !== null) {
      entries.push({ siteId, price: eff })
    }
  }

  if (entries.length === 0) {
    return {
      totalLinked,
      validPriceCount: 0,
      inStockCount,
      min: null,
      max: null,
      avg: null,
      median: null,
      cheapestSiteId: null,
      pricierSiteId: null,
      diffVsMinPct: null,
      diffVsAvgPct: null,
      position: 'unlinked',
      visualRatio: null,
    }
  }

  const sorted = [...entries].sort((a, b) => a.price - b.price)
  const minEntry = sorted[0]!
  const maxEntry = sorted[sorted.length - 1]!
  const sum = sorted.reduce((acc, item) => acc + item.price, 0)
  const avg = round2(sum / sorted.length)
  const mid = Math.floor(sorted.length / 2)
  const median =
    sorted.length % 2 === 1
      ? sorted[mid]!.price
      : round2((sorted[mid - 1]!.price + sorted[mid]!.price) / 2)

  const ourPrice = toFinitePositive(row.price) ?? 0
  const diffVsMinPct = minEntry.price > 0 && ourPrice > 0 ? round1(((ourPrice - minEntry.price) / minEntry.price) * 100) : null
  const diffVsAvgPct = avg > 0 && ourPrice > 0 ? round1(((ourPrice - avg) / avg) * 100) : null

  let position: MarketPosition = 'equal'
  if (ourPrice > 0) {
    if (ourPrice < minEntry.price - 0.009) position = 'cheaper'
    else if (ourPrice > minEntry.price + 0.009) position = 'pricier'
    else position = 'equal'
  }

  const corridorMin = ourPrice > 0 ? Math.min(minEntry.price, ourPrice) : minEntry.price
  const corridorMax = ourPrice > 0 ? Math.max(maxEntry.price, ourPrice) : maxEntry.price
  const span = corridorMax - corridorMin
  const visualRatio =
    ourPrice <= 0 ? null : span < 0.01 ? 0.5 : Math.min(1, Math.max(0, (ourPrice - corridorMin) / span))

  return {
    totalLinked,
    validPriceCount: sorted.length,
    inStockCount,
    min: minEntry.price,
    max: maxEntry.price,
    avg,
    median,
    cheapestSiteId: minEntry.siteId,
    pricierSiteId: maxEntry.siteId,
    diffVsMinPct,
    diffVsAvgPct,
    position,
    visualRatio,
  }
}

export function computeMarginInfo(
  sellingPrice: number | null | undefined,
  purchaseCost: number | null | undefined,
  minMarginPercent?: number | null,
  minMarkupFixed?: number | null,
): MarginInfo | null {
  const sell = toFinitePositive(sellingPrice)
  const cost = toFinitePositive(purchaseCost)
  if (sell === null || cost === null) return null

  const marginUah = round2(sell - cost)
  const marginPct = round1(((sell - cost) / sell) * 100)
  const markupPct = round1(((sell - cost) / cost) * 100)
  const belowCost = sell < cost - 0.001
  const belowPct =
    minMarginPercent !== null &&
    minMarginPercent !== undefined &&
    Number.isFinite(minMarginPercent) &&
    marginPct + 0.05 < minMarginPercent
  const belowFixed =
    minMarkupFixed !== null &&
    minMarkupFixed !== undefined &&
    Number.isFinite(minMarkupFixed) &&
    marginUah + 0.009 < minMarkupFixed

  return {
    marginUah,
    marginPct,
    markupPct,
    belowCost,
    belowMinMargin: belowPct || belowFixed,
    hasWarning: belowCost || belowPct || belowFixed,
  }
}

export function computeMarginFloor(
  purchaseCost: number | null | undefined,
  minMarginPercent: number | null | undefined,
  minMarkupFixed: number | null | undefined,
): number | null {
  const cost = toFinitePositive(purchaseCost)
  if (cost === null) return null

  let floor: number | null = null
  if (minMarginPercent !== null && minMarginPercent !== undefined && Number.isFinite(minMarginPercent)) {
    const clampedPct = Math.min(95, Math.max(-100, minMarginPercent))
    const marginFloor = clampedPct >= 0 ? cost / (1 - clampedPct / 100) : cost * (1 + clampedPct / 100)
    floor = floor === null ? marginFloor : Math.max(floor, marginFloor)
  }
  if (minMarkupFixed !== null && minMarkupFixed !== undefined && Number.isFinite(minMarkupFixed)) {
    const fixedFloor = cost + minMarkupFixed
    floor = floor === null ? fixedFloor : Math.max(floor, fixedFloor)
  }
  return floor !== null ? round2(Math.max(0.01, floor)) : null
}

export function roundBenchmarkPrice(value: number, mode: FormulaRoundingMode): number {
  const clamped = Math.max(0, value)
  if (clamped === 0) return 0

  switch (mode) {
    case 'int':
      return Math.max(1, Math.round(clamped))
    case '5': {
      const r = Math.round(clamped / 5) * 5
      return r > 0 ? r : Math.max(1, Math.round(clamped))
    }
    case '10': {
      const r = Math.round(clamped / 10) * 10
      return r > 0 ? r : Math.max(1, Math.round(clamped))
    }
    case '9': {
      const tens = Math.round(clamped / 10) * 10
      return tens >= 10 ? tens - 1 : Math.max(1, Math.round(clamped))
    }
    case '99': {
      const tens = Math.round(clamped / 10) * 10
      return tens >= 10 ? round2(tens - 0.1) : round2(Math.max(1, Math.round(clamped)) - 0.1)
    }
    case 'none':
    default:
      return round2(clamped)
  }
}

export function roundUpToFloor(floor: number, mode: FormulaRoundingMode): number {
  const target = Math.max(0.01, floor)
  switch (mode) {
    case 'int':
      return Math.ceil(target)
    case '5':
      return Math.ceil(target / 5) * 5
    case '10':
      return Math.ceil(target / 10) * 10
    case '9': {
      if (target < 9) return 9
      const tens = Math.ceil((target + 1) / 10) * 10
      return tens - 1
    }
    case '99': {
      if (target <= 9.9) return 9.9
      const tens = Math.ceil((target + 0.1) / 10) * 10
      return round2(tens - 0.1)
    }
    case 'none':
    default:
      return Math.ceil(target * 100) / 100
  }
}

export function evaluateRowFormula(
  row: Pick<PriceBenchmarkRowDto, 'price' | 'oldPrice' | 'purchaseCost' | 'links'>,
  formula: WorkspaceFormulaDto,
  siteIds: readonly string[],
): FormulaEvaluation {
  const market = computeMarketStats(row, siteIds, formula.ignoreOutOfStockCompetitors)

  let baseValue: number | null = null
  let missingReason: string | null = null

  switch (formula.baseSource) {
    case 'min_competitor':
      baseValue = market.min
      if (baseValue === null) missingReason = 'Немає актуальних цін конкурентів'
      break
    case 'avg_competitor':
      baseValue = market.avg
      if (baseValue === null) missingReason = 'Немає актуальних цін конкурентів'
      break
    case 'median_competitor':
      baseValue = market.median
      if (baseValue === null) missingReason = 'Немає актуальних цін конкурентів'
      break
    case 'max_competitor':
      baseValue = market.max
      if (baseValue === null) missingReason = 'Немає актуальних цін конкурентів'
      break
    case 'specific_site': {
      const cell = formula.specificSiteId ? row.links?.[formula.specificSiteId] : undefined
      if (!cell) {
        missingReason = 'Товар не прив’язаний до обраного сайту'
      } else if (
        formula.ignoreOutOfStockCompetitors &&
        cell.inStock === false &&
        toFinitePositive(cell.manualPriceOverride) === null
      ) {
        missingReason = 'Немає в наявності на обраному сайті'
      } else {
        baseValue = effectiveCompetitorPrice(cell)
        if (baseValue === null) missingReason = 'Ціну з обраного сайту ще не отримано'
      }
      break
    }
    case 'purchase_cost':
      baseValue = toFinitePositive(row.purchaseCost)
      if (baseValue === null) missingReason = 'Немає собівартості у прибуткових накладних'
      break
    case 'current_price':
      baseValue = toFinitePositive(row.price)
      if (baseValue === null) missingReason = 'Немає поточної ціни'
      break
  }

  if (baseValue === null || baseValue <= 0) {
    return {
      recommendedPrice: null,
      recommendedOldPrice: null,
      baseValue: null,
      minFloor: computeMarginFloor(row.purchaseCost, formula.minMarginPercent, formula.minMarkupFixed),
      clampedByMargin: false,
      clampedByMaxStep: false,
      reason: missingReason,
    }
  }

  const pct = Number.isFinite(formula.adjustmentPercent) ? formula.adjustmentPercent : 0
  const fixed = Number.isFinite(formula.adjustmentFixed) ? formula.adjustmentFixed : 0
  let candidate = baseValue * (1 + pct / 100) + fixed
  candidate = Math.max(0.01, candidate)

  let clampedByMaxStep = false
  const currentPrice = toFinitePositive(row.price)
  if (
    currentPrice !== null &&
    formula.maxChangePercent !== null &&
    formula.maxChangePercent !== undefined &&
    formula.maxChangePercent > 0
  ) {
    const step = formula.maxChangePercent / 100
    const lowBound = currentPrice * (1 - step)
    const highBound = currentPrice * (1 + step)
    if (candidate < lowBound - 0.001) {
      candidate = lowBound
      clampedByMaxStep = true
    } else if (candidate > highBound + 0.001) {
      candidate = highBound
      clampedByMaxStep = true
    }
  }

  const minFloor = computeMarginFloor(row.purchaseCost, formula.minMarginPercent, formula.minMarkupFixed)
  let clampedByMargin = false
  if (minFloor !== null && candidate < minFloor - 0.001) {
    candidate = minFloor
    clampedByMargin = true
  }

  let recommendedPrice = roundBenchmarkPrice(candidate, formula.roundingMode)
  if (minFloor !== null && recommendedPrice < minFloor - 0.001) {
    recommendedPrice = roundUpToFloor(minFloor, formula.roundingMode)
    clampedByMargin = true
  }

  const currentOld = toFinitePositive(row.oldPrice)
  let recommendedOldPrice: number | null = null

  switch (formula.oldPriceRule) {
    case 'clear':
      recommendedOldPrice = null
      break
    case 'previous_when_lowered':
      if (currentPrice !== null && recommendedPrice < currentPrice - 0.009) {
        recommendedOldPrice = currentPrice
      } else if (currentOld !== null && currentOld > recommendedPrice + 0.009) {
        recommendedOldPrice = currentOld
      }
      break
    case 'max_market':
      if (market.max !== null && market.max > recommendedPrice + 0.009) {
        recommendedOldPrice = roundBenchmarkPrice(market.max, formula.roundingMode)
        if (recommendedOldPrice <= recommendedPrice) {
          recommendedOldPrice = market.max > recommendedPrice ? market.max : null
        }
      }
      break
    case 'unchanged':
    default:
      recommendedOldPrice = currentOld !== null && currentOld > recommendedPrice + 0.009 ? currentOld : null
      break
  }

  return {
    recommendedPrice,
    recommendedOldPrice,
    baseValue,
    minFloor,
    clampedByMargin,
    clampedByMaxStep,
    reason: null,
  }
}

export function isDraftModified(row: Pick<PriceBenchmarkRowDto, 'price' | 'oldPrice'>, draft: BenchmarkRowDraft | undefined): boolean {
  if (!draft) return false
  const current = round2(row.price)
  const parsed = parsePriceDraft(draft.priceInput)
  const priceChanged = parsed === null ? draft.priceInput.trim() !== formatPriceDraft(current) : Math.abs(parsed - current) >= 0.009

  const currentOld = toFinitePositive(row.oldPrice)
  let oldChanged = false
  if (draft.oldPriceMode === 'clear') {
    oldChanged = currentOld !== null
  } else if (draft.oldPriceMode === 'set') {
    const parsedOld = parsePriceDraft(draft.oldPriceInput)
    oldChanged = parsedOld === null ? true : currentOld === null || Math.abs(parsedOld - currentOld) >= 0.009
  }

  return priceChanged || oldChanged
}

export function isDraftRowValid(draft: BenchmarkRowDraft): boolean {
  const newPrice = parsePriceDraft(draft.priceInput)
  if (newPrice === null || newPrice <= 0) return false
  if (draft.oldPriceMode === 'set') {
    const oldPrice = parsePriceDraft(draft.oldPriceInput)
    if (oldPrice === null || oldPrice <= newPrice) return false
  }
  return true
}
