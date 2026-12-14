import { SegmentedControl } from '@mantine/core'
import { IconChartBar, IconChevronRight, IconClock, IconTable } from '@tabler/icons-react'
import { memo, useCallback, useMemo, useState } from 'react'
import { formatPrice } from '@polivalko/shared/lib/format'
import { AnalyticsChart, type ChartPoint } from '@/shared/ui/AnalyticsChart'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { moneyAmount, moneyAmountOrNull, type SalesReport } from '../api/reportsApi'
import {
  comparisonShortLabel,
  formatDayFull,
  formatDayLong,
  formatDayShort,
  formatDayWithWeekday,
  formatHourLabel,
  formatSignedCount,
  formatSignedMoney,
  numberFormat,
} from '../lib/reportPeriod'
import { ReportDelta } from './ReportDelta'

type DayChartMetric = 'revenue' | 'orders' | 'avg'
type HourChartMetric = 'revenue' | 'orders'

type ReportTrendSectionProps = {
  report: SalesReport
  onSelectDay: (isoDay: string) => void
}

const DAY_METRIC_OPTIONS = [
  { value: 'revenue', label: 'Оборот' },
  { value: 'orders', label: 'Продажі' },
  { value: 'avg', label: 'Середній чек' },
]

const HOUR_METRIC_OPTIONS = [
  { value: 'revenue', label: 'Оборот' },
  { value: 'orders', label: 'Продажі' },
]

export const ReportTrendSection = memo(function ReportTrendSection({ report, onSelectDay }: ReportTrendSectionProps) {
  const singleDay = report.from === report.to
  if (singleDay) {
    return <SingleDayView report={report} />
  }
  return <MultiDayView report={report} onSelectDay={onSelectDay} />
})

const SingleDaySummaryTable = memo(function SingleDaySummaryTable({
  report,
  comparing,
  priorLabel,
}: {
  report: SalesReport
  comparing: boolean
  priorLabel: string
}) {
  const cur = report.current
  const prev = report.previous
  const summaryRows: {
    key: string
    label: string
    kind: 'money' | 'count'
    current: number
    previous: number | null
    inverse?: boolean
  }[] = useMemo(
    () => [
      { key: 'net', label: 'Чистий оборот', kind: 'money', current: moneyAmount(cur.netRevenue), previous: prev ? moneyAmount(prev.netRevenue) : null },
      { key: 'gross', label: 'Оборот до повернень', kind: 'money', current: moneyAmount(cur.grossRevenue), previous: prev ? moneyAmount(prev.grossRevenue) : null },
      { key: 'refunds', label: 'Повернення покупців', kind: 'money', current: moneyAmount(cur.refunds), previous: prev ? moneyAmount(prev.refunds) : null, inverse: true },
      { key: 'orders', label: 'Кількість продажів', kind: 'count', current: cur.orders, previous: prev ? prev.orders : null },
      { key: 'avg', label: 'Середній чек', kind: 'money', current: moneyAmount(cur.averageCheck), previous: prev ? moneyAmount(prev.averageCheck) : null },
      { key: 'items', label: 'Продано товарів (од., після повернень)', kind: 'count', current: cur.itemsSold, previous: prev ? prev.itemsSold : null },
      { key: 'customers', label: 'Покупці (оцінка)', kind: 'count', current: cur.uniqueCustomers, previous: prev ? prev.uniqueCustomers : null },
      { key: 'discounts', label: 'Знижки на касі', kind: 'money', current: moneyAmount(cur.discounts), previous: prev ? moneyAmount(prev.discounts) : null, inverse: true },
      { key: 'cancelled', label: 'Скасовано на сайті', kind: 'count', current: cur.cancelledOrders, previous: prev ? prev.cancelledOrders : null, inverse: true },
    ],
    [cur, prev],
  )

  return (
    <section className="rep-card">
      <header className="rep-card-head">
        <h2 className="rep-card-title">
          <MetricLabel icon={IconTable}>{comparing ? 'Порівняння показників дня' : 'Показники дня'}</MetricLabel>
        </h2>
        <span className="rep-muted">{formatDayFull(report.from)}</span>
      </header>
      <div className="rep-card-body is-flush">
        <div className="rep-table-scroll">
          <table className="rep-table rep-compare-table">
            <thead>
              <tr>
                <th scope="col">Показник</th>
                <th scope="col" className="is-num">Обраний день</th>
                {comparing ? <th scope="col" className="is-num">{priorLabel}</th> : null}
                {comparing ? <th scope="col" className="is-num">Різниця</th> : null}
                {comparing ? <th scope="col" className="is-num">%</th> : null}
              </tr>
            </thead>
            <tbody>
              {summaryRows.map((row) => {
                const fmt = row.kind === 'money' ? formatPrice : (v: number) => numberFormat.format(v)
                const diff = row.previous != null ? row.current - row.previous : null
                return (
                  <tr key={row.key}>
                    <td>{row.label}</td>
                    <td className="is-num is-strong">{fmt(row.current)}</td>
                    {comparing ? (
                      <td className="is-num rep-cell-muted">
                        {row.previous != null ? fmt(row.previous) : '—'}
                      </td>
                    ) : null}
                    {comparing ? (
                      <td className="is-num">
                        {diff != null ? (
                          <span className="rep-cell-diff">
                            {row.kind === 'money' ? formatSignedMoney(diff) : formatSignedCount(diff)}
                          </span>
                        ) : '—'}
                      </td>
                    ) : null}
                    {comparing ? (
                      <td className="is-num">
                        <ReportDelta
                          current={row.current}
                          previous={row.previous}
                          inverse={row.inverse}
                          kind={row.kind}
                          compact
                        />
                      </td>
                    ) : null}
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      </div>
    </section>
  )
})

function SingleDayView({ report }: { report: SalesReport }) {
  const [metric, setMetric] = useState<HourChartMetric>('revenue')
  const comparing = report.compare !== 'none' && report.previous !== null
  const priorLabel = comparisonShortLabel(report.compare, true)

  const formatMetric = useCallback(
    (value: number) => (metric === 'revenue' ? formatPrice(value) : numberFormat.format(Math.round(value))),
    [metric],
  )

  const points: ChartPoint[] = useMemo(
    () =>
      report.byHour.map((row) => {
        const label = formatHourLabel(row.hour)
        const value = metric === 'revenue' ? moneyAmount(row.netRevenue) : row.orders
        const previous = comparing
          ? metric === 'revenue'
            ? moneyAmountOrNull(row.compareNetRevenue)
            : row.compareOrders
          : undefined
        return {
          label,
          axisLabel: label,
          value,
          ...(comparing ? { previous } : {}),
        }
      }),
    [comparing, metric, report.byHour],
  )

  const hasHourlyActivity = useMemo(
    () => points.some((p) => (p.value ?? 0) !== 0 || (p.previous ?? 0) !== 0),
    [points],
  )

  return (
    <div className="rep-trend-grid is-single">
      <section className="rep-card">
        <header className="rep-card-head">
          <div className="rep-card-title-wrap">
            <h2 className="rep-card-title">
              <MetricLabel
                icon={IconClock}
                hint={report.includesAccounting ? 'Документи без точного часу проведення відображаються о 00:00.' : undefined}
              >
                {metric === 'revenue' ? 'Чистий оборот за годинами' : 'Продажі за годинами'}
              </MetricLabel>
            </h2>
            {comparing ? (
              <p className="rep-card-legend">
                <span><i className="rep-swatch is-current" />{formatDayShort(report.from)}</span>
                <span><i className="rep-swatch is-previous" />{report.compareFrom ? formatDayShort(report.compareFrom) : priorLabel}</span>
              </p>
            ) : null}
          </div>
          <SegmentedControl
            size="xs"
            aria-label="Показник погодинного графіка"
            data={HOUR_METRIC_OPTIONS}
            value={metric}
            onChange={(value) => setMetric(value === 'orders' ? 'orders' : 'revenue')}
          />
        </header>
        <div className="rep-card-body">
          {hasHourlyActivity ? (
            <AnalyticsChart
              label={metric === 'revenue' ? 'Чистий оборот за годинами у гривнях' : 'Кількість продажів за годинами'}
              points={points}
              format={formatMetric}
              variant="bars"
              previousLabel={priorLabel}
            />
          ) : (
            <p className="rep-empty-note">За {formatDayLong(report.from)} продажів немає.</p>
          )}
        </div>
      </section>

      <SingleDaySummaryTable report={report} comparing={comparing} priorLabel={priorLabel} />
    </div>
  )
}

const MultiDayTable = memo(function MultiDayTable({
  report,
  comparing,
  priorLabel,
  onSelectDay,
}: {
  report: SalesReport
  comparing: boolean
  priorLabel: string
  onSelectDay: (isoDay: string) => void
}) {
  const showPos = report.includesAccounting && (report.channel === 'all' || report.channel === 'pos')
  const showOnline = report.channel === 'all' || report.channel === 'online'
  const { rows, totals, showWholesale } = useMemo(() => {
    let hasWholesale = report.channel === 'wholesale'
    let orders = 0
    let onlineRevenue = 0
    let posRevenue = 0
    let wholesaleRevenue = 0
    let refunds = 0
    let netRevenue = 0
    for (const day of report.byDay) {
      const ws = moneyAmount(day.wholesaleRevenue)
      if (ws !== 0 || day.wholesaleOrders > 0) hasWholesale = true
      orders += day.orders
      onlineRevenue += moneyAmount(day.onlineRevenue)
      posRevenue += moneyAmount(day.posRevenue)
      wholesaleRevenue += ws
      refunds += moneyAmount(day.refunds)
      netRevenue += moneyAmount(day.netRevenue)
    }
    return {
      rows: [...report.byDay].reverse(),
      totals: { orders, onlineRevenue, posRevenue, wholesaleRevenue, refunds, netRevenue },
      showWholesale: report.includesAccounting && hasWholesale,
    }
  }, [report.byDay, report.channel, report.includesAccounting])

  return (
    <section className="rep-card">
      <header className="rep-card-head">
        <h2 className="rep-card-title">
          <MetricLabel
            icon={IconTable}
            hint="Суми за каналами вже вказано за вирахуванням повернень. Натисніть на день, щоб відкрити погодинний звіт."
          >
            Деталізація за днями
          </MetricLabel>
        </h2>
        <span className="rep-muted">Суми за каналами вже за вирахуванням повернень · натисніть на день для годин</span>
      </header>
      <div className="rep-card-body is-flush">
        <div className="rep-table-scroll">
          <table className="rep-table rep-daily-table">
            <thead>
              <tr>
                <th scope="col">День</th>
                <th scope="col" className="is-num">Продажі</th>
                <th scope="col" className="is-num">Чистий оборот</th>
                <th scope="col" className="is-num">Повернення</th>
                {showOnline ? <th scope="col" className="is-num">Онлайн</th> : null}
                {showPos ? <th scope="col" className="is-num">Каса</th> : null}
                {showWholesale ? <th scope="col" className="is-num">Накладні</th> : null}
                <th scope="col" className="is-num">Середній чек</th>
                {comparing ? <th scope="col" className="is-num">{priorLabel} (оборот)</th> : null}
              </tr>
            </thead>
            <tbody>
              {rows.map((day) => {
                const net = moneyAmount(day.netRevenue)
                const compareNet = moneyAmountOrNull(day.compareNetRevenue)
                const refunds = moneyAmount(day.refunds)
                return (
                  <tr key={day.date} className="rep-clickable-row" onClick={() => onSelectDay(day.date)}>
                    <td>
                      <button
                        type="button"
                        className="rep-day-link"
                        title={`Відкрити звіт за ${formatDayLong(day.date)}`}
                        onClick={(event) => {
                          event.stopPropagation()
                          onSelectDay(day.date)
                        }}
                      >
                        <span>{formatDayWithWeekday(day.date)}</span>
                        <IconChevronRight size={14} stroke={1.8} aria-hidden="true" />
                      </button>
                    </td>
                    <td className="is-num">{numberFormat.format(day.orders)}</td>
                    <td className="is-num is-strong">{formatPrice(net)}</td>
                    <td className={`is-num${refunds > 0 ? ' is-warn' : ' rep-cell-muted'}`}>
                      {refunds > 0 ? formatPrice(refunds) : '—'}
                    </td>
                    {showOnline ? <td className="is-num">{formatPrice(moneyAmount(day.onlineRevenue))}</td> : null}
                    {showPos ? <td className="is-num">{formatPrice(moneyAmount(day.posRevenue))}</td> : null}
                    {showWholesale ? <td className="is-num">{formatPrice(moneyAmount(day.wholesaleRevenue))}</td> : null}
                    <td className="is-num">{day.orders > 0 ? formatPrice(moneyAmount(day.averageCheck)) : '—'}</td>
                    {comparing ? (
                      <td className="is-num">
                        <div className="rep-cell-delta">
                          {compareNet != null ? (
                            <span className="rep-cell-muted">{formatPrice(compareNet)}</span>
                          ) : null}
                          <ReportDelta current={net} previous={compareNet} kind="money" compact />
                        </div>
                      </td>
                    ) : null}
                  </tr>
                )
              })}
            </tbody>
            <tfoot>
              <tr>
                <th scope="row">Разом за період</th>
                <td className="is-num is-strong">{numberFormat.format(totals.orders)}</td>
                <td className="is-num is-strong">{formatPrice(totals.netRevenue)}</td>
                <td className="is-num is-strong">{totals.refunds > 0 ? formatPrice(totals.refunds) : '—'}</td>
                {showOnline ? <td className="is-num is-strong">{formatPrice(totals.onlineRevenue)}</td> : null}
                {showPos ? <td className="is-num is-strong">{formatPrice(totals.posRevenue)}</td> : null}
                {showWholesale ? <td className="is-num is-strong">{formatPrice(totals.wholesaleRevenue)}</td> : null}
                <td className="is-num is-strong">{formatPrice(moneyAmount(report.current.averageCheck))}</td>
                {comparing ? (
                  <td className="is-num">
                    <div className="rep-cell-delta">
                      {report.previous ? (
                        <span className="rep-cell-muted">{formatPrice(moneyAmount(report.previous.netRevenue))}</span>
                      ) : null}
                      <ReportDelta
                        current={moneyAmount(report.current.netRevenue)}
                        previous={report.previous ? moneyAmount(report.previous.netRevenue) : null}
                        kind="money"
                        compact
                      />
                    </div>
                  </td>
                ) : null}
              </tr>
            </tfoot>
          </table>
        </div>
      </div>
    </section>
  )
})

function MultiDayView({ report, onSelectDay }: { report: SalesReport; onSelectDay: (isoDay: string) => void }) {
  const [metric, setMetric] = useState<DayChartMetric>('revenue')
  const comparing = report.compare !== 'none' && report.previous !== null
  const priorLabel = comparisonShortLabel(report.compare, false)

  const formatMetric = useCallback(
    (value: number) => (metric === 'orders' ? numberFormat.format(Math.round(value)) : formatPrice(value)),
    [metric],
  )

  const points: ChartPoint[] = useMemo(
    () =>
      report.byDay.map((day) => {
        const value =
          metric === 'revenue'
            ? moneyAmount(day.netRevenue)
            : metric === 'orders'
              ? day.orders
              : moneyAmount(day.averageCheck)

        const previous = comparing
          ? metric === 'revenue'
            ? moneyAmountOrNull(day.compareNetRevenue)
            : metric === 'orders'
              ? day.compareOrders
              : moneyAmountOrNull(day.compareAverageCheck)
          : undefined

        const label = day.compareDate
          ? `${formatDayWithWeekday(day.date)} (проти ${formatDayShort(day.compareDate)})`
          : formatDayWithWeekday(day.date)

        return {
          label,
          axisLabel: formatDayShort(day.date),
          value,
          ...(comparing ? { previous } : {}),
        }
      }),
    [comparing, metric, report.byDay],
  )

  const hasChartData = useMemo(
    () => points.some((p) => (p.value ?? 0) !== 0 || (p.previous ?? 0) !== 0),
    [points],
  )

  return (
    <div className="rep-trend-stack">
      <section className="rep-card">
        <header className="rep-card-head">
          <div className="rep-card-title-wrap">
            <h2 className="rep-card-title">
              <MetricLabel icon={IconChartBar}>
                {metric === 'revenue'
                  ? 'Чистий оборот за днями'
                  : metric === 'orders'
                    ? 'Продажі за днями'
                    : 'Середній чек за днями'}
              </MetricLabel>
            </h2>
            {comparing ? (
              <p className="rep-card-legend">
                <span><i className="rep-swatch is-current" />Обраний період</span>
                <span><i className="rep-swatch is-previous" />{priorLabel}</span>
              </p>
            ) : null}
          </div>
          <SegmentedControl
            size="xs"
            aria-label="Показник денного графіка"
            data={DAY_METRIC_OPTIONS}
            value={metric}
            onChange={(value) => setMetric(value as DayChartMetric)}
          />
        </header>
        <div className="rep-card-body">
          {hasChartData ? (
            <AnalyticsChart
              label="Динаміка продажів за днями"
              points={points}
              format={formatMetric}
              variant="bars"
              previousLabel={priorLabel}
            />
          ) : (
            <p className="rep-empty-note">За обраний період продажів немає.</p>
          )}
        </div>
      </section>

      <MultiDayTable report={report} comparing={comparing} priorLabel={priorLabel} onSelectDay={onSelectDay} />
    </div>
  )
}
