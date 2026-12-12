import { useMemo, useRef, useState, type FormEvent } from 'react'
import { newIdempotencyKey } from '@polivalko/shared/api/browser'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage, type Problem } from '@/shared/api/problem'
import { notifySummaryStale } from '@/shared/lib/events'
import { createRefund, getOrder, type ConsoleOrder } from '../api/orderDetailApi'
import { refundAvailabilityChanged, refundConfirmationPending } from './refundAvailability'
import { refundAttemptExpired, saveRefundAttempt, type RefundAttempt } from './refundAttempt'

const kyivDate = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' })

const UNKNOWN_RESULT = 'Підтвердження не надійшло. Натисніть «Повторити запит», щоб отримати результат цього повернення.'
const CONFIRMED_RESULT = 'Повернення підтверджено. Натисніть «Повторити запит», щоб завантажити актуальне замовлення.'
const STILL_RUNNING = 'Повернення ще обробляється. Зачекайте кілька секунд і натисніть «Повторити запит».'

const EXPIRED_ATTEMPT = 'Строк повторення запиту минув. Звірте журнал повернень перед оформленням нової операції.'

export function useRefund(order: ConsoleOrder, scope: string, restored: RefundAttempt | null, onChange: (order: ConsoleOrder) => void, onSynced: (order: ConsoleOrder) => void) {
  const [pending, setPendingState] = useState<RefundAttempt | null>(restored)
  const [memoryOnly, setMemoryOnly] = useState(false)
  const [quantities, setQuantities] = useState<Record<string, number>>(() =>
    Object.fromEntries(pending?.body.lines.map(line => [line.productId, line.quantity]) ?? []))
  const [reason, setReason] = useState(pending?.body.reason ?? '')
  const [returnToStock, setReturnToStock] = useState(pending?.body.returnToStock ?? true)
  const [cancelOrderOnSuccess, setCancelOrderOnSuccess] = useState(pending?.body.cancelOrderOnSuccess ?? false)
  const [accountId, setAccountId] = useState<string | null>(pending?.body.accountId ?? null)
  const [paymentDay, setPaymentDay] = useState(() => pending?.body.paymentDay ?? kyivDate.format(new Date()))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(() => {
    if (!pending) return null
    if (pending.confirmed) return CONFIRMED_RESULT
    return refundAttemptExpired(pending) ? EXPIRED_ATTEMPT : UNKNOWN_RESULT
  })
  const inFlight = useRef(false)

  function setPending(attempt: RefundAttempt | null) {
    const saved = saveRefundAttempt(scope, attempt)
    setMemoryOnly(attempt !== null && !saved)
    setPendingState(attempt)
  }

  const refundable = useMemo(() => new Map(order.refundable.map((line) => [line.productId, line.quantity])), [order.refundable])
  const amount = order.items.reduce((sum, item) => sum + (quantities[item.productId] ?? 0) * Number(item.unitPrice.value), 0)
  const completedRefunded = Math.max(
    Number(order.refundedAmount.value),
    order.refunds.filter((r) => r.status === 'succeeded').reduce((sum, r) => sum + Number(r.amount.value), 0),
  )
  const isFullOrderRefund = (order.status === 'paid' || order.status === 'readyForPickup')
    && !order.navkoloShippedAt
    && amount > 0
    && Math.round((completedRefunded + amount) * 100) >= Math.round(Number(order.total.value) * 100)
  const valid = amount > 0 && Math.round(amount * 100) <= Math.round(Number(order.refundLimit?.value ?? 0) * 100)
    && reason.trim().length > 0 && (order.refundMethod !== 'manual' || Boolean(accountId))
  const canSubmit = !busy && (pending !== null || valid)

  function setQuantity(productId: string, value: number) {
    const max = refundable.get(productId) ?? 0
    setQuantities((current) => ({ ...current, [productId]: Math.max(0, Math.min(Math.floor(value) || 0, max)) }))
  }

  function reset() {
    setQuantities({})
    setReason('')
    setReturnToStock(true)
    setCancelOrderOnSuccess(false)
    setAccountId(null)
    setPaymentDay(kyivDate.format(new Date()))
    setError(null)
  }

  async function sync(): Promise<boolean> {
    try {
      const fresh = await getOrder(order.number)
      if (!fresh.data) return false
      setQuantities({})
      onSynced(fresh.data)
      return true
    } catch {
      return false
    }
  }

  async function submit(event: FormEvent) {
    event.preventDefault()
    if (!canSubmit || inFlight.current) return
    inFlight.current = true
    setBusy(true)
    setError(null)
    const lines = Object.entries(quantities)
      .filter(([, quantity]) => quantity > 0)
      .map(([productId, quantity]) => ({ productId, quantity }))
      .sort((a, b) => a.productId.localeCompare(b.productId))
    const body = { lines, reason: reason.trim(), returnToStock, accountId: order.refundMethod === 'manual' ? accountId : null,
      ...(order.refundMethod === 'manual' ? { paymentDay } : {}),
      ...(isFullOrderRefund && cancelOrderOnSuccess ? { cancelOrderOnSuccess: true } : {}) }
    const operation: RefundAttempt = pending ?? { key: newIdempotencyKey(), createdAt: Date.now(), body }
    const send = () => withCsrf((headers) => {
      if (refundAttemptExpired(operation)) throw new Error(EXPIRED_ATTEMPT)
      return createRefund(headers, order.number, operation.key, operation.body)
    })
    function finish(fresh: ConsoleOrder) {
      setPending(null)
      reset()
      onChange(fresh)
      notifySummaryStale()
    }
    async function loadConfirmedOrder() {
      const fresh = await getOrder(order.number).catch(() => null)
      if (fresh?.data) finish(fresh.data)
      else {
        setPending({ ...operation, confirmed: true })
        setError(CONFIRMED_RESULT)
      }
    }
    try {
      if (pending?.confirmed) {
        await loadConfirmedOrder()
        return
      }
      if (pending && refundAttemptExpired(pending)) {
        if (await sync()) {
          setPending(null)
          reset()
        }
        setError(EXPIRED_ATTEMPT)
        return
      }
      if (!pending) setPending(operation)
      // A lost response may follow a committed refund. Only replay the exact submitted operation.
      let retry = Boolean(pending)
      const result = pending ? await send() : await send().catch(() => {
        retry = true
        return send()
      })
      if (result.data) {
        // The cached receipt can predate another manager's refund.
        if (result.response.headers.has('Idempotent-Replayed')) await loadConfirmedOrder()
        else finish(result.data)
      } else {
        const problem = result.error as Problem | undefined
        if (refundConfirmationPending(result.response.status, problem, retry)) {
          setPending(operation)
          setError(problem?.code === 'idempotency.in_progress' ? STILL_RUNNING : UNKNOWN_RESULT)
          return
        }
        setPending(null)
        if (refundAvailabilityChanged(problem)) {
          const refreshed = await sync()
          setError(refreshed
            ? 'Доступний залишок змінився. Перевірте оновлені повернення й доступні кількості.'
            : 'Доступний залишок змінився. Оновіть картку замовлення, щоб перевірити доступні кількості.')
        } else setError(problem?.errors ? Object.values(problem.errors).flat().join(' ') : problemMessage(problem, 'Повернення не оформлено.'))
      }
    } catch {
      setPending(operation)
      setError(UNKNOWN_RESULT)
    } finally {
      inFlight.current = false
      setBusy(false)
    }
  }

  const message = pending && memoryOnly && error ? `${error} Залиште цю вкладку відкритою до підтвердження.` : error
  return { quantities, setQuantity, reason, setReason, returnToStock, setReturnToStock, cancelOrderOnSuccess, setCancelOrderOnSuccess, isFullOrderRefund, accountId, setAccountId, paymentDay, setPaymentDay, busy, awaitingConfirmation: pending !== null, reviewExpired: pending !== null && error === EXPIRED_ATTEMPT, error: message, refundable, amount, canSubmit, submit, reset }
}

export type OrderRefundState = ReturnType<typeof useRefund>
