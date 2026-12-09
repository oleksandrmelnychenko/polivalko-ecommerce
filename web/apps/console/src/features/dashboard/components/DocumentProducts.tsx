import { Button, CloseButton, Pagination, SegmentedControl, Select, TextInput } from '@mantine/core'
import { IconArrowLeft, IconChartBar, IconChartPie, IconChevronDown, IconSearch } from '@tabler/icons-react'
import { useCallback, useDeferredValue, useMemo, useState } from 'react'
import { searchRecords, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { PurchaseInvoices } from './PurchaseInvoices'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { TableChip } from '@/shared/ui/TableChip'
import { dateRange, formatAmount, formatPrice } from '@/shared/lib/salesFormat'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { DashboardState } from './DashboardSkeleton'
import { getProductProfit, type DocumentSales } from '../api/dashboardApi'
import { shortDayMonthYear, trailingEmptyDays } from '../lib/insights'
import { CalculationInfo } from './CalculationInfo'
import { DashboardCard } from './DashboardCard'
import { DeltaChip } from './DeltaChip'
import { ProductReportDetails, ProductReportOverview } from './ProductReportOverview'

type Product = DocumentSales['products'][number]
const batch = 10
const percent = new Intl.NumberFormat('uk-UA', { style: 'percent', maximumFractionDigits: 2 })
const share = (n: number | null) => {
  if (n == null) return '—'
  if (n !== 0 && Math.abs(n) < .0001) return n > 0 ? '< 0,01 %' : 'між −0,01 % і 0 %'
  return percent.format(n)
}

export type ProductSalesScope = 'month_yoy' | 'dashboard'

export function DocumentProducts({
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
  function openProfit(product: Product | null) {
    setPicked(product)
    setOpened(true)
  }
  return <DashboardCard flush className="dash-product-report report-card" title="Продажі товарів"
    aside={
      <div className="dash-products-aside">
        {onScopeChange && (
          <SegmentedControl
            size="xs"
            aria-label="Період продажів товарів"
            value={scope}
            onChange={(value) => onScopeChange(value === 'dashboard' ? 'dashboard' : 'month_yoy')}
            data={[
              { value: 'month_yoy', label: 'Цей місяць до торішнього' },
              { value: 'dashboard', label: 'Обраний період' },
            ]}
          />
        )}
        <button type="button" className="report-action" aria-label="Звіт про прибуток" title="Звіт про прибуток"
          aria-haspopup="dialog" onClick={() => openProfit(null)}><IconChartBar size={17} aria-hidden="true" /></button>
      </div>
    }>
    <PeriodProducts data={data} scope={scope} open={openProfit} />
    <AppEditorModal opened={opened} onClose={() => setOpened(false)} size="standard" className="dash-profit-modal"
      title={<MetricLabel icon={IconChartBar}>Валовий прибуток за товарами</MetricLabel>}>
      <div className="dash-product-report dash-profit-panel">
        <HistoricalProfit key={picked ? JSON.stringify([picked.account, picked.code]) : 'all'} picked={picked} clear={() => setPicked(null)} />
      </div>
    </AppEditorModal>
  </DashboardCard>
}

function PeriodProducts({ data, scope, open }: { data: DocumentSales; scope: ProductSalesScope; open: (p: Product) => void }) {
  const [limit, setLimit] = useState(batch)
  const [search, setSearch] = useState('')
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
  const [order, setOrder] = useState(withProfit > 0 ? 'profit' : 'highest')
  const effectiveOrder = withProfit === 0 && ['profit', 'loss', 'margin'].includes(order)
    ? 'highest'
    : !hasPreviousProducts && order === 'yoy_growth'
      ? 'highest'
      : order

  const matches = useMemo(() => {
    const queryText = deferredSearch.trim()
    const filtered = queryText
      ? searchRecords(data.products, queryText, {
          fields: [
            { name: 'sku', weight: 10, isCode: true, value: p => p.sku },
            { name: 'code', weight: 10, isCode: true, value: p => p.code },
            { name: 'name', weight: 9, value: p => p.name },
          ],
        }).map(hit => hit.item)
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
  }, [data.products, deferredSearch, effectiveOrder])

  const visible = matches.slice(0, limit)
  const compareText = data.compareStart && data.compareThrough
    ? `${shortDayMonthYear(data.compareStart)}–${shortDayMonthYear(data.compareThrough)}`
    : null
  const missingDays = trailingEmptyDays(data.start, data.through, data.latest)
  const latestHint = missingDays >= 2 && data.latest ? ` · док. по ${shortDayMonthYear(data.latest)}` : ''
  const periodLabel = scope === 'month_yoy'
    ? `Цей місяць (${shortDayMonthYear(data.start)}–${shortDayMonthYear(data.through)}${latestHint})${compareText ? ` проти торішнього (${compareText})` : ''}`
    : `${dateRange(data.start, data.through)}${latestHint}${compareText ? ` · порівняння: ${compareText}` : ''}`
  const overviewCompare = data.incompleteProducts
    ? undefined
    : {
        current: data.current.net,
        previous: data.previous.net,
        previousText: formatPrice(data.previous.net),
        label: data.compareMode === 'yoy' ? 'Минулого року за цей же період' : 'Період порівняння',
      }

  return <>
    <ProductReportOverview value={formatPrice(totalNet)}
      label={data.incompleteProducts ? 'Виручка за товарами (без неповних документів)' : 'Чистий оборот за товарами'}
      period={periodLabel}
      comparison={overviewCompare}
      groups={[{ label: 'Прибуток пораховано', count: withProfit },
        { label: 'Без собівартості', count: data.products.length - withProfit }]} />
    <ProductReportDetails label={`Список товарів (${formatAmount(data.products.length)})`}>
    <div className="dash-products-period dash-with-info"><span>{periodLabel}</span>
      <CalculationInfo title="Як розраховано показники продажів">
        <section><strong>Собівартість, прибуток і маржа</strong>
          <p>Собівартість беремо з документа продажу. Якщо вона не вказана — беремо закупівельну ціну з останньої прибуткової накладної на цей склад. У день продажу враховуються лише поставки, оформлені раніше за продаж.</p>
          <p>Повернення покупців зменшують і виручку, і собівартість. Валовий прибуток = виручка мінус собівартість; маржа = частка прибутку у виручці. Товари без відомої собівартості показано в кінці рейтингу прибутку.</p>
        </section>
        <section><strong>Частка обороту та групи ABC</strong>
          <p>Частка — це виручка товару після повернень, поділена на весь чистий оборот за період.</p>
          <p>Групи ABC показують внесок товару у виручку: A — основні товари (дають перші 80% виручки), B — середні (наступні 15%), C — решта 5%.</p>
        </section>
      </CalculationInfo>
    </div>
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
          ...(hasPreviousProducts ? [{value:'yoy_growth', label: data.compareMode === 'yoy' ? 'Найбільший ріст до минулого року' : 'Найбільший ріст до порівняння'}] : []),
          ...(withProfit ? [{value:'profit',label:'Найбільший прибуток'}, {value:'loss',label:'Найменший прибуток'},
            {value:'margin',label:'Найвища маржа'}] : [])]}
        onChange={v => { setOrder(v ?? 'highest'); setLimit(batch) }} />
    </div>
    <div className="dash-product-count" aria-live="polite"><span>Показано <b>{formatAmount(visible.length)} із {formatAmount(matches.length)}</b></span>
      <span>Прибуток пораховано для <b>{formatAmount(withProfit)} із {formatAmount(data.products.length)}</b></span></div>
    {visible.length > 0 ? <ol className="report-tiles" aria-label="Продажі товарів за період">
      {visible.map((p, i) => <li className="report-tile" key={JSON.stringify([p.account, p.code, p.sku, p.name])}>
        <header className="report-tile-head">
          <h3>{p.code ? <button className="dash-product-link" aria-haspopup="dialog" title="Відкрити звіт про прибуток цього товару" onClick={() => open(p)}>{p.name}</button> : p.name}</h3>
          <div className="report-tile-meta"><span>№ {i + 1}</span>{p.sku && <span>Арт. {p.sku}</span>}{p.abc && <span title={`Група ABC (${p.abc}): внесок товару у виручку`}>ABC: {p.abc}</span>}</div>
        </header>
        <div className="report-tile-metric">
          <span className="report-metric-label">Чистий оборот</span>
          <div className="report-metric-line">
            <strong>{formatPrice(p.net)}</strong>
            {p.previousNet != null && <DeltaChip current={p.net} previous={p.previousNet} />}
            {p.share != null && <TableChip tone="product" value={share(p.share) + ' обороту'} />}
          </div>
          {p.previousNet != null && (
            <span className="stock-metric-context">
              {data.compareMode === 'yoy' ? 'Торік' : data.compareMode === 'previous' ? 'Попередній період' : 'Обраний період'}: {formatPrice(p.previousNet)}
            </span>
          )}
        </div>
        <details className="report-tile-details">
          <summary aria-label={`Деталі продажів · ${p.name}`} title="Деталі продажів"><IconChevronDown size={17} aria-hidden="true" /></summary>
          <div className="report-tile-body">
            <dl className="report-tile-facts">
              <div><dt>Прибуток</dt><dd data-loss={p.profit != null && p.profit < 0 || undefined}>{p.profit == null ? '—' : formatPrice(p.profit)}</dd>
                {!!p.purchaseSources?.length && p.profit != null && <dd className="app-cell-sub">за останньою закупівлею</dd>}</div>
              <div><dt>Маржа</dt><dd data-loss={p.margin != null && p.margin < 0 || undefined}>{share(p.margin)}</dd></div>
              {p.cost != null && <div><dt>Собівартість</dt><dd>{formatPrice(p.cost)}</dd></div>}
              {p.share == null && <div><dt>Частка обороту</dt><dd>—</dd></div>}
            </dl>
            {!!p.purchaseSources?.length && <PurchaseInvoices invoices={p.purchaseSources} />}
            {p.profit == null && p.lines != null && <span className="app-cell-sub">
              Немає собівартості для {formatAmount(p.lines - p.costedLines)} із {formatAmount(p.lines)} продажів.
              {p.costedLines > 0 && <> За рештою прибуток — {formatPrice(p.coveredNet - p.coveredCost)}.</>}
            </span>}
          </div>
        </details>
      </li>)}
    </ol> : <p className="dash-rank-empty">Товарів за цими умовами немає.</p>}
    {matches.length > batch && <div className="dash-rank-actions">
      {visible.length < matches.length && <Button variant="default" size="xs" onClick={() => setLimit(limit + batch)}>Показати ще {Math.min(batch, matches.length-limit)}</Button>}
      {limit > batch && <Button variant="subtle" size="xs" onClick={() => setLimit(batch)}>Згорнути</Button>}
    </div>}
    {data.incompleteProducts > 0 && <p className="dash-report-note">Ще {formatAmount(data.incompleteProducts)} документів не вдалося розбити по товарах (неповний склад позицій).</p>}
    </ProductReportDetails>
  </>
}

function HistoricalProfit({ picked, clear }: { picked: Product | null; clear: () => void }) {
  const [page, setPage] = useState(1)
  const [sort, setSort] = useState('profit')
  const [committedSearch, setCommittedSearch] = useState('')
  const handleCommitSearch = useCallback((next: string) => {
    setCommittedSearch(next.trim())
    setPage(1)
  }, [])
  const search = useDebouncedSearch(committedSearch, handleCommitSearch, 300)

  const params = new URLSearchParams({ page: String(page), sort, search: committedSearch })
  if (picked?.code) { params.set('code', picked.code); params.set('account', picked.account) }
  const query = useApiQuery('product-profit?' + params, (signal) => getProductProfit(params, signal), { keepPrevious: true, staleTime: 120_000 })
  const report = query.data
  const totals = report?.available && <section className="dash-profit-totals">
    <header><h3>Підсумки архівного звіту про прибуток</h3><span>{dateRange(report.start, report.through)}</span></header>
    <dl>
      <div><dt>Оборот</dt><dd>{formatPrice(report.net)}</dd></div>
      <div><dt>Валовий прибуток</dt><dd>{formatPrice(report.profit)}</dd></div>
      <div><dt>Товарів</dt><dd>{formatAmount(report.total)}</dd></div>
      <div><dt>Збиткових товарів</dt><dd>{formatAmount(report.lossCount)}</dd></div>
    </dl>
  </section>
  return <>
    {picked && <header className="dash-profit-product-head">
      <div><h3>{picked.name}</h3><small>Код {picked.code}</small></div>
      <Button size="xs" radius="xl" variant="default" leftSection={<IconArrowLeft size={14} />} onClick={clear}>Усі товари</Button>
    </header>}
    {!picked && <div className="dash-product-tools">
      <TextInput
        size="sm"
        radius="xl"
        leftSection={<IconSearch size={16} />}
        rightSection={search.text ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={search.clear} /> : null}
        aria-label="Пошук у звіті про прибуток"
        placeholder="Назва або код"
        maxLength={160}
        value={search.text}
        onChange={e => search.changeText(e.currentTarget.value)}
        onKeyDown={e => { if (e.key === 'Enter') search.flush() }}
      />
      <Select size="sm" radius="xl" aria-label="Сортування товарів у звіті" allowDeselect={false} value={sort}
        data={[{value:'profit',label:'Найбільший прибуток'}, {value:'lowest',label:'Найменший прибуток'},
          {value:'margin',label:'Найвища маржа'}, {value:'sales',label:'Найбільший оборот'}]}
        onChange={v => { search.flush(); setSort(v ?? 'profit'); setPage(1) }} />
    </div>}
    {query.status !== 'ready' ? <DashboardState kind={query.status} onRetry={query.reload} /> :
      !report?.available ? <p className="dash-rank-empty">Історичний звіт про валовий прибуток ще недоступний.</p> : <>
        {!picked && totals}
        {report.rows.length > 0 && <ol className="dash-profit-rows" data-selected={picked ? true : undefined}>
          {report.rows.map((p,i) => <li key={p.code}>
            {!picked && <div className="dash-profit-identity"><span className="dash-invoice-count">{(page-1)*25+i+1}</span>
              <div><strong>{p.name}</strong><small>Код {p.code}</small></div></div>}
            <div className="dash-profit-amount"><span>Валовий прибуток</span>
              <strong data-loss={p.profit < 0 || undefined}>{formatPrice(p.profit)}</strong></div>
            <dl className="dash-finance-chips">
              <div className="dash-revenue-chip"><dt>Оборот</dt><dd>{formatPrice(p.net)}</dd></div>
              <div><dt>Собівартість</dt><dd>{formatPrice(p.cost)}</dd></div>
              <div data-margin={p.margin ? (p.margin > 0 ? 'positive' : 'negative') : undefined}><dt>Маржа</dt><dd>{share(p.margin)}</dd></div>
              <div className="dash-turnover-share-chip"><dt><IconChartPie size={13} aria-hidden="true" />Частка обороту</dt><dd>{share(p.share)}</dd></div>
            </dl>
          </li>)}</ol>}
        {report.matches === 0 && <p className="dash-rank-empty">{picked ? 'Цього товару немає в архівному звіті про прибуток за цей період.' : 'За пошуком товарів немає.'}</p>}
        {picked && totals}
        {report.matches > 25 && <div className="dash-product-tools"><Pagination size="sm" siblings={0} total={Math.ceil(report.matches/25)} value={page} onChange={setPage} /></div>}
      </>}
  </>
}
