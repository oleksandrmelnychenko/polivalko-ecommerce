import {
  IconAlertTriangle,
  IconArrowDownRight,
  IconArrowUpRight,
  IconCheck,
  IconLink,
} from '@tabler/icons-react'
import { formatSignedPercent } from '../lib/formulaEngine'

export type KpiQuickFilter = 'all' | 'linked' | 'cheaper' | 'pricier' | 'margin_warn' | 'dirty'

export type BenchmarkKpiMetrics = {
  totalProducts: number
  linkedProducts: number
  cheaperCount: number
  pricierCount: number
  severePricierCount: number
  marginWarningCount: number
  dirtyCount: number
  currentAvgMarginPct: number | null
  projectedAvgMarginPct: number | null
  projectedMarginDeltaUah: number
}

const intFmt = new Intl.NumberFormat('uk-UA')
const signedUahFmt = new Intl.NumberFormat('uk-UA', {
  minimumFractionDigits: 0,
  maximumFractionDigits: 0,
  signDisplay: 'always',
})

export function BenchmarkKpiStrip({
  metrics,
  activeFilter,
  onSelectFilter,
}: {
  metrics: BenchmarkKpiMetrics
  activeFilter: KpiQuickFilter
  onSelectFilter: (next: KpiQuickFilter) => void
}) {
  const linkCoveragePct =
    metrics.totalProducts > 0 ? Math.round((metrics.linkedProducts / metrics.totalProducts) * 100) : 0

  const marginDeltaPct =
    metrics.currentAvgMarginPct !== null && metrics.projectedAvgMarginPct !== null
      ? Math.round((metrics.projectedAvgMarginPct - metrics.currentAvgMarginPct) * 10) / 10
      : null

  function toggle(target: KpiQuickFilter) {
    onSelectFilter(activeFilter === target ? 'all' : target)
  }

  return (
    <div className="pb-kpi-strip" role="region" aria-label="Позиція на ринку та зведення">
      <button
        type="button"
        className={`pb-kpi-card ${activeFilter === 'linked' ? 'is-active' : ''}`}
        onClick={() => toggle('linked')}
      >
        <div className="pb-kpi-head">
          <span className="pb-kpi-icon is-neutral">
            <IconLink size={15} />
          </span>
          <span className="pb-kpi-label">Покриття сайтів</span>
        </div>
        <div className="pb-kpi-value-row">
          <strong className="pb-kpi-value">
            {intFmt.format(metrics.linkedProducts)}
            <small> / {intFmt.format(metrics.totalProducts)}</small>
          </strong>
          <span className="pb-kpi-pill is-neutral">{linkCoveragePct}%</span>
        </div>
        <div className="pb-kpi-bar">
          <span style={{ width: `${linkCoveragePct}%` }} />
        </div>
      </button>

      <button
        type="button"
        className={`pb-kpi-card ${activeFilter === 'cheaper' ? 'is-active' : ''}`}
        onClick={() => toggle('cheaper')}
      >
        <div className="pb-kpi-head">
          <span className="pb-kpi-icon is-good">
            <IconArrowDownRight size={15} />
          </span>
          <span className="pb-kpi-label">Дешевші / в ринку</span>
        </div>
        <div className="pb-kpi-value-row">
          <strong className="pb-kpi-value is-good">{intFmt.format(metrics.cheaperCount)}</strong>
          <span className="pb-kpi-sub">вигідна ціна</span>
        </div>
      </button>

      <button
        type="button"
        className={`pb-kpi-card ${activeFilter === 'pricier' ? 'is-active' : ''}`}
        onClick={() => toggle('pricier')}
      >
        <div className="pb-kpi-head">
          <span className="pb-kpi-icon is-warn">
            <IconArrowUpRight size={15} />
          </span>
          <span className="pb-kpi-label">Дорожчі за ринок</span>
        </div>
        <div className="pb-kpi-value-row">
          <strong className={`pb-kpi-value ${metrics.pricierCount > 0 ? 'is-warn' : ''}`}>
            {intFmt.format(metrics.pricierCount)}
          </strong>
          {metrics.severePricierCount > 0 ? (
            <span className="pb-kpi-pill is-danger">суттєво: {intFmt.format(metrics.severePricierCount)}</span>
          ) : (
            <span className="pb-kpi-sub">вище мін. конкурента</span>
          )}
        </div>
      </button>

      <button
        type="button"
        className={`pb-kpi-card ${activeFilter === 'margin_warn' ? 'is-active' : ''}`}
        onClick={() => toggle('margin_warn')}
      >
        <div className="pb-kpi-head">
          <span className="pb-kpi-icon is-danger">
            <IconAlertTriangle size={15} />
          </span>
          <span className="pb-kpi-label">Контроль маржі</span>
        </div>
        <div className="pb-kpi-value-row">
          <strong className={`pb-kpi-value ${metrics.marginWarningCount > 0 ? 'is-danger' : ''}`}>
            {intFmt.format(metrics.marginWarningCount)}
          </strong>
          <span className="pb-kpi-sub">
            {metrics.currentAvgMarginPct !== null
              ? `сер. маржа ${metrics.currentAvgMarginPct.toFixed(1)}%`
              : 'нижче мін. порогу'}
          </span>
        </div>
      </button>

      <button
        type="button"
        className={`pb-kpi-card is-draft-card ${activeFilter === 'dirty' ? 'is-active' : ''} ${metrics.dirtyCount > 0 ? 'has-drafts' : ''}`}
        onClick={() => toggle('dirty')}
      >
        <div className="pb-kpi-head">
          <span className="pb-kpi-icon is-brand">
            <IconCheck size={15} />
          </span>
          <span className="pb-kpi-label">Чернетка змін</span>
        </div>
        <div className="pb-kpi-value-row">
          <strong className="pb-kpi-value">{intFmt.format(metrics.dirtyCount)}</strong>
          {metrics.dirtyCount > 0 && marginDeltaPct !== null ? (
            <span className={`pb-kpi-pill ${marginDeltaPct >= 0 ? 'is-good' : 'is-warn'}`}>
              маржа {formatSignedPercent(marginDeltaPct)} ({signedUahFmt.format(metrics.projectedMarginDeltaUah)} ₴)
            </span>
          ) : (
            <span className="pb-kpi-sub">готово до запису</span>
          )}
        </div>
      </button>
    </div>
  )
}
