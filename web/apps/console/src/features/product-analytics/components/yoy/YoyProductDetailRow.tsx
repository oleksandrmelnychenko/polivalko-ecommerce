import { Loader, Tooltip } from '@mantine/core'
import { IconArrowUpRight, IconPackage } from '@tabler/icons-react'
import { memo, useMemo } from 'react'
import { Link } from 'react-router-dom'
import { formatUnitLabel } from '@/shared/lib/salesFormat'
import type { YoyMetric, YoyProductMonthsResponse } from '../../api/businessAnalytics'
import {
  formatMoneyExact,
  formatMoneyShort,
  formatQtyValue,
  metricValueFromCell,
} from './yoyUtils'

type Props = {
  data: YoyProductMonthsResponse | undefined
  loading: boolean
  error: string | null
  metric: YoyMetric
  baseYear: string | null
  compareYear: string | null
  colSpan: number
}

const SERIES_COLORS = ['#9ca3af', '#64748b', '#3b82f6', '#00a046']

function MonthlyComparisonChart({
  data,
  metric,
  baseYear,
  compareYear,
}: {
  data: YoyProductMonthsResponse
  metric: YoyMetric
  baseYear: string | null
  compareYear: string | null
}) {
  // Show up to the latest 4 years on the sparkline chart so lines stay legible
  const chartYears = useMemo(() => {
    const all = data.years
    const picked = all.slice(-4)
    if (baseYear && !picked.includes(baseYear)) return [baseYear, ...picked.slice(-3)]
    if (compareYear && !picked.includes(compareYear)) return [...picked.slice(-3), compareYear]
    return picked
  }, [baseYear, compareYear, data.years])

  const series = useMemo(() => {
    const list = chartYears.map((yr, idx) => {
      const vals = data.months.map((m) => metricValueFromCell(m.byYear[yr], metric) ?? 0)
      const isCompare = yr === compareYear
      const isBase = yr === baseYear
      const color = isCompare ? '#00a046' : isBase ? '#19191b' : SERIES_COLORS[idx % (SERIES_COLORS.length - 1)]
      return { year: yr, vals, color, isCompare, isBase }
    })
    const peak = list.reduce((acc, s) => Math.max(acc, ...s.vals), 0)
    return { list, maxVal: peak > 0 ? peak : 1 }
  }, [baseYear, chartYears, compareYear, data.months, metric])

  const W = 540
  const H = 104
  const padL = 8
  const padR = 8
  const padT = 10
  const padB = 22
  const innerW = W - padL - padR
  const innerH = H - padT - padB
  const xFor = (idx: number) => padL + (idx / 11) * innerW
  const yFor = (val: number) => padT + innerH - Math.max(0, val / series.maxVal) * innerH

  return (
    <div className="yoy-detail-chart-wrap">
      <div className="yoy-detail-legend">
        {series.list.map((s) => (
          <span key={s.year} className="yoy-detail-legend-item" data-primary={s.isCompare || undefined}>
            <i style={{ background: s.color }} aria-hidden="true" />
            {s.year}
          </span>
        ))}
      </div>
      <svg className="yoy-detail-svg" viewBox={`0 0 ${W} ${H}`} role="img" aria-label="Помісячна динаміка товару по роках">
        {[0, 0.5, 1].map((t) => {
          const y = padT + innerH * (1 - t)
          return <line key={t} x1={padL} x2={W - padR} y1={y} y2={y} className="yoy-detail-grid" />
        })}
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
                    v > 0 ? (
                      <circle key={i} cx={xFor(i)} cy={yFor(v)} r={2.8} fill={s.color} stroke="white" strokeWidth={1} />
                    ) : null,
                  )
                : null}
            </g>
          )
        })}
        {data.months.map((m, i) => (
          <text key={m.month} x={xFor(i)} y={H - 5} textAnchor="middle" className="yoy-detail-axis">
            {m.label}
          </text>
        ))}
      </svg>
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
  colSpan,
}: Props) {
  const unitLabel = data?.product.unit ? formatUnitLabel(data.product.unit) : ''
  const orderedYears = useMemo(() => (data ? [...data.years].reverse() : []), [data])

  return (
    <tr className="yoy-detail-tr">
      <td colSpan={colSpan} className="yoy-detail-td">
        <div className="yoy-detail-panel">
          {loading && !data ? (
            <div className="yoy-detail-status" role="status">
              <Loader size={14} />
              Завантажуємо помісячну історію товару…
            </div>
          ) : error ? (
            <div className="yoy-detail-status is-error" role="alert">
              {error}
            </div>
          ) : data ? (
            <>
              <div className="yoy-detail-head">
                <div className="yoy-detail-meta">
                  {data.product.categoryPath ? (
                    <span className="yoy-detail-path">{data.product.categoryPath}</span>
                  ) : null}
                  {data.product.brand ? <span className="yoy-detail-tag">{data.product.brand}</span> : null}
                  {data.product.stock !== null ? (
                    <span className="yoy-stock-pill" data-empty={data.product.stock <= 0 || undefined}>
                      <IconPackage size={12} aria-hidden="true" />
                      Залишок: {formatQtyValue(data.product.stock, unitLabel)}
                    </span>
                  ) : null}
                </div>
                {data.product.catalogId ? (
                  <Link
                    to={`/catalog/products/${encodeURIComponent(data.product.catalogId)}`}
                    className="yoy-detail-link"
                  >
                    Картка товару
                    <IconArrowUpRight size={13} aria-hidden="true" />
                  </Link>
                ) : null}
              </div>

              <MonthlyComparisonChart
                data={data}
                metric={metric}
                baseYear={baseYear}
                compareYear={compareYear}
              />

              <div className="yoy-detail-matrix-scroll">
                <table className="yoy-detail-matrix">
                  <thead>
                    <tr>
                      <th scope="col">Рік</th>
                      {data.months.map((m) => (
                        <th key={m.month} scope="col">
                          {m.label}
                        </th>
                      ))}
                      <th scope="col" className="is-num">
                        Разом
                      </th>
                      <th scope="col" className="is-num">
                        Сер. ціна
                      </th>
                      <th scope="col" className="is-num">
                        Маржа
                      </th>
                    </tr>
                  </thead>
                  <tbody>
                    {orderedYears.map((yr) => {
                      const yearTotal = data.totalsByYear[yr]
                      const rowPeak = Math.max(
                        1,
                        ...data.months.map((m) => Math.abs(metricValueFromCell(m.byYear[yr], metric) ?? 0)),
                      )
                      const marginPct =
                        yearTotal && yearTotal.profit !== null && yearTotal.net > 0
                          ? (yearTotal.profit / yearTotal.net) * 100
                          : null
                      return (
                        <tr key={yr} data-active={yr === compareYear || undefined}>
                          <th scope="row">{yr}</th>
                          {data.months.map((m) => {
                            const cell = m.byYear[yr]
                            const val = metricValueFromCell(cell, metric)
                            const intensity = val !== null && val !== 0 ? Math.min(1, Math.abs(val) / rowPeak) : 0
                            const bg =
                              val === null || val === 0
                                ? undefined
                                : val < 0
                                  ? `rgb(220 38 38 / ${(0.06 + intensity * 0.22).toFixed(2)})`
                                  : `rgb(0 160 70 / ${(0.06 + intensity * 0.24).toFixed(2)})`
                            const text =
                              val === null
                                ? '—'
                                : metric === 'qty'
                                  ? formatQtyValue(val)
                                  : formatMoneyShort(val)
                            const tooltip = cell
                              ? `${m.fullLabel} ${yr} · Оборот: ${formatMoneyExact(cell.net)} ₴${cell.qty !== null ? ` · К-ть: ${formatQtyValue(cell.qty, unitLabel)}` : ''}${cell.avgPrice !== null ? ` · Сер. ціна: ${formatMoneyExact(cell.avgPrice)} ₴` : ''}${cell.profit !== null ? ` · Прибуток: ${formatMoneyExact(cell.profit)} ₴` : ''}`
                              : `${m.fullLabel} ${yr} · Продажів не було`
                            return (
                              <td key={m.month} className="is-num">
                                <Tooltip label={tooltip} openDelay={180}>
                                  <span className="yoy-heat-cell" data-empty={val === null || undefined} style={bg ? { backgroundColor: bg } : undefined}>
                                    {text}
                                  </span>
                                </Tooltip>
                              </td>
                            )
                          })}
                          <td className="is-num yoy-detail-total">
                            {yearTotal
                              ? metric === 'qty'
                                ? formatQtyValue(yearTotal.qty, unitLabel)
                                : `${formatMoneyShort(metric === 'profit' ? yearTotal.profit : yearTotal.net)} ₴`
                              : '—'}
                          </td>
                          <td className="is-num yoy-detail-muted">
                            {yearTotal?.avgPrice != null ? `${formatMoneyExact(yearTotal.avgPrice)} ₴` : '—'}
                          </td>
                          <td className="is-num yoy-detail-muted">
                            {marginPct !== null ? `${marginPct.toFixed(1)}%` : '—'}
                          </td>
                        </tr>
                      )
                    })}
                  </tbody>
                </table>
              </div>
            </>
          ) : null}
        </div>
      </td>
    </tr>
  )
})
