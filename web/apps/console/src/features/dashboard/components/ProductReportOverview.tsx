import { IconChevronDown } from '@tabler/icons-react'
import type { ReactNode } from 'react'
import { DeltaChip } from './DeltaChip'

type OverviewProps = {
  value: string
  label: string
  period: string
  comparison?: {
    current: number
    previous: number
    previousText: string
    label: string
  }
  groups: [{ label: string; count: number }, { label: string; count: number }]
}

export function ProductReportOverview({ value, label, period, comparison, groups }: OverviewProps) {
  const total = groups[0].count + groups[1].count
  const share = total ? groups[0].count / total : 0
  return (
    <div className="report-overview">
      <div className="report-lead">
        <div className="report-value-row">
          <strong className="report-value">{value}</strong>
          {comparison ? <DeltaChip current={comparison.current} previous={comparison.previous} /> : null}
        </div>
        <span>{label}</span>
        {comparison ? (
          <small className="report-compare-line">
            {comparison.label}: <strong>{comparison.previousText}</strong>
          </small>
        ) : null}
      </div>
      <div className="report-distribution">
        <div className="report-dot-track" data-empty={!total || undefined} aria-hidden="true">
          <i style={{ width: `${share * 100}%` }} />
        </div>
        <dl className="report-legend">
          {groups.map((group) => (
            <div key={group.label}>
              <dt>{group.label}</dt>
              <dd>{group.count.toLocaleString('uk-UA')}</dd>
            </div>
          ))}
        </dl>
      </div>
      <small className="report-period">{period}</small>
    </div>
  )
}

export function ProductReportDetails({ label, children }: { label: string; children: ReactNode }) {
  return (
    <details className="report-details">
      <summary>
        {label}
        <IconChevronDown size={16} aria-hidden="true" />
      </summary>
      {children}
    </details>
  )
}
