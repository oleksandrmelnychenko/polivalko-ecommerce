import { ProductMeta } from '@/shared/ui/ProductCode'
import { ActionIcon, Button, CloseButton, Group, SegmentedControl, Select, Stack, TextInput, Tooltip } from '@mantine/core'
import { plural } from '@polivalko/shared/lib/format'
import {
  IconBuildingWarehouse,
  IconCheck,
  IconPackage,
  IconRefresh,
  IconSearch,
  IconShoppingCart,
  IconShoppingCartPlus,
  IconSparkles,
  IconTruckDelivery,
} from '@tabler/icons-react'
import { useCallback, useMemo, useRef } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { useAuth, usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { dateLabel, formatPrice, formatUnitLabel } from '@/shared/lib/salesFormat'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import {
  getSupplierStock,
  type SupplierStockProduct,
  type SupplierStockSummary,
} from '../api/dashboardApi'
import { SupplierBasket, useSupplierBasket } from '../components/SupplierBasket'
import { SupplierOrders } from '../components/SupplierOrders'
import { DEFAULT_PERIOD, PERIODS, numberFormat, readPeriod, supplierBasketAccountKey } from '../lib/insights'
import './dashboard.css'
import './suppliers.css'

const PERIOD_OPTIONS = PERIODS.map((period) => ({ value: String(period), label: `${period} днів` }))
const COVER_OPTIONS = [
  { value: '7', label: 'Запас на 7 дн.' },
  { value: '14', label: 'Запас на 14 дн.' },
  { value: '30', label: 'Запас на 30 дн.' },
]
const SORT_OPTIONS = [
  { value: 'purchase', label: 'За пріоритетом закупівлі' },
  { value: 'turnover', label: 'За чистими продажами' },
  { value: 'stock', label: 'За залишком (менше спочатку)' },
]
const VALID_SORT_VALUES = new Set(SORT_OPTIONS.map((o) => o.value))
const VALID_STOCK_VALUES = new Set(['all', 'buy', 'season-review', 'out', 'low', 'in-stock'])
const priceFormat = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 4 })
const daysUnit = new Intl.NumberFormat('uk-UA', { style: 'unit', unit: 'day', unitDisplay: 'short', maximumFractionDigits: 1 })

const statusNotes: Record<string, string> = {
  covered: 'Запасу вистачає',
  'no-demand': 'Без продажів за період',
  sales: 'Не вдалося зіставити продажі',
  units: 'Розбіжність одиниць (склад і продажі)',
  price: 'Нульова або від’ємна маржа',
  cost: 'Невідома собівартість',
  reserves: 'Резерв перевищує залишок',
  incoming: 'Потребу покриває поставка',
  'supply-review': 'Уточнити статус/дату поставки',
  'season-review': 'Перевірити перед сезоном (був попит торік)',
}

function purchaseAmount(item: SupplierStockSummary) {
  if (!item.buyCount) return '—'
  if (item.unpriced === item.buyCount) return 'Без ціни'
  return (item.unpriced ? 'від ' : '') + formatPrice(item.buyAmount)
}

function stockLabel(item: SupplierStockProduct) {
  if (item.available <= 0) return 'Немає'
  if (item.stockDays == null) return 'У наявності'
  return item.stockDays < 0.1 ? '< 0,1 дн.' : `на ${daysUnit.format(item.stockDays)}`
}

// In narrow columns allow a break between thousands, keeping the decimal part and ₴ together.
function tablePrice(amount: number) {
  return formatPrice(amount).replace(/\u00a0(?=\d)/g, ' ')
}

export function SuppliersPurchasingPage() {
  const { me } = useAuth()
  const accountKey = supplierBasketAccountKey(me)
  return accountKey ? <SuppliersWorkspace key={accountKey} account={accountKey} /> : null
}

function SuppliersWorkspace({ account }: { account: string }) {
  const { can } = usePermissions()
  const [params, setParams] = useSearchParams()
  const days = readPeriod(params)
  const cover = ['7', '14', '30'].includes(params.get('cover') ?? '') ? (params.get('cover') as string) : '14'
  const seasonal = params.get('seasonal') !== '0'
  const rawStock = params.get('stock') ?? 'all'
  const stock =
    VALID_STOCK_VALUES.has(rawStock) && (seasonal || rawStock !== 'season-review')
      ? rawStock
      : 'all'
  const rawSort = params.get('sort') ?? 'purchase'
  const sort = VALID_SORT_VALUES.has(rawSort) ? rawSort : 'purchase'
  const supplier = params.get('supplier') ?? ''
  const searchTerm = params.get('q') ?? ''
  const page = Math.max(1, Number(params.get('page')) || 1)
  const basket = useSupplierBasket(account)
  const forceRefresh = useRef(false)

  const update = useCallback(
    (patch: Record<string, string | null>) => {
      setParams(
        (current) => {
          const next = new URLSearchParams(current)
          for (const [k, v] of Object.entries(patch)) {
            if (v === null || v === '') next.delete(k)
            else next.set(k, v)
          }
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )

  const commitSearch = useCallback(
    (value: string) => {
      update({ q: value.trim() || null, page: null })
    },
    [update],
  )

  const search = useDebouncedSearch(searchTerm, commitSearch, 260)

  const queryParams = new URLSearchParams({
    days: String(days),
    coverDays: cover,
    seasonal: seasonal ? '1' : '0',
    stock,
    sort,
    page: String(page),
  })
  if (supplier) queryParams.set('supplier', supplier)
  if (searchTerm) queryParams.set('search', searchTerm)

  const query = useApiQuery(
    'supplier-stock?' + queryParams,
    (signal) => {
      const req = new URLSearchParams(queryParams)
      if (forceRefresh.current) {
        forceRefresh.current = false
        req.set('refresh', '1')
      }
      return getSupplierStock(req, signal)
    },
    { keepPrevious: true, staleTime: 120_000 },
  )

  const report = query.status === 'ready' ? query.data : undefined
  const activeSupplier: SupplierStockSummary | undefined = useMemo(
    () => report?.suppliers.find((s) => s.id === report.selectedSupplier),
    [report],
  )
  const budgetGroups = useMemo(() => report?.supplierBudget.suppliers ?? [], [report?.supplierBudget.suppliers])
  const sources = useMemo(
    () => new Map(budgetGroups.flatMap((group) => group.items.map((item) => [item.id, { group, item }] as const))),
    [budgetGroups],
  )
  const pickedById = useMemo(
    () => new Map(basket.picked.map((row) => [row.id, row])),
    [basket.picked],
  )
  const activeBudgetGroup = useMemo(
    () => (activeSupplier ? budgetGroups.find((g) => (g.id ?? '__none__') === activeSupplier.id) : undefined),
    [activeSupplier, budgetGroups],
  )

  function refresh() {
    forceRefresh.current = true
    query.reload()
  }

  return (
    <Stack gap="sm" className="ledger-workspace sup-page">
      <PageHeader
        title="Постачальники й закупівлі"
        actions={
          <Group gap={6} wrap="nowrap" className="sup-header-actions">
            <SegmentedControl
              size="xs"
              aria-label="Період продажів"
              data={PERIOD_OPTIONS}
              value={String(days)}
              onChange={(v) => update({ days: v === String(DEFAULT_PERIOD) ? null : v, page: null })}
            />
            <Select
              size="xs"
              radius="xl"
              className="sup-cover-select"
              aria-label="Цільовий запас у днях"
              allowDeselect={false}
              filter={smartOptionsFilter}
              data={COVER_OPTIONS}
              value={cover}
              onChange={(v) => {
                search.flush()
                update({ cover: v === '14' ? null : (v ?? '14'), page: null })
              }}
            />
            <SegmentedControl
              size="xs"
              aria-label="Режим прогнозу"
              value={seasonal ? 'season' : 'rate'}
              data={[
                { value: 'season', label: 'Сезон' },
                { value: 'rate', label: 'Темп' },
              ]}
              onChange={(v) => {
                search.flush()
                update({
                  seasonal: v === 'season' ? null : '0',
                  ...(v !== 'season' && rawStock === 'season-review' ? { stock: null } : {}),
                  page: null,
                })
              }}
            />
            <Tooltip label="Оновити розрахунок">
              <ActionIcon variant="default" radius="xl" size={32} aria-label="Оновити" loading={query.isFetching} onClick={refresh}>
                <IconRefresh size={16} stroke={1.7} />
              </ActionIcon>
            </Tooltip>
          </Group>
        }
      />

      {report ? (
        <>
          <div className="sup-kpis">
            <div className="sup-kpi-card">
              <MetricLabel icon={IconTruckDelivery}>Постачальники</MetricLabel>
              <div className="sup-kpi-row">
                <strong>{numberFormat.format(report.summary.supplierCount)}</strong>
                <span className="sup-kpi-sub">{numberFormat.format(report.summary.totalProducts)} поз.</span>
              </div>
            </div>
            <div className="sup-kpi-card">
              <MetricLabel icon={IconSparkles}>Рекомендовано докупити</MetricLabel>
              <div className="sup-kpi-row">
                <strong>{formatPrice(report.summary.buyAmount)}</strong>
                <span className="sup-kpi-sub">
                  {numberFormat.format(report.summary.buyCount)} поз.
                  {report.summary.seasonReviewCount > 0 && ` · сезон ${numberFormat.format(report.summary.seasonReviewCount)}`}
                </span>
              </div>
            </div>
            <div className="sup-kpi-card">
              <MetricLabel icon={IconPackage}>Немає / закінчуються</MetricLabel>
              <div className="sup-kpi-row">
                <strong>{numberFormat.format(report.summary.outCount + report.summary.lowCount)}</strong>
                <span className="sup-kpi-sub">
                  Немає {numberFormat.format(report.summary.outCount)} · Мало {numberFormat.format(report.summary.lowCount)}
                </span>
              </div>
            </div>
            <div className="sup-kpi-card">
              <MetricLabel icon={IconBuildingWarehouse}>У наявності (&gt;{report.threshold} од.)</MetricLabel>
              <div className="sup-kpi-row">
                <strong>{numberFormat.format(report.summary.inStockCount)}</strong>
              </div>
            </div>
          </div>

          {basket.picked.length > 0 && (
            <section className="ledger-card sup-basket-card">
              <SupplierBasket
                basket={basket}
                groups={budgetGroups}
                days={days}
                cover={report.coverDays}
                through={report.asOf ?? report.through}
                seasonal={report.seasonal}
              />
              {basket.error && <p role="alert">{basket.error}</p>}
            </section>
          )}

          <div className="sup-layout">
            <aside className="sup-list-panel" aria-label="Список постачальників">
              <div className="sup-panel-head">
                <TextInput
                  size="xs"
                  radius="xl"
                  leftSection={<IconSearch size={14} />}
                  rightSection={
                    search.text ? (
                      <CloseButton size="sm" aria-label="Очистити пошук" onClick={search.clear} />
                    ) : null
                  }
                  placeholder="Назва або артикул"
                  aria-label="Пошук за постачальником, товаром або артикулом"
                  value={search.text}
                  onChange={(e) => search.changeText(e.currentTarget.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') search.flush()
                  }}
                />
              </div>
              {report.suppliers.length > 0 ? (
                <div className="sup-list-scroll">
                  <div className="sup-list-head" aria-hidden="true">
                    <span>Постачальник</span>
                    <span>До закупівлі</span>
                  </div>
                  <ul className="sup-list">
                    {report.suppliers.map((item) => {
                      const active = item.id === report.selectedSupplier
                      const name = item.name || 'Без постачальника'
                      const amount = purchaseAmount(item)
                      const purchase = item.buyCount
                        ? `До закупівлі · ${numberFormat.format(item.buyCount)} поз. (${amount})`
                        : 'Немає рекомендацій до закупівлі'
                      const tooltip = [
                        name,
                        purchase,
                        item.unpriced ? `Без ціни · ${numberFormat.format(item.unpriced)} поз.` : null,
                        item.periodNet == null ? null : `Продажі за ${report.days} дн. · ${formatPrice(item.periodNet)}`,
                        `Товарів ${numberFormat.format(item.productCount)} · У наявності ${numberFormat.format(item.inStockCount)}`,
                        `Мало ${numberFormat.format(item.lowCount)} · Немає ${numberFormat.format(item.outCount)}`,
                        item.lastReceiptDay ? `Остання поставка · ${dateLabel(item.lastReceiptDay)}` : null,
                      ].filter(Boolean).join('\n')
                      return (
                        <li key={item.id}>
                          <button
                            type="button"
                            className={`sup-item${active ? ' is-active' : ''}`}
                            aria-current={active ? 'true' : undefined}
                            aria-label={`${name}. ${purchase}`}
                            title={tooltip}
                            onClick={() => update({ supplier: item.id, page: null })}
                          >
                            <span className="sup-item-name">{name}</span>
                            <span className="sup-item-amount">{amount}</span>
                          </button>
                        </li>
                      )
                    })}
                  </ul>
                </div>
              ) : (
                <PageState kind="empty" title="За цим запитом постачальників не знайдено" />
              )}
            </aside>

            <section className="sup-detail-panel" aria-label="Товари вибраного постачальника">
              {activeSupplier ? (
                <>
                  <header className="sup-detail-head">
                    <div>
                      <h2>{activeSupplier.name || 'Товари без постачальника'}</h2>
                      <div className="sup-detail-sub">
                        {can(PermissionKeys.Accounting.SupplierMovement) && (
                          <Link to={'/warehouse/supplier-movement?' + new URLSearchParams({ supplier: activeSupplier.id, days: String(days) })}>
                            Рух у цінах закупівлі
                          </Link>
                        )}
                        <span>Позицій · {numberFormat.format(activeSupplier.productCount)}</span>
                        {activeSupplier.periodNet != null && <span>Продажі клієнтам ({days} дн.) · {formatPrice(activeSupplier.periodNet)}</span>}
                        {activeSupplier.buyCount > 0 && (
                          <span>
                            До закупівлі · <b>{numberFormat.format(activeSupplier.buyCount)} поз.</b> ({purchaseAmount(activeSupplier)})
                            {activeSupplier.unpriced > 0 && ` · без ціни ${numberFormat.format(activeSupplier.unpriced)} поз.`}
                          </span>
                        )}
                      </div>
                    </div>
                    {activeBudgetGroup && activeBudgetGroup.items.length > 0 && (
                      <Button
                        size="xs"
                        radius="xl"
                        color="dark"
                        leftSection={<IconShoppingCart size={15} />}
                        onClick={() => basket.add([activeBudgetGroup])}
                      >
                        У кошик усі рекомендовані ({activeBudgetGroup.items.length})
                      </Button>
                    )}
                  </header>

                  <div className="sup-filters">
                    <Select
                      size="xs"
                      radius="xl"
                      aria-label="Стан залишку"
                      allowDeselect={false}
                      filter={smartOptionsFilter}
                      value={stock}
                      onChange={(v) => {
                        search.flush()
                        update({ stock: v === 'all' ? null : (v ?? 'all'), page: null })
                      }}
                      data={[
                        { value: 'all', label: `Усі товари · ${numberFormat.format(report.counts.all)}` },
                        { value: 'buy', label: `До закупівлі · ${numberFormat.format(report.counts.buy)}` },
                        ...(seasonal
                          ? [{ value: 'season-review', label: `Перед сезоном · ${numberFormat.format(report.counts.seasonReview)}` }]
                          : []),
                        { value: 'out', label: `Немає (0) · ${numberFormat.format(report.counts.out)}` },
                        { value: 'low', label: `Мало (1–${report.threshold}) · ${numberFormat.format(report.counts.low)}` },
                        { value: 'in-stock', label: `У наявності · ${numberFormat.format(report.counts.inStock)}` },
                      ]}
                      style={{ minWidth: 190 }}
                    />
                    <Select
                      size="xs"
                      radius="xl"
                      aria-label="Сортування товарів"
                      allowDeselect={false}
                      filter={smartOptionsFilter}
                      value={sort}
                      onChange={(v) => {
                        search.flush()
                        update({ sort: v === 'purchase' ? null : (v ?? 'purchase'), page: null })
                      }}
                      data={SORT_OPTIONS}
                      style={{ minWidth: 210 }}
                    />
                    <div className="sup-paginator">
                      <Paginator
                        page={report.page}
                        pageSize={report.pageSize}
                        totalPages={Math.max(1, Math.ceil(report.matches / report.pageSize))}
                        isLoading={query.isFetching}
                        onPageChange={(p) => update({ page: p > 1 ? String(p) : null })}
                      />
                    </div>
                  </div>

                  {report.products.length > 0 ? (
                    <>
                      <div className="sup-products">
                        <table className="dash-compact-table sup-products-table" aria-label="Товари постачальника">
                          <thead>
                            <tr>
                              <th scope="col">Товар</th>
                              <th scope="col" className="sup-measure">Ціна закупівлі</th>
                              <th scope="col" className="sup-measure">Продажі</th>
                              <th scope="col" className="sup-measure">Залишок</th>
                              <th scope="col" className="sup-measure">Докупити</th>
                              <th scope="col" className="sup-action">Дії</th>
                            </tr>
                          </thead>
                          <tbody>
                            {report.products.map((item) => {
                              const unit = formatUnitLabel(item.unit, 'од.')
                              const source = sources.get(item.id)
                              const pickedRow = source ? pickedById.get(item.id) : undefined
                              const inBasket =
                                source != null &&
                                pickedRow !== undefined &&
                                pickedRow.supplier === source.group.id &&
                                pickedRow.unit === item.unit
                              const note = statusNotes[item.purchaseStatus] ?? ''
                              return (
                                <tr key={item.id}>
                                  <td className="sup-col-name">
                                    <Link className="sup-product-name" to={'/catalog/products/' + encodeURIComponent(item.id)} title={item.name}>
                                      {item.name}
                                    </Link>
                                    <ProductMeta id={item.id} sku={item.sku} />
                                    <SupplierOrders supply={item.supply} unit={item.unit} canOpen={can(PermissionKeys.Accounting.Trade)} />
                                  </td>

                                  <td className="sup-measure" data-label="Ціна закупівлі">
                                    {item.lastPurchase?.unitPrice != null ? (
                                      <span className="app-money" title={item.lastPurchase.number ? `Накладна ${item.lastPurchase.number} (${item.lastPurchase.day ?? ''})` : undefined}>
                                        {priceFormat.format(item.lastPurchase.unitPrice)} ₴
                                      </span>
                                    ) : (
                                      <span className="sup-cell-sub">—</span>
                                    )}
                                  </td>

                                  <td className="sup-measure" data-label="Продажі">
                                    {item.net != null ? (
                                      <span className="app-money" title={item.margin != null ? `Маржа ${Math.round(item.margin * 100)}%` : undefined}>
                                        {tablePrice(item.net)}
                                      </span>
                                    ) : (
                                      item.soldQty == null && <span className="sup-cell-sub">—</span>
                                    )}
                                    {item.soldQty != null && (
                                      <span className="sup-cell-sub">{numberFormat.format(item.soldQty)} {unit}</span>
                                    )}
                                  </td>

                                  <td className="sup-measure" data-label="Залишок">
                                    <span
                                      className="app-number"
                                      title={`Склад: ${numberFormat.format(item.onHand)} · Резерв: ${numberFormat.format(item.reserved)}`}
                                    >
                                      {numberFormat.format(item.available)} {unit}
                                    </span>
                                    <span className="sup-cell-sub" data-stock={item.available <= 0 ? 'out' : item.purchaseStatus}>
                                      {stockLabel(item)}
                                    </span>
                                  </td>

                                  <td className="sup-measure" data-label="Докупити">
                                    {item.purchaseStatus === 'buy' ? (
                                      <>
                                        <strong
                                          className="app-number"
                                          title={item.priorityProfit > 0 ? `Очік. прибуток: ${formatPrice(item.priorityProfit)}` : undefined}
                                        >
                                          {numberFormat.format(item.buyQuantity)} {unit}
                                        </strong>
                                        <span className="sup-cell-sub">
                                          {item.lastPurchase?.amount != null ? tablePrice(item.lastPurchase.amount) : 'Без ціни'}
                                        </span>
                                      </>
                                    ) : seasonal && item.season ? (
                                      <span title={note || undefined}>
                                        Сезон ×{numberFormat.format(item.season.factor)}
                                        <span className="sup-cell-sub">
                                          {item.season.source === 'product' ? 'Товар' : 'Категорія'} · {numberFormat.format(item.season.years)}{' '}
                                          {plural(item.season.years, 'сезон', 'сезони', 'сезонів')}
                                        </span>
                                      </span>
                                    ) : item.historicalDemand != null ? (
                                      <span className="sup-cell-sub" title={note || undefined}>
                                        Торік · {numberFormat.format(item.historicalDemand)} {unit}
                                      </span>
                                    ) : (
                                      <span className="sup-cell-sub" title={note || undefined}>
                                        —
                                      </span>
                                    )}
                                  </td>

                                  <td className="sup-action">
                                    {source && (
                                      inBasket ? (
                                        <Tooltip label="У кошику">
                                          <span className="sup-in-cart" role="img" aria-label={'У кошику · ' + item.name}>
                                            <IconCheck size={17} aria-hidden="true" />
                                          </span>
                                        </Tooltip>
                                      ) : (
                                        <Tooltip label="У кошик">
                                          <ActionIcon
                                            size={30}
                                            color="dark"
                                            aria-label={'У кошик · ' + item.name}
                                            onClick={() => basket.add([{ ...source.group, items: [source.item] }])}
                                          >
                                            <IconShoppingCartPlus size={16} aria-hidden="true" />
                                          </ActionIcon>
                                        </Tooltip>
                                      )
                                    )}
                                  </td>
                                </tr>
                              )
                            })}
                          </tbody>
                        </table>
                      </div>
                      <div className="app-table-bottom-pager">
                        <Paginator
                          page={report.page}
                          pageSize={report.pageSize}
                          totalPages={Math.max(1, Math.ceil(report.matches / report.pageSize))}
                          isLoading={query.isFetching}
                          onPageChange={(p) => update({ page: p > 1 ? String(p) : null })}
                        />
                      </div>
                    </>
                  ) : (
                    <PageState
                      kind="empty"
                      title="За цими фільтрами товарів у постачальника немає"
                      action={
                        stock !== 'all' ? (
                          <Button variant="default" size="xs" onClick={() => update({ stock: null, page: null })}>
                            Показати всі товари
                          </Button>
                        ) : undefined
                      }
                    />
                  )}
                </>
              ) : (
                <PageState kind="empty" title="Оберіть постачальника ліворуч" />
              )}
            </section>
          </div>
        </>
      ) : (
        <PageState
          kind={query.status === 'ready' ? 'empty' : query.status}
          description={problemMessage(query.problem, 'Не вдалося завантажити товари й рекомендації за постачальниками.')}
          onRetry={refresh}
        />
      )}
    </Stack>
  )
}
