import { IconArrowDownRight, IconArrowUpRight, IconBox, IconTrendingUp } from '@tabler/icons-react'
import { MetricLabel } from '@/shared/ui/MetricCard'
import type { YoyCategoryNode, YoyDelta, YoyMetric, YoyTrend, YoyYearCell } from '../../api/businessAnalytics'
import {
  deltaForMetric,
  formatDeltaAbs,
  formatDeltaPct,
  formatMetricValue,
  metricValueOrZero,
  UNKNOWN_CATEGORY_ID,
} from './yoyUtils'

type Props = {
  compareYear: string | null
  baseYear: string | null
  metric: YoyMetric
  windowLabel: string
  grandByYear: Record<string, YoyYearCell>
  grandDelta: YoyDelta
  grandMixedUnits: boolean
  grandUnit: string
  roots: YoyCategoryNode[]
  activeSkusCompare: number
  activeSkusBase: number
  newSkusCount: number
  lostSkusCount: number
  onFocusGroup: (groupId: string) => void
  onSelectTrend: (trend: YoyTrend) => void
}

const METRIC_TITLES: Record<YoyMetric, string> = {
  net: 'Чистий оборот',
  profit: 'Валовий прибуток',
  qty: 'Продана кількість',
}

export function YoyKpiStrip({
  compareYear,
  baseYear,
  metric,
  windowLabel,
  grandByYear,
  grandDelta,
  grandMixedUnits,
  grandUnit,
  roots,
  activeSkusCompare,
  activeSkusBase,
  newSkusCount,
  lostSkusCount,
  onFocusGroup,
  onSelectTrend,
}: Props) {
  const grandD = deltaForMetric(grandDelta, metric)
  const pool = roots.filter((r) => r.id !== UNKNOWN_CATEGORY_ID)
  const candidates = pool.length > 0 ? pool : roots

  let topGrowing: YoyCategoryNode | null = null
  let topFalling: YoyCategoryNode | null = null
  for (const node of candidates) {
    const d = deltaForMetric(node.delta, metric).abs
    if (d === null) continue
    if (d > 0 && (!topGrowing || d > (deltaForMetric(topGrowing.delta, metric).abs ?? 0))) {
      topGrowing = node
    }
    if (d < 0 && (!topFalling || d < (deltaForMetric(topFalling.delta, metric).abs ?? 0))) {
      topFalling = node
    }
  }

  const topGD = topGrowing ? deltaForMetric(topGrowing.delta, metric) : null
  const topFD = topFalling ? deltaForMetric(topFalling.delta, metric) : null
  const skuDiff = activeSkusCompare - activeSkusBase

  return (
    <div className="yoy-kpi-strip">
      <div className="pa-card yoy-kpi-card">
        <MetricLabel icon={IconTrendingUp} hint={windowLabel}>
          {METRIC_TITLES[metric]} {compareYear ? `· ${compareYear}` : ''}
        </MetricLabel>
        <div className="yoy-kpi-main">
          <strong>
            {formatMetricValue(compareYear ? grandByYear[compareYear] : undefined, metric, {
              unit: grandUnit,
              mixedUnits: grandMixedUnits,
              withCurrency: metric !== 'qty',
            })}
          </strong>
          {baseYear ? (
            <span className="yoy-delta-pill" data-tone={grandDelta.status}>
              {formatDeltaPct(grandD.pct, grandDelta.status)}
            </span>
          ) : null}
        </div>
        <div className="yoy-kpi-sub">
          {baseYear ? (
            <>
              <span>
                {formatDeltaAbs(grandD.abs, metric, { unit: grandUnit, mixedUnits: grandMixedUnits })} до {baseYear}
              </span>
              <span className="yoy-kpi-muted">
                ({formatMetricValue(grandByYear[baseYear], metric, { unit: grandUnit, mixedUnits: grandMixedUnits, withCurrency: metric !== 'qty' })})
              </span>
            </>
          ) : (
            <span className="yoy-kpi-muted">{windowLabel}</span>
          )}
        </div>
      </div>

      <button
        type="button"
        className="pa-card yoy-kpi-card yoy-kpi-card--interactive"
        disabled={!topGrowing}
        onClick={() => topGrowing && onFocusGroup(topGrowing.id)}
      >
        <MetricLabel icon={IconArrowUpRight} hint="Натисніть, щоб розкрити групу з найбільшим приростом">
          Найбільший ріст
        </MetricLabel>
        {topGrowing && topGD ? (
          <>
            <div className="yoy-kpi-main">
              <strong className="yoy-tone-up">
                {formatDeltaAbs(topGD.abs, metric, { unit: topGrowing.unit, mixedUnits: topGrowing.mixedUnits })}
              </strong>
              <span className="yoy-delta-pill" data-tone={topGrowing.delta.status}>
                {formatDeltaPct(topGD.pct, topGrowing.delta.status)}
              </span>
            </div>
            <div className="yoy-kpi-sub">
              <span className="yoy-kpi-group-name" title={topGrowing.name}>
                {topGrowing.name}
              </span>
              <span className="yoy-kpi-muted">
                {compareYear ? formatMetricValue(topGrowing.byYear[compareYear], metric, { unit: topGrowing.unit, mixedUnits: topGrowing.mixedUnits, withCurrency: metric !== 'qty' }) : ''}
              </span>
            </div>
          </>
        ) : (
          <div className="yoy-kpi-empty">Немає груп зі зростанням</div>
        )}
      </button>

      <button
        type="button"
        className="pa-card yoy-kpi-card yoy-kpi-card--interactive"
        disabled={!topFalling}
        onClick={() => topFalling && onFocusGroup(topFalling.id)}
      >
        <MetricLabel icon={IconArrowDownRight} hint="Натисніть, щоб розкрити групу з найбільшим просіданням">
          Найбільше падіння
        </MetricLabel>
        {topFalling && topFD ? (
          <>
            <div className="yoy-kpi-main">
              <strong className="yoy-tone-down">
                {formatDeltaAbs(topFD.abs, metric, { unit: topFalling.unit, mixedUnits: topFalling.mixedUnits })}
              </strong>
              <span className="yoy-delta-pill" data-tone={topFalling.delta.status}>
                {formatDeltaPct(topFD.pct, topFalling.delta.status)}
              </span>
            </div>
            <div className="yoy-kpi-sub">
              <span className="yoy-kpi-group-name" title={topFalling.name}>
                {topFalling.name}
              </span>
              <span className="yoy-kpi-muted">
                {compareYear
                  ? `${metricValueOrZero(topFalling.byYear, compareYear, metric) === 0 ? '0' : formatMetricValue(topFalling.byYear[compareYear], metric, { unit: topFalling.unit, mixedUnits: topFalling.mixedUnits, withCurrency: metric !== 'qty' })}`
                  : ''}
              </span>
            </div>
          </>
        ) : (
          <div className="yoy-kpi-empty">Немає груп із падінням</div>
        )}
      </button>

      <div className="pa-card yoy-kpi-card">
        <MetricLabel icon={IconBox} hint="Кількість унікальних позицій із продажами у вибраному вікні">
          Позицій у продажах
        </MetricLabel>
        <div className="yoy-kpi-main">
          <strong>{activeSkusCompare.toLocaleString('uk-UA')}</strong>
          {baseYear ? (
            <span className="yoy-kpi-muted">
              vs {activeSkusBase.toLocaleString('uk-UA')} ({skuDiff > 0 ? `+${skuDiff}` : skuDiff < 0 ? `−${Math.abs(skuDiff)}` : '0'})
            </span>
          ) : null}
        </div>
        <div className="yoy-kpi-chips">
          {newSkusCount > 0 ? (
            <button type="button" className="yoy-mini-chip is-new" onClick={() => onSelectTrend('new')}>
              +{newSkusCount} нових
            </button>
          ) : null}
          {lostSkusCount > 0 ? (
            <button type="button" className="yoy-mini-chip is-lost" onClick={() => onSelectTrend('lost')}>
              −{lostSkusCount} зникли
            </button>
          ) : null}
          {newSkusCount === 0 && lostSkusCount === 0 ? (
            <span className="yoy-kpi-muted">Без нових або вибулих SKU</span>
          ) : null}
        </div>
      </div>
    </div>
  )
}
