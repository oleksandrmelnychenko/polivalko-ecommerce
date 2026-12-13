import { memo, useMemo, useState, type KeyboardEvent } from 'react'
import { useElementClientWidth } from '@/shared/ui/data-table/useElementClientWidth'
import './analytics-chart.css'

export type ChartPoint = {
  label: string
  axisLabel: string
  value: number | null
  low?: number
  high?: number
  previous?: number | null
}

type Props = {
  label: string
  points: readonly ChartPoint[]
  format: (value: number) => string
  variant: 'bars' | 'forecast'
  baseline?: number
  previousLabel?: string
}

const HEIGHT = 215
const PAD = { left: 52, right: 16, top: 15, bottom: 28 }
const compact = new Intl.NumberFormat('uk-UA', { notation: 'compact', maximumFractionDigits: 1 })

const AnalyticsChartTable = memo(function AnalyticsChartTable({
  points,
  paired,
  previousLabel,
  variant,
  format,
}: {
  points: readonly ChartPoint[]
  paired: boolean
  previousLabel: string
  variant: 'bars' | 'forecast'
  format: (value: number) => string
}) {
  return (
    <details className="pa-chart-details">
      <summary>Значення в таблиці</summary>
      <div className="pa-table-scroll">
        <table className="pa-table">
          <thead><tr><th scope="col">Період</th><th scope="col">Значення</th>{paired && <th scope="col">{previousLabel}</th>}{variant === 'forecast' ? <th scope="col">Діапазон</th> : null}</tr></thead>
          <tbody>
            {points.map((item) => (
              <tr key={item.label}>
                <td>{item.label}</td>
                <td>{item.value === null ? '—' : format(item.value)}</td>
                {paired && <td>{item.previous == null ? '—' : format(item.previous)}</td>}
                {variant === 'forecast' ? <td>{item.low === undefined || item.high === undefined ? '—' : `${format(item.low)} – ${format(item.high)}`}</td> : null}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </details>
  )
})

export const AnalyticsChart = memo(function AnalyticsChart({ label, points, format, variant, baseline, previousLabel = 'Рік тому' }: Props) {
  const [element, setElement] = useState<HTMLDivElement | null>(null)
  const [active, setActive] = useState<number | null>(null)
  const width = useElementClientWidth(element)
  const bottom = HEIGHT - PAD.bottom

  const geometry = useMemo(() => {
    const paired = variant === 'bars' && points.some((point) => point.previous !== undefined)
    let dataMin = 0
    let dataMax = Math.max(0, baseline ?? 0)
    for (const p of points) {
      if (p.low != null) {
        if (p.low < dataMin) dataMin = p.low
        if (p.low > dataMax) dataMax = p.low
      }
      if (p.value != null) {
        if (p.value < dataMin) dataMin = p.value
        if (p.value > dataMax) dataMax = p.value
      }
      if (p.high != null) {
        if (p.high < dataMin) dataMin = p.high
        if (p.high > dataMax) dataMax = p.high
      }
      if (p.previous != null) {
        if (p.previous < dataMin) dataMin = p.previous
        if (p.previous > dataMax) dataMax = p.previous
      }
    }
    const tickSize = tickStep(dataMax - dataMin)
    const min = Math.floor(dataMin / tickSize) * tickSize
    const max = Math.ceil(dataMax / tickSize) * tickSize || tickSize
    const span = max - min
    const ticks = Array.from({ length: Math.round(span / tickSize) + 1 }, (_, i) => min + i * tickSize)
    const tickLabels = ticks.map((tick) => compact.format(tick))
    const maxLabelLen = tickLabels.reduce((acc, text) => Math.max(acc, text.length), 3)
    const padLeft = Math.max(66, Math.ceil(maxLabelLen * 7.2) + 14)
    const plotWidth = Math.max(0, width - padLeft - PAD.right)
    const band = plotWidth / Math.max(1, points.length)
    const x = (i: number) => padLeft + (i + 0.5) * band
    const y = (value: number) => bottom - ((value - min) * (bottom - PAD.top)) / span
    const zero = y(0)
    const labelEvery = Math.max(1, Math.ceil(points.length / Math.max(1, Math.floor(plotWidth / 54))))

    let linePath = ''
    let bandPoints = ''
    if (variant === 'forecast' && plotWidth > 0) {
      const lineCommands: string[] = []
      const upper: string[] = []
      const lower: string[] = []
      let connecting = false
      for (let index = 0; index < points.length; index++) {
        const item = points[index]
        const px = x(index)
        if (item.high !== undefined) upper.push(`${px},${y(item.high)}`)
        if (item.low !== undefined) lower.push(`${px},${y(item.low)}`)
        if (item.value === null) {
          connecting = false
          continue
        }
        lineCommands.push(`${connecting ? 'L' : 'M'}${px},${y(item.value)}`)
        connecting = true
      }
      linePath = lineCommands.join(' ')
      if (upper.length > 1 && upper.length === lower.length) {
        bandPoints = [...upper, ...lower.reverse()].join(' ')
      }
    }
    const barWidth = Math.max(1, Math.min(22, band * (paired ? 0.34 : 0.62)))
    return { paired, min, span, ticks, tickLabels, padLeft, plotWidth, band, zero, labelEvery, linePath, bandPoints, barWidth }
  }, [baseline, bottom, points, variant, width])

  // Keep the axes and hit targets mounted when only the highlighted point changes.
  const plot = useMemo(() => {
    if (geometry.plotWidth <= 0) return null
    const { paired, min, span, ticks, tickLabels, padLeft, band, zero, labelEvery, linePath, bandPoints, barWidth } = geometry
    const x = (i: number) => padLeft + (i + 0.5) * band
    const y = (value: number) => bottom - ((value - min) * (bottom - PAD.top)) / span
    return (
      <g aria-hidden="true">
        {ticks.map((tick, tickIndex) => (
          <g key={tick}>
            <line className="pa-chart-grid" x1={padLeft} x2={width - PAD.right} y1={y(tick)} y2={y(tick)} />
            <text className="pa-chart-axis" x={padLeft - 8} y={y(tick)} dy="0.32em" textAnchor="end">{tickLabels[tickIndex]}</text>
          </g>
        ))}
        {baseline !== undefined ? (
          <line className="pa-chart-reference" x1={padLeft} x2={width - PAD.right} y1={y(baseline)} y2={y(baseline)} />
        ) : null}
        {bandPoints ? (
          <polygon className="pa-chart-band" points={bandPoints} />
        ) : null}
        {variant === 'forecast' ? <path className="pa-chart-line" d={linePath} /> : null}
        {points.map((item, i) => {
          const position = x(i)
          const height = item.value === null ? 0 : Math.abs(zero - y(item.value))
          return (
            <g key={item.label}>
              {variant === 'bars' && item.value !== null && height > 0 ? (
                <rect className="pa-chart-bar" x={position - barWidth * (paired ? 1 : 0.5)} y={Math.min(zero, y(item.value))} width={barWidth} height={height} rx={Math.min(3, barWidth / 2)} />
              ) : null}
              {paired && item.previous != null && <rect fill="#8291a6" x={position} y={Math.min(zero, y(item.previous))} width={barWidth} height={Math.abs(zero - y(item.previous))} rx={2} />}
              {i % labelEvery === 0 && (i === 0 || i < points.length - labelEvery / 2) ? (
                <text className="pa-chart-axis" x={position} y={HEIGHT - 9} textAnchor="middle">{item.axisLabel}</text>
              ) : null}
              <rect className="pa-chart-hit" x={position - band / 2} y={PAD.top} width={band} height={bottom - PAD.top} onPointerEnter={() => setActive(i)} onPointerDown={() => setActive(i)} />
            </g>
          )
        })}
      </g>
    )
  }, [baseline, bottom, geometry, points, variant, width])

  const { paired, min, span, padLeft, plotWidth, band, zero, barWidth } = geometry
  const y = (value: number) => bottom - ((value - min) * (bottom - PAD.top)) / span
  const point = active === null ? undefined : points[active]

  const activeX = padLeft + ((active ?? 0) + 0.5) * band
  const activeHeight = point?.value == null ? 0 : Math.abs(zero - y(point.value))

  function onKeyDown(event: KeyboardEvent<SVGSVGElement>) {
    const direction = event.key === 'ArrowLeft' ? -1 : event.key === 'ArrowRight' ? 1 : 0
    if (event.key === 'Home' || event.key === 'End') {
      event.preventDefault()
      setActive(event.key === 'Home' ? 0 : points.length - 1)
    } else if (direction) {
      event.preventDefault()
      setActive((index) => Math.max(0, Math.min(points.length - 1, (index ?? 0) + direction)))
    }
  }

  return (
    <div className="pa-chart" ref={setElement}>
      <div className="pa-chart-readout" aria-live="polite">
        {point ? (
          <><span>{point.label}</span><strong>{point.value === null ? 'Даних немає' : format(point.value)}</strong>
            {paired && <span>{previousLabel} · {point.previous == null ? '—' : format(point.previous)}</span>}
            {point.low !== undefined && point.high !== undefined ? <span>{format(point.low)} – {format(point.high)}</span> : null}</>
        ) : null}
      </div>
      {plotWidth > 0 ? (
        <svg
          width={width}
          height={HEIGHT}
          role="group"
          tabIndex={0}
          aria-label={`${label}. Стрілки ліворуч і праворуч перемикають значення.`}
          onKeyDown={onKeyDown}
          onFocus={() => setActive((index) => index ?? 0)}
          onBlur={() => setActive(null)}
          onPointerLeave={() => setActive(null)}
        >
          {plot}
          {point && active !== null && (
            <g aria-hidden="true" pointerEvents="none">
              {variant === 'bars' && point.value !== null && activeHeight > 0 && (
                <rect className="pa-chart-bar" data-active="true" x={activeX - barWidth * (paired ? 1 : 0.5)} y={Math.min(zero, y(point.value))} width={barWidth} height={activeHeight} rx={Math.min(3, barWidth / 2)} />
              )}
              <line className="pa-chart-cursor" x1={activeX} x2={activeX} y1={PAD.top} y2={bottom} />
              {point.value !== null && variant !== 'bars' && <circle className="pa-chart-dot" cx={activeX} cy={y(point.value)} r={4} />}
            </g>
          )}
        </svg>
      ) : null}
      <AnalyticsChartTable points={points} paired={paired} previousLabel={previousLabel} variant={variant} format={format} />
    </div>
  )
})

function tickStep(range: number) {
  if (range <= 0) return 1
  const target = range / 4
  const magnitude = 10 ** Math.floor(Math.log10(target))
  const factor = [1, 2, 2.5, 5, 10].find((value) => value * magnitude >= target) ?? 10
  return factor * magnitude
}
