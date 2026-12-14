import { Alert, Button, Checkbox, Group, Text, Textarea } from '@mantine/core'
import { IconAlertTriangle, IconCheck, IconClipboardCheck, IconReceiptRefund, IconRefresh, IconX } from '@tabler/icons-react'
import { useEffect, useRef, useState } from 'react'
import { newIdempotencyKey } from '@polivalko/shared/api/browser'
import type { OrderStatus } from '@polivalko/shared/api/types'
import { formatMoney } from '@polivalko/shared/lib/format'
import { orderStatusLabel } from '@polivalko/shared/lib/labels'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { NETWORK_ERROR, problemMessage, type Problem } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { notifySummaryStale } from '@/shared/lib/events'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { OrderStatusChip } from '@/shared/ui/StatusChip'
import { createRefund, getOrder, type ConsoleOrder } from '../api/orderDetailApi'
import type { OrderStatusChange } from '../lib/useOrderStatusChange'
import { OrderCard, OrderCardBody } from './OrderCard'

const uah = (value: number) => formatMoney({ value: value.toFixed(2), currency: 'UAH' })

const ACTION_LABEL: Partial<Record<OrderStatus, string>> = {
  confirmed: 'Підтвердити замовлення',
  awaitingPayment: 'Передати на оплату',
  shipped: 'Позначити відправленим',
  readyForPickup: 'Позначити готовим до видачі',
  completed: 'Позначити виконаним',
}

const ACTION_HINT: Partial<Record<OrderStatus, string>> = {
  confirmed: 'Товар є, ціну погоджено з покупцем.',
  awaitingPayment: 'Покупцю відкриється оплата на сторінці замовлення.',
  shipped: 'Посилку передано Новій пошті.',
  readyForPickup: 'Замовлення зібране й чекає на покупця в магазині.',
  completed: 'Покупець отримав замовлення.',
}

function orderRoute(order: ConsoleOrder): OrderStatus[] {
  const start: OrderStatus = order.status === 'awaitingConfirmation' ? 'awaitingConfirmation' : 'new'
  const payment: OrderStatus[] = ['card', 'bank_transfer'].includes(order.paymentMethod) ? ['awaitingPayment', 'paid'] : []
  const fulfilment: OrderStatus = order.deliveryMethod === 'pickup' && !order.navkoloShippedAt
    ? 'readyForPickup' : 'shipped'
  return [start, 'confirmed', ...payment, fulfilment, 'completed']
}

export function OrderStatusPanel({ order, status, onOrderChange }: { order: ConsoleOrder; status: OrderStatusChange; onOrderChange: (order: ConsoleOrder) => void }) {
  const { comment, setComment, busy, error, clearError, change } = status
  const { can } = usePermissions()
  const [cancelOpen, setCancelOpen] = useState(false)
  const [cancelReason, setCancelReason] = useState('')
  const [cancelReturnToStock, setCancelReturnToStock] = useState(true)
  const [refundCancelOpen, setRefundCancelOpen] = useState(false)
  const [refundCancelReason, setRefundCancelReason] = useState('')
  const [refundCancelBusy, setRefundCancelBusy] = useState(false)
  const [refundCancelError, setRefundCancelError] = useState<string | null>(null)
  const [syncingPending, setSyncingPending] = useState(false)
  const refundCancelKeyRef = useRef<string | null>(null)

  const route = orderRoute(order)
  const current = route.indexOf(order.status)
  const cancelled = order.status === 'cancelled'
  const nextSteps = order.allowedTransitions.filter((next) => next !== 'cancelled')
  const canCancel = order.allowedTransitions.includes('cancelled')
  const cancelShown = cancelOpen && canCancel

  const pendingCancelRefund = order.refunds.find((r) => r.status === 'pending' && r.cancelOrderOnSuccess)
  const completedRefunded = Math.max(
    Number(order.refundedAmount.value),
    order.refunds.filter((r) => r.status === 'succeeded').reduce((sum, r) => sum + Number(r.amount.value), 0),
  )
  const fullRefundLines = order.refundable
    .filter((r) => r.quantity > 0)
    .map((r) => ({ productId: r.productId, quantity: r.quantity }))
    .sort((a, b) => a.productId.localeCompare(b.productId))
  const itemPriceById = new Map(order.items.map((i) => [i.productId, Number(i.unitPrice.value)]))
  const fullRefundAmount = fullRefundLines.reduce((sum, l) => sum + l.quantity * (itemPriceById.get(l.productId) ?? 0), 0)
  const fullRefundCoversOrder = fullRefundAmount > 0
    && Math.round((completedRefunded + fullRefundAmount) * 100) >= Math.round(Number(order.total.value) * 100)
  const canCancelWithRefund = !canCancel
    && !cancelled
    && !pendingCancelRefund
    && (order.status === 'paid' || order.status === 'readyForPickup')
    && !order.navkoloShippedAt
    && can(PermissionKeys.Orders.CreateRefund)
    && order.refundMethod === 'provider'
    && fullRefundLines.length > 0
    && fullRefundCoversOrder
  const refundCancelShown = refundCancelOpen && canCancelWithRefund
  const paidNeedsRefundHint = !canCancel
    && !cancelled
    && order.status !== 'completed'
    && !pendingCancelRefund
    && !canCancelWithRefund
    && (order.paymentStatus === 'succeeded' || order.paymentStatus === 'partiallyRefunded')

  const pendingCancelRefundId = pendingCancelRefund?.id ?? null

  useEffect(() => {
    if (!pendingCancelRefundId) return
    let active = true
    let ticks = 0
    const timer = window.setInterval(() => {
      ticks += 1
      if (ticks > 12) {
        window.clearInterval(timer)
        return
      }
      void getOrder(order.number)
        .then((res) => {
          if (active && res.data) {
            if (res.data.status !== order.status || res.data.paymentStatus !== order.paymentStatus) notifySummaryStale()
            onOrderChange(res.data)
          }
        })
        .catch(() => undefined)
    }, 2500)
    return () => {
      active = false
      window.clearInterval(timer)
    }
  }, [pendingCancelRefundId, order.number, order.status, order.paymentStatus, onOrderChange])

  async function refreshPending() {
    setSyncingPending(true)
    try {
      const fresh = await getOrder(order.number)
      if (fresh.data) onOrderChange(fresh.data)
    } finally {
      setSyncingPending(false)
    }
  }

  function openCancel() {
    clearError()
    setCancelReason('')
    setCancelReturnToStock(true)
    setCancelOpen(true)
  }

  function closeCancel() {
    setCancelOpen(false)
    setCancelReason('')
    setCancelReturnToStock(true)
    clearError()
  }

  async function confirmCancel() {
    if (!(await change('cancelled', cancelReason, order.status === 'shipped' ? { returnToStock: cancelReturnToStock } : undefined))) return
    setCancelOpen(false)
    setCancelReason('')
    setCancelReturnToStock(true)
  }

  function openRefundCancel() {
    setRefundCancelError(null)
    setRefundCancelReason('')
    refundCancelKeyRef.current = newIdempotencyKey()
    setRefundCancelOpen(true)
  }

  function closeRefundCancel() {
    if (refundCancelBusy) return
    setRefundCancelOpen(false)
    setRefundCancelReason('')
    setRefundCancelError(null)
    refundCancelKeyRef.current = null
  }

  async function confirmRefundCancel() {
    const trimmed = refundCancelReason.trim()
    if (!trimmed || refundCancelBusy) return
    setRefundCancelBusy(true)
    setRefundCancelError(null)
    const idempotencyKey = (refundCancelKeyRef.current ??= newIdempotencyKey())
    try {
      const result = await withCsrf((headers) =>
        createRefund(headers, order.number, idempotencyKey, {
          lines: fullRefundLines,
          reason: trimmed,
          returnToStock: true,
          accountId: null,
          cancelOrderOnSuccess: true,
        }),
      )
      if (result.data) {
        refundCancelKeyRef.current = null
        setRefundCancelOpen(false)
        setRefundCancelReason('')
        onOrderChange(result.data)
        notifySummaryStale()
        return
      }
      const problem = result.error as Problem | undefined
      if (result.response.status === 409) {
        refundCancelKeyRef.current = null
        const fresh = await getOrder(order.number).catch(() => null)
        if (fresh?.data) onOrderChange(fresh.data)
      } else if (result.response.status >= 400 && result.response.status < 500 && problem?.code !== 'idempotency.in_progress') {
        refundCancelKeyRef.current = null
      }
      setRefundCancelError(problem?.errors ? Object.values(problem.errors).flat().join(' ') : problemMessage(problem, 'Не вдалося оформити повернення.'))
    } catch {
      setRefundCancelError(NETWORK_ERROR)
    } finally {
      setRefundCancelBusy(false)
    }
  }

  return (
    <OrderCard icon={IconClipboardCheck} className="order-area-status order-status-panel order-no-print" title="Статус замовлення">
      <OrderCardBody>
        {order.codPrepayment?.isDue && order.status === 'confirmed' ? (
          <Alert mb="sm" color="orange">
            Щоб відправити замовлення, зафіксуйте передоплату {formatMoney(order.codPrepayment.due)} у блоці оплати.
          </Alert>
        ) : null}
        <Group gap={8} mb="sm">
          <Text size="sm" c="dimmed">
            Зараз:
          </Text>
          <OrderStatusChip status={order.status} />
        </Group>

        {cancelled ? (
          <Text size="sm" c="dimmed">
            Замовлення скасоване, змінити статус уже не можна. Причину видно в історії нижче.
          </Text>
        ) : (
          <ol className="order-route" aria-label="Шлях замовлення">
            {route.map((step, index) => {
              const state = index < current ? 'done' : index === current ? 'current' : 'next'
              return (
                <li key={step} className="order-route-step" data-state={state}>
                  <span className="order-route-mark" aria-hidden="true">
                    {state === 'done' ? <IconCheck size={12} stroke={3} /> : null}
                  </span>
                  <span className="order-route-label">{orderStatusLabel[step] ?? step}</span>
                  {state === 'current' ? <span className="order-route-now">зараз</span> : null}
                </li>
              )
            })}
          </ol>
        )}

        {pendingCancelRefund ? (
          <Alert mt="sm" color="blue" variant="light" icon={<IconReceiptRefund size={16} />} role="status">
            <Text size="xs">
              Повернення <strong className="money">{formatMoney(pendingCancelRefund.amount)}</strong> в обробці — після підтвердження банком замовлення скасується автоматично.
            </Text>
            <Button
              mt={6}
              size="compact-xs"
              variant="subtle"
              leftSection={<IconRefresh size={13} stroke={2} />}
              loading={syncingPending}
              onClick={() => void refreshPending()}
            >
              Оновити статус
            </Button>
          </Alert>
        ) : null}

        {nextSteps.length > 0 ? (
          <div className="order-status-next">
            <Textarea
              label="Коментар до зміни"
              placeholder="Необов'язково, видно в історії замовлення"
              value={comment}
              maxLength={300}
              autosize
              minRows={1}
              maxRows={4}
              disabled={busy !== null || Boolean(pendingCancelRefund)}
              onChange={(event) => setComment(event.currentTarget.value)}
            />
            {nextSteps.map((next) => (
              <div key={next} className="order-status-action">
                <Button
                  fullWidth
                  loading={busy === next}
                  disabled={(busy !== null && busy !== next) || Boolean(pendingCancelRefund)}
                  onClick={() => void change(next, comment)}
                >
                  {ACTION_LABEL[next] ?? `Перевести в «${orderStatusLabel[next] ?? next}»`}
                </Button>
                {ACTION_HINT[next] ? (
                  <Text size="xs" c="dimmed">
                    {ACTION_HINT[next]}
                  </Text>
                ) : null}
              </div>
            ))}
          </div>
        ) : null}

        {canCancel ? (
          <Button
            className="order-status-cancel"
            variant="subtle"
            color="red"
            size="xs"
            leftSection={<IconX size={14} stroke={2} />}
            disabled={busy !== null}
            onClick={openCancel}
          >
            Скасувати замовлення
          </Button>
        ) : null}

        {canCancelWithRefund ? (
          <Button
            className="order-status-cancel"
            variant="subtle"
            color="red"
            size="xs"
            leftSection={<IconReceiptRefund size={14} stroke={2} />}
            disabled={busy !== null}
            onClick={openRefundCancel}
          >
            Скасувати і повернути кошти
          </Button>
        ) : null}

        {paidNeedsRefundHint ? (
          <Text size="xs" c="dimmed" mt="xs">
            Замовлення оплачене: щоб скасувати його, спочатку оформіть повне повернення коштів у блоці «Повернення».
          </Text>
        ) : null}

        <Text size="xs" c="dimmed" mt="sm">
          {order.paymentMethod === 'card'
            ? 'Статус карткової оплати оновлюється після підтвердження банку.'
            : 'Після отримання коштів зафіксуйте оплату на касу або рахунок у картці замовлення. Повна оплата оновить статус.'}
        </Text>

        {error && !cancelShown ? (
          <Alert mt="sm" color="red" variant="light" icon={<IconAlertTriangle size={16} />} role="alert">
            {error}
          </Alert>
        ) : null}
      </OrderCardBody>

      <AppModal
        opened={cancelShown}
        title={`Скасувати замовлення ${order.number}?`}
        size={460}
        closeOnClickOutside={busy === null}
        closeOnEscape={busy === null}
        withCloseButton={busy === null}
        onClose={closeCancel}
      >
        <Text size="sm" mb="sm">
          Покупець побачить статус «Скасоване». Змінити статус після цього вже не можна.
        </Text>
        {order.status === 'shipped' ? (
          <Checkbox
            mb="sm"
            label="Повернути відвантажений товар на склад"
            description="Зніміть позначку, якщо посилку втрачено, пошкоджено або товар не повернеться в продаж."
            checked={cancelReturnToStock}
            disabled={busy !== null}
            onChange={(event) => setCancelReturnToStock(event.currentTarget.checked)}
          />
        ) : null}
        <Textarea
          label="Причина скасування"
          placeholder="Наприклад: покупець відмовився, товару немає"
          required
          value={cancelReason}
          maxLength={300}
          autosize
          minRows={2}
          maxRows={5}
          disabled={busy !== null}
          onChange={(event) => setCancelReason(event.currentTarget.value)}
          data-autofocus
        />
        {error ? (
          <Alert mt="sm" color="red" variant="light" icon={<IconAlertTriangle size={16} />} role="alert">
            {error}
          </Alert>
        ) : null}
        <AppModalFooter>
          <Button variant="default" disabled={busy !== null} onClick={closeCancel}>
            Не скасовувати
          </Button>
          <Button color="red" loading={busy === 'cancelled'} disabled={!cancelReason.trim()} onClick={() => void confirmCancel()}>
            Скасувати замовлення
          </Button>
        </AppModalFooter>
      </AppModal>

      <AppModal
        opened={refundCancelShown}
        title={`Скасувати і повернути кошти за ${order.number}?`}
        size={460}
        closeOnClickOutside={!refundCancelBusy}
        closeOnEscape={!refundCancelBusy}
        withCloseButton={!refundCancelBusy}
        onClose={closeRefundCancel}
      >
        <Text size="sm" mb="xs">
          До повернення на картку покупця: <strong className="money">{uah(fullRefundAmount)}</strong> ({fullRefundLines.reduce((sum, l) => sum + l.quantity, 0)} шт.).
        </Text>
        <Text size="xs" c="dimmed" mb="sm">
          Платіжна система поверне кошти на картку, сайт видасть чек повернення й зніме резерв товару, а замовлення перейде у статус «Скасоване» одразу після підтвердження банком.
        </Text>
        <Textarea
          label="Причина скасування"
          placeholder="Наприклад: покупець відмовився, товару немає"
          required
          value={refundCancelReason}
          maxLength={500}
          autosize
          minRows={2}
          maxRows={5}
          disabled={refundCancelBusy}
          onChange={(event) => setRefundCancelReason(event.currentTarget.value)}
          data-autofocus
        />
        {refundCancelError ? (
          <Alert mt="sm" color="red" variant="light" icon={<IconAlertTriangle size={16} />} role="alert">
            {refundCancelError}
          </Alert>
        ) : null}
        <AppModalFooter>
          <Button variant="default" disabled={refundCancelBusy} onClick={closeRefundCancel}>
            Не скасовувати
          </Button>
          <Button color="red" loading={refundCancelBusy} disabled={!refundCancelReason.trim()} onClick={() => void confirmRefundCancel()}>
            Скасувати і повернути {uah(fullRefundAmount)}
          </Button>
        </AppModalFooter>
      </AppModal>
    </OrderCard>
  )
}
