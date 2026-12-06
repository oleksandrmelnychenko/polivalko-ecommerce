import { IconTrendingDown, IconTrendingUp } from '@tabler/icons-react'
import { computeDelta, formatSignedCount, formatSignedMoney } from '../lib/reportPeriod'

type ReportDeltaProps = {
  current: number
  previous: number | null | undefined
  inverse?: boolean
  kind?: 'money' | 'count'
  showAbsolute?: boolean
  compact?: boolean
}

export function ReportDelta({
  current,
  previous,
  inverse = false,
  kind = 'money',
  showAbsolute = false,
  compact = false,
}: ReportDeltaProps) {
  const result = computeDelta(current, previous, inverse)
  if (!result) return null

  const absText = showAbsolute
    ? kind === 'money'
      ? formatSignedMoney(result.diff)
      : formatSignedCount(result.diff)
    : null

  const toneClass = result.kind === 'flat' ? 'is-flat' : result.good ? 'is-good' : 'is-bad'
  const Icon = result.kind === 'up' ? IconTrendingUp : result.kind === 'down' ? IconTrendingDown : null

  return (
    <span className={`rep-delta-wrap${compact ? ' is-compact' : ''}`}>
      <span className={`rep-delta ${toneClass}`}>
        {Icon ? <Icon size={13} stroke={2} aria-hidden="true" /> : null}
        {result.percentLabel}
      </span>
      {absText ? <span className={`rep-delta-abs ${toneClass}`}>{absText}</span> : null}
    </span>
  )
}
