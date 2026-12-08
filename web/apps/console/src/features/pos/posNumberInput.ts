/**
 * Safely parses Mantine NumberInput values (which may be emitted as `number` or formatted `string`,
 * especially when typing decimals, commas, or trailing zeros).
 */
export function parsePosNumberInput(value: string | number | null | undefined): number | '' | null {
  if (value === null || value === undefined || value === '') return ''
  if (typeof value === 'number') return Number.isFinite(value) ? value : null
  const normalized = value
    .replace(/[\s\u00A0]+/g, '')
    .replace(/[₴%]/g, '')
    .replace(',', '.')
    .trim()
  if (!normalized) return ''
  const parsed = Number(normalized)
  return Number.isFinite(parsed) ? parsed : null
}

export function roundPosMoney(value: number): number {
  return Math.round((value + Number.EPSILON) * 100) / 100
}

export function toPosMoney(value: string | number | null | undefined): number {
  const parsed = parsePosNumberInput(value)
  if (parsed === null || parsed === '') return 0
  return Math.max(0, roundPosMoney(parsed))
}

export function toPosDiscount(value: string | number | null | undefined): number {
  const parsed = parsePosNumberInput(value)
  if (parsed === null || parsed === '') return 0
  return Math.min(50, Math.max(0, roundPosMoney(parsed)))
}
