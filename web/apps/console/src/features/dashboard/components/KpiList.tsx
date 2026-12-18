import { IconReceipt2, IconShoppingBag, IconUsers, IconWallet, type Icon } from '@tabler/icons-react'
import { formatMoney } from '@polivalko/shared/lib/format'
import { MetricTile, MetricTrack } from '@/shared/ui/MetricCard'
import type { Dashboard } from '../api/dashboardApi'
import { compareShortLabel, numberFormat } from '../lib/insights'
import { DeltaChip } from './DeltaChip'

export function KpiList({ data }: { data: Dashboard }) {
  const { current, previous } = data
  const cmpLabel = compareShortLabel(
    (data.compareMode as 'previous' | 'yoy' | 'custom' | undefined) ?? 'previous',
    data.compareStart ?? undefined,
    data.compareThrough ?? undefined,
  )
  const kpis = [
    {
      label: 'Оборот сайту',
      hint: 'Сума підтверджених і виконаних замовлень із сайту (включно з післяплатою) за вирахуванням повернень. Це оборот, не прибуток.',
      icon: IconWallet,
      now: Number(current.revenue.value),
      before: Number(previous.revenue.value),
      value: formatMoney(current.revenue),
      prior: formatMoney(previous.revenue),
    },
    {
      label: 'Підтверджені замовлення',
      hint: 'Замовлення сайту в роботі та виконані (без нових, тих, що очікують підтвердження чи оплати, та скасованих).',
      icon: IconShoppingBag,
      now: current.orders,
      before: previous.orders,
      value: numberFormat.format(current.orders),
      prior: numberFormat.format(previous.orders),
    },
    {
      label: 'Середній чек сайту',
      hint: 'Оборот сайту, поділений на кількість підтверджених замовлень за період.',
      icon: IconReceipt2,
      now: Number(current.averageOrder.value),
      before: Number(previous.averageOrder.value),
      value: formatMoney(current.averageOrder),
      prior: formatMoney(previous.averageOrder),
    },
    {
      label: 'Покупці сайту',
      hint: 'Кількість унікальних номерів телефонів серед підтверджених замовлень за період.',
      icon: IconUsers,
      now: current.customers,
      before: previous.customers,
      value: numberFormat.format(current.customers),
      prior: numberFormat.format(previous.customers),
    },
  ]

  return <KpiTiles items={kpis} compareLabel={cmpLabel} />
}

export function KpiTiles({
  items,
  compareLabel = 'Попередній період',
}: {
  items: {
    label: string; hint?: string; icon: Icon; now: number; before: number; value: string; prior: string; inverse?: boolean
  }[]
  compareLabel?: string
}) {
  return (
    <ul className="dash-kpis compact-metrics" aria-label="Показники за період">
      {items.map(({ label, hint, icon: Icon, now, before, value, prior, inverse }) => {
        const scale = Math.max(Math.abs(now), Math.abs(before), 1)
        return (
          <MetricTile key={label} icon={Icon} label={label} hint={hint}>
            <div className="dash-kpi-amount">
              <strong className="metric-amount">{value}</strong>
              <DeltaChip current={now} previous={before} inverse={inverse} />
            </div>
            <div className="dash-kpi-prior" title={`${compareLabel}: ${prior}`}>
              <span className="dash-kpi-prior-label">{compareLabel}</span>
              <strong className="dash-kpi-prior-val">{prior}</strong>
            </div>
            <div className="dash-kpi-lines" aria-hidden="true">
              {[now, before].map((amount, index) => (
                <MetricTrack key={index} value={Math.abs(amount)} max={scale} muted={index === 1} />
              ))}
            </div>
          </MetricTile>
        )
      })}
    </ul>
  )
}
