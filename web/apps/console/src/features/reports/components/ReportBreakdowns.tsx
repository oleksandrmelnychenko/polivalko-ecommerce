import { ProductCode } from '@/shared/ui/ProductCode'
import { CloseButton, TextInput } from '@mantine/core'
import {
  IconArrowDown,
  IconArrowsSort,
  IconArrowUp,
  IconBuildingStore,
  IconCreditCard,
  IconListCheck,
  IconPackage,
  IconSearch,
} from '@tabler/icons-react'
import { memo, useDeferredValue, useMemo, useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { formatPrice, plural } from '@polivalko/shared/lib/format'
import { orderStatusLabel } from '@polivalko/shared/lib/labels'
import { compareSortableValues, createSearchIndex, ukCompare, type SearchField } from '@polivalko/shared/lib/searchEngine'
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
type TopProduct = SalesReport['topProducts'][number]
type TopProductSortKey = 'name' | 'quantity' | 'revenue' | 'delta'
const TOP_PRODUCT_SEARCH_FIELDS: readonly SearchField<TopProduct>[] = [
  { name: 'sku', weight: 10, isCode: true, value: (p) => p.sku },
  { name: 'name', weight: 9, value: (p) => p.name },
]

const TopProductsCard = memo(function TopProductsCard({
  topProducts,
  comparing,
  canCatalog,
}: {
  topProducts: SalesReport['topProducts']
  comparing: boolean
  canCatalog: boolean
}) {
  const navigate = useNavigate()
  const [productSearch, setProductSearch] = useState('')
  const deferredSearch = useDeferredValue(productSearch)
  const [productSort, setProductSort] = useState<{ key: TopProductSortKey; dir: 'asc' | 'desc' }>({
    key: 'revenue',
    dir: 'desc',
  })
  const searchIndex = useMemo(
    () => (topProducts.length > 5 ? createSearchIndex(topProducts, TOP_PRODUCT_SEARCH_FIELDS) : null),
    [topProducts],
  )

  const displayedTopProducts = useMemo(() => {
    const base =
      searchIndex && deferredSearch.trim()
        ? searchIndex.search(deferredSearch).map((hit) => hit.item)
        : topProducts

    const factor = productSort.dir === 'desc' ? -1 : 1
    const getVal = (p: TopProduct): string | number | null => {
      switch (productSort.key) {
        case 'name':
          return p.name
        case 'quantity':
          return p.quantity
        case 'revenue':
          return moneyAmount(p.revenue)
        case 'delta': {
          const prev = moneyAmountOrNull(p.compareRevenue)
          return prev == null ? null : moneyAmount(p.revenue) - prev
        }
      }
    }

    return [...base].sort((a, b) => {
      const av = getVal(a)
      const bv = getVal(b)
      const aEmpty = av === null || av === undefined || av === ''
      const bEmpty = bv === null || bv === undefined || bv === ''
      if (aEmpty && bEmpty) return ukCompare(a.name, b.name)
      if (aEmpty) return 1
      if (bEmpty) return -1
      return compareSortableValues(av, bv) * factor || ukCompare(a.name, b.name)
    })
  }, [deferredSearch, productSort, searchIndex, topProducts])

  function toggleTopProductSort(key: TopProductSortKey, defaultDir: 'asc' | 'desc') {
    setProductSort((prev) =>
      prev.key === key
        ? { key, dir: prev.dir === 'asc' ? 'desc' : 'asc' }
        : { key, dir: defaultDir },
    )
  }

  function renderProductSortBtn(key: TopProductSortKey, label: string, defaultDir: 'asc' | 'desc') {
    const active = productSort.key === key
    const Icon = active ? (productSort.dir === 'asc' ? IconArrowUp : IconArrowDown) : IconArrowsSort
    return (
      <button
        type="button"
        onClick={() => toggleTopProductSort(key, defaultDir)}
        style={{
          display: 'inline-flex',
          alignItems: 'center',
          gap: 4,
          border: 0,
          padding: 0,
          background: 'transparent',
          color: 'inherit',
          font: 'inherit',
          cursor: 'pointer',
        }}
      >
        <span>{label}</span>
        <Icon size={13} stroke={1.8} aria-hidden="true" style={{ opacity: active ? 1 : 0.45 }} />
      </button>
    )
  }

  return (
    <section className="rep-card">
      <header className="rep-card-head">
        <h2 className="rep-card-title">
          <MetricLabel icon={IconPackage}>Лідери продажів за період</MetricLabel>
        </h2>
        {topProducts.length > 0 ? (
          <span className="rep-muted">
            {deferredSearch.trim() && topProducts.length > 5
              ? `${displayedTopProducts.length} із ${topProducts.length}`
              : `Перші ${topProducts.length}`}
          </span>
        ) : null}
      </header>
      <div className="rep-card-body is-flush">
        {topProducts.length === 0 ? (
          <div className="rep-card-body">
            <p className="rep-empty-note">Проданих товарів за вибраний період немає.</p>
          </div>
        ) : (
          <>
            {topProducts.length > 5 ? (
              <div style={{ padding: '8px 14px 4px' }}>
                <TextInput
                  size="xs"
                  radius="xl"
                  aria-label="Швидкий пошук серед лідерів продажів"
                  placeholder="Пошук за назвою або артикулом…"
                  leftSection={<IconSearch size={14} />}
                  rightSection={
                    productSearch ? (
                      <CloseButton size="xs" aria-label="Очистити пошук" onClick={() => setProductSearch('')} />
                    ) : null
                  }
                  value={productSearch}
                  onChange={(e) => setProductSearch(e.currentTarget.value)}
                />
              </div>
            ) : null}
            {displayedTopProducts.length === 0 ? (
              <div className="rep-card-body">
                <p className="rep-empty-note">За цим пошуком товарів у списку лідерів немає.</p>
              </div>
            ) : (
              <div className="rep-table-scroll">
                <table className="rep-table">
                  <thead>
                    <tr>
                      <th scope="col" aria-sort={productSort.key === 'name' ? (productSort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>
                        {renderProductSortBtn('name', 'Товар', 'asc')}
                      </th>
                      <th scope="col" className="is-num" aria-sort={productSort.key === 'revenue' ? (productSort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>
                        {renderProductSortBtn('revenue', 'Оборот', 'desc')}
                      </th>
                      <th scope="col" className="is-num" aria-sort={productSort.key === 'quantity' ? (productSort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>
                        {renderProductSortBtn('quantity', 'К-сть', 'desc')}
                      </th>
                      {comparing ? (
                        <th scope="col" className="is-num" aria-sort={productSort.key === 'delta' ? (productSort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>
                          {renderProductSortBtn('delta', 'Зміна', 'desc')}
                        </th>
                      ) : null}
                    </tr>
                  </thead>
                  <tbody>
                    {displayedTopProducts.map((product, index) => {
                      const revenue = moneyAmount(product.revenue)
                      const prevRevenue = comparing ? moneyAmountOrNull(product.compareRevenue) : null
                      const hasProductLink = canCatalog && Boolean(product.productId) && product.productId !== ZERO_UUID
                      return (
                        <tr
                          key={hasProductLink ? product.productId : `${product.sku || 'item'}-${index}`}
                          className={hasProductLink ? 'app-row-clickable' : undefined}
                          onClick={
                            hasProductLink
                              ? (event) => {
                                  if (event.target instanceof HTMLElement && event.target.closest('a, button, input')) return
                                  navigate(`/catalog/products/${product.productId}`)
                                }
                              : undefined
                          }
                        >
                          <td>
                            <div className="rep-product-cell">
                              {hasProductLink ? (
                                <Link className="rep-product-link" to={`/catalog/products/${product.productId}`}>
                                  {product.name}
                                </Link>
                              ) : (
                                <span className="rep-product-name">{product.name}</span>
                              )}
                              <ProductCode id={product.productId} />{product.sku ? <span className="rep-product-sku">{product.sku}</span> : null}
                            </div>
                          </td>
                          <td className="is-num is-strong app-money">{formatPrice(revenue)}</td>
                          <td className="is-num app-number">{numberFormat.format(product.quantity)}</td>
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
          </>
        )}
      </div>
    </section>
  )
})

type ReportBreakdownsProps = {
  report: SalesReport
  canOrders: boolean
  canCatalog: boolean
  onSelectChannel: (channel: ReportChannel) => void
}

export const ReportBreakdowns = memo(function ReportBreakdowns({ report, canOrders, canCatalog, onSelectChannel }: ReportBreakdownsProps) {
  const comparing = report.compare !== 'none' && report.previous !== null
  const channels = useMemo(
    () => [...report.byChannel].sort((a, b) => moneyAmount(b.netRevenue) - moneyAmount(a.netRevenue)),
    [report.byChannel],
  )
  const payments = useMemo(
    () => [...report.byPaymentMethod].sort((a, b) => moneyAmount(b.amount) - moneyAmount(a.amount)),
    [report.byPaymentMethod],
  )
  const statuses = useMemo(
    () => [...report.byOrderStatus].sort((a, b) => b.orders - a.orders),
    [report.byOrderStatus],
  )
  const totalStatuses = useMemo(
    () => statuses.reduce((sum, item) => sum + item.orders, 0),
    [statuses],
  )
  const canFilterChannel = report.channel === 'all' && channels.length > 1

  return (
    <div className="rep-breakdowns-grid">
      <section className="rep-card">
        <header className="rep-card-head">
          <h2 className="rep-card-title">
            <MetricLabel
              icon={IconBuildingStore}
              hint="Чистий обсяг продажів (за вирахуванням повернень) у розрізі каналів. Натисніть на канал, щоб відфільтрувати звіт."
            >
              Канали продажу
            </MetricLabel>
          </h2>
          {report.channel !== 'all' ? (
            <button type="button" className="rep-inline-action" onClick={() => onSelectChannel('all')}>
              Показати всі
            </button>
          ) : null}
        </header>
        <div className="rep-card-body">
          {channels.length === 0 ? (
            <p className="rep-empty-note">Даних за каналами за обраний період немає.</p>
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
                          {plural(item.orders, 'продаж', 'продажі', 'продажів')} · середній чек{' '}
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
            <MetricLabel
              icon={IconCreditCard}
              hint="Розподіл чистого обсягу продажів (мінус повернення). Неоплачені видаткові накладні та залишки без способу оплати потрапляють у «Не вказано / неоплачено»."
            >
              Способи оплати
            </MetricLabel>
          </h2>
        </header>
        <div className="rep-card-body">
          {payments.length === 0 ? (
            <p className="rep-empty-note">Даних за способами оплати за обраний період немає.</p>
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
                          {item.orders === 0 && item.method === 'other'
                            ? 'неоплачені залишки / інше'
                            : `${numberFormat.format(item.orders)} ${plural(item.orders, 'операція', 'операції', 'операцій')}`}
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
            <MetricLabel
              icon={IconListCheck}
              hint="Усі замовлення сайту за датою створення (включно з новими, неоплаченими й скасованими; без самовивозів, оплачених на касі). Тому загальна сума може відрізнятися від чистого обсягу продажів."
            >
              Статуси онлайн-замовлень
            </MetricLabel>
          </h2>
          <span className="rep-muted">
            {`${numberFormat.format(totalStatuses)} ${plural(totalStatuses, 'замовлення', 'замовлення', 'замовлень')}`}
          </span>
        </header>
        <div className="rep-card-body">
          {statuses.length === 0 ? (
            <p className="rep-empty-note">
              {report.channel === 'pos' || report.channel === 'wholesale'
                ? 'Статуси доступні лише для каналу «Інтернет-магазин» або «Усі канали».'
                : 'Онлайн-замовлень за обраний період немає.'}
            </p>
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

      <TopProductsCard topProducts={report.topProducts} comparing={comparing} canCatalog={canCatalog} />
    </div>
  )
})
