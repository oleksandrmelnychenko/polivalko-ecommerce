import { SegmentedControl } from '@mantine/core'
import { IconCash, IconReceiptRefund, IconShoppingBag, IconWallet } from '@tabler/icons-react'
import { memo, useMemo } from 'react'
import { dateLabel, dateRange, formatAmount, formatPrice } from '@/shared/lib/salesFormat'
import type { DocumentSales } from '../api/dashboardApi'
import { compareShortLabel, shortDayMonthYear, type Metric } from '../lib/insights'
import { DashboardCard } from './DashboardCard'
import { KpiTiles } from './KpiList'
import { RevenueChart } from './RevenueChart'

const METRIC_OPTIONS = [
  { value: 'revenue', label: 'Оборот, грн' },
  { value: 'orders', label: 'Продажі, шт.' },
]

const metrics = [
  {
    field: 'net',
    title: 'Чистий оборот',
    hint: 'Сума всіх проведених видаткових накладних і касових чеків за вирахуванням повернень покупців. Це оборот (не прибуток і не лише оплачені гроші).',
    icon: IconWallet,
    format: formatPrice,
  },
  {
    field: 'purchases',
    title: 'Кількість продажів',
    hint: 'Загальна кількість проведених продажів клієнтам: касові чеки + видаткові накладні (без повернень).',
    icon: IconShoppingBag,
    format: formatAmount,
  },
  {
    field: 'gross',
    title: 'Оборот до повернень',
    hint: 'Загальна сума проведених видаткових накладних і касових чеків до вирахування повернень покупців.',
    icon: IconCash,
    format: formatPrice,
  },
  {
    field: 'returned',
    title: 'Повернення покупців',
    hint: 'Сума проведених повернень від покупців за датою повернення.',
    icon: IconReceiptRefund,
    format: formatPrice,
  },
] as const

export const DocumentSalesFeatures = memo(function DocumentSalesFeatures({ data, metric, onMetric }: { data: DocumentSales; metric: Metric; onMetric: (value: Metric) => void }) {
  const turnover = metric === 'revenue'
  const primaryLabel = `Обраний (${shortDayMonthYear(data.start)}–${shortDayMonthYear(data.through)})`
  const cmpLabel = compareShortLabel(data.compareMode, data.compareStart, data.compareThrough)
  const docMeta = [
    dateRange(data.start, data.through),
    `чеків ${formatAmount(data.current.receipts)} · видаткових накладних ${formatAmount(data.current.invoices)} · повернень ${formatAmount(data.current.refunds)}`,
    data.latest ? `дані до ${dateLabel(data.latest)}` : null,
  ]
    .filter(Boolean)
    .join(' · ')
  const chartDays = useMemo(
    () => data.byDay.map((d) => ({ date: d.day, count: d.purchases, amount: d.net })),
    [data.byDay],
  )
  const compareChartDays = useMemo(
    () => data.compareByDay?.map((d) => ({ date: d.day, count: d.purchases, amount: d.net })),
    [data.compareByDay],
  )

  return (
    <DashboardCard
      className="dash-chart-card"
      title={
        <span className="dash-chart-heading">
          <span>{turnover ? 'Чистий оборот за днями' : 'Кількість продажів за днями'}</span>
          <small className="dash-chart-meta">{docMeta}</small>
        </span>
      }
      aside={
        <SegmentedControl
          size="xs"
          aria-label="Показник графіка"
          value={metric}
          data={METRIC_OPTIONS}
          onChange={(value) => onMetric(value === 'orders' ? 'orders' : 'revenue')}
        />
      }
    >
      <RevenueChart
        documents
        metric={metric}
        days={chartDays}
        compareDays={compareChartDays}
        compareMode={data.compareMode}
        primaryLabel={primaryLabel}
        compareLabel={cmpLabel}
      />
    </DashboardCard>
  )
})

export const DocumentKpis = memo(function DocumentKpis({ data }: { data: DocumentSales }) {
  const cmpLabel = compareShortLabel(data.compareMode, data.compareStart, data.compareThrough)
  return (
    <KpiTiles
      compareLabel={cmpLabel}
      items={metrics.map(({ field, title, hint, icon, format }) => ({
        label: title,
        hint,
        icon,
        now: data.current[field],
        before: data.previous[field],
        value: format(data.current[field]),
        prior: format(data.previous[field]),
        inverse: field === 'returned',
      }))}
    />
  )
})
