import { Button, Loader } from '@mantine/core'
import { IconArrowUpRight, IconRefresh, IconTruckDelivery } from '@tabler/icons-react'
import { memo, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import type {
  YoyCategoryMonthsResponse,
  YoyDeltaStatus,
  YoyMetric,
  YoyProductMonthRow,
  YoyProductMonthsResponse,
  YoyWindowMode,
  YoyYearCell,
} from '../../api/businessAnalytics'
import {
  computeClientDelta,
  deltaForMetric,
  formatDeltaAbs,
  formatDeltaPct,
  formatMarginPp,
  formatMoneyExact,
  formatMoneyShort,
  formatQtyValue,
  formatSignedPct,
  formatYoyUnit,
  metricValueFromCell,
} from './yoyUtils'

type SharedDetailData = {
  asOf: string
  years: string[]
  totalsByYear: Record<string, YoyYearCell>
  months: YoyProductMonthRow[]
}

export type WindowHighlight = {
  windowMode: YoyWindowMode
  windowLabel?: string
  fromMonth: number
  toMonth: number
  asOfMonth: number
}

const SERIES_COLORS = ['#9ca3af', '#64748b', '#3b82f6', '#00a046']

function isMonthInWindow(month: number, windowHighlight?: WindowHighlight): boolean {
  if (!windowHighlight || windowHighlight.windowMode === 'full') return true
  if (windowHighlight.windowMode === 'ytd') return month <= windowHighlight.asOfMonth
  return month >= windowHighlight.fromMonth && month <= windowHighlight.toMonth
}

function pickChartYears(all: string[], baseYear: string | null, compareYear: string | null): string[] {
  const picked = new Set<string>(all.slice(-4))
  if (baseYear && all.includes(baseYear)) picked.add(baseYear)
  if (compareYear && all.includes(compareYear)) picked.add(compareYear)
  const ordered = all.filter((yr) => picked.has(yr))
  if (ordered.length <= 4) return ordered
  const keep = new Set<string>()
  if (baseYear && all.includes(baseYear)) keep.add(baseYear)
  if (compareYear && all.includes(compareYear)) keep.add(compareYear)
  for (let i = ordered.length - 1; i >= 0 && keep.size < 4; i -= 1) {
    keep.add(ordered[i])
  }
  return all.filter((yr) => keep.has(yr))
}

const compactFmt = new Intl.NumberFormat('uk-UA', { notation: 'compact', maximumFractionDigits: 1 })
const compactWholeFmt = new Intl.NumberFormat('uk-UA', { notation: 'compact', maximumFractionDigits: 0 })

function formatAxisTick(val: number, metric: YoyMetric): string {
  const abs = Math.abs(val)
  const sign = val < 0 ? '−' : ''
  if (abs >= 1_000_000) return `${sign}${compactFmt.format(abs)}`
  if (abs >= 10_000) return `${sign}${compactWholeFmt.format(abs)}`
  if (abs >= 1000) return `${sign}${compactFmt.format(abs)}`
  return metric === 'qty' ? formatQtyValue(val) : formatMoneyShort(val)
}

function MonthlyComparisonChart({
  data,
  metric,
  unitLabel,
  mixedUnits,
  baseYear,
  compareYear,
  windowHighlight,
  ariaLabel,
}: {
  data: SharedDetailData
  metric: YoyMetric
  unitLabel: string
  mixedUnits: boolean
  baseYear: string | null
  compareYear: string | null
  windowHighlight?: WindowHighlight
  ariaLabel: string
}) {
  const [hoverMonthIdx, setHoverMonthIdx] = useState<number | null>(null)
  const effectiveMetric: YoyMetric = metric === 'qty' && mixedUnits ? 'net' : metric

  const chartYears = useMemo(
    () => pickChartYears(data.years, baseYear, compareYear),
    [baseYear, compareYear, data.years],
  )

  const series = useMemo(() => {
    const list = chartYears.map((yr, idx) => {
      const vals = data.months.map((m) => metricValueFromCell(m.byYear[yr], effectiveMetric) ?? 0)
      const isCompare = yr === compareYear
      const isBase = yr === baseYear
      const color = isCompare ? '#00a046' : isBase ? '#19191b' : SERIES_COLORS[idx % (SERIES_COLORS.length - 1)]
      return { year: yr, vals, color, isCompare, isBase }
    })
    const allVals = list.flatMap((s) => s.vals)
    let minVal = Math.min(0, ...allVals)
    let maxVal = Math.max(0, ...allVals)
    if (maxVal === minVal) {
      maxVal = 1
      minVal = 0
    }
    return { list, minVal, maxVal }
  }, [baseYear, chartYears, compareYear, data.months, effectiveMetric])

  const W = 1240
  const H = 88
  const padL = 44
  const padR = 16
  const padT = 8
  const padB = 18
  const innerW = W - padL - padR
  const innerH = H - padT - padB
  const span = series.maxVal - series.minVal || 1
  const xFor = (idx: number) => padL + (idx / 11) * innerW
  const yFor = (val: number) => padT + innerH - ((val - series.minVal) / span) * innerH
  const zeroY = yFor(0)

  const ticks = useMemo(() => {
    if (series.minVal < 0) return [series.maxVal, 0, series.minVal]
    return [series.maxVal, series.maxVal / 2, 0]
  }, [series.maxVal, series.minVal])

  const highlightRange = useMemo(() => {
    if (!windowHighlight || windowHighlight.windowMode === 'full') return null
    const startIdx = windowHighlight.windowMode === 'ytd' ? 0 : Math.max(0, windowHighlight.fromMonth - 1)
    const endIdx =
      windowHighlight.windowMode === 'ytd'
        ? Math.max(0, Math.min(11, windowHighlight.asOfMonth - 1))
        : Math.max(startIdx, Math.min(11, windowHighlight.toMonth - 1))
    const step = innerW / 11
    const startX = padL + (startIdx / 11) * innerW
    const endX = padL + (endIdx / 11) * innerW
    const x1 = Math.max(padL, startX - step * 0.35)
    const x2 = Math.min(W - padR, endX + step * 0.35)
    return { x: x1, width: Math.max(8, x2 - x1) }
  }, [innerW, padL, padR, windowHighlight])

  const hoveredMonth = hoverMonthIdx !== null ? data.months[hoverMonthIdx] : null

  return (
    <div className="yoy-detail-chart-wrap">
      <div className="yoy-detail-chart-top">
        <div className="yoy-detail-legend">
          {series.list.map((s) => (
            <span key={s.year} className="yoy-detail-legend-item" data-primary={s.isCompare || undefined}>
              <i style={{ background: s.color }} aria-hidden="true" />
              {s.year}
            </span>
          ))}
          {metric === 'qty' && mixedUnits ? (
            <span className="yoy-detail-legend-note">Графік за оборотом (різні од. виміру)</span>
          ) : null}
        </div>
        {hoveredMonth ? (
          <div className="yoy-detail-hover-readout">
            <b>{hoveredMonth.fullLabel}:</b>{' '}
            {series.list
              .slice()
              .reverse()
              .map((s) => {
                const cell = hoveredMonth.byYear[s.year]
                const v = metricValueFromCell(cell, effectiveMetric)
                if (v === null) return `${s.year}: —`
                if (effectiveMetric === 'qty') {
                  const netPart = cell && cell.net !== null ? ` (${formatMoneyShort(cell.net)} ₴)` : ''
                  return `${s.year}: ${formatQtyValue(v, unitLabel)}${netPart}`
                }
                const qtyPart = !mixedUnits && cell && cell.qty !== null ? ` (${formatQtyValue(cell.qty, unitLabel)})` : ''
                return `${s.year}: ${formatMoneyShort(v)} ₴${qtyPart}`
              })
              .join(' · ')}
          </div>
        ) : null}
      </div>
      <svg
        className="yoy-detail-svg"
        viewBox={`0 0 ${W} ${H}`}
        role="img"
        aria-label={ariaLabel}
        onMouseLeave={() => setHoverMonthIdx(null)}
      >
        {highlightRange ? (
          <rect
            x={highlightRange.x}
            y={padT}
            width={highlightRange.width}
            height={innerH}
            rx={4}
            className="yoy-detail-window-band"
          />
        ) : null}
        {ticks.map((tVal, idx) => {
          const y = yFor(tVal)
          const isZero = tVal === 0 && series.minVal < 0
          return (
            <g key={idx}>
              <line
                x1={padL}
                x2={W - padR}
                y1={y}
                y2={y}
                className={isZero ? 'yoy-detail-grid is-zero' : 'yoy-detail-grid'}
              />
              <text x={padL - 5} y={y + 3} textAnchor="end" className="yoy-detail-y-axis">
                {formatAxisTick(tVal, effectiveMetric)}
              </text>
            </g>
          )
        })}
        {hoverMonthIdx !== null ? (
          <line
            x1={xFor(hoverMonthIdx)}
            x2={xFor(hoverMonthIdx)}
            y1={padT}
            y2={padT + innerH}
            className="yoy-detail-hover-line"
          />
        ) : null}
        {series.list.map((s) => {
          const d = s.vals.map((v, i) => `${i === 0 ? 'M' : 'L'}${xFor(i).toFixed(1)},${yFor(v).toFixed(1)}`).join(' ')
          return (
            <g key={s.year}>
              <path
                d={d}
                fill="none"
                stroke={s.color}
                strokeWidth={s.isCompare ? 2.4 : s.isBase ? 1.8 : 1.25}
                strokeDasharray={s.isCompare || s.isBase ? undefined : '3 3'}
                strokeLinecap="round"
                strokeLinejoin="round"
                opacity={s.isCompare ? 1 : s.isBase ? 0.8 : 0.55}
              />
              {s.isCompare
                ? s.vals.map((v, i) =>
                    v !== 0 ? (
                      <circle
                        key={i}
                        cx={xFor(i)}
                        cy={yFor(v)}
                        r={hoverMonthIdx === i ? 4 : 2.8}
                        fill={s.color}
                        stroke="white"
                        strokeWidth={1}
                      />
                    ) : null,
                  )
                : null}
            </g>
          )
        })}
        {data.months.map((m, i) => {
          const colW = innerW / 11
          return (
            <g key={m.month}>
              <rect
                x={xFor(i) - colW / 2}
                y={padT}
                width={colW}
                height={innerH + padB}
                fill="transparent"
                onMouseEnter={() => setHoverMonthIdx(i)}
              />
              <text
                x={xFor(i)}
                y={H - 5}
                textAnchor="middle"
                className={hoverMonthIdx === i ? 'yoy-detail-axis is-hover' : 'yoy-detail-axis'}
              >
                {m.label}
              </text>
            </g>
          )
        })}
        {series.minVal < 0 ? (
          <line x1={padL} x2={W - padR} y1={zeroY} y2={zeroY} className="yoy-detail-grid is-zero" />
        ) : null}
      </svg>
    </div>
  )
}

function PriceVolumeMixStrip({
  windowByYear,
  fallbackTotalsByYear,
  baseYear,
  compareYear,
  unitLabel,
  mixedUnits,
  scopeTitle,
}: {
  windowByYear?: Record<string, YoyYearCell>
  fallbackTotalsByYear: Record<string, YoyYearCell>
  baseYear: string | null
  compareYear: string | null
  unitLabel: string
  mixedUnits: boolean
  scopeTitle: string
}) {
  const effectiveByYear = windowByYear ?? fallbackTotalsByYear
  const delta = useMemo(
    () => computeClientDelta(effectiveByYear, baseYear, compareYear, 'net'),
    [baseYear, compareYear, effectiveByYear],
  )
  const curCell = compareYear ? effectiveByYear[compareYear] : undefined
  if (!baseYear || !compareYear) return null

  const hasAny =
    delta.netPct !== null ||
    (!mixedUnits && (delta.qtyPct !== null || delta.avgPricePct !== null || curCell?.qty != null)) ||
    curCell?.margin != null

  if (!hasAny) return null

  return (
    <div
      className="yoy-mix-strip"
      aria-label="Зміна обороту, ціни, кількості та маржі"
      title={`Зміна обороту, ціни, кількості й маржі (${baseYear}→${compareYear} · ${scopeTitle})`}
    >
      <span className="yoy-mix-label">
        {baseYear}→{compareYear}:
      </span>
      <span className="yoy-mix-pill" data-tone={delta.netPct !== null ? (delta.netPct >= 0 ? 'up' : 'down') : undefined}>
        Оборот: <b>{formatSignedPct(delta.netPct)}</b>
      </span>
      {!mixedUnits && (delta.qtyPct !== null || curCell?.qty != null) ? (
        <span className="yoy-mix-pill" data-tone={delta.qtyPct !== null ? (delta.qtyPct >= 0 ? 'up' : 'down') : undefined}>
          К-ть:{' '}
          <b>
            {curCell?.qty != null ? formatQtyValue(curCell.qty, unitLabel) : formatSignedPct(delta.qtyPct)}
          </b>
          {curCell?.qty != null && delta.qtyPct !== null
            ? ` (${delta.qtyAbs !== null ? `${formatDeltaAbs(delta.qtyAbs, 'qty', { unit: unitLabel })} · ` : ''}${formatSignedPct(delta.qtyPct)})`
            : ''}
        </span>
      ) : null}
      {!mixedUnits && delta.avgPricePct !== null ? (
        <span className="yoy-mix-pill" data-tone={delta.avgPricePct >= 0 ? 'up' : 'down'}>
          Ціна: <b>{formatSignedPct(delta.avgPricePct)}</b>
        </span>
      ) : null}
      {curCell?.margin != null ? (
        <span className="yoy-mix-pill">
          Маржа {compareYear}: <b>{(curCell.margin * 100).toFixed(1).replace('.', ',')}%</b>
          {delta.marginDiff !== null ? ` (${formatMarginPp(delta.marginDiff)})` : ''}
        </span>
      ) : null}
    </div>
  )
}

function formatMonthDeltaPct(pct: number | null | undefined, status: YoyDeltaStatus): string {
  if (status === 'new') return 'Уперше'
  if (status === 'lost') return '−100%'
  return formatDeltaPct(pct, status)
}

function monthBlockTone(abs: number | null, status: YoyDeltaStatus): YoyDeltaStatus | undefined {
  if (status === 'new' || status === 'lost') return status
  if (abs === null) return undefined
  if (abs > 0) return 'growing'
  if (abs < 0) return 'falling'
  return 'flat'
}

function MonthlyMatrixTable({
  data,
  metric,
  unitLabel,
  mixedUnits,
  baseYear,
  compareYear,
  windowHighlight,
}: {
  data: SharedDetailData
  metric: YoyMetric
  unitLabel: string
  mixedUnits: boolean
  baseYear: string | null
  compareYear: string | null
  windowHighlight?: WindowHighlight
}) {
  const moneyMetric: 'net' | 'profit' = metric === 'profit' ? 'profit' : 'net'
  const orderedYears = useMemo(() => [...data.years].reverse(), [data.years])

  const moneyPeak = useMemo(() => {
    let peak = 1
    for (const yr of orderedYears) {
      for (const m of data.months) {
        const v = Math.abs(metricValueFromCell(m.byYear[yr], moneyMetric) ?? 0)
        if (v > peak) peak = v
      }
    }
    return peak
  }, [data.months, moneyMetric, orderedYears])

  const qtyPeak = useMemo(() => {
    if (mixedUnits) return 1
    let peak = 1
    for (const yr of orderedYears) {
      for (const m of data.months) {
        const v = Math.abs(m.byYear[yr]?.qty ?? 0)
        if (v > peak) peak = v
      }
    }
    return peak
  }, [data.months, mixedUnits, orderedYears])

  const totalMoneyDelta = useMemo(
    () => computeClientDelta(data.totalsByYear, baseYear, compareYear, moneyMetric),
    [baseYear, compareYear, data.totalsByYear, moneyMetric],
  )
  const totalMoneyD = deltaForMetric(totalMoneyDelta, moneyMetric)
  const totalMoneyStatus =
    moneyMetric === 'profit' && totalMoneyD.abs === null ? 'flat' : totalMoneyDelta.status
  const totalMoneyTone = monthBlockTone(totalMoneyD.abs, totalMoneyStatus)
  const showTotalMoneyDelta =
    totalMoneyD.abs !== null ||
    (moneyMetric !== 'profit' && (totalMoneyDelta.status === 'new' || totalMoneyDelta.status === 'lost'))

  const totalQtyDelta = useMemo(
    () => (mixedUnits ? null : computeClientDelta(data.totalsByYear, baseYear, compareYear, 'qty')),
    [baseYear, compareYear, data.totalsByYear, mixedUnits],
  )
  const totalQtyTone = totalQtyDelta ? monthBlockTone(totalQtyDelta.qtyAbs, totalQtyDelta.status) : undefined
  const showTotalQtyDelta = Boolean(
    totalQtyDelta &&
      (totalQtyDelta.qtyAbs !== null || totalQtyDelta.status === 'new' || totalQtyDelta.status === 'lost'),
  )

  const highlightActiveWindow = Boolean(windowHighlight && windowHighlight.windowMode !== 'full')
  const moneyHeading = moneyMetric === 'profit' ? 'Прибуток, ₴' : 'У сумі, ₴'
  const qtyHeading = unitLabel && unitLabel !== 'шт' ? `К-ть (${unitLabel})` : 'У штуках'
  const deltaRowLabel = baseYear && compareYear ? `${baseYear.slice(2)}→${compareYear.slice(2)}` : ''

  const renderColGroup = () => (
    <colgroup>
      <col className="yoy-matrix-col-year" />
      {data.months.map((m) => (
        <col key={m.month} className="yoy-matrix-col-month" />
      ))}
      <col className="yoy-matrix-col-total" />
      <col className="yoy-matrix-col-price" />
      <col className="yoy-matrix-col-margin" />
    </colgroup>
  )

  return (
    <div className="yoy-detail-matrices">
      {/* Table 1: Money by month */}
      <div className="yoy-detail-matrix-scroll">
        <table className="yoy-detail-matrix">
          {renderColGroup()}
          <thead>
            <tr>
              <th scope="col" className="yoy-matrix-sticky yoy-matrix-corner">
                {moneyHeading}
              </th>
              {data.months.map((m) => (
                <th
                  key={m.month}
                  scope="col"
                  className="is-num"
                  data-in-window={(highlightActiveWindow && isMonthInWindow(m.month, windowHighlight)) || undefined}
                >
                  {m.label}
                </th>
              ))}
              <th scope="col" className="is-num yoy-year-group-start">
                Разом
              </th>
              <th scope="col" className="is-num yoy-year-group-start" title="Середня ціна продажу за рік">
                Сер. ціна
              </th>
              <th scope="col" className="is-num" title="Валова маржа за рік">
                Маржа
              </th>
            </tr>
          </thead>
          <tbody>
            {orderedYears.map((yr) => {
              const yearTotal = data.totalsByYear[yr]
              const totalMoneyVal = yearTotal ? metricValueFromCell(yearTotal, moneyMetric) : null
              const marginPct = yearTotal?.margin != null ? yearTotal.margin * 100 : null
              return (
                <tr key={yr} data-active={yr === compareYear || undefined}>
                  <th scope="row" className="yoy-matrix-sticky">
                    {yr}
                  </th>
                  {data.months.map((m) => {
                    const cell = m.byYear[yr]
                    const val = metricValueFromCell(cell, moneyMetric)
                    const intensity = val !== null && val !== 0 ? Math.min(1, Math.abs(val) / moneyPeak) : 0
                    const bg =
                      val === null || val === 0
                        ? undefined
                        : val < 0
                          ? `rgb(220 38 38 / ${(0.04 + intensity * 0.09).toFixed(2)})`
                          : `rgb(0 160 70 / ${(0.03 + intensity * 0.09).toFixed(2)})`
                    const titleText = cell
                      ? `${m.fullLabel} ${yr} · Оборот: ${formatMoneyExact(cell.net)} ₴${!mixedUnits && cell.qty !== null ? ` · Кількість: ${formatQtyValue(cell.qty, unitLabel)}` : ''}${!mixedUnits && cell.avgPrice !== null ? ` · Середня ціна: ${formatMoneyExact(cell.avgPrice)} ₴` : ''}${cell.profit !== null ? ` · Прибуток: ${formatMoneyExact(cell.profit)} ₴` : ''}`
                      : `${m.fullLabel} ${yr} · Продажів не було`
                    const inWin = highlightActiveWindow && isMonthInWindow(m.month, windowHighlight)
                    return (
                      <td
                        key={m.month}
                        className="is-num yoy-matrix-val-td"
                        data-in-window={inWin || undefined}
                        data-empty={val === null || undefined}
                        title={titleText}
                        style={bg ? { backgroundColor: bg } : undefined}
                      >
                        {val === null ? '—' : formatMoneyShort(val)}
                      </td>
                    )
                  })}
                  <td className="is-num yoy-detail-total yoy-year-group-start">
                    {totalMoneyVal === null ? '—' : formatMoneyShort(totalMoneyVal)}
                  </td>
                  <td className="is-num yoy-detail-muted yoy-year-group-start">
                    {!mixedUnits && yearTotal?.avgPrice != null ? `${formatMoneyExact(yearTotal.avgPrice)} ₴` : '—'}
                  </td>
                  <td className="is-num yoy-detail-muted">
                    {marginPct !== null ? `${marginPct.toFixed(1).replace('.', ',')}%` : '—'}
                  </td>
                </tr>
              )
            })}
            {baseYear && compareYear ? (
              <tr className="yoy-matrix-delta-row">
                <th scope="row" className="yoy-matrix-sticky">
                  {deltaRowLabel}
                </th>
                {data.months.map((m) => {
                  const md = computeClientDelta(m.byYear, baseYear, compareYear, moneyMetric)
                  const pairD = deltaForMetric(md, moneyMetric)
                  const hasDelta =
                    pairD.abs !== null ||
                    (moneyMetric !== 'profit' && (md.status === 'new' || md.status === 'lost'))
                  const tone = monthBlockTone(pairD.abs, moneyMetric === 'profit' && pairD.abs === null ? 'flat' : md.status)
                  const inWin = highlightActiveWindow && isMonthInWindow(m.month, windowHighlight)
                  const deltaTooltip =
                    md.status === 'new'
                      ? `У ${baseYear} році продажів не було${pairD.abs !== null ? ` (${formatDeltaAbs(pairD.abs, moneyMetric)})` : ''}`
                      : md.status === 'lost'
                        ? `У ${compareYear} році продажів не було${pairD.abs !== null ? ` (${formatDeltaAbs(pairD.abs, moneyMetric)})` : ''}`
                        : pairD.abs !== null
                          ? `${m.fullLabel}: ${formatDeltaAbs(pairD.abs, moneyMetric)}`
                          : undefined
                  return (
                    <td key={m.month} className="is-num" data-in-window={inWin || undefined}>
                      {hasDelta && tone ? (
                        <span className="yoy-matrix-delta-val" data-tone={tone} title={deltaTooltip}>
                          {formatMonthDeltaPct(pairD.pct, tone)}
                        </span>
                      ) : (
                        <span className="yoy-matrix-delta-empty">—</span>
                      )}
                    </td>
                  )
                })}
                <td
                  className="is-num yoy-detail-total yoy-year-group-start"
                  title={totalMoneyD.abs !== null ? formatDeltaAbs(totalMoneyD.abs, moneyMetric) : undefined}
                >
                  {showTotalMoneyDelta && totalMoneyTone ? (
                    <span className="yoy-matrix-delta-val" data-tone={totalMoneyTone}>
                      {formatDeltaPct(totalMoneyD.pct, totalMoneyTone)}
                    </span>
                  ) : (
                    '—'
                  )}
                </td>
                <td className="is-num yoy-detail-muted yoy-year-group-start">
                  {!mixedUnits && totalMoneyDelta.avgPricePct !== null ? (
                    <span
                      className="yoy-matrix-delta-sub"
                      data-tone={
                        totalMoneyDelta.avgPricePct > 0
                          ? 'up'
                          : totalMoneyDelta.avgPricePct < 0
                            ? 'down'
                            : undefined
                      }
                    >
                      {formatSignedPct(totalMoneyDelta.avgPricePct)}
                    </span>
                  ) : (
                    '—'
                  )}
                </td>
                <td className="is-num yoy-detail-muted">
                  {totalMoneyDelta.marginDiff !== null ? formatMarginPp(totalMoneyDelta.marginDiff) : '—'}
                </td>
              </tr>
            ) : null}
          </tbody>
        </table>
      </div>

      {/* Table 2: Units by month (hidden when group mixes incompatible units) */}
      {!mixedUnits ? (
        <div className="yoy-detail-matrix-scroll yoy-detail-matrix-scroll--qty">
          <table className="yoy-detail-matrix yoy-detail-matrix--qty">
            {renderColGroup()}
            <thead>
              <tr>
                <th scope="col" className="yoy-matrix-sticky yoy-matrix-corner yoy-matrix-corner--qty">
                  {qtyHeading}
                </th>
                {data.months.map((m) => (
                  <th
                    key={m.month}
                    scope="col"
                    className="is-num"
                    data-in-window={(highlightActiveWindow && isMonthInWindow(m.month, windowHighlight)) || undefined}
                  >
                    {m.label}
                  </th>
                ))}
                <th scope="col" className="is-num yoy-year-group-start">
                  Разом
                </th>
                <th scope="col" colSpan={2} className="is-num yoy-year-group-start">
                  Зміна, %
                </th>
              </tr>
            </thead>
            <tbody>
              {orderedYears.map((yr) => {
                const yearTotal = data.totalsByYear[yr]
                const totalQtyVal = yearTotal && yearTotal.qty !== null ? yearTotal.qty : null
                return (
                  <tr key={yr} data-active={yr === compareYear || undefined}>
                    <th scope="row" className="yoy-matrix-sticky">
                      {yr}
                    </th>
                    {data.months.map((m) => {
                      const cell = m.byYear[yr]
                      const qtyVal = cell && cell.qty !== null ? cell.qty : null
                      const intensity = qtyVal !== null && qtyVal !== 0 ? Math.min(1, Math.abs(qtyVal) / qtyPeak) : 0
                      const bg =
                        qtyVal === null || qtyVal === 0
                          ? undefined
                          : qtyVal < 0
                            ? `rgb(220 38 38 / ${(0.04 + intensity * 0.09).toFixed(2)})`
                            : `rgb(37 99 235 / ${(0.03 + intensity * 0.08).toFixed(2)})`
                      const titleText =
                        cell && qtyVal !== null
                          ? `${m.fullLabel} ${yr} · Кількість: ${formatQtyValue(qtyVal, unitLabel)} · Оборот: ${formatMoneyExact(cell.net)} ₴`
                          : `${m.fullLabel} ${yr} · Продажів не було`
                      const inWin = highlightActiveWindow && isMonthInWindow(m.month, windowHighlight)
                      return (
                        <td
                          key={m.month}
                          className="is-num yoy-matrix-val-td"
                          data-in-window={inWin || undefined}
                          data-empty={qtyVal === null || undefined}
                          title={titleText}
                          style={bg ? { backgroundColor: bg } : undefined}
                        >
                          {qtyVal === null ? '—' : formatQtyValue(qtyVal)}
                        </td>
                      )
                    })}
                    <td className="is-num yoy-detail-total yoy-year-group-start" data-empty={totalQtyVal === null || undefined}>
                      {totalQtyVal === null ? '—' : formatQtyValue(totalQtyVal)}
                    </td>
                    <td colSpan={2} className="is-num yoy-detail-muted yoy-year-group-start" />
                  </tr>
                )
              })}
              {baseYear && compareYear ? (
                <tr className="yoy-matrix-delta-row">
                  <th scope="row" className="yoy-matrix-sticky">
                    {deltaRowLabel}
                  </th>
                  {data.months.map((m) => {
                    const md = computeClientDelta(m.byYear, baseYear, compareYear, 'qty')
                    const tone = monthBlockTone(md.qtyAbs, md.status)
                    const inWin = highlightActiveWindow && isMonthInWindow(m.month, windowHighlight)
                    const pctNote = md.qtyPct !== null ? ` (${formatSignedPct(md.qtyPct)})` : ''
                    const qtyTooltip =
                      md.qtyAbs !== null
                        ? `${m.fullLabel}: ${formatDeltaAbs(md.qtyAbs, 'qty', { unit: unitLabel })}${pctNote}`
                        : undefined
                    return (
                      <td key={m.month} className="is-num" data-in-window={inWin || undefined}>
                        {md.qtyAbs !== null && tone ? (
                          <span className="yoy-matrix-delta-val" data-tone={tone} title={qtyTooltip}>
                            {formatDeltaAbs(md.qtyAbs, 'qty')}
                          </span>
                        ) : (
                          <span className="yoy-matrix-delta-empty">—</span>
                        )}
                      </td>
                    )
                  })}
                  <td className="is-num yoy-detail-total yoy-year-group-start">
                    {totalQtyDelta && totalQtyDelta.qtyAbs !== null && totalQtyTone ? (
                      <span className="yoy-matrix-delta-val" data-tone={totalQtyTone}>
                        {formatDeltaAbs(totalQtyDelta.qtyAbs, 'qty')}
                      </span>
                    ) : (
                      '—'
                    )}
                  </td>
                  <td colSpan={2} className="is-num yoy-detail-total yoy-year-group-start">
                    {showTotalQtyDelta && totalQtyTone && totalQtyDelta ? (
                      <span className="yoy-matrix-delta-val" data-tone={totalQtyTone}>
                        {formatDeltaPct(totalQtyDelta.qtyPct, totalQtyTone)}
                      </span>
                    ) : (
                      '—'
                    )}
                  </td>
                </tr>
              ) : null}
            </tbody>
          </table>
        </div>
      ) : null}
    </div>
  )
}

export const YoyProductDetailRow = memo(function YoyProductDetailRow({
  data,
  loading,
  error,
  metric,
  baseYear,
  compareYear,
  windowByYear,
  windowHighlight,
  demandLinkTo,
  colSpan,
  onRetry,
}: {
  data: YoyProductMonthsResponse | undefined
  loading: boolean
  error: string | null
  metric: YoyMetric
  baseYear: string | null
  compareYear: string | null
  windowByYear?: Record<string, YoyYearCell>
  windowHighlight?: WindowHighlight
  demandLinkTo?: string
  colSpan: number
  onRetry?: () => void
}) {
  const unitLabel = formatYoyUnit(data?.product.unit)
  const scopeTitle =
    windowByYear && windowHighlight?.windowMode !== 'full'
      ? (windowHighlight?.windowLabel ?? 'вибраний період')
      : 'повний рік'

  return (
    <tr className="yoy-detail-tr">
      <td colSpan={colSpan} className="yoy-detail-td">
        <div className="yoy-detail-panel">
          {loading && !data ? (
            <div className="yoy-detail-status" role="status">
              <Loader size={14} />
              Завантажуємо помісячну історію товару…
            </div>
          ) : error && !data ? (
            <div className="yoy-detail-status is-error" role="alert">
              <span>{error}</span>
              {onRetry ? (
                <Button size="compact-xs" variant="default" leftSection={<IconRefresh size={12} />} onClick={onRetry}>
                  Повторити
                </Button>
              ) : null}
            </div>
          ) : data ? (
            <>
              <div className="yoy-detail-head">
                <div className="yoy-detail-meta">
                  <PriceVolumeMixStrip
                    windowByYear={windowByYear}
                    fallbackTotalsByYear={data.totalsByYear}
                    baseYear={baseYear}
                    compareYear={compareYear}
                    unitLabel={unitLabel}
                    mixedUnits={data.product.mixedUnits}
                    scopeTitle={scopeTitle}
                  />
                  {loading ? <Loader size={12} /> : null}
                </div>
                <div className="yoy-detail-actions">
                  {demandLinkTo ? (
                    <Link to={demandLinkTo} className="yoy-detail-link">
                      <IconTruckDelivery size={12} aria-hidden="true" />
                      Попит і закупівлі
                    </Link>
                  ) : null}
                  {data.product.catalogId ? (
                    <Link
                      to={`/catalog/products/${encodeURIComponent(data.product.catalogId)}`}
                      className="yoy-detail-link"
                    >
                      Картка товару
                      <IconArrowUpRight size={12} aria-hidden="true" />
                    </Link>
                  ) : null}
                </div>
              </div>

              <MonthlyComparisonChart
                data={data}
                metric={metric}
                unitLabel={unitLabel}
                mixedUnits={data.product.mixedUnits}
                baseYear={baseYear}
                compareYear={compareYear}
                windowHighlight={windowHighlight}
                ariaLabel={`Помісячна динаміка товару ${data.product.name}`}
              />

              <MonthlyMatrixTable
                data={data}
                metric={metric}
                unitLabel={unitLabel}
                mixedUnits={data.product.mixedUnits}
                baseYear={baseYear}
                compareYear={compareYear}
                windowHighlight={windowHighlight}
              />
            </>
          ) : (
            <div className="yoy-detail-status" role="status">
              <Loader size={14} />
              Оновлюємо помісячну історію…
            </div>
          )}
        </div>
      </td>
    </tr>
  )
})

export const YoyCategoryDetailRow = memo(function YoyCategoryDetailRow({
  data,
  loading,
  error,
  metric,
  baseYear,
  compareYear,
  windowByYear,
  windowHighlight,
  colSpan,
  entityLabel = 'категорії',
  onRetry,
}: {
  data: YoyCategoryMonthsResponse | undefined
  loading: boolean
  error: string | null
  metric: YoyMetric
  baseYear: string | null
  compareYear: string | null
  windowByYear?: Record<string, YoyYearCell>
  windowHighlight?: WindowHighlight
  colSpan: number
  entityLabel?: string
  onRetry?: () => void
}) {
  const unitLabel = formatYoyUnit(data?.category.unit)
  const scopeTitle =
    windowByYear && windowHighlight?.windowMode !== 'full'
      ? (windowHighlight?.windowLabel ?? 'вибраний період')
      : 'повний рік'

  return (
    <tr className="yoy-detail-tr yoy-detail-tr--category">
      <td colSpan={colSpan} className="yoy-detail-td">
        <div className="yoy-detail-panel">
          {loading && !data ? (
            <div className="yoy-detail-status" role="status">
              <Loader size={14} />
              Формуємо помісячну динаміку…
            </div>
          ) : error && !data ? (
            <div className="yoy-detail-status is-error" role="alert">
              <span>{error}</span>
              {onRetry ? (
                <Button size="compact-xs" variant="default" leftSection={<IconRefresh size={12} />} onClick={onRetry}>
                  Повторити
                </Button>
              ) : null}
            </div>
          ) : data ? (
            <>
              <div className="yoy-detail-head">
                <div className="yoy-detail-meta">
                  <PriceVolumeMixStrip
                    windowByYear={windowByYear}
                    fallbackTotalsByYear={data.totalsByYear}
                    baseYear={baseYear}
                    compareYear={compareYear}
                    unitLabel={unitLabel}
                    mixedUnits={data.category.mixedUnits}
                    scopeTitle={scopeTitle}
                  />
                  {loading ? <Loader size={12} /> : null}
                </div>
              </div>

              <MonthlyComparisonChart
                data={data}
                metric={metric}
                unitLabel={unitLabel}
                mixedUnits={data.category.mixedUnits}
                baseYear={baseYear}
                compareYear={compareYear}
                windowHighlight={windowHighlight}
                ariaLabel={`Помісячна динаміка ${entityLabel} ${data.category.name}`}
              />

              <MonthlyMatrixTable
                data={data}
                metric={metric}
                unitLabel={unitLabel}
                mixedUnits={data.category.mixedUnits}
                baseYear={baseYear}
                compareYear={compareYear}
                windowHighlight={windowHighlight}
              />
            </>
          ) : (
            <div className="yoy-detail-status" role="status">
              <Loader size={14} />
              Оновлюємо помісячну динаміку…
            </div>
          )}
        </div>
      </td>
    </tr>
  )
})
