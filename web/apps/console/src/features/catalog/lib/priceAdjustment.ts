export type BulkPriceMode = 'percent' | 'delta' | 'fixed' | 'markup_cost' | 'margin_cost'
export type PriceRoundingMode = 'none' | 'int' | '5' | '10' | '9'
export type ComparePriceAction = 'keep' | 'set_current_as_old' | 'clear_old'

export type PriceRiskKind = 'zero_price' | 'below_cost' | 'large_drop' | 'large_jump' | 'compare_not_higher'

export type PriceRisk = {
  kind: PriceRiskKind
  message: string
}

export type MarginMetrics = {
  profit: number
  markupPct: number
  marginPct: number | null
  isBelowCost: boolean
}

export function parsePriceInput(raw: string): number | null {
  const normalized = raw.trim().replace(/\s+/g, '').replace(',', '.')
  if (!normalized) return null
  if (!/^\d{1,10}(\.\d{1,2})?$/.test(normalized)) return null
  const num = Number(normalized)
  return Number.isFinite(num) ? Math.round(num * 100) / 100 : null
}

export function parseSignedDecimal(raw: string): number | null {
  const normalized = raw.trim().replace(/\s+/g, '').replace(',', '.')
  if (!normalized) return null
  if (!/^[+-]?\d{1,10}(\.\d{1,2})?$/.test(normalized)) return null
  const num = Number(normalized)
  return Number.isFinite(num) ? num : null
}

export function roundAdjustedPrice(value: number, mode: PriceRoundingMode): number {
  const clamped = Math.max(0, value)
  switch (mode) {
    case 'int':
      return Math.round(clamped)
    case '5':
      return Math.max(0, Math.round(clamped / 5) * 5)
    case '10':
      return Math.max(0, Math.round(clamped / 10) * 10)
    case '9': {
      const rounded10 = Math.round(clamped / 10) * 10
      return rounded10 >= 10 ? rounded10 - 1 : Math.round(clamped)
    }
    default:
      return Math.round(clamped * 100) / 100
  }
}

export function computeAdjustedPrice(
  current: number,
  mode: 'percent' | 'delta' | 'fixed',
  amount: number,
  rounding: PriceRoundingMode,
): number {
  let raw = current
  if (mode === 'percent') raw = current * (1 + amount / 100)
  else if (mode === 'delta') raw = current + amount
  else raw = amount
  return roundAdjustedPrice(raw, rounding)
}

export function computeFormulaPrice(
  current: number,
  lastPurchasePrice: number | null,
  mode: BulkPriceMode,
  amount: number,
  rounding: PriceRoundingMode,
): number | null {
  if (mode === 'percent' || mode === 'delta' || mode === 'fixed') {
    return computeAdjustedPrice(current, mode, amount, rounding)
  }
  if (lastPurchasePrice === null || !Number.isFinite(lastPurchasePrice) || lastPurchasePrice <= 0) {
    return null
  }
  if (mode === 'markup_cost') {
    if (amount < -100) return null
    return roundAdjustedPrice(lastPurchasePrice * (1 + amount / 100), rounding)
  }
  // mode === 'margin_cost': target gross margin = (price - cost) / price = amount / 100 => price = cost / (1 - amount / 100)
  if (amount < 0 || amount >= 99) return null
  return roundAdjustedPrice(lastPurchasePrice / (1 - amount / 100), rounding)
}

export function computeMarginMetrics(price: number, lastPurchasePrice: number | null): MarginMetrics | null {
  if (lastPurchasePrice === null || !Number.isFinite(lastPurchasePrice) || lastPurchasePrice <= 0) return null
  if (!Number.isFinite(price)) return null
  const profit = Math.round((price - lastPurchasePrice) * 100) / 100
  const markupPct = ((price - lastPurchasePrice) / lastPurchasePrice) * 100
  const marginPct = price > 0 ? ((price - lastPurchasePrice) / price) * 100 : null
  return {
    profit,
    markupPct,
    marginPct,
    isBelowCost: price > 0 && price < lastPurchasePrice,
  }
}

export function formatPriceInput(value: number | null): string {
  if (value === null || !Number.isFinite(value)) return ''
  return Number.isInteger(value) ? String(value) : value.toFixed(2)
}

export function diffPercent(current: number, next: number): number | null {
  if (current <= 0) return null
  return ((next - current) / current) * 100
}

export function isBulkValueValid(mode: BulkPriceMode, parsed: number | null): boolean {
  if (parsed === null || !Number.isFinite(parsed)) return false
  switch (mode) {
    case 'fixed':
      return parsed >= 0
    case 'percent':
    case 'markup_cost':
      return parsed >= -100
    case 'margin_cost':
      return parsed >= 0 && parsed < 99
    case 'delta':
      return true
  }
}

/**
 * Resolves the effective compare-at (old) price that will actually be saved on the backend:
 * when the manager raises a discounted product's price up to/above its old price without touching
 * the compare-at field, the save flow automatically clears the stale compare-at price.
 */
export function resolveEffectiveOldPrice(
  currentPrice: number,
  currentOldPrice: number | null,
  nextPrice: number,
  oldPriceMode: 'unchanged' | 'set' | 'clear',
  parsedOldInput: number | null,
): { oldPrice: number | null; autoCleared: boolean } {
  if (oldPriceMode === 'clear') return { oldPrice: null, autoCleared: false }
  if (oldPriceMode === 'set') return { oldPrice: parsedOldInput, autoCleared: false }
  if (currentOldPrice !== null && (currentOldPrice > currentPrice) !== (currentOldPrice > nextPrice)) {
    return currentOldPrice > nextPrice
      ? { oldPrice: currentOldPrice, autoCleared: false }
      : { oldPrice: null, autoCleared: true }
  }
  return { oldPrice: currentOldPrice, autoCleared: false }
}

export function evaluatePriceRisks(
  currentPrice: number,
  nextPrice: number,
  nextOldPrice: number | null,
  lastPurchasePrice: number | null = null,
): PriceRisk[] {
  const risks: PriceRisk[] = []
  if (nextPrice === 0 && currentPrice > 0) {
    risks.push({ kind: 'zero_price', message: 'Ціна обнуляється (0 ₴)' })
  } else {
    if (lastPurchasePrice !== null && lastPurchasePrice > 0 && nextPrice > 0 && nextPrice < lastPurchasePrice) {
      risks.push({
        kind: 'below_cost',
        message: `Нижче закупівельної ціни (${formatPriceInput(lastPurchasePrice)} ₴)`,
      })
    }
    if (currentPrice > 0) {
      const pct = ((nextPrice - currentPrice) / currentPrice) * 100
      if (pct <= -50) {
        risks.push({ kind: 'large_drop', message: `Зниження на ${Math.abs(Math.round(pct))}%` })
      } else if (pct >= 100) {
        risks.push({ kind: 'large_jump', message: `Зростання на +${Math.round(pct)}%` })
      }
    }
  }
  if (nextOldPrice !== null && nextOldPrice <= nextPrice) {
    risks.push({ kind: 'compare_not_higher', message: 'Перекреслена ціна не вища за нову' })
  }
  return risks
}

export function conflictReasonLabel(reason: string): string {
  switch (reason) {
    case 'price_changed':
      return 'Ціну або акцію вже змінив інший користувач'
    case 'archived':
      return 'Товар перенесено в архів'
    case 'missing_product':
      return 'Товар не знайдено'
    case 'compare_at_conflict':
      return 'Нова ціна перетинає перекреслену акційну ціну'
    default:
      return 'Конфлікт оновлення — оновіть рядок'
  }
}

export function extractPriceConflicts(error: unknown): Record<string, string> {
  const map: Record<string, string> = {}
  if (!error || typeof error !== 'object') return map
  const list = (error as { conflicts?: unknown }).conflicts
  if (!Array.isArray(list)) return map
  for (const item of list) {
    if (item && typeof item === 'object') {
      const id = (item as { productId?: unknown }).productId
      const reason = (item as { reason?: unknown }).reason
      if (typeof id === 'string' && typeof reason === 'string') {
        map[id] = conflictReasonLabel(reason)
      }
    }
  }
  return map
}
