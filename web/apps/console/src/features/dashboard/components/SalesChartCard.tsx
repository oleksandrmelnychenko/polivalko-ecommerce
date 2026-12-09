import { SegmentedControl } from '@mantine/core'
import { memo, useMemo } from 'react'
import { dateRange } from '@/shared/lib/salesFormat'
import type { Dashboard } from '../api/dashboardApi'
import { compareShortLabel, shortDayMonthYear, type Metric } from '../lib/insights'
import { DashboardCard } from './DashboardCard'
import { RevenueChart } from './RevenueChart'

const METRICS = [
  { value: 'revenue', label: 'Виручка, грн' },
  { value: 'orders', label: 'Замовлення' },
]

export const SalesChartCard = memo(function SalesChartCard({ data, metric, onMetric }: { data: Dashboard; metric: Metric; onMetric: (metric: Metric) => void }) {
  const primaryLabel =
    data.start && data.through
      ? `Обраний (${shortDayMonthYear(data.start)}–${shortDayMonthYear(data.through)})`
      : 'Обраний період'
  const compareMode = (data.compareMode as 'previous' | 'yoy' | 'custom' | undefined) ?? 'previous'
  const cmpLabel = compareShortLabel(compareMode, data.compareStart ?? undefined, data.compareThrough ?? undefined)
  const rangeText = data.byDay.length ? dateRange(data.byDay[0].date, data.byDay[data.byDay.length - 1].date) : ''
  const chartDays = useMemo(
    () => data.byDay.map((d) => ({ date: d.date, count: d.orders, amount: Number(d.revenue.value) })),
    [data.byDay],
  )
  const compareChartDays = useMemo(
    () => data.compareByDay?.map((d) => ({ date: d.date, count: d.orders, amount: Number(d.revenue.value) })),
    [data.compareByDay],
  )
  return (
    <DashboardCard
      className="dash-chart-card"
      title={
        <span className="dash-chart-heading">
          <span>{metric === 'revenue' ? 'Виручка сайту по днях' : 'Замовлення сайту по днях'}</span>
          {rangeText ? <small className="dash-chart-meta">{rangeText} · підтверджені та виконані замовлення</small> : null}
        </span>
      }
      aside={<SegmentedControl size="xs" aria-label="Показник графіка" data={METRICS} value={metric} onChange={(value) => onMetric(value as Metric)} />}
    >
      <RevenueChart
        days={chartDays}
        compareDays={compareChartDays}
        compareMode={compareMode}
        primaryLabel={primaryLabel}
        compareLabel={cmpLabel}
        metric={metric}
      />
    </DashboardCard>
  )
})
