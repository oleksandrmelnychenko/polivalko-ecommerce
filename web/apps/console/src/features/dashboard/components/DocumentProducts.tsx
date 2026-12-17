import { ProductCode } from '@/shared/ui/ProductCode'
import { Button, CloseButton, SegmentedControl, Select, TextInput } from '@mantine/core'
import { IconChartBar, IconChevronDown, IconSearch } from '@tabler/icons-react'
import { Fragment, lazy, memo, Suspense, useCallback, useDeferredValue, useMemo, useState } from 'react'
import { createSearchIndex, ukCompare, type SearchField } from '@polivalko/shared/lib/searchEngine'
import { PurchaseInvoices } from './PurchaseInvoices'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { TableChip } from '@/shared/ui/TableChip'
import { formatAmount, formatPrice } from '@/shared/lib/salesFormat'
import { DashboardSkeleton } from './DashboardSkeleton'
import type { DocumentSales } from '../api/dashboardApi'
import { CalculationInfo } from './CalculationInfo'
import { DashboardCard } from './DashboardCard'
import { DeltaChip } from './DeltaChip'
import { ProductReportDetails, ProductReportOverview } from './ProductReportOverview'

const LazyHistoricalProfit = lazy(() =>
  import('./HistoricalProfitPanel').then((m) => ({ default: m.HistoricalProfit })),
)

type Product = DocumentSales['products'][number]
const PRODUCT_SEARCH_FIELDS: readonly SearchField<Product>[] = [
  { name: 'sku', weight: 10, isCode: true, value: (p) => p.sku },
  { name: 'code', weight: 10, isCode: true, value: (p) => p.code },
  { name: 'name', weight: 9, value: (p) => p.name },
]
const SCOPE_OPTIONS = [
  { value: 'month_yoy', label: 'Цей місяць до торішнього' },
  { value: 'dashboard', label: 'Обраний період' },
]
const batch = 10
const percent = new Intl.NumberFormat('uk-UA', { style: 'percent', maximumFractionDigits: 2 })
const share = (n: number | null) => {
  if (n == null) return '—'
  if (n !== 0 && Math.abs(n) < .0001) return n > 0 ? '< 0,01 %' : 'між −0,01 % і 0 %'
  return percent.format(n)
}

export type ProductSalesScope = 'month_yoy' | 'dashboard'

export const DocumentProducts = memo(function DocumentProducts({
  data,
  scope = 'month_yoy',
  onScopeChange,
}: {
  data: DocumentSales
  scope?: ProductSalesScope
  onScopeChange?: (scope: ProductSalesScope) => void
}) {
  const [opened, setOpened] = useState(false)
  const [picked, setPicked] = useState<Product | null>(null)
  const openProfit = useCallback((product: Product | null) => {
    setPicked(product)
    setOpened(true)
  }, [])
  const clearPicked = useCallback(() => setPicked(null), [])
  const closeModal = useCallback(() => setOpened(false), [])
  return <DashboardCard flush className="dash-product-report report-card" title="Продажі товарів"
    aside={
      <div className="dash-products-aside">
        {onScopeChange && (
          <SegmentedControl
            size="xs"
            aria-label="Період продажів товарів"
            value={scope}
            onChange={(value) => onScopeChange(value === 'dashboard' ? 'dashboard' : 'month_yoy')}
            data={SCOPE_OPTIONS}
          />
        )}
        <button type="button" className="report-action" aria-label="Звіт про прибуток" title="Звіт про прибуток"
          aria-haspopup="dialog" onClick={() => openProfit(null)}><IconChartBar size={17} aria-hidden="true" /></button>
      </div>
    }>
    <PeriodProducts data={data} open={openProfit} />
    <AppEditorModal opened={opened} onClose={closeModal} size="standard" className="dash-profit-modal"
      title={<MetricLabel icon={IconChartBar}>Валовий прибуток за товарами</MetricLabel>}>
      <div className="dash-product-report dash-profit-panel">
        {opened && (
          <Suspense fallback={<DashboardSkeleton inset label="Завантаження звіту про прибуток" />}>
            <LazyHistoricalProfit key={picked ? JSON.stringify([picked.account, picked.code]) : 'all'} picked={picked} clear={clearPicked} />
          </Suspense>
        )}
      </div>
    </AppEditorModal>
  </DashboardCard>
})

const PeriodProducts = memo(function PeriodProducts({ data, open }: { data: DocumentSales; open: (p: Product) => void }) {
  const [limit, setLimit] = useState(batch)
  const [search, setSearch] = useState('')
  const [expanded, setExpanded] = useState<Set<string>>(() => new Set())
  const toggleRow = useCallback((key: string) => {
    setExpanded((prev) => {
      const next = new Set(prev)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      return next
    })
  }, [])
  const deferredSearch = useDeferredValue(search)
  const { withProfit, hasPreviousProducts, totalNet } = useMemo(() => {
    let profitCount = 0
    let hasPrev = false
    let netSum = 0
    for (const p of data.products) {
      if (p.profit != null) profitCount += 1
      if (p.previousNet != null) hasPrev = true
      netSum += p.net
    }
    return { withProfit: profitCount, hasPreviousProducts: hasPrev, totalNet: netSum }
  }, [data.products])
  const searchIndex = useMemo(() => createSearchIndex(data.products, PRODUCT_SEARCH_FIELDS), [data.products])
  const [order, setOrder] = useState(withProfit > 0 ? 'profit' : 'highest')
  const effectiveOrder = withProfit === 0 && ['profit', 'loss', 'margin'].includes(order)
    ? 'highest'
    : !hasPreviousProducts && order === 'yoy_growth'
      ? 'highest'
      : order

  const matches = useMemo(() => {
    const queryText = deferredSearch.trim()
    const filtered = queryText
      ? searchIndex.search(queryText).map((hit) => hit.item)
      : [...data.products]

    if (effectiveOrder === 'lowest') {
      filtered.sort((a, b) => a.net - b.net || ukCompare(a.name, b.name))
    } else if (effectiveOrder === 'yoy_growth') {
      filtered.sort((a, b) => (b.net - (b.previousNet ?? 0)) - (a.net - (a.previousNet ?? 0)) || ukCompare(a.name, b.name))
    } else if (effectiveOrder === 'highest') {
      if (queryText) {
        filtered.sort((a, b) => b.net - a.net || ukCompare(a.name, b.name))
      }
    } else if (effectiveOrder === 'profit' || effectiveOrder === 'loss' || effectiveOrder === 'margin') {
      const metric = effectiveOrder === 'margin' ? 'margin' : 'profit'
      filtered.sort((a, b) => {
        const left = a[metric]
        const right = b[metric]
        if (left == null || right == null) return Number(left == null) - Number(right == null)
        return (effectiveOrder === 'loss' ? left - right : right - left) || ukCompare(a.name, b.name)
      })
    }
    return filtered
  }, [data.products, deferredSearch, effectiveOrder, searchIndex])

  const visible = matches.slice(0, limit)
  const overviewCompare = data.incompleteProducts
    ? undefined
    : {
        current: data.current.net,
        previous: data.previous.net,
        previousText: formatPrice(data.previous.net),
        label: data.compareMode === 'yoy' ? 'Минулого року за цей самий період' : 'Період порівняння',
      }

  return <>
    <ProductReportOverview value={formatPrice(totalNet)}
      label={data.incompleteProducts ? 'Чистий обсяг продажів за товарами (без неповних документів)' : 'Чистий обсяг продажів за товарами'}
      comparison={overviewCompare}
      groups={[{ label: 'Прибуток пораховано', count: withProfit },
        { label: 'Без собівартості', count: data.products.length - withProfit }]} />
    <ProductReportDetails label={`Список товарів (${formatAmount(data.products.length)})`}>
    <div className="dash-product-tools">
      <TextInput
        size="sm"
        radius="xl"
        leftSection={<IconSearch size={16} />}
        rightSection={search ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={() => { setSearch(''); setLimit(batch) }} /> : null}
        aria-label="Пошук товару за період"
        placeholder="Назва, код або артикул"
        value={search}
        onChange={e => { setSearch(e.currentTarget.value); setLimit(batch) }}
      />
      <Select size="sm" radius="xl" aria-label="Сортування товарів за період" allowDeselect={false} value={effectiveOrder}
        data={[{value:'highest', label:'Найбільший оборот'}, {value:'lowest', label:'Найменший оборот'},
          ...(hasPreviousProducts ? [{value:'yoy_growth', label: data.compareMode === 'yoy' ? 'Найбільше зростання до минулого року' : 'Найбільше зростання до періоду порівняння'}] : []),
          ...(withProfit ? [{value:'profit',label:'Найбільший прибуток'}, {value:'loss',label:'Найменший прибуток'},
            {value:'margin',label:'Найвища маржа'}] : [])]}
        onChange={v => { setOrder(v ?? 'highest'); setLimit(batch) }} />
    </div>
    <div className="dash-product-count" aria-live="polite">
      <span className="dash-with-info">
        Показано <b>{formatAmount(visible.length)} із {formatAmount(matches.length)}</b>
        <CalculationInfo title="Як розраховано показники продажів">
          <section><strong>Собівартість, прибуток і маржа</strong>
            <p>Собівартість беремо з документа продажу. Якщо вона не вказана — беремо закупівельну ціну з останньої прибуткової накладної на цей склад. У день продажу враховуються лише поставки, оформлені раніше за продаж.</p>
            <p>Сума повернень зменшує і оборот, і собівартість. Валовий прибуток = оборот мінус собівартість; маржа = частка прибутку в обороті. Товари без відомої собівартості показано в кінці рейтингу прибутку.</p>
          </section>
          <section><strong>Частка обороту та групи ABC</strong>
            <p>Частка — це оборот товару після повернень, поділена на весь чистий обсяг продажів за період.</p>
            <p>Групи ABC показують внесок товару в оборот: A — основні товари (дають перші 80% обороту), B — середні (наступні 15%), C — решта 5%.</p>
          </section>
        </CalculationInfo>
      </span>
      <span>Прибуток пораховано для <b>{formatAmount(withProfit)} із {formatAmount(data.products.length)}</b></span>
    </div>
    {visible.length > 0 ? (
      <div className="dash-compact-table-wrap">
        <table className="dash-compact-table" aria-label="Продажі товарів за період">
          <thead>
            <tr>
              <th className="is-center is-tight">#</th>
              <th className="is-num">Оборот</th>
              <th>Товар</th>
              <th className="is-num">Прибуток</th>
              <th className="is-num is-tight">Маржа</th>
              <th className="is-center is-tight" aria-label="Деталі" />
            </tr>
          </thead>
          <tbody>
            {visible.map((p, i) => {
              const rowKey = JSON.stringify([p.account, p.code, p.sku, p.name])
              const isOpen = expanded.has(rowKey)
              return (
                <Fragment key={rowKey}>
                  <tr className="app-row-clickable" onClick={() => toggleRow(rowKey)}>
                    <td className="is-center is-tight">
                      <span className="app-number">{i + 1}</span>
                    </td>
                    <td className="is-num">
                      <div className="app-money">{formatPrice(p.net)}</div>
                      {p.previousNet != null && <DeltaChip current={p.net} previous={p.previousNet} />}
                    </td>
                    <td>
                      {p.code ? (
                        <button
                          type="button"
                          className="dash-product-link"
                          aria-haspopup="dialog"
                          title="Відкрити звіт про прибуток цього товару"
                          onClick={(e) => {
                            e.stopPropagation()
                            open(p)
                          }}
                        >
                          {p.name}
                        </button>
                      ) : (
                        <span className="app-cell-title">{p.name}</span>
                      )}
                      <div className="dash-compact-meta">
                        <ProductCode code={p.code} />{p.sku && <span>Арт. {p.sku}</span>}
                        {p.abc && <span title={`Група ABC (${p.abc}): внесок товару в оборот`}>ABC: {p.abc}</span>}
                        {p.share != null && <TableChip tone="product" value={share(p.share)} />}
                      </div>
                    </td>
                    <td className="is-num">
                      <span className="app-money" data-loss={(p.profit != null && p.profit < 0) || undefined}>
                        {p.profit == null ? '—' : formatPrice(p.profit)}
                      </span>
                    </td>
                    <td className="is-num is-tight">
                      <span className="app-number" data-loss={(p.margin != null && p.margin < 0) || undefined}>
                        {share(p.margin)}
                      </span>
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
                        <div className="report-tile-body" style={{ borderTop: 0, padding: 0 }}>
                          <dl className="report-tile-facts">
                            {p.previousNet != null && (
                              <div>
                                <dt>{data.compareMode === 'yoy' ? 'Торік' : data.compareMode === 'previous' ? 'Попередній період' : 'Обраний період'}</dt>
                                <dd>{formatPrice(p.previousNet)}</dd>
                              </div>
                            )}
                            <div>
                              <dt>Прибуток</dt>
                              <dd data-loss={(p.profit != null && p.profit < 0) || undefined}>{p.profit == null ? '—' : formatPrice(p.profit)}</dd>
                              {!!p.purchaseSources?.length && p.profit != null && <dd className="app-cell-sub">за останньою закупівлею</dd>}
                            </div>
                            <div>
                              <dt>Маржа</dt>
                              <dd data-loss={(p.margin != null && p.margin < 0) || undefined}>{share(p.margin)}</dd>
                            </div>
                            {p.cost != null && (
                              <div>
                                <dt>Собівартість</dt>
                                <dd>{formatPrice(p.cost)}</dd>
                              </div>
                            )}
                            <div>
                              <dt>Частка обороту</dt>
                              <dd>{share(p.share)}</dd>
                            </div>
                          </dl>
                          {!!p.purchaseSources?.length && <PurchaseInvoices invoices={p.purchaseSources} />}
                          {p.profit == null && p.lines != null && (
                            <span className="app-cell-sub">
                              Немає собівартості для {formatAmount(p.lines - p.costedLines)} із {formatAmount(p.lines)} продажів.
                              {p.costedLines > 0 && <> За рештою прибуток — {formatPrice(p.coveredNet - p.coveredCost)}.</>}
                            </span>
                          )}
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
    ) : <p className="dash-rank-empty">Товарів за цими умовами немає.</p>}
    {matches.length > batch && <div className="dash-rank-actions">
      {visible.length < matches.length && <Button variant="default" size="xs" onClick={() => setLimit(limit + batch)}>Показати ще {Math.min(batch, matches.length-limit)}</Button>}
      {limit > batch && <Button variant="subtle" size="xs" onClick={() => setLimit(batch)}>Згорнути</Button>}
    </div>}
    {data.incompleteProducts > 0 && <p className="dash-report-note">Ще {formatAmount(data.incompleteProducts)} документів не вдалося розбити за товарами (неповний склад позицій).</p>}
    </ProductReportDetails>
  </>
})
