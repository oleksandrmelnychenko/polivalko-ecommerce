import { Tooltip } from '@mantine/core'
import { IconInfoCircle, type Icon } from '@tabler/icons-react'
import type { ReactNode } from 'react'
import './metric-card.css'

export function MetricLabel({ icon: Glyph, hint, children }: { icon: Icon; hint?: string; children: ReactNode }) {
  return (
    <span className="metric-label">
      <Glyph size={16} stroke={1.7} aria-hidden="true" />
      <span className="metric-label-text">{children}</span>
      {hint ? (
        <Tooltip label={hint} multiline maw={260} withArrow openDelay={120}>
          <span className="metric-hint" tabIndex={0} aria-label={hint}>
            <IconInfoCircle size={14} stroke={1.8} aria-hidden="true" />
          </span>
        </Tooltip>
      ) : null}
    </span>
  )
}

export function MetricTile({ icon, label, hint, children }: { icon: Icon; label: string; hint?: string; children: ReactNode }) {
  return <li className="metric-tile"><MetricLabel icon={icon} hint={hint}>{label}</MetricLabel>{children}</li>
}

export function MetricTrack({ value, max, muted = false }: { value: number; max: number; muted?: boolean }) {
  const percent = max > 0 ? Math.min(100, Math.max(0, value / max * 100)) : 0
  return <span className="metric-track" aria-hidden="true"><span data-muted={muted || undefined} style={{ width: `${percent}%` }} /></span>
}
