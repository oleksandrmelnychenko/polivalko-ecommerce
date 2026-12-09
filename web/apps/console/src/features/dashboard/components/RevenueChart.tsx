import { useState, type KeyboardEvent } from 'react'
import { formatPrice, plural } from '@polivalko/shared/lib/format'
import { useElementClientWidth } from '@/shared/ui/data-table/useElementClientWidth'
import type { CompareMode } from '../api/dashboardApi'
import { alignCompareDays, asDate, barPath, compact, delta, kyivTodayIso, longDate, niceMax, shortDate, shortDayMonthYear, type Metric } from '../lib/insights'

const HEIGHT = 166
const PAD = { top: 22, right: 8, bottom: 24, left: 66 }

export type ChartDay = { date: string; count: number; amount: number }

export function RevenueChart({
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
  const todayIso = kyivTodayIso()

  const amountLabel = documents ? 'Чистий оборот' : 'Виручка сайту'
  const countLabel = documents ? 'Кількість продажів' : 'Замовлення'
  const value = (d: ChartDay) => (metric === 'revenue' ? d.amount : d.count)
  const values = days.map(value)
  const hasCompare = Boolean(compareDays && compareDays.length > 0)
  const { aligned: alignedCompare, tableRows } = alignCompareDays(days, compareDays, compareMode)
  const cmpValues = hasCompare ? days.map((_, i) => (alignedCompare[i] ? value(alignedCompare[i]!) : 0)) : []
  const allValues = hasCompare ? [...values, ...cmpValues] : values
  const peak = Math.max(...allValues, 0)
  const trough = Math.min(...allValues, 0)
  const hasValues = peak > 0 || trough < 0
  const top = peak > 0 ? niceMax(peak) : 0
  const bottom = trough < 0 ? -niceMax(-trough) : 0
  const ticks = [0, 0.25, 0.5, 0.75, 1].map((t) => bottom + t * (top - bottom))

  const plotW = Math.max(width - PAD.left - PAD.right, 0)
  const plotH = HEIGHT - PAD.top - PAD.bottom
  const band = days.length ? plotW / days.length : 0
  const usePairedBars = hasCompare && days.length <= 45
  const barW = usePairedBars
    ? Math.max(Math.min(14, (band - 3) / 2, band * 0.4), 1.5)
    : Math.max(Math.min(20, band - 2, band * 0.72), 1.5)
  const y = (v: number) => PAD.top + plotH * (top - v) / (top - bottom || 1)
  const labelEvery = Math.ceil(days.length / Math.max(Math.floor(plotW / 76), 1))
  const mainPeak = Math.max(...values, 0)
  const peakIndex = mainPeak > 0 ? values.lastIndexOf(mainPeak) : -1
  const format = (v: number) => (metric === 'revenue' ? formatPrice(v) : v.toLocaleString('uk-UA'))
  const tick = (v: number) => (metric === 'revenue' ? (v === 0 ? '0' : compact.format(v)) : Number.isInteger(v) ? String(v) : '')

  const compareLinePath = (() => {
    if (!hasCompare || usePairedBars || width <= 0) return ''
    const parts: string[] = []
    let segmentStarted = false
    for (let i = 0; i < days.length; i++) {
      const c = alignedCompare[i]
      if (!c) {
        segmentStarted = false
        continue
      }
      const cx = PAD.left + i * band + band / 2
      const cy = y(value(c))
      parts.push(`${segmentStarted ? 'L' : 'M'}${cx.toFixed(1)},${cy.toFixed(1)}`)
      segmentStarted = true
    }
    return parts.join(' ')
  })()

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
  const currentCompare = active !== null && hasCompare ? alignedCompare[active] ?? null : null
  const total = values.reduce((s, v) => s + v, 0)
  const compareTotal = hasCompare ? compareDays!.reduce((s, d) => s + value(d), 0) : 0
  const lengthMismatch = hasCompare && compareDays!.length !== days.length

  return (
    <div className="dash-chart" ref={setBox}>
      {hasCompare && (
        <div className="dash-chart-legend" aria-label="Легенда порівняння">
          <span className="dash-chart-legend-item">
            <i className="is-primary" />
            {primaryLabel} · <b>{format(total)}</b>
          </span>
          <span className="dash-chart-legend-item">
            <i className="is-compare" />
            {compareLabel || 'Порівняння'} · <b>{format(compareTotal)}</b>
            {lengthMismatch ? <span className="dash-chart-legend-note">({compareDays!.length} дн. проти {days.length} дн.)</span> : null}
          </span>
        </div>
      )}
      {width > 0 && hasValues ? (
        <svg
          width={width}
          height={HEIGHT}
          role="group"
          tabIndex={0}
          aria-label={`${metric === 'revenue' ? amountLabel : countLabel} по днях, разом ${format(total)}. Стрілки ліворуч і праворуч перемикають дні.`}
          onKeyDown={onKey}
          onFocus={() => setActive((a) => a ?? days.length - 1)}
          onBlur={() => setActive(null)}
          onPointerLeave={() => setActive(null)}
        >
          <g className="dash-chart-grid dash-chart-axis">
            {ticks.map((t) => (
              <g key={t}>
                {t !== 0 ? <line x1={PAD.left} x2={width - PAD.right} y1={y(t)} y2={y(t)} /> : null}
                <text className={metric === 'revenue' ? 'money' : undefined} x={PAD.left - 8} y={y(t)} dy="0.32em" textAnchor="end">
                  {tick(t)}
                </text>
              </g>
            ))}
          </g>
          <line className="dash-chart-base" x1={PAD.left} x2={width - PAD.right} y1={y(0)} y2={y(0)} />
          {days.map((d, i) => {
            const v = values[i]
            const cv = hasCompare ? cmpValues[i] : 0
            const slotCenter = PAD.left + i * band + band / 2
            const h = v === 0 ? 0 : Math.max(Math.abs(y(0) - y(v)), 2)
            const ch = cv === 0 ? 0 : Math.max(Math.abs(y(0) - y(cv)), 2)
            const primaryX = usePairedBars ? slotCenter + 0.75 : slotCenter - barW / 2
            const compareX = slotCenter - barW - 0.75
            return (
              <g key={d.date} className={`dash-chart-col${active === i ? ' is-active' : ''}`} onPointerEnter={() => setActive(i)}>
                <rect className="dash-chart-hit" x={PAD.left + i * band} y={PAD.top} width={band} height={plotH} />
                {usePairedBars && ch > 0 ? (
                  <path className="dash-chart-bar-cmp" d={barPath(compareX, cv < 0 ? y(0) : y(0) - ch, barW, ch)} />
                ) : null}
                {h > 0 ? <path className="dash-chart-bar" d={barPath(primaryX, v < 0 ? y(0) : y(0) - h, barW, h)} /> : null}
              </g>
            )
          })}
          {compareLinePath ? <path className="dash-chart-line-cmp" d={compareLinePath} fill="none" /> : null}
          {peakIndex >= 0 && active === null ? (
            <text
              className={`dash-chart-label${metric === 'revenue' ? ' money' : ''}`}
              x={PAD.left + peakIndex * band + band / 2}
              y={y(mainPeak) - 6}
              textAnchor={peakIndex > days.length - 3 ? 'end' : 'middle'}
            >
              {format(mainPeak)}
            </text>
          ) : null}
          <g className="dash-chart-axis">
            {days.map((d, i) =>
              (days.length - 1 - i) % labelEvery === 0 ? (
                <text key={d.date} x={PAD.left + i * band + band / 2} y={HEIGHT - 6} textAnchor={i === days.length - 1 ? 'end' : 'middle'}>
                  {!documents && i === days.length - 1 && d.date === todayIso ? 'сьогодні' : shortDate.format(asDate(d.date))}
                </text>
              ) : null,
            )}
          </g>
        </svg>
      ) : null}
      {current && active !== null && hasValues ? (
        <div
          className="dash-chart-tip"
          style={{ left: Math.min(Math.max(PAD.left + active * band + band / 2, 100), width - 100), top: Math.max(PAD.top + 8, y(values[active])) }}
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
      {!hasValues ? (
        <p className="dash-chart-empty">
          {documents
            ? metric === 'revenue'
              ? 'За цей період оборот нульовий.'
              : 'За цей період продажів немає.'
            : metric === 'revenue'
              ? 'За цей період виручки немає.'
              : 'За цей період замовлень немає.'}
        </p>
      ) : null}
      <details className="dash-chart-table">
        <summary>Таблиця по днях ({tableRows.length})</summary>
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
              {[...tableRows].reverse().map(({ day: d, compare: cmp }) => {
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
    </div>
  )
}
