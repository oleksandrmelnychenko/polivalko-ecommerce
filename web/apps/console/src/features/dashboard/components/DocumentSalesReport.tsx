import { SegmentedControl } from '@mantine/core'
import { IconCash, IconReceiptRefund, IconShoppingBag, IconWallet } from '@tabler/icons-react'
import { dateLabel, dateRange, formatAmount, formatPrice } from '@/shared/lib/salesFormat'
import type { DocumentSales } from '../api/dashboardApi'
import { compareShortLabel, type Metric } from '../lib/insights'
import { DashboardCard } from './DashboardCard'
import { KpiTiles } from './KpiList'
import { RevenueChart } from './RevenueChart'

const metrics = [
  { field: 'net', title: 'Чистий оборот', icon: IconWallet, format: formatPrice },
  { field: 'purchases', title: 'Покупки', icon: IconShoppingBag, format: formatAmount },
  { field: 'gross', title: 'Продажі до повернень', icon: IconCash, format: formatPrice },
  { field: 'returned', title: 'Сума повернень', icon: IconReceiptRefund, format: formatPrice },
] as const

export function DocumentSalesFeatures({ data, metric, onMetric }: { data: DocumentSales; metric: Metric; onMetric: (value: Metric) => void }) {
  const turnover = metric === 'revenue'
  const cmpLabel = compareShortLabel(data.compareMode, data.compareStart, data.compareThrough)
  const docMeta = [
    dateRange(data.start, data.through),
    `чеків ${formatAmount(data.current.receipts)} · накладних ${formatAmount(data.current.invoices)} · повернень ${formatAmount(data.current.refunds)}`,
    data.latest ? `останній док. ${dateLabel(data.latest)}` : null,
  ]
    .filter(Boolean)
    .join(' · ')

  return (
    <DashboardCard
      className="dash-chart-card"
      title={
        <span className="dash-chart-heading">
          <span>{turnover ? 'Чистий оборот по днях' : 'Покупки по днях'}</span>
          <small className="dash-chart-meta">{docMeta}</small>
        </span>
      }
      aside={
        <SegmentedControl
          size="xs"
          aria-label="Показник графіка"
          value={metric}
          data={[
            { value: 'revenue', label: 'Оборот' },
            { value: 'orders', label: 'Покупки' },
          ]}
          onChange={(value) => onMetric(value === 'orders' ? 'orders' : 'revenue')}
        />
      }
    >
      <RevenueChart
        documents
        metric={metric}
        days={data.byDay.map((d) => ({ date: d.day, count: d.purchases, amount: d.net }))}
        compareDays={data.compareByDay?.map((d) => ({ date: d.day, count: d.purchases, amount: d.net }))}
        compareLabel={cmpLabel}
      />
    </DashboardCard>
  )
}

export function DocumentKpis({ data }: { data: DocumentSales }) {
  const cmpLabel = compareShortLabel(data.compareMode, data.compareStart, data.compareThrough)
  return (
    <KpiTiles
      compareLabel={cmpLabel}
      items={metrics.map(({ field, title, icon, format }) => ({
        label: title,
        icon,
        now: data.current[field],
        before: data.previous[field],
        value: format(data.current[field]),
        prior: format(data.previous[field]),
        inverse: field === 'returned',
      }))}
    />
  )
}
