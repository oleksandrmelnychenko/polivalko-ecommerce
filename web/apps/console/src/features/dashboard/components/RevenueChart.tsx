import { memo, useMemo, useState, type KeyboardEvent } from 'react'
import { formatPrice, plural } from '@polivalko/shared/lib/format'
import { useElementClientWidth } from '@/shared/ui/data-table/useElementClientWidth'
import type { CompareMode } from '../api/dashboardApi'
import { alignCompareDays, asDate, barPath, compact, delta, kyivTodayIso, longDate, niceMax, shortDate, shortDayMonthYear, type Metric } from '../lib/insights'

const HEIGHT = 166
const PAD = { top: 22, right: 8, bottom: 24, left: 66 }
const PLOT_H = HEIGHT - PAD.top - PAD.bottom

export type ChartDay = { date: string; count: number; amount: number }

const RevenueChartTable = memo(function RevenueChartTable({
  tableRows,
  documents,
  amountLabel,
  hasCompare,
  metric,
}: {
  tableRows: { day: ChartDay | null; compare: ChartDay | null }[]
  documents: boolean
  amountLabel: string
  hasCompare: boolean
  metric: Metric
}) {
  const reversedRows = useMemo(() => [...tableRows].reverse(), [tableRows])
  return (
    <details className="dash-chart-table">
      <summary>Таблиця за днями ({tableRows.length})</summary>
      <div className="dash-chart-table-scroll">
        <table>
          <thead>
            <tr>
              <th scope="col">День</th>
              <th scope="col" className="is-num">
                {documents ? 'Продажів' : 'Замовлень'}
              </th>
              <th scope="col" className="is-num">
                {amountLabel}
              </th>
              {hasCompare ? (
                <>
                  <th scope="col">Дата порівняння</th>
                  <th scope="col" className="is-num">
                    {metric === 'revenue' ? 'Сума порівняння' : documents ? 'Продажів у порівнянні' : 'Замовлень у порівнянні'}
                  </th>
                  <th scope="col" className="is-num">
                    Зміна
                  </th>
                </>
              ) : null}
            </tr>
          </thead>
          <tbody>
            {reversedRows.map(({ day: d, compare: cmp }) => {
              const diff = d && cmp ? delta(metric === 'revenue' ? d.amount : d.count, metric === 'revenue' ? cmp.amount : cmp.count) : null
              const rowKey = `${d?.date ?? 'none'}|${cmp?.date ?? 'none'}`
              return (
                <tr key={rowKey}>
                  <td>{d ? shortDayMonthYear(d.date) : '—'}</td>
                  <td className="is-num">{d ? d.count.toLocaleString('uk-UA') : '—'}</td>
                  <td className="is-num">
                    {d ? <span className="money">{formatPrice(d.amount)}</span> : '—'}
                  </td>
                  {hasCompare ? (
                    <>
                      <td>{cmp ? shortDayMonthYear(cmp.date) : '—'}</td>
                      <td className="is-num">
                        {cmp ? (
                          metric === 'revenue' ? (
                            <span className="money">{formatPrice(cmp.amount)}</span>
                          ) : (
                            cmp.count.toLocaleString('uk-UA')
                          )
                        ) : (
                          '—'
                        )}
                      </td>
                      <td className={`is-num ${diff && diff.kind !== 'flat' ? (diff.good ? 'is-good-text' : 'is-bad-text') : ''}`}>
                        {diff ? diff.label : '—'}
                      </td>
                    </>
                  ) : null}
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>
    </details>
  )
})

export const RevenueChart = memo(function RevenueChart({
  days,
  compareDays,
  compareMode,
  primaryLabel = 'Обраний період',
  compareLabel,
  metric,
  documents = false,
}: {
  days: ChartDay[]
  compareDays?: ChartDay[]
  compareMode?: CompareMode
  primaryLabel?: string
  compareLabel?: string
  metric: Metric
  documents?: boolean
}) {
  const [box, setBox] = useState<HTMLDivElement | null>(null)
  const width = useElementClientWidth(box)
  const [active, setActive] = useState<number | null>(null)

  const amountLabel = documents ? 'Чистий обсяг продажів' : 'Оборот сайту'
  const countLabel = documents ? 'Кількість продажів' : 'Замовлення'

  const series = useMemo(() => {
    const readVal = (d: ChartDay) => (metric === 'revenue' ? d.amount : d.count)
    const values = days.map(readVal)
    const hasCompare = Boolean(compareDays && compareDays.length > 0)
    const { aligned: alignedCompare, tableRows } = alignCompareDays(days, compareDays, compareMode)
    const cmpValues = hasCompare ? days.map((_, i) => (alignedCompare[i] ? readVal(alignedCompare[i]!) : 0)) : []
    let peak = 0
    let trough = 0
    let mainPeak = 0
    let peakIndex = -1
    let total = 0
    for (let i = 0; i < values.length; i++) {
      const v = values[i]
      total += v
      if (v > peak) peak = v
      if (v < trough) trough = v
      if (v >= mainPeak && v > 0) {
        mainPeak = v
        peakIndex = i
      }
    }
    for (let i = 0; i < cmpValues.length; i++) {
      const cv = cmpValues[i]
      if (cv > peak) peak = cv
      if (cv < trough) trough = cv
    }
    const compareTotal = hasCompare ? compareDays!.reduce((s, d) => s + readVal(d), 0) : 0
    const hasValues = peak > 0 || trough < 0
    const top = peak > 0 ? niceMax(peak) : 0
    const bottom = trough < 0 ? -niceMax(-trough) : 0
    const ticks = [0, 0.25, 0.5, 0.75, 1].map((t) => bottom + t * (top - bottom))
    const lengthMismatch = hasCompare && compareDays!.length !== days.length
    const todayIso = kyivTodayIso()
    return {
      values,
      hasCompare,
      alignedCompare,
      tableRows,
      cmpValues,
      total,
      compareTotal,
      hasValues,
      top,
      bottom,
      ticks,
      mainPeak,
      peakIndex,
      lengthMismatch,
      todayIso,
    }
  }, [compareDays, compareMode, days, metric])

  const layout = useMemo(() => {
    const plotW = Math.max(width - PAD.left - PAD.right, 0)
    const band = days.length ? plotW / days.length : 0
    const usePairedBars = series.hasCompare && days.length <= 45
    const barW = usePairedBars
      ? Math.max(Math.min(14, (band - 3) / 2, band * 0.4), 1.5)
      : Math.max(Math.min(20, band - 2, band * 0.72), 1.5)
    const span = series.top - series.bottom || 1
    const yOf = (v: number) => PAD.top + (PLOT_H * (series.top - v)) / span
    const yZero = yOf(0)
    const labelEvery = Math.ceil(days.length / Math.max(Math.floor(plotW / 76), 1))

    let compareLinePath = ''
    if (series.hasCompare && !usePairedBars && width > 0) {
      const parts: string[] = []
      let segmentStarted = false
      for (let i = 0; i < days.length; i++) {
        const c = series.alignedCompare[i]
        if (!c) {
          segmentStarted = false
          continue
        }
        const cx = PAD.left + i * band + band / 2
        const cy = yOf(series.cmpValues[i])
        parts.push(`${segmentStarted ? 'L' : 'M'}${cx.toFixed(1)},${cy.toFixed(1)}`)
        segmentStarted = true
      }
      compareLinePath = parts.join(' ')
    }

    const bars = days.map((d, i) => {
      const v = series.values[i]
      const cv = series.hasCompare ? series.cmpValues[i] : 0
      const slotCenter = PAD.left + i * band + band / 2
      const h = v === 0 ? 0 : Math.max(Math.abs(yZero - yOf(v)), 2)
      const ch = cv === 0 ? 0 : Math.max(Math.abs(yZero - yOf(cv)), 2)
      const primaryX = usePairedBars ? slotCenter + 0.75 : slotCenter - barW / 2
      const compareX = slotCenter - barW - 0.75
      return {
        date: d.date,
        hitX: PAD.left + i * band,
        primaryPath: h > 0 ? barPath(primaryX, v < 0 ? yZero : yZero - h, barW, h) : '',
        comparePath: usePairedBars && ch > 0 ? barPath(compareX, cv < 0 ? yZero : yZero - ch, barW, ch) : '',
      }
    })

    const axisLabels: { date: string; x: number; anchor: 'end' | 'middle'; text: string }[] = []
    for (let i = 0; i < days.length; i++) {
      if ((days.length - 1 - i) % labelEvery === 0) {
        const d = days[i]
        axisLabels.push({
          date: d.date,
          x: PAD.left + i * band + band / 2,
          anchor: i === days.length - 1 ? 'end' : 'middle',
          text: !documents && i === days.length - 1 && d.date === series.todayIso ? 'сьогодні' : shortDate.format(asDate(d.date)),
        })
      }
    }

    return { plotW, band, yZero, span, compareLinePath, bars, axisLabels }
  }, [days, documents, series, width])

  const y = (v: number) => PAD.top + (PLOT_H * (series.top - v)) / layout.span
  const format = (v: number) => (metric === 'revenue' ? formatPrice(v) : v.toLocaleString('uk-UA'))
  const tick = (v: number) => (metric === 'revenue' ? (v === 0 ? '0' : compact.format(v)) : Number.isInteger(v) ? String(v) : '')

  function onKey(event: KeyboardEvent) {
    if (!days.length) return
    const step = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0
    if (event.key === 'Home' || event.key === 'End') {
      event.preventDefault()
      setActive(event.key === 'Home' ? 0 : days.length - 1)
    } else if (step) {
      event.preventDefault()
      setActive((a) => Math.min(Math.max((a ?? days.length - 1) + step, 0), days.length - 1))
    }
  }

  const current = active !== null ? days[active] : null
  const currentCompare = active !== null && series.hasCompare ? series.alignedCompare[active] ?? null : null

  return (
    <div className="dash-chart" ref={setBox}>
      {series.hasCompare && (
        <div className="dash-chart-legend" aria-label="Легенда порівняння">
          <span className="dash-chart-legend-item">
            <i className="is-primary" />
            {primaryLabel} · <b>{format(series.total)}</b>
          </span>
          <span className="dash-chart-legend-item">
            <i className="is-compare" />
            {compareLabel || 'Порівняння'} · <b>{format(series.compareTotal)}</b>
            {series.lengthMismatch ? <span className="dash-chart-legend-note">({compareDays!.length} дн. проти {days.length} дн.)</span> : null}
          </span>
        </div>
      )}
      {width > 0 && series.hasValues ? (
        <svg
          width={width}
          height={HEIGHT}
          role="group"
          tabIndex={0}
          aria-label={`${metric === 'revenue' ? amountLabel : countLabel} за днями, разом ${format(series.total)}. Стрілки ліворуч і праворуч перемикають дні.`}
          onKeyDown={onKey}
          onFocus={() => setActive((a) => a ?? days.length - 1)}
          onBlur={() => setActive(null)}
          onPointerLeave={() => setActive(null)}
        >
          <g className="dash-chart-grid dash-chart-axis">
            {series.ticks.map((t) => (
              <g key={t}>
                {t !== 0 ? <line x1={PAD.left} x2={width - PAD.right} y1={y(t)} y2={y(t)} /> : null}
                <text className={metric === 'revenue' ? 'money' : undefined} x={PAD.left - 8} y={y(t)} dy="0.32em" textAnchor="end">
                  {tick(t)}
                </text>
              </g>
            ))}
          </g>
          <line className="dash-chart-base" x1={PAD.left} x2={width - PAD.right} y1={layout.yZero} y2={layout.yZero} />
          {layout.bars.map((bar, i) => (
            <g key={bar.date} className={`dash-chart-col${active === i ? ' is-active' : ''}`} onPointerEnter={() => setActive(i)}>
              <rect className="dash-chart-hit" x={bar.hitX} y={PAD.top} width={layout.band} height={PLOT_H} />
              {bar.comparePath ? <path className="dash-chart-bar-cmp" d={bar.comparePath} /> : null}
              {bar.primaryPath ? <path className="dash-chart-bar" d={bar.primaryPath} /> : null}
            </g>
          ))}
          {layout.compareLinePath ? <path className="dash-chart-line-cmp" d={layout.compareLinePath} fill="none" /> : null}
          {series.peakIndex >= 0 && active === null ? (
            <text
              className={`dash-chart-label${metric === 'revenue' ? ' money' : ''}`}
              x={PAD.left + series.peakIndex * layout.band + layout.band / 2}
              y={y(series.mainPeak) - 6}
              textAnchor={series.peakIndex > days.length - 3 ? 'end' : 'middle'}
            >
              {format(series.mainPeak)}
            </text>
          ) : null}
          <g className="dash-chart-axis">
            {layout.axisLabels.map((lbl) => (
              <text key={lbl.date} x={lbl.x} y={HEIGHT - 6} textAnchor={lbl.anchor}>
                {lbl.text}
              </text>
            ))}
          </g>
        </svg>
      ) : null}
      {current && active !== null && series.hasValues ? (
        <div
          className="dash-chart-tip"
          style={{ left: Math.min(Math.max(PAD.left + active * layout.band + layout.band / 2, 100), width - 100), top: Math.max(PAD.top + 8, y(series.values[active])) }}
          aria-live="polite"
        >
          <span>{longDate.format(asDate(current.date))}</span>
          <b>
            <span className="money">{formatPrice(current.amount)}</span>
          </b>
          <span>
            {current.count} {documents ? plural(current.count, 'продаж', 'продажі', 'продажів') : plural(current.count, 'замовлення', 'замовлення', 'замовлень')}
          </span>
          {currentCompare ? (
            <div className="dash-chart-tip-cmp">
              <span>{shortDayMonthYear(currentCompare.date)}:</span>{' '}
              <strong>{formatPrice(currentCompare.amount)}</strong> · {currentCompare.count}{' '}
              {documents ? plural(currentCompare.count, 'продаж', 'продажі', 'продажів') : plural(currentCompare.count, 'замовлення', 'замовлення', 'замовлень')}
            </div>
          ) : null}
        </div>
      ) : null}
      {!series.hasValues ? (
        <p className="dash-chart-empty">
          {documents
            ? metric === 'revenue'
              ? 'За цей період оборот нульовий.'
              : 'За цей період продажів немає.'
            : metric === 'revenue'
              ? 'За цей період обороту немає.'
              : 'За цей період замовлень немає.'}
        </p>
      ) : null}
      <RevenueChartTable
        tableRows={series.tableRows}
        documents={documents}
        amountLabel={amountLabel}
        hasCompare={series.hasCompare}
        metric={metric}
      />
    </div>
  )
})
