export type BulkPriceMode = 'percent' | 'delta' | 'fixed'
export type PriceRoundingMode = 'none' | 'int' | '5' | '10' | '9'
export type ComparePriceAction = 'keep' | 'set_current_as_old' | 'clear_old'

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
