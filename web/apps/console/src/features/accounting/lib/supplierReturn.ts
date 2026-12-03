import type { components } from '@polivalko/shared/api/schema'

type Schema = components['schemas']
export type SupplierReceiptLine = Schema['SupplierReturnSourceLine']
export type SupplierReceipt = Schema['SupplierReturnSource']
export type SupplierReturn = Schema['SupplierReturnState']

function cents(value: number | string) {
  const [units, fractional = ''] = String(value).split('.')
  return BigInt(units) * 100n + BigInt(fractional.slice(0, 2).padEnd(2, '0'))
}
const thousandths = (n: number) => BigInt(Math.round(n * 1000))

/** Match the receipt's cumulative rounding, including the last cent of a split line. */
export function supplierReturnAmount(line: SupplierReceiptLine, quantity: number): bigint {
  const remaining = cents(line.total) - cents(line.returnedAmount)
  if (thousandths(quantity) === thousandths(line.remainingQuantity)) return remaining
  const accumulated = ((thousandths(line.returnedQuantity) + thousandths(quantity)) * cents(line.price) + 500n) / 1000n
  const delta = accumulated - cents(line.returnedAmount)
  return delta < 0n ? 0n : delta > remaining ? remaining : delta
}

export function changedReturnAmount(lines: SupplierReceiptLine[], saved: SupplierReturn['lines']) {
  const byPosition = new Map(lines.map(line => [line.position, line]))
  for (const item of saved) {
    const source = byPosition.get(item.position)
    if (!source || item.quantity > source.remainingQuantity) continue
    const current = supplierReturnAmount(source, item.quantity)
    const previous = cents(item.amount)
    if (current !== previous) return { position: item.position, previous, current }
  }
  return null
}

export function supplierSelection(lines: SupplierReceiptLine[], input: Record<number, string>) {
  const selected: { position: number; quantity: number }[] = []
  let total = 0n
  let invalid = false
  const perSku = new Map<string, number>()
  for (const line of lines) {
    const raw = (input[line.position] ?? '').trim().replace(',', '.')
    if (!raw || /^0(?:\.0{1,3})?$/.test(raw)) continue
    const quantity = Number(raw)
    if (!/^\d+(?:\.\d{1,3})?$/.test(raw) || quantity <= 0 || quantity > line.remainingQuantity) {
      invalid = true
      continue
    }
    selected.push({ position: line.position, quantity })
    total += supplierReturnAmount(line, quantity)
    perSku.set(line.productId, (perSku.get(line.productId) ?? 0) + Math.round(quantity * 1000))
  }
  const shortage = lines.find(line =>
    (perSku.get(line.productId) ?? 0) > Math.round((line.warehouseQuantity - line.reservedQuantity) * 1000)
    && perSku.has(line.productId))
  return { selected, total, invalid, shortage }
}
