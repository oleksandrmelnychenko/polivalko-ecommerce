import {
  IconAlertTriangle,
  IconArrowDownRight,
  IconArrowUpRight,
  IconBox,
  IconTrendingUp,
} from '@tabler/icons-react'
import { MetricLabel } from '@/shared/ui/MetricCard'
import type {
  YoyCategoryNode,
  YoyDelta,
  YoyMetric,
  YoySummaryPairStats,
  YoyTrend,
  YoyYearCell,
} from '../../api/businessAnalytics'
import {
  deltaForMetric,
  formatDeltaAbs,
  formatDeltaPct,
  formatMetricValue,
  formatYoyUnit,
  isOtherBucketId,
} from './yoyUtils'

type Props = {
  compareYear: string | null
  baseYear: string | null
  metric: YoyMetric
  groupBy: 'category' | 'brand'
  trend: YoyTrend
  stockoutOnly: boolean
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
  stockoutFallingCount: number
  skuCountByYear?: Record<string, number>
  skuPairStats?: Record<string, YoySummaryPairStats>
  onFocusGroup: (groupId: string) => void
  onSelectTrend: (trend: YoyTrend) => void
  onToggleStockout: () => void
}

const METRIC_TITLES: Record<YoyMetric, string> = {
  net: 'Чистий обсяг продажів',
  profit: 'Валовий прибуток',
  qty: 'Продано (кількість)',
}

export function YoyKpiStrip({
  compareYear,
  baseYear,
  metric,
  groupBy,
  trend,
  stockoutOnly,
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
  stockoutFallingCount,
  skuCountByYear,
  skuPairStats,
  onFocusGroup,
  onSelectTrend,
  onToggleStockout,
}: Props) {
  const grandD = deltaForMetric(grandDelta, metric)
  const grandUnitLabel = formatYoyUnit(grandUnit)
  const pool = roots.filter((r) => !isOtherBucketId(r.id))
  const candidates = pool.length > 0 ? pool : roots
  const entityGenitive = groupBy === 'brand' ? 'брендів' : 'категорій'
  const entityAccusative = groupBy === 'brand' ? 'бренду' : 'категорії'

  // Avoid cross-unit ranking in qty mode when categories use different units (e.g. м vs шт)
  const canRankUnits = metric !== 'qty' || !grandMixedUnits

  let topGrowing: YoyCategoryNode | null = null
  let topFalling: YoyCategoryNode | null = null
  if (canRankUnits) {
    for (const node of candidates) {
      if (metric === 'qty' && node.mixedUnits) continue
      const d = deltaForMetric(node.delta, metric).abs
      if (d === null) continue
      if (d > 0 && (!topGrowing || d > (deltaForMetric(topGrowing.delta, metric).abs ?? 0))) {
        topGrowing = node
      }
      if (d < 0 && (!topFalling || d < (deltaForMetric(topFalling.delta, metric).abs ?? 0))) {
        topFalling = node
      }
    }
  }

  const topGD = topGrowing ? deltaForMetric(topGrowing.delta, metric) : null
  const topFD = topFalling ? deltaForMetric(topFalling.delta, metric) : null

  // Live 0ms SKU counts for the currently selected (baseYear, compareYear) pair
  const pairKey = baseYear && compareYear ? `${baseYear}|${compareYear}` : null
  const livePair = pairKey && skuPairStats ? skuPairStats[pairKey] : undefined
  const curSkus = livePair?.activeCompare ?? (compareYear && skuCountByYear ? skuCountByYear[compareYear] ?? activeSkusCompare : activeSkusCompare)
  const prevSkus = livePair?.activeBase ?? (baseYear && skuCountByYear ? skuCountByYear[baseYear] ?? activeSkusBase : activeSkusBase)
  const liveNew = livePair?.newCount ?? newSkusCount
  const liveLost = livePair?.lostCount ?? lostSkusCount
  const liveStockoutFalling = livePair?.stockoutFallingCount ?? stockoutFallingCount
  const skuDiff = curSkus - prevSkus

  const grandPillVisible = Boolean(baseYear) && !(metric === 'qty' && grandMixedUnits) && (grandD.abs !== null || grandDelta.status === 'new' || grandDelta.status === 'lost')

  return (
    <div className="yoy-kpi-strip">
      <div className="pa-card yoy-kpi-card">
        <MetricLabel icon={IconTrendingUp} hint={windowLabel}>
          {METRIC_TITLES[metric]} {compareYear ? `· ${compareYear}` : ''}
        </MetricLabel>
        <div className="yoy-kpi-main">
          <strong>
            {formatMetricValue(compareYear ? grandByYear[compareYear] : undefined, metric, {
              unit: grandUnitLabel,
              mixedUnits: grandMixedUnits,
              withCurrency: metric !== 'qty',
            })}
          </strong>
          {grandPillVisible ? (
            <span className="yoy-delta-pill" data-tone={grandDelta.status}>
              {formatDeltaPct(grandD.pct, grandDelta.status)}
            </span>
          ) : null}
        </div>
        <div className="yoy-kpi-sub">
          {baseYear ? (
            <>
              <span>
                {formatDeltaAbs(grandD.abs, metric, { unit: grandUnitLabel, mixedUnits: grandMixedUnits })} до {baseYear}
              </span>
              <span className="yoy-kpi-muted">
                ({formatMetricValue(grandByYear[baseYear], metric, {
                  unit: grandUnitLabel,
                  mixedUnits: grandMixedUnits,
                  withCurrency: metric !== 'qty',
                })})
              </span>
            </>
          ) : (
            <span className="yoy-kpi-muted">{windowLabel}</span>
          )}
        </div>
      </div>

      <div className="pa-card yoy-kpi-card" data-interactive={Boolean(topGrowing) || undefined}>
        <MetricLabel icon={IconArrowUpRight} hint={`Натисніть на показник, щоб перейти до ${entityAccusative} з найбільшим приростом`}>
          Найбільший приріст
        </MetricLabel>
        {!canRankUnits ? (
          <div className="yoy-kpi-empty">Різні одиниці виміру — оберіть «Оборот» або «Прибуток»</div>
        ) : topGrowing && topGD ? (
          <button
            type="button"
            className="yoy-kpi-action"
            onClick={() => onFocusGroup(topGrowing.id)}
          >
            <div className="yoy-kpi-main">
              <strong className="yoy-tone-up">
                {formatDeltaAbs(topGD.abs, metric, {
                  unit: formatYoyUnit(topGrowing.unit),
                  mixedUnits: topGrowing.mixedUnits,
                })}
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
                {compareYear
                  ? formatMetricValue(topGrowing.byYear[compareYear], metric, {
                      unit: formatYoyUnit(topGrowing.unit),
                      mixedUnits: topGrowing.mixedUnits,
                      withCurrency: metric !== 'qty',
                    })
                  : ''}
              </span>
            </div>
          </button>
        ) : (
          <div className="yoy-kpi-empty">Немає {entityGenitive} зі зростанням</div>
        )}
      </div>

      <div className="pa-card yoy-kpi-card" data-interactive={Boolean(topFalling) || undefined}>
        <MetricLabel icon={IconArrowDownRight} hint={`Натисніть на показник, щоб перейти до ${entityAccusative} з найбільшим падінням`}>
          Найбільше падіння
        </MetricLabel>
        {!canRankUnits ? (
          <div className="yoy-kpi-empty">Різні одиниці виміру — оберіть «Оборот» або «Прибуток»</div>
        ) : topFalling && topFD ? (
          <button
            type="button"
            className="yoy-kpi-action"
            onClick={() => onFocusGroup(topFalling.id)}
          >
            <div className="yoy-kpi-main">
              <strong className="yoy-tone-down">
                {formatDeltaAbs(topFD.abs, metric, {
                  unit: formatYoyUnit(topFalling.unit),
                  mixedUnits: topFalling.mixedUnits,
                })}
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
                  ? formatMetricValue(topFalling.byYear[compareYear], metric, {
                      unit: formatYoyUnit(topFalling.unit),
                      mixedUnits: topFalling.mixedUnits,
                      withCurrency: metric !== 'qty',
                    })
                  : ''}
              </span>
            </div>
          </button>
        ) : (
          <div className="yoy-kpi-empty">Немає {entityGenitive} із падінням</div>
        )}
      </div>

      <div className="pa-card yoy-kpi-card">
        <MetricLabel icon={IconBox} hint="Кількість унікальних товарів із продажами у вибраному періоді">
          Позицій у продажах
        </MetricLabel>
        <div className="yoy-kpi-main">
          <strong>{curSkus.toLocaleString('uk-UA')}</strong>
          {baseYear ? (
            <span className="yoy-kpi-muted">
              було {prevSkus.toLocaleString('uk-UA')} ({skuDiff > 0 ? `+${skuDiff}` : skuDiff < 0 ? `−${Math.abs(skuDiff)}` : '0'})
            </span>
          ) : null}
        </div>
        <div className="yoy-kpi-chips">
          {baseYear && liveNew > 0 ? (
            <button
              type="button"
              className="yoy-mini-chip is-new"
              aria-pressed={trend === 'new'}
              data-active={trend === 'new' || undefined}
              onClick={() => onSelectTrend('new')}
            >
              +{liveNew} нових
            </button>
          ) : null}
          {baseYear && liveLost > 0 ? (
            <button
              type="button"
              className="yoy-mini-chip is-lost"
              aria-pressed={trend === 'lost'}
              data-active={trend === 'lost' || undefined}
              onClick={() => onSelectTrend('lost')}
            >
              {liveLost} без продажів
            </button>
          ) : null}
          {baseYear && liveStockoutFalling > 0 ? (
            <button
              type="button"
              className="yoy-mini-chip is-stockout"
              aria-pressed={stockoutOnly}
              data-active={stockoutOnly || undefined}
              title="Показати позиції із падінням продажів, яких зараз немає на складі (залишок = 0)"
              onClick={onToggleStockout}
            >
              <IconAlertTriangle size={11} aria-hidden="true" />
              {liveStockoutFalling} без залишку
            </button>
          ) : null}
          {!baseYear || (liveNew === 0 && liveLost === 0 && liveStockoutFalling === 0) ? (
            <span className="yoy-kpi-muted">
              {baseYear ? 'Без нових позицій і позицій без продажів' : 'Виберіть 2 роки для порівняння'}
            </span>
          ) : null}
        </div>
      </div>
    </div>
  )
}
