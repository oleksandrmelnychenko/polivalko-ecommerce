import { formatDateTime, formatMoney } from '@polivalko/shared/lib/format'
import { CopyText } from '@/shared/ui/CopyText'
import { OrderStatusChip, PaymentStatusChip } from '@/shared/ui/StatusChip'
import { TableChip } from '@/shared/ui/TableChip'
import type { ConsoleOrder } from '../api/orderDetailApi'

export function OrderHero({ order, printedAt }: { order: ConsoleOrder; printedAt: string }) {
  const pieces = order.items.reduce((sum, item) => sum + item.quantity, 0)
  const refunded = Number(order.refundedAmount.value) > 0
  const showPaymentChip = !(
    (order.status === 'paid' && order.paymentStatus === 'succeeded')
    || (order.status === 'awaitingPayment' && order.paymentStatus === 'pending')
  )

  return (
    <>
      <p className="order-print-only order-print-stamp">
        <strong>Poli-Valko</strong> · накладна для комплектування · надруковано {formatDateTime(printedAt)}
      </p>
      <section className="order-hero" aria-label={`Замовлення ${order.number}`}>
        <div className="order-hero-main">
          <span className="order-eyebrow">Замовлення</span>
          <h1 className="order-number">
            <CopyText value={order.number} />
          </h1>
          <div className="order-hero-chips">
            <OrderStatusChip size="lg" status={order.status} />
            {showPaymentChip ? <PaymentStatusChip size="lg" status={order.paymentStatus} /> : null}
            {order.hasShortage && (
              <TableChip
                size="lg"
                tone="warning"
                value={order.shortageQuantity && order.shortageQuantity > 0 ? `Потрібна дозакупівля · ${order.shortageQuantity} шт.` : 'Потрібна дозакупівля'}
              />
            )}
          </div>
          <span className="order-hero-created">створено {formatDateTime(order.createdAt)}</span>
        </div>
        <dl className="order-metrics">
          <div className="order-metric">
            <dt>Разом до сплати</dt>
            <dd className="app-money">{formatMoney(order.total)}</dd>
          </div>
          <div className="order-metric">
            <dt>Склад</dt>
            <dd>
              {pieces} шт. · {order.items.length} поз.
            </dd>
          </div>
          {refunded ? (
            <div className="order-metric is-refund">
              <dt>Повернено</dt>
              <dd className="app-money">−{formatMoney(order.refundedAmount)}</dd>
            </div>
          ) : null}
        </dl>
      </section>
    </>
  )
}
