import { Tooltip } from '@mantine/core'
import { useId } from 'react'
import type { PriceHistoryPointDto } from '../api/types'
import { formatMoneyCompact, formatSignedPercent, type MarketStats } from '../lib/formulaEngine'

export function PriceSparkline({
  history,
  currentPrice,
}: {
  history: readonly PriceHistoryPointDto[]
  currentPrice: number | null
}) {
  const gradId = useId()
  const points: number[] = []
  for (const item of history) {
    if (item.price !== null && Number.isFinite(item.price) && item.price > 0) {
      points.push(item.price)
    }
  }
  if (currentPrice !== null && Number.isFinite(currentPrice) && currentPrice > 0) {
    if (points.length === 0 || Math.abs(points[points.length - 1]! - currentPrice) >= 0.01) {
      points.push(currentPrice)
    }
  }

  if (points.length < 2) return null

  const width = 58
  const height = 18
  const padX = 2
  const padY = 3
  const min = Math.min(...points)
  const max = Math.max(...points)
  const span = max - min

  const coords = points.map((val, idx) => {
    const x = padX + (idx / (points.length - 1)) * (width - padX * 2)
    const y =
      span < 0.01
        ? height / 2
        : height - padY - ((val - min) / span) * (height - padY * 2)
    return { x, y }
  })

  const polyline = coords.map((c) => `${c.x.toFixed(1)},${c.y.toFixed(1)}`).join(' ')
  const area = `${coords[0]!.x.toFixed(1)},${height} ${polyline} ${coords[coords.length - 1]!.x.toFixed(1)},${height}`
  const first = points[0]!
  const last = points[points.length - 1]!
  const stroke = last < first - 0.01 ? '#e03131' : last > first + 0.01 ? '#00a046' : '#868e96'
  const lastCoord = coords[coords.length - 1]!

  return (
    <svg
      className="pb-sparkline"
      width={width}
      height={height}
      viewBox={`0 0 ${width} ${height}`}
      aria-hidden="true"
    >
      <defs>
        <linearGradient id={gradId} x1="0" y1="0" x2="0" y2="1">
          <stop offset="0%" stopColor={stroke} stopOpacity={0.2} />
          <stop offset="100%" stopColor={stroke} stopOpacity={0} />
        </linearGradient>
      </defs>
      <polygon points={area} fill={`url(#${gradId})`} />
      <polyline
        fill="none"
        stroke={stroke}
        strokeWidth="1.5"
        strokeLinecap="round"
        strokeLinejoin="round"
        points={polyline}
      />
      <circle cx={lastCoord.x} cy={lastCoord.y} r="2" fill={stroke} />
    </svg>
  )
}

export function MarketRangeSummary({
  ourPrice,
  stats,
  highlightThresholdPct,
}: {
  ourPrice: number
  stats: MarketStats
  highlightThresholdPct: number
}) {
  if (stats.validPriceCount === 0 || stats.min === null || stats.max === null || stats.avg === null) {
    return <span className="pb-muted-dash">Немає цін</span>
  }

  const diffMin = stats.diffVsMinPct ?? 0
  const tone =
    stats.position === 'cheaper' || stats.position === 'equal'
      ? 'good'
      : diffMin > highlightThresholdPct
        ? 'danger'
        : 'warn'

  const corridorMin = ourPrice > 0 ? Math.min(stats.min, ourPrice) : stats.min
  const corridorMax = ourPrice > 0 ? Math.max(stats.max, ourPrice) : stats.max
  const span = corridorMax - corridorMin
  const compLeftPct = span < 0.01 ? 15 : ((stats.min - corridorMin) / span) * 100
  const compRightPct = span < 0.01 ? 85 : ((stats.max - corridorMin) / span) * 100
  const ourPct = stats.visualRatio !== null ? stats.visualRatio * 100 : 50

  const tooltipLabel = `Ринок (${stats.validPriceCount}): мін ${formatMoneyCompact(stats.min)} · сер ${formatMoneyCompact(stats.avg)} · мед ${formatMoneyCompact(stats.median)} · макс ${formatMoneyCompact(stats.max)}. Наша ціна: ${formatMoneyCompact(ourPrice)} (${formatSignedPercent(stats.diffVsMinPct)} до мін.)`

  return (
    <Tooltip label={tooltipLabel} multiline maw={320}>
      <div className="pb-market-cell">
        <div className="pb-market-numbers">
          <span className="pb-market-min" title="Мінімальна ціна конкурентів">
            {formatMoneyCompact(stats.min)}
          </span>
          <span className="pb-market-sep">/</span>
          <span className="pb-market-avg" title="Середня ціна конкурентів">
            {formatMoneyCompact(stats.avg)}
          </span>
          {stats.max > stats.min + 0.01 ? (
            <>
              <span className="pb-market-sep">/</span>
              <span className="pb-market-max" title="Максимальна ціна конкурентів">
                {formatMoneyCompact(stats.max)}
              </span>
            </>
          ) : null}
        </div>
        <div className="pb-range-track" aria-hidden="true">
          <span
            className="pb-range-corridor"
            style={{
              left: `${Math.max(0, Math.min(100, compLeftPct))}%`,
              width: `${Math.max(6, Math.min(100, compRightPct - compLeftPct))}%`,
            }}
          />
          <span
            className={`pb-range-marker is-${tone}`}
            style={{ left: `${Math.max(4, Math.min(96, ourPct))}%` }}
          />
        </div>
      </div>
    </Tooltip>
  )
}
