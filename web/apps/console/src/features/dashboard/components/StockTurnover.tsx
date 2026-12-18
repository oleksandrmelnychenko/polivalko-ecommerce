import { ProductCode } from '@/shared/ui/ProductCode'
import { Button, CloseButton, Select, TextInput } from '@mantine/core'
import { IconChevronDown, IconAdjustmentsHorizontal, IconSearch, IconShoppingCart } from '@tabler/icons-react'
import { Fragment, memo, useCallback, useContext, useEffect, useId, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { useAuth } from '@/features/auth'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { problemMessage } from '@/shared/api/problem'
import { onConsoleEvent } from '@/shared/lib/events'
import { dateRange, formatPrice, formatUnitLabel } from '@/shared/lib/salesFormat'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { DocumentOverlayContext } from '@/shared/ui/DocumentLink'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { DashboardSkeleton, DashboardState } from './DashboardSkeleton'
import { TableChip } from '@/shared/ui/TableChip'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { getStockTurnover } from '../api/dashboardApi'
import { numberFormat, supplierBasketAccountKey } from '../lib/insights'
import { DashboardCard } from './DashboardCard'
import { ProductReportDetails, ProductReportOverview } from './ProductReportOverview'
import { CalculationInfo } from './CalculationInfo'
import { SupplierOrders } from './SupplierOrders'
import { BudgetBySupplier, ReceiptPrice } from './SupplierPurchases'
import { useSupplierBasket } from './SupplierBasket'

const percent = new Intl.NumberFormat('uk-UA', { style: 'percent', maximumFractionDigits: 2 })
const defaultStock = 'buy'
const daysWithUnit = new Intl.NumberFormat('uk-UA', { style: 'unit', unit: 'day', unitDisplay: 'long', maximumFractionDigits: 1 })

function stockCoverageLabel(available: number, days: number | null) {
  if (available <= 0) return 'Запас вичерпано'
  if (days == null) return 'Малий залишок'
  if (days < 0.1) return 'Запас менш ніж на 0,1 дня'
  return 'Вистачить на ' + daysWithUnit.format(days)
}
const decisionText = {
  covered: 'Запасу вистачає — докуповувати не потрібно',
  'no-demand': 'Докуповувати не потрібно — за період не було продажів',
  sales: 'Недостатньо даних про продажі для розрахунку',
  units: 'Різні одиниці виміру на складі й у продажах — перевірте',
  price: 'Перевірити ціну й рентабельність',
  cost: 'Уточнити собівартість',
  reserves: 'Резерви перевищують залишок — перевірте',
  incoming: 'Докуповувати не потрібно — потребу покриває поставка',
  'supply-review': 'Уточнити поставку перед закупівлею',
  'season-review': 'Сезонний товар: зараз продажів немає, перевірте потребу вручну',
}

function formatShare(value: number) {
  if (value > 0 && value < 0.0001) return '< 0,01 %'
  if (value < 0 && value > -0.0001) return 'між −0,01 % і 0 %'
  return percent.format(value)
}

type StockTurnoverProps = { supplier?: string; days: number; purchasesOpen: boolean; openPurchases: () => void; closePurchases: () => void }

export const StockTurnover = memo(function StockTurnover(props: StockTurnoverProps) {
  const { me } = useAuth()
  const accountKey = supplierBasketAccountKey(me)
  return accountKey ? <StockReport key={accountKey} account={accountKey} {...props} /> : null
})

function StockReport({ supplier, days, account, purchasesOpen, openPurchases, closePurchases }: StockTurnoverProps & { account: string }) {
  const documentOpen = useContext(DocumentOverlayContext)
  const basket = useSupplierBasket(account)
  const [filtersOpen, setFiltersOpen] = useState(false)
  const [expanded, setExpanded] = useState<Set<string>>(() => new Set())
  const toggleRow = useCallback((id: string) => {
    setExpanded((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }, [])
  const filterPanel = useId()
  const [filters, setFilters] = useState({ page: 1, pageDays: days, stock: defaultStock, search: '', cover: '14', sort: 'purchase', seasonal: true })
  const changedFilters = [filters.stock !== defaultStock, filters.cover !== '14', filters.sort !== 'purchase', !filters.seasonal].filter(Boolean).length
  const commitSearch = useCallback((value: string) => {
    setFilters(current => ({ ...current, search: value.trim(), page: 1 }))
  }, [])
  const search = useDebouncedSearch(filters.search, commitSearch, 300)
  const hasAnyFilter = changedFilters > 0 || Boolean(filters.search || search.text.trim())
  const resetFilters = () => {
    search.clear()
    setFilters({ page: 1, pageDays: days, stock: defaultStock, search: '', cover: '14', sort: 'purchase', seasonal: true })
  }
  const params = new URLSearchParams({
    days: String(days), page: String(filters.pageDays === days ? filters.page : 1), stock: filters.stock, search: filters.search,
    coverDays: filters.cover, sort: filters.sort,
  })
  if (supplier) params.set('supplier', supplier)
  if (filters.seasonal) params.set('seasonal', '1')
  const query = useApiQuery(
    'stock-turnover?' + params,
    (signal) => getStockTurnover(new URLSearchParams(params), signal),
    { keepPrevious: true, staleTime: 120_000 },
  )
  const { reload } = query
  useEffect(() => onConsoleEvent('summary-stale', reload), [reload])
  const report = query.status === 'ready' ? query.data : undefined
  // Counters follow the search; an older service sends only the totals of all products.
  const counts = report && (report.counts ?? { all: report.total, buy: report.buyCount, supplyReview: report.supplyReview ?? 0,
    seasonReview: report.seasonalReview ?? 0, ordered: report.withOrders, out: report.outCount, low: report.lowCount })
  const showStock = (stock: string) => setFilters(current => ({ ...current, stock, page: 1 }))
  const sources = useMemo(
    () => new Map(report?.supplierBudget?.suppliers.flatMap(group => group.items.map(item => [item.id, { group, item }] as const))),
    [report?.supplierBudget?.suppliers],
  )
  const pickedById = useMemo(
    () => new Map(basket.picked.map((row) => [row.id, row])),
    [basket.picked],
  )
  return (
    <DashboardCard title={<span id="zakupivli">Потреба в закупівлі</span>} className="dash-product-report dash-stock-impact report-card" flush
      aside={<button type="button" className="report-action" title="План закупівель у постачальників"
        aria-label="План закупівель у постачальників" aria-haspopup="dialog" onClick={openPurchases}><IconShoppingCart size={19} aria-hidden="true" /></button>}>
      {report ? <ProductReportOverview value={report.incompleteSales ? '—' : numberFormat.format(report.buyCount)}
        label="Товарів до закупівлі"
        note={report.incompleteSales ? 'Бракує даних для розрахунку закупівлі' : undefined}
        period={dateRange(report.start, report.through)}
        groups={[{ label: 'Немає в наявності', count: report.outCount }, { label: 'Малий залишок', count: report.lowCount }]} />
        : query.isLoading ? <DashboardSkeleton inset label="Завантаження залишків" />
        : <DashboardState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={reload}
            description={problemMessage(query.problem, 'Не вдалося завантажити залишки й продажі товарів.')} />}
      <ProductReportDetails label="Залишки та закупівлі">
      {report && <div className="dash-product-summary">
        <span className="dash-with-info">Оборот товарів із малим залишком (до {numberFormat.format(report.threshold)} од.)
          <CalculationInfo title="Які товари враховано в обороті">
            <p>Враховано видимі товари з обліком залишків, які закінчуються або потребують поповнення. Після вибору постачальника суми й частки розраховуються лише для його товарів.</p>
            {report.share != null && <p>Частка від загального чистого обсягу продажів за період · {formatPrice(report.periodNet)}.</p>}
          </CalculationInfo>
        </span>
        <div className="dash-product-summary-value"><strong>{report.net != null ? formatPrice(report.net) : 'Оборот невідомий'}</strong>
          {report.share != null && <TableChip tone="product" value={formatShare(report.share) + ' обороту'} />}</div>
        <small>{dateRange(report.start, report.through)}</small>
        {report.periodNet <= 0 && <small>Частка доступна, коли загальний оборот додатний.</small>}
        {report.unknownCount > 0 && <small>Товарів без даних про оборот · {numberFormat.format(report.unknownCount)}.</small>}
      </div>}
      <div className="dash-product-tools dash-stock-search">
        <TextInput
          size="sm"
          radius="xl"
          leftSection={<IconSearch size={16} />}
          rightSection={search.text ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={search.clear} /> : null}
          aria-label="Пошук товарів із малим залишком"
          placeholder="Назва або артикул"
          maxLength={120}
          value={search.text}
          onChange={event => search.changeText(event.currentTarget.value)}
          onKeyDown={event => { if (event.key === 'Enter') search.flush() }}
        />
        <Button size="sm" variant="default" radius="xl" leftSection={<IconAdjustmentsHorizontal size={16} />} aria-controls={filterPanel}
          aria-expanded={filtersOpen} onClick={() => setFiltersOpen(open => !open)}>Фільтри{changedFilters > 0 && ' · ' + changedFilters}</Button>
        {hasAnyFilter && (
          <Button size="sm" variant="subtle" radius="xl" onClick={resetFilters}>Скинути фільтри</Button>
        )}
      </div>
      <div className="dash-product-tools dash-stock-filters" id={filterPanel} hidden={!filtersOpen}>
        <Select size="sm" radius="xl" label="Доступність" aria-label="Доступність товарів" allowDeselect={false} value={filters.stock}
          data={[
            { value: 'buy', label: counts ? `До закупівлі · ${numberFormat.format(counts.buy)}` : 'До закупівлі' },
            { value: 'supply-review', label: counts ? `Уточнити поставку · ${numberFormat.format(counts.supplyReview)}` : 'Уточнити поставку' },
            { value: 'all', label: counts ? `Усі · ${numberFormat.format(counts.all)}` : 'Усі' },
            ...(filters.seasonal ? [{ value: 'season-review', label: 'Перевірити перед сезоном' + (counts ? ' · ' + counts.seasonReview : '') }] : []),
            { value: 'ordered', label: counts ? `Очікується поставка · ${numberFormat.format(counts.ordered)}` : 'Очікується поставка' },
            { value: 'out', label: counts ? `Немає · ${numberFormat.format(counts.out)}` : 'Немає' },
            { value: 'low', label: counts ? `Мало · ${numberFormat.format(counts.low)}` : 'Мало' },
          ]}
          onChange={value => showStock(value ?? defaultStock)} />
        <Select size="sm" radius="xl" label="Запас на" allowDeselect={false} value={filters.cover}
          data={[{ value: '7', label: '7 днів' }, { value: '14', label: '14 днів' }, { value: '30', label: '30 днів' }]}
          onChange={value => setFilters(current => ({ ...current, cover: value ?? '14', page: 1 }))} />
        <Select size="sm" radius="xl" label="Сортування" allowDeselect={false} value={filters.sort}
          data={[{ value: 'purchase', label: 'За очікуваним прибутком' }, { value: 'turnover', label: 'За оборотом' }]}
          onChange={value => setFilters(current => ({ ...current, sort: value ?? 'purchase', page: 1 }))} />
        <Select size="sm" radius="xl" label="План попиту" allowDeselect={false} value={filters.seasonal ? 'season' : 'rate'}
          data={[{ value: 'season', label: 'З урахуванням сезону' }, { value: 'rate', label: 'За поточним темпом' }]}
          onChange={value => setFilters(current => ({ ...current, seasonal: value === 'season', stock: current.stock === 'season-review' ? defaultStock : current.stock, page: 1 }))} />
      </div>
      {report && counts ? <>
        {(report.incompleteSales ?? 0) > 0 && <p className="dash-report-note" role="status">План закупівель тимчасово не розраховано: у {numberFormat.format(report.incompleteSales ?? 0)} документах продажу неповний або неузгоджений склад товарів. Перевірте ці документи, щоб точно оцінити попит для кожного товару.</p>}
        <div className="dash-product-count dash-stock-count">
          <span className="dash-with-info">До закупівлі · <b>{numberFormat.format(counts.buy)}</b>
          {counts.supplyReview > 0 && filters.stock !== 'supply-review' && <Button size="compact-xs" variant="subtle" onClick={() => showStock('supply-review')}>
            ще {numberFormat.format(counts.supplyReview)} · уточнити поставку</Button>}
          <CalculationInfo title="Як розраховано потребу в закупівлі">
            <p>Середні продажі на день — кількість проданого за останні {days} завершених днів (за вирахуванням повернень), поділена на {days}. Від потреби на {report.coverDays} днів віднімаємо вільний залишок після резервів і округлюємо штучні товари вгору.</p>
            {report.seasonal && <p>Сезонна поправка порівнює продажі у ці самі тижні за останні 2–3 роки (спочатку за самим товаром, інакше за категорією). Якщо історії замало, використовуємо поточний темп.</p>}
            <p>Підтверджені поставки від постачальників зменшують потребу. Якщо поставка прострочена, без дати або потребує звірки, показуємо мінімальну потребу (якщо поставка дійде) і повну потребу без неї. Список відсортовано за очікуваним валовим прибутком.</p>
          </CalculationInfo>
          </span>
          <span aria-live="polite">Показано <b>{report.rows.length ? numberFormat.format((report.page - 1) * report.pageSize + 1) + '–' + numberFormat.format((report.page - 1) * report.pageSize + report.rows.length) : '0'} із {numberFormat.format(report.matches)}</b></span>
        </div>
        {report.matches > report.pageSize && (
          <div className="dash-table-top-pager">
            <span />
            <Paginator
              page={report.page}
              pageSize={report.pageSize}
              totalPages={Math.ceil(report.matches / report.pageSize)}
              isLoading={query.isFetching}
              onPageChange={page => setFilters(current => ({ ...current, page, pageDays: days }))}
            />
          </div>
        )}
        {report.rows.length > 0 ? (
          <div className="dash-compact-table-wrap">
            <table className="dash-compact-table" aria-label="Залишки товарів">
              <thead>
                <tr>
                  <th>Товар</th>
                  <th className="is-num">Докупити / Статус</th>
                  <th className="is-num">Залишок</th>
                  <th className="is-num">Прибуток / Оборот</th>
                  <th className="is-num is-tight">Дії</th>
                  <th className="is-center is-tight" aria-label="Деталі" />
                </tr>
              </thead>
              <tbody>
                {report.rows.map(item => {
                  const unit = formatUnitLabel(item.unit, 'од.')
                  const source = sources.get(item.id)
                  const pickedRow = source ? pickedById.get(item.id) : undefined
                  const inBasket = pickedRow !== undefined && source !== undefined && pickedRow.supplier === source.group.id && pickedRow.unit === item.unit
                  const isOpen = expanded.has(item.id)
                  return (
                    <Fragment key={item.id}>
                      <tr className="app-row-clickable" onClick={() => toggleRow(item.id)}>
                        <td>
                          <Link
                            className="dash-compact-link"
                            to={'/catalog/products/' + encodeURIComponent(item.id)}
                            onClick={(e) => e.stopPropagation()}
                          >
                            {item.name}
                          </Link>
                          <div className="dash-compact-meta">
                            <ProductCode id={item.id} />{item.sku && <span>Арт. {item.sku}</span>}
                            {item.stockDays != null && item.season && item.season.factor !== 1 && (
                              <TableChip tone="success" value="Сезон" />
                            )}
                          </div>
                          <SupplierOrders supply={item.supply} unit={item.unit} />
                        </td>
                        <td className="is-num">
                          {item.purchaseStatus === 'buy' ? (
                            <>
                              <div className="dash-compact-val">
                                {numberFormat.format(item.buyQuantity)} {unit}
                              </div>
                              {item.lastPurchase?.amount != null && (
                                <div className="app-cell-sub">{formatPrice(item.lastPurchase.amount)}</div>
                              )}
                            </>
                          ) : (
                            <span className="app-cell-sub">{decisionText[item.purchaseStatus]}</span>
                          )}
                        </td>
                        <td className="is-num">
                          <div className="app-number">
                            {numberFormat.format(item.available)} {unit}
                          </div>
                          <TableChip tone="product" value={stockCoverageLabel(item.available, item.stockDays)} />
                        </td>
                        <td className="is-num">
                          {item.purchaseStatus === 'buy' ? (
                            <>
                              <div className="app-money">{formatPrice(item.priorityProfit)}</div>
                              <div className="app-cell-sub">очік. прибуток</div>
                            </>
                          ) : (
                            <div className="app-money">{item.net == null ? '—' : formatPrice(item.net)}</div>
                          )}
                        </td>
                        <td className="is-num is-tight" onClick={(e) => e.stopPropagation()}>
                          {source ? (
                            inBasket ? (
                              <TableChip tone="success" value="У кошику" />
                            ) : (
                              <Button
                                size="compact-xs"
                                radius="xl"
                                color="dark"
                                leftSection={<IconShoppingCart size={13} aria-hidden="true" />}
                                onClick={() => basket.add([{ ...source.group, items: [source.item] }])}
                              >
                                У кошик
                              </Button>
                            )
                          ) : (
                            <span className="app-cell-sub">—</span>
                          )}
                        </td>
                        <td className="is-center is-tight">
                          <span className="dash-expand-chevron" data-open={isOpen || undefined}>
                            <IconChevronDown size={15} aria-hidden="true" />
                          </span>
                        </td>
                      </tr>
                      {isOpen && (
                        <tr className="dash-row-expand">
                          <td colSpan={6}>
                            <div className="dash-stock-breakdown-body" style={{ borderTop: 0, padding: 0 }}>
                              <dl className="dash-stock-facts">
                                <div><dt>На складі / у резерві</dt><dd>{numberFormat.format(item.onHand)} / {numberFormat.format(item.reserved)} {item.unit || 'од.'}</dd></div>
                                {item.season && item.season.factor !== 1 && item.dailyRate != null && item.dailyRate > 0 && <div><dt>Прогноз продажів на день (з сезоном)</dt>
                                  <dd>{numberFormat.format(item.dailyRate * item.season.factor)} {item.unit || 'од.'}</dd></div>}
                                {item.dailyRate != null && <div><dt>Продажі на день</dt><dd>{item.dailyRate > 0 && item.dailyRate < 0.001 ? '< 0,001' : numberFormat.format(item.dailyRate)} {item.unit || 'од.'}</dd></div>}
                                <div><dt>Чистий обсяг продажів</dt><dd>{item.net == null ? 'Невідомий' : formatPrice(item.net)}</dd></div>
                                <div><dt>Частка обороту</dt><dd>{item.share == null ? '—' : formatShare(item.share)}</dd></div>
                                {item.dailyRate !== 0 && <div data-margin={item.margin ? (item.margin > 0 ? 'positive' : 'negative') : undefined}>
                                  <dt>Маржа</dt><dd>{item.margin == null ? 'невідома' : formatShare(item.margin)}</dd>
                                </div>}
                              </dl>
                              {item.need != null && item.minimumNeed != null && item.minimumNeed < item.need && <div className="app-cell-sub">
                                Мінімально (якщо очікувана поставка дійде). Без неї знадобиться <b>{numberFormat.format(item.need)} {item.unit || 'од.'}</b>.</div>}
                              {item.purchaseStatus === 'supply-review' && item.need != null && <div className="app-cell-sub">
                                Без цієї поставки знадобиться <b>{numberFormat.format(item.need)} {item.unit || 'од.'}</b>.</div>}
                              {item.unitSource === 'sales' && <span className="app-cell-sub">Одиницю «{item.unit}» взято з продажів, бо в залишках вона не вказана.</span>}
                              {report.seasonal && item.dailyRate != null && item.dailyRate > 0 && <p className="dash-stock-season">{item.season
                                ? `Сезонний коефіцієнт за історією ${item.season.source === 'product' ? 'товару' : 'категорії'}: ×${numberFormat.format(item.season.factor)} (враховано сезонів: ${numberFormat.format(item.season.years)}).`
                                : `Потребу визначено за продажами за ${days} днів — для сезонної поправки замало історії.`}</p>}
                              {item.historicalDemand != null && <span className="app-cell-sub">У відповідні тижні попередніх сезонів ({item.historicalSeasons}) продавалося близько {numberFormat.format(item.historicalDemand)} {item.unit} за {report.coverDays} дн.</span>}
                              {item.supply.within > 0 && <span className="app-cell-sub">Очікується поставка вчасно: {numberFormat.format(item.supply.within)} {item.unit}
                                {item.needBeforeIncoming != null && ' (загальна потреба без поставок — ' + numberFormat.format(item.needBeforeIncoming) + ' ' + (item.unit || 'од.') + ')'}</span>}
                              {item.purchaseStatus !== 'buy' && item.need != null && item.need > 0 && item.minimumNeed === item.need && <span className="app-cell-sub">Розрахункова потреба · {numberFormat.format(item.need)} {item.unit || 'од.'}</span>}
                              {report.supplierBudget && <ReceiptPrice purchase={item.lastPurchase} />}
                            </div>
                          </td>
                        </tr>
                      )}
                    </Fragment>
                  )
                })}
              </tbody>
            </table>
          </div>
        ) : <p className="dash-rank-empty">{report.total === 0 ? 'Усі товари є в достатній кількості.' : 'За цими умовами товарів немає.'}</p>}
        {report.matches > report.pageSize && (
          <div className="app-table-bottom-pager">
            <Paginator
              page={report.page}
              pageSize={report.pageSize}
              totalPages={Math.ceil(report.matches / report.pageSize)}
              isLoading={query.isFetching}
              onPageChange={page => setFilters(current => ({ ...current, page, pageDays: days }))}
            />
          </div>
        )}
      </> : query.isLoading && <DashboardSkeleton inset label="Завантаження товарів до закупівлі" />}
      </ProductReportDetails>
      <AppEditorModal opened={purchasesOpen} onClose={closePurchases} size="standard" className="dash-purchases-modal"
        overlayProps={{ backgroundOpacity: 0.25, blur: 0, style: { backdropFilter: 'none' } }}
        closeOnEscape={!documentOpen} closeOnClickOutside={!documentOpen} trapFocus={!documentOpen}
        title={<MetricLabel icon={IconShoppingCart}>Закупівлі за постачальниками</MetricLabel>}>
        {purchasesOpen && (report?.supplierBudget ? <BudgetBySupplier basket={basket} budget={report.supplierBudget}
          count={report.buyCount} through={report.asOf ?? report.through} cover={report.coverDays} days={days} seasonal={!!report.seasonal} />
          : <DashboardState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={reload}
              description={problemMessage(query.problem, 'Розрахунок закупівель недоступний.')} />)}
      </AppEditorModal>
    </DashboardCard>
  )
}
