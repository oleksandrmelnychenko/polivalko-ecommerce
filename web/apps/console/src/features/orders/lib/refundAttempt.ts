export type RefundAttempt = {
  key: string
  createdAt: number
  confirmed?: boolean
  body: {
    lines: { productId: string; quantity: number }[]
    reason: string
    returnToStock: boolean
    accountId: string | null
    paymentDay?: string
    cancelOrderOnSuccess?: boolean
  }
}

const retentionMs = 72 * 60 * 60 * 1000
const uuid = /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i
type Store = Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>

export function refundAttemptScope(staffEmail: string, number: string): string {
  return 'polivalko.refund.v1:' + JSON.stringify([staffEmail.trim().toLowerCase(), number])
}

export function refundAttemptExpired(attempt: RefundAttempt, now = Date.now()): boolean {
  return now < attempt.createdAt || now - attempt.createdAt >= retentionMs
}

export function loadRefundAttempt(scope: string, storage?: Store): RefundAttempt | null {
  try {
    const raw = (storage ?? window.sessionStorage).getItem(scope)
    if (!raw) return null
    const entry: Partial<RefundAttempt> | null = JSON.parse(raw)
    const body = entry?.body
    if (!entry || typeof entry.key !== 'string' || !uuid.test(entry.key)
      || !Number.isSafeInteger(entry.createdAt) || Number(entry.createdAt) <= 0
      || (entry.confirmed !== undefined && typeof entry.confirmed !== 'boolean')
      || !body || typeof body.reason !== 'string' || !body.reason.trim() || body.reason.length > 500
      || typeof body.returnToStock !== 'boolean' || !(body.accountId === null || (typeof body.accountId === 'string' && uuid.test(body.accountId)))
      || (body.paymentDay !== undefined && (typeof body.paymentDay !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(body.paymentDay)))
      || (body.cancelOrderOnSuccess !== undefined && typeof body.cancelOrderOnSuccess !== 'boolean')
      || !Array.isArray(body.lines) || !body.lines.length
      || !body.lines.every(line => line && typeof line.productId === 'string' && uuid.test(line.productId) && Number.isSafeInteger(line.quantity) && line.quantity > 0)) return null
    return entry as RefundAttempt
  } catch {
    return null
  }
}

export function saveRefundAttempt(scope: string, attempt: RefundAttempt | null, storage?: Store): boolean {
  try {
    const store = storage ?? window.sessionStorage
    if (attempt) store.setItem(scope, JSON.stringify(attempt))
    else store.removeItem(scope)
    return true
  } catch {
    return false
  }
}
