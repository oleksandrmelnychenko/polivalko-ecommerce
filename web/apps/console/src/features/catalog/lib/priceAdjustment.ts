export type BulkPriceMode = 'percent' | 'delta' | 'fixed'
export type PriceRoundingMode = 'none' | 'int' | '5' | '10' | '9'
export type ComparePriceAction = 'keep' | 'set_current_as_old' | 'clear_old'

export type PriceRiskKind = 'zero_price' | 'large_drop' | 'large_jump' | 'compare_not_higher'

export type PriceRisk = {
  kind: PriceRiskKind
  message: string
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
  mode: BulkPriceMode,
  amount: number,
  rounding: PriceRoundingMode,
): number {
  let raw = current
  if (mode === 'percent') raw = current * (1 + amount / 100)
  else if (mode === 'delta') raw = current + amount
  else raw = amount
  return roundAdjustedPrice(raw, rounding)
}

export function formatPriceInput(value: number | null): string {
  if (value === null || !Number.isFinite(value)) return ''
  return Number.isInteger(value) ? String(value) : value.toFixed(2)
}

export function diffPercent(current: number, next: number): number | null {
  if (current <= 0) return null
  return ((next - current) / current) * 100
}

export function evaluatePriceRisks(
  currentPrice: number,
  nextPrice: number,
  nextOldPrice: number | null,
): PriceRisk[] {
  const risks: PriceRisk[] = []
  if (nextPrice === 0 && currentPrice > 0) {
    risks.push({ kind: 'zero_price', message: 'Ціна обнуляється (0 ₴)' })
  } else if (currentPrice > 0) {
    const pct = ((nextPrice - currentPrice) / currentPrice) * 100
    if (pct <= -50) {
      risks.push({ kind: 'large_drop', message: `Зниження на ${Math.abs(Math.round(pct))}%` })
    } else if (pct >= 100) {
      risks.push({ kind: 'large_jump', message: `Зростання на +${Math.round(pct)}%` })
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
