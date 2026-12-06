import {
  IconBuildingStore,
  IconCreditCard,
  IconListCheck,
  IconPackage,
} from '@tabler/icons-react'
import { Link } from 'react-router-dom'
import { formatPrice, plural } from '@polivalko/shared/lib/format'
import { orderStatusLabel } from '@polivalko/shared/lib/labels'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { OrderStatusChip } from '@/shared/ui/StatusChip'
import { moneyAmount, moneyAmountOrNull, type SalesReport } from '../api/reportsApi'
import {
  channelLabel,
  formatShare,
  numberFormat,
  paymentMethodBucketLabel,
  type ReportChannel,
} from '../lib/reportPeriod'
import { ReportDelta } from './ReportDelta'

const ZERO_UUID = '00000000-0000-0000-0000-000000000000'

type ReportBreakdownsProps = {
  report: SalesReport
  canOrders: boolean
  canCatalog: boolean
  onSelectChannel: (channel: ReportChannel) => void
}

export function ReportBreakdowns({ report, canOrders, canCatalog, onSelectChannel }: ReportBreakdownsProps) {
  const comparing = report.compare !== 'none' && report.previous !== null
  const channels = [...report.byChannel].sort((a, b) => moneyAmount(b.netRevenue) - moneyAmount(a.netRevenue))
  const payments = [...report.byPaymentMethod].sort((a, b) => moneyAmount(b.amount) - moneyAmount(a.amount))
  const statuses = [...report.byOrderStatus].sort((a, b) => b.orders - a.orders)
  const canFilterChannel = report.channel === 'all' && channels.length > 1

  return (
    <div className="rep-breakdowns-grid">
      <section className="rep-card">
        <header className="rep-card-head">
          <h2 className="rep-card-title">
            <MetricLabel icon={IconBuildingStore}>Канали продажу</MetricLabel>
          </h2>
          {report.channel !== 'all' ? (
            <button type="button" className="rep-inline-action" onClick={() => onSelectChannel('all')}>
              Показати всі
            </button>
          ) : null}
        </header>
        <div className="rep-card-body">
          {channels.length === 0 ? (
            <p className="rep-empty-note">Даних за каналами за вибраний період немає.</p>
          ) : (
            <ul className="rep-barlist">
              {channels.map((item) => {
                const net = moneyAmount(item.netRevenue)
                const prevNet = comparing ? moneyAmountOrNull(item.compareNetRevenue) : null
                const width = `${Math.min(100, Math.max(0, item.sharePercent))}%`
                const clickable =
                  canFilterChannel &&
                  (item.channel === 'online' || item.channel === 'pos' || item.channel === 'wholesale')

                return (
                  <li key={item.channel}>
                    <div className="rep-barlist-top">
                      <div className="rep-barlist-name">
                        {clickable ? (
                          <button
                            type="button"
                            className="rep-filter-link"
                            onClick={() => onSelectChannel(item.channel as ReportChannel)}
                          >
                            {channelLabel(item.channel)}
                          </button>
                        ) : (
                          <span>{channelLabel(item.channel)}</span>
                        )}
                        <span className="rep-barlist-sub">
                          {numberFormat.format(item.orders)}{' '}
                          {plural(item.orders, 'продаж', 'продажі', 'продажів')} · сер. чек{' '}
                          {formatPrice(moneyAmount(item.averageCheck))}
                        </span>
                      </div>
                      <div className="rep-barlist-values">
                        <strong>{formatPrice(net)}</strong>
                        <span className="rep-barlist-share">{formatShare(item.sharePercent)}</span>
                        {comparing ? <ReportDelta current={net} previous={prevNet} kind="money" compact /> : null}
                      </div>
                    </div>
                    <span className="rep-barlist-track" aria-hidden="true">
                      <span className="rep-barlist-fill" style={{ width }} />
                    </span>
                  </li>
                )
              })}
            </ul>
          )}
        </div>
      </section>

      <section className="rep-card">
        <header className="rep-card-head">
          <h2 className="rep-card-title">
            <MetricLabel icon={IconCreditCard}>Способи оплати</MetricLabel>
          </h2>
        </header>
        <div className="rep-card-body">
          {payments.length === 0 ? (
            <p className="rep-empty-note">Даних за способами оплати за вибраний період немає.</p>
          ) : (
            <ul className="rep-barlist">
              {payments.map((item) => {
                const amount = moneyAmount(item.amount)
                const prevAmount = comparing ? moneyAmountOrNull(item.compareAmount) : null
                const width = `${Math.min(100, Math.max(0, item.sharePercent))}%`
                return (
                  <li key={item.method}>
                    <div className="rep-barlist-top">
                      <div className="rep-barlist-name">
                        <span>{paymentMethodBucketLabel(item.method)}</span>
                        <span className="rep-barlist-sub">
                          {numberFormat.format(item.orders)}{' '}
                          {plural(item.orders, 'операція', 'операції', 'операцій')}
                        </span>
                      </div>
                      <div className="rep-barlist-values">
                        <strong>{formatPrice(amount)}</strong>
                        <span className="rep-barlist-share">{formatShare(item.sharePercent)}</span>
                        {comparing ? <ReportDelta current={amount} previous={prevAmount} kind="money" compact /> : null}
                      </div>
                    </div>
                    <span className="rep-barlist-track" aria-hidden="true">
                      <span className="rep-barlist-fill" style={{ width }} />
                    </span>
                  </li>
                )
              })}
            </ul>
          )}
        </div>
      </section>

      <section className="rep-card">
        <header className="rep-card-head">
          <h2 className="rep-card-title">
            <MetricLabel icon={IconListCheck}>Статуси онлайн-замовлень</MetricLabel>
          </h2>
          <span className="rep-muted">
            {numberFormat.format(statuses.reduce((sum, item) => sum + item.orders, 0))} замовл.
          </span>
        </header>
        <div className="rep-card-body">
          {statuses.length === 0 ? (
            <p className="rep-empty-note">Онлайн-замовлень за вибраний період немає.</p>
          ) : (
            <ul className="rep-status-list">
              {statuses.map((item) => {
                const revenue = moneyAmount(item.revenue)
                const chip = <OrderStatusChip status={item.status} />
                const label = orderStatusLabel[item.status] ?? item.status
                return (
                  <li key={item.status}>
                    <div className="rep-status-chip-cell">
                      {canOrders ? (
                        <Link
                          to={`/sales/orders?status=${encodeURIComponent(item.status)}&from=${report.from}&to=${report.to}`}
                          aria-label={`${label}: відкрити замовлення за період`}
                        >
                          {chip}
                        </Link>
                      ) : (
                        chip
                      )}
                    </div>
                    <div className="rep-status-metrics">
                      <span className="rep-status-count">
                        {numberFormat.format(item.orders)}{' '}
                        {plural(item.orders, 'замовлення', 'замовлення', 'замовлень')}
                      </span>
                      <strong>{formatPrice(revenue)}</strong>
                      {comparing ? (
                        <ReportDelta
                          current={item.orders}
                          previous={item.compareOrders}
                          kind="count"
                          inverse={item.status === 'cancelled'}
                          compact
                        />
                      ) : null}
                    </div>
                  </li>
                )
              })}
            </ul>
          )}
        </div>
      </section>

      <section className="rep-card">
        <header className="rep-card-head">
          <h2 className="rep-card-title">
            <MetricLabel icon={IconPackage}>Топ товарів за період</MetricLabel>
          </h2>
          {report.topProducts.length > 0 ? (
            <span className="rep-muted">Топ {report.topProducts.length}</span>
          ) : null}
        </header>
        <div className="rep-card-body is-flush">
          {report.topProducts.length === 0 ? (
            <div className="rep-card-body">
              <p className="rep-empty-note">Проданих товарів за вибраний період немає.</p>
            </div>
          ) : (
            <div className="rep-table-scroll">
              <table className="rep-table">
                <thead>
                  <tr>
                    <th scope="col">Товар</th>
                    <th scope="col" className="is-num">К-сть</th>
                    <th scope="col" className="is-num">Виручка</th>
                    {comparing ? <th scope="col" className="is-num">Зміна</th> : null}
                  </tr>
                </thead>
                <tbody>
                  {report.topProducts.map((product, index) => {
                    const revenue = moneyAmount(product.revenue)
                    const prevRevenue = comparing ? moneyAmountOrNull(product.compareRevenue) : null
                    const hasProductLink = canCatalog && Boolean(product.productId) && product.productId !== ZERO_UUID
                    return (
                      <tr key={hasProductLink ? product.productId : `${product.sku || 'item'}-${index}`}>
                        <td>
                          <div className="rep-product-cell">
                            {hasProductLink ? (
                              <Link className="rep-product-link" to={`/catalog/products/${product.productId}`}>
                                {product.name}
                              </Link>
                            ) : (
                              <span className="rep-product-name">{product.name}</span>
                            )}
                            {product.sku ? <span className="rep-product-sku">{product.sku}</span> : null}
                          </div>
                        </td>
                        <td className="is-num">{numberFormat.format(product.quantity)}</td>
                        <td className="is-num is-strong">{formatPrice(revenue)}</td>
                        {comparing ? (
                          <td className="is-num">
                            <ReportDelta current={revenue} previous={prevRevenue} kind="money" compact />
                          </td>
                        ) : null}
                      </tr>
                    )
                  })}
                </tbody>
              </table>
            </div>
          )}
        </div>
      </section>
    </div>
  )
}
