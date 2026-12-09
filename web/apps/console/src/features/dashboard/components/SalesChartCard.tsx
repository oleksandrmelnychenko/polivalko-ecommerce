import { SegmentedControl } from '@mantine/core'
import type { Dashboard } from '../api/dashboardApi'
import { compareShortLabel, shortDayMonthYear, type Metric } from '../lib/insights'
import { DashboardCard } from './DashboardCard'
import { RevenueChart } from './RevenueChart'

const METRICS = [
  { value: 'revenue', label: 'Виручка, ₴' },
  { value: 'orders', label: 'Замовлення, шт' },
]

export function SalesChartCard({ data, metric, onMetric }: { data: Dashboard; metric: Metric; onMetric: (metric: Metric) => void }) {
  const primaryLabel =
    data.start && data.through
      ? `Обраний (${shortDayMonthYear(data.start)}–${shortDayMonthYear(data.through)})`
      : 'Обраний період'
  const compareMode = (data.compareMode as 'previous' | 'yoy' | 'custom' | undefined) ?? 'previous'
  const cmpLabel = compareShortLabel(compareMode, data.compareStart ?? undefined, data.compareThrough ?? undefined)
  return (
    <DashboardCard
      className="dash-chart-card"
      title={metric === 'revenue' ? 'Виручка по днях' : 'Замовлення по днях'}
      aside={<SegmentedControl size="xs" aria-label="Показник графіка" data={METRICS} value={metric} onChange={(value) => onMetric(value as Metric)} />}
    >
      <RevenueChart
        days={data.byDay.map((d) => ({ date: d.date, count: d.orders, amount: Number(d.revenue.value) }))}
        compareDays={data.compareByDay?.map((d) => ({ date: d.date, count: d.orders, amount: Number(d.revenue.value) }))}
        compareMode={compareMode}
        primaryLabel={primaryLabel}
        compareLabel={cmpLabel}
        metric={metric}
      />
    </DashboardCard>
  )
}
