import { DocumentLink } from '@/shared/ui/DocumentLink'
import { Button, CloseButton, Group, Loader, SegmentedControl, TextInput } from '@mantine/core'
import { IconArrowUpRight, IconCalendarStats, IconChartBar, IconChartLine, IconCheckbox, IconCoins, IconFileInvoice, IconListCheck, IconRefresh, IconSearch, IconTable } from '@tabler/icons-react'
import { useMemo, useRef, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { searchRecords } from '@polivalko/shared/lib/searchEngine'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { ReportYears } from './ReportYears'
import { readBusiness } from '../api/businessAnalytics'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { dateRange } from '../lib/format'
import './annual-invoices.css'
import { AnalyticsChart } from './AnalyticsChart'
import { formatValue } from './BusinessForecast'

type Period = {
  documents: number
  lineDocuments: number
  discrepancies: number
  sales: number | null
  returns: number | null
  net: number | null
  lineNet: number | null
  difference: number | null
  cash: number | null
  cashDocuments: number
  cashDiscrepancies: number
  documentNet: number | null
  documentLineNet: number | null
}
type Issue = { id: string; number: string; day: string; header: number | null; lines: number | null; inRegister: boolean; reason: string; receipt?: boolean }
type Annual = {
  year: number
  through: string
  total: Period
  months: Period[]
  issues: Issue[]
  cashIssues?: Issue[]
}
const months = ['Січ', 'Лют', 'Бер', 'Кві', 'Тра', 'Чер', 'Лип', 'Сер', 'Вер', 'Жов', 'Лис', 'Гру']


const chartSeries = [
  { value: 'documentNet', label: 'Чистий обсяг продажів' },
  { value: 'sales', label: 'Видаткові накладні' },
  { value: 'cash', label: 'Касові чеки' },
  { value: 'returns', label: 'Сума повернень' },
] as const
const columns = ['Період', 'Документів', 'Накладні, грн', 'Касові чеки, грн', 'Сума повернень, грн', 'Чистий обсяг продажів, грн', 'Сума за товарами, грн', 'Розбіжність, грн', 'Із розбіжностями']

function PeriodRow({ name, period }: { name: string; period: Period }) {
  const difference = period.documentNet == null || period.documentLineNet == null ? null : period.documentLineNet - period.documentNet
  return <tr>
    <th scope="row">{name}</th>
    {[period.documents + period.cashDocuments, period.sales, period.cash, period.returns, period.documentNet, period.documentLineNet,
      difference, period.discrepancies + period.cashDiscrepancies].map((value, i) => <td key={columns[i + 1]}>{formatValue(value)}</td>)}
  </tr>
}

export function AnnualInvoices() {
  return <ReportYears report="invoices">{(year, years) => <InvoiceReport year={year} years={years} />}</ReportYears>
}

function InvoiceReport({ year, years }: { year: number; years: number[] }) {
  const [params, setParams] = useSearchParams()
  const request = new URLSearchParams({ year: String(year) })
  if (params.get('supplier')) request.set('supplier', params.get('supplier')!)
  const [series, setSeries] = useState<(typeof chartSeries)[number]['value']>('documentNet')
  const [issueSearch, setIssueSearch] = useState('')
  const [issueKind, setIssueKind] = useState<'all' | 'invoices' | 'receipts'>('all')
  const forceRefresh = useRef(false)
  const result = useApiQuery(
    'invoices-' + request,
    (signal) => {
      const refreshFlag = forceRefresh.current ? '&refresh=1' : ''
      forceRefresh.current = false
      return readBusiness<Annual>('documents', request.toString() + refreshFlag, signal)
    },
    { staleTime: 180_000 },
  )
  const failed = result.status === 'error' || result.status === 'forbidden'
  const report = failed ? undefined : result.data
  const total = report?.total
  const count = total ? total.documents + total.cashDocuments : 0
  const issues = total ? total.discrepancies + total.cashDiscrepancies : 0
  const cashIssues = useMemo(() => report?.cashIssues ?? [], [report?.cashIssues])
  const listed = useMemo(() => (report ? [...report.issues, ...cashIssues] : []), [cashIssues, report])
  const filteredIssues = useMemo(() => {
    const byKind =
      issueKind === 'all'
        ? listed
        : issueKind === 'receipts'
          ? listed.filter((item) => Boolean(item.receipt))
          : listed.filter((item) => !item.receipt)
    if (!issueSearch.trim()) return byKind
    return searchRecords(byKind, issueSearch, {
      fields: [
        { name: 'number', weight: 10, isCode: true, value: (item) => item.number },
        { name: 'reason', weight: 8, value: (item) => item.reason },
        { name: 'day', weight: 6, isCode: true, value: (item) => item.day },
        { name: 'kind', weight: 4, value: (item) => (item.receipt ? 'Касовий чек' : 'Накладна') },
      ],
    }).map((hit) => hit.item)
  }, [issueKind, issueSearch, listed])
  const empty = total && !count && !total.lineDocuments
  const end = report?.through ?? `${year}-12-31`
  const partial = end < `${year}-12-31`

  return (
    <div className="annual-invoices">
      <div className="annual-top-row">
        <section className="pa-card annual-toolbar" aria-labelledby="annual-title">
          <div className="annual-toolbar-head">
            <h2 id="annual-title"><MetricLabel icon={IconFileInvoice}>Звірка продажів</MetricLabel></h2>
            <div className="annual-controls">
              <label>Рік <select value={year} onChange={(event) => setParams({ tab: 'invoices', year: event.currentTarget.value }, { replace: true })}>
                {years.map(value => <option key={value}>{value}</option>)}
              </select></label>
              <Button size="xs" variant="default" leftSection={<IconRefresh size={14} />} disabled={result.isFetching} onClick={() => { forceRefresh.current = true; result.reload() }}>Звірити</Button>
            </div>
          </div>
          <p className="annual-status" role={failed ? 'alert' : 'status'}>
            {result.isFetching ? <><Loader size={13} />Звіряємо документи за {year} рік…</> :
              failed ? (result.problem?.title ?? 'Не вдалося завантажити документи продажу.') :
              empty ? 'За цей рік проведених документів продажу не знайдено.' :
              issues ? `Документів для перевірки — ${formatValue(issues)}.` :
              <><IconCheckbox size={15} />Суми збігаються{report && partial ? ` · ${dateRange(`${year}-01-01`, end)}` : ''}</>}
          </p>
        </section>
        {report && total && !empty && (
          <div className="ba-overview-metrics annual-metrics">
            <div className="pa-card"><MetricLabel icon={IconCoins}>Чистий обсяг продажів</MetricLabel><strong>{formatValue(total.documentNet)}{total.documentNet != null && <small>₴</small>}</strong></div>
            <div className="pa-card"><MetricLabel icon={IconCalendarStats}>Документів за період</MetricLabel><strong>{formatValue(count)}</strong></div>
            <div className="pa-card"><MetricLabel icon={IconListCheck}>Із розбіжностями</MetricLabel><strong>{formatValue(issues)}</strong></div>
          </div>
        )}
      </div>
      {report && total && !empty && <>
        <section className="pa-card annual-chart">
          <header><h3><MetricLabel icon={IconChartLine}>Оборот за місяцями</MetricLabel></h3>
            <SegmentedControl aria-label="Показник графіка" value={series} onChange={setSeries} data={[...chartSeries]} />
          </header>
          <AnalyticsChart label="Оборот за документами, грн" variant="bars" format={(v) => `${formatValue(v)} ₴`}
            points={report.months.map((period, i) => ({ axisLabel: months[i], label: months[i] + ' ' + year, value: period[series] }))} />
        </section>
        <section className="pa-card">
          <header><h3><MetricLabel icon={IconTable}>Звірка за місяцями</MetricLabel></h3>
            <details className="annual-method"><summary>Як рахуємо</summary><p>Суми документів у гривнях звіряються із сумою їхніх товарних рядків. Чек, пов’язаний із проведеною видатковою накладною, враховується один раз. Сума повернень зменшує чистий обсяг продажів.</p></details>
          </header>
          <div className="annual-scroll" role="region" aria-label="Звірка за місяцями" tabIndex={0}><table>
            <thead><tr>{columns.map(h => <th key={h} scope="col">{h}</th>)}</tr></thead>
            <tbody>{report.months.map((period, i) => <PeriodRow key={i} period={period} name={months[i]} />)}</tbody>
            <tfoot><PeriodRow period={total} name={partial ? 'Від початку року' : 'За рік'} /></tfoot>
          </table></div>
        </section>
        {(listed.length > 0 || total.cashDiscrepancies > 0) && <section className="pa-card">
          <header>
            <h3><MetricLabel icon={IconChartBar}>Документи для перевірки</MetricLabel></h3>
            <span>{listed.length < issues ? `Показано ${formatValue(filteredIssues.length)} із ${formatValue(listed.length)} у списку (усього ${formatValue(issues)})` : `Показано ${formatValue(filteredIssues.length)} із ${formatValue(issues)}`}</span>
          </header>
          {/* The list holds at most 50 invoices or returns and 50 receipts; the counts above cover all of them. */}
          {total.cashDiscrepancies > cashIssues.length && <p>Касових чеків із розбіжностями — {formatValue(total.cashDiscrepancies)}{cashIssues.length > 0 ? `; у списку перші ${cashIssues.length}` : '; у списку їх немає'}.</p>}
          {listed.length > 0 && <>
            <Group gap="xs" wrap="wrap" px="sm" pb="xs">
              <TextInput
                size="xs"
                radius="xl"
                style={{ flex: '1 1 220px' }}
                aria-label="Пошук документів для перевірки"
                placeholder="Номер, дата або причина розбіжності…"
                leftSection={<IconSearch size={14} />}
                rightSection={issueSearch ? <CloseButton size="xs" aria-label="Очистити пошук" onClick={() => setIssueSearch('')} /> : null}
                value={issueSearch}
                onChange={(e) => setIssueSearch(e.currentTarget.value)}
              />
              {cashIssues.length > 0 && (
                <SegmentedControl
                  size="xs"
                  aria-label="Тип документів із розбіжностями"
                  value={issueKind}
                  onChange={(v) => setIssueKind(v === 'receipts' ? 'receipts' : v === 'invoices' ? 'invoices' : 'all')}
                  data={[
                    { value: 'all', label: 'Усі' },
                    { value: 'invoices', label: 'Накладні' },
                    { value: 'receipts', label: 'Чеки' },
                  ]}
                />
              )}
              {(issueSearch || issueKind !== 'all') && (
                <Button size="xs" variant="subtle" radius="xl" onClick={() => { setIssueSearch(''); setIssueKind('all') }}>
                  Скинути
                </Button>
              )}
            </Group>
            {filteredIssues.length > 0 ? <ul className="annual-issues">{filteredIssues.map(item => <li key={item.id}>
              <div>{item.inRegister ? <Button component={DocumentLink} id={item.id} size="xs" variant="default" rightSection={<IconArrowUpRight size={14} />}>{item.number}</Button> : <strong>{item.number}</strong>}
                {item.receipt && <span>Касовий чек</span>}<time dateTime={item.day}>{item.day}</time></div>
              <div><span>Сума документа: <b>{formatValue(item.header)} грн</b></span><span>Сума за товарами: <b>{formatValue(item.lines)} грн</b></span></div>
              <p>{item.reason}</p>
            </li>)}</ul> : <p role="status">За цим пошуком документів із розбіжностями не знайдено.</p>}
          </>}
        </section>}
      </>}
    </div>
  )
}
