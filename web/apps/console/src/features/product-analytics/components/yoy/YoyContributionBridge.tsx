import { IconArrowsSplit2 } from '@tabler/icons-react'
import { memo, useMemo } from 'react'
import { MetricLabel } from '@/shared/ui/MetricCard'
import type { YoyCategoryNode, YoyGroupBy, YoyMetric, YoyYearCell } from '../../api/businessAnalytics'
import {
  deltaForMetric,
  formatDeltaAbs,
  formatDeltaPct,
  formatMetricValue,
  formatYoyUnit,
  isOtherBucketId,
} from './yoyUtils'

type Props = {
  baseYear: string | null
  compareYear: string | null
  metric: YoyMetric
  groupBy: YoyGroupBy
  grandByYear: Record<string, YoyYearCell>
  grandMixedUnits: boolean
  grandUnit: string
  roots: YoyCategoryNode[]
  onFocusGroup: (groupId: string) => void
}

type MoverItem = {
  id: string
  name: string
  abs: number
  pct: number | null
  status: YoyCategoryNode['delta']['status']
  unit: string
  mixedUnits: boolean
}

export const YoyContributionBridge = memo(function YoyContributionBridge({
  baseYear,
  compareYear,
  metric,
  groupBy,
  grandByYear,
  grandMixedUnits,
  grandUnit,
  roots,
  onFocusGroup,
}: Props) {
  const computed = useMemo(() => {
    if (!baseYear || !compareYear) return null
    if (metric === 'qty' && grandMixedUnits) return null

    const pool = roots.filter((r) => !isOtherBucketId(r.id))
    const source = pool.length > 0 ? pool : roots

    const gainers: MoverItem[] = []
    const decliners: MoverItem[] = []
    let totalGain = 0
    let totalLoss = 0

    for (const node of source) {
      if (metric === 'qty' && node.mixedUnits) continue
      const d = deltaForMetric(node.delta, metric)
      if (d.abs === null || d.abs === 0) continue
      const item: MoverItem = {
        id: node.id,
        name: node.name,
        abs: d.abs,
        pct: d.pct,
        status: node.delta.status,
        unit: formatYoyUnit(node.unit),
        mixedUnits: node.mixedUnits,
      }
      if (d.abs > 0) {
        gainers.push(item)
        totalGain += d.abs
      } else {
        decliners.push(item)
        totalLoss += d.abs
      }
    }

    if (gainers.length === 0 && decliners.length === 0) return null

    gainers.sort((a, b) => b.abs - a.abs)
    decliners.sort((a, b) => a.abs - b.abs)

    const topGainers = gainers.slice(0, 4)
    const topDecliners = decliners.slice(0, 4)
    const maxAbs = Math.max(
      1,
      ...topGainers.map((g) => Math.abs(g.abs)),
      ...topDecliners.map((l) => Math.abs(l.abs)),
    )

    return { topGainers, topDecliners, totalGain, totalLoss, maxAbs }
  }, [baseYear, compareYear, grandMixedUnits, metric, roots])

  if (!computed || !baseYear || !compareYear) return null

  const grandUnitLabel = formatYoyUnit(grandUnit)
  const nounGenitive = groupBy === 'brand' ? 'брендів' : 'категорій'
  const baseFormatted = formatMetricValue(grandByYear[baseYear], metric, {
    unit: grandUnitLabel,
    mixedUnits: grandMixedUnits,
    withCurrency: metric !== 'qty',
  })
  const compareFormatted = formatMetricValue(grandByYear[compareYear], metric, {
    unit: grandUnitLabel,
    mixedUnits: grandMixedUnits,
    withCurrency: metric !== 'qty',
  })

  return (
    <section className="pa-card yoy-bridge-card" aria-label={`Внесок ${nounGenitive} у зміну за рік`}>
      <div className="yoy-bridge-head">
        <MetricLabel
          icon={IconArrowsSplit2}
          hint={`Які ${groupBy === 'brand' ? 'бренди' : 'категорії'} дали найбільший приріст і найбільше падіння між ${baseYear} та ${compareYear} роками`}
        >
          Внесок {nounGenitive} у зміну ({baseYear} → {compareYear})
        </MetricLabel>
        <div className="yoy-bridge-summary">
          <span>
            {baseYear}: <b>{baseFormatted}</b>
          </span>
          {computed.totalGain > 0 ? (
            <span className="yoy-tone-up">
              зростання {formatDeltaAbs(computed.totalGain, metric, { unit: grandUnitLabel })}
            </span>
          ) : null}
          {computed.totalLoss < 0 ? (
            <span className="yoy-tone-down">
              падіння {formatDeltaAbs(computed.totalLoss, metric, { unit: grandUnitLabel })}
            </span>
          ) : null}
          <span>
            {compareYear}: <b>{compareFormatted}</b>
          </span>
        </div>
      </div>

      <div className="yoy-bridge-grid">
        <div className="yoy-bridge-col">
          <div className="yoy-bridge-col-title is-up">Найбільший приріст</div>
          {computed.topGainers.length > 0 ? (
            <ul className="yoy-bridge-list">
              {computed.topGainers.map((item) => {
                const widthPct = Math.max(6, Math.round((Math.abs(item.abs) / computed.maxAbs) * 100))
                return (
                  <li key={item.id}>
                    <button
                      type="button"
                      className="yoy-bridge-row"
                      title={`Перейти до «${item.name}» у таблиці`}
                      onClick={() => onFocusGroup(item.id)}
                    >
                      <span className="yoy-bridge-name">{item.name}</span>
                      <span className="yoy-bridge-track" aria-hidden="true">
                        <span className="yoy-bridge-fill is-up" style={{ width: `${widthPct}%` }} />
                      </span>
                      <span className="yoy-bridge-val is-up">
                        {formatDeltaAbs(item.abs, metric, { unit: item.unit, mixedUnits: item.mixedUnits })}
                      </span>
                      <span className="yoy-bridge-pct">{formatDeltaPct(item.pct, item.status)}</span>
                    </button>
                  </li>
                )
              })}
            </ul>
          ) : (
            <div className="yoy-bridge-empty">Немає зростання у вибраному періоді</div>
          )}
        </div>

        <div className="yoy-bridge-col">
          <div className="yoy-bridge-col-title is-down">Найбільше падіння</div>
          {computed.topDecliners.length > 0 ? (
            <ul className="yoy-bridge-list">
              {computed.topDecliners.map((item) => {
                const widthPct = Math.max(6, Math.round((Math.abs(item.abs) / computed.maxAbs) * 100))
                return (
                  <li key={item.id}>
                    <button
                      type="button"
                      className="yoy-bridge-row"
                      title={`Перейти до «${item.name}» у таблиці`}
                      onClick={() => onFocusGroup(item.id)}
                    >
                      <span className="yoy-bridge-name">{item.name}</span>
                      <span className="yoy-bridge-track" aria-hidden="true">
                        <span className="yoy-bridge-fill is-down" style={{ width: `${widthPct}%` }} />
                      </span>
                      <span className="yoy-bridge-val is-down">
                        {formatDeltaAbs(item.abs, metric, { unit: item.unit, mixedUnits: item.mixedUnits })}
                      </span>
                      <span className="yoy-bridge-pct">{formatDeltaPct(item.pct, item.status)}</span>
                    </button>
                  </li>
                )
              })}
            </ul>
          ) : (
            <div className="yoy-bridge-empty">Немає падіння у вибраному періоді</div>
          )}
        </div>
      </div>
    </section>
  )
})
