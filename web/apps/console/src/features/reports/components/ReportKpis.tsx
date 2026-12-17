import { Tooltip } from '@mantine/core'
import {
  IconBan,
  IconCash,
  IconDiscount2,
  IconInfoCircle,
  IconReceipt2,
  IconReceiptRefund,
  IconShoppingBag,
  IconUsers,
  IconWallet,
  type Icon,
} from '@tabler/icons-react'
import { formatPrice, plural } from '@polivalko/shared/lib/format'
import { MetricTile, MetricTrack } from '@/shared/ui/MetricCard'
import { moneyAmount, type SalesReport } from '../api/reportsApi'
import { comparisonShortLabel, numberFormat } from '../lib/reportPeriod'
import { ReportDelta } from './ReportDelta'

type PrimaryTile = {
  key: string
  label: string
  hint: string
  icon: Icon
  kind: 'money' | 'count'
  now: number
  before: number | null
  value: string
  prior: string | null
  subtitle?: string
  inverse?: boolean
}

type SecondaryTile = {
  key: string
  label: string
  hint: string
  icon: Icon
  kind: 'money' | 'count'
  now: number
  before: number | null
  value: string
  prior: string | null
  inverse?: boolean
}

export function ReportKpis({ report }: { report: SalesReport }) {
  const { current, previous } = report
  const singleDay = report.from === report.to
  const priorLabel = comparisonShortLabel(report.compare, singleDay)

  const curNet = moneyAmount(current.netRevenue)
  const prevNet = previous ? moneyAmount(previous.netRevenue) : null
  const curAvg = moneyAmount(current.averageCheck)
  const prevAvg = previous ? moneyAmount(previous.averageCheck) : null
  const curRefunds = moneyAmount(current.refunds)
  const prevRefunds = previous ? moneyAmount(previous.refunds) : null
  const curGross = moneyAmount(current.grossRevenue)
  const prevGross = previous ? moneyAmount(previous.grossRevenue) : null
  const curDiscounts = moneyAmount(current.discounts)
  const prevDiscounts = previous ? moneyAmount(previous.discounts) : null

  const primary: PrimaryTile[] = [
    {
      key: 'net',
      label: 'Чистий обсяг продажів',
      hint: 'Сума всіх підтверджених продажів за вирахуванням повернень покупців. Це оборот (не прибуток; включає післяплату й неоплачені видаткові накладні).',
      icon: IconWallet,
      kind: 'money',
      now: curNet,
      before: prevNet,
      value: formatPrice(curNet),
      prior: prevNet != null ? formatPrice(prevNet) : null,
    },
    {
      key: 'orders',
      label: 'Кількість продажів',
      hint: 'Підтверджені замовлення із сайту, касові чеки та видаткові накладні. Одиниці товару вказано за вирахуванням повернень.',
      icon: IconShoppingBag,
      kind: 'count',
      now: current.orders,
      before: previous ? previous.orders : null,
      value: numberFormat.format(current.orders),
      prior: previous ? numberFormat.format(previous.orders) : null,
      subtitle: `${numberFormat.format(current.itemsSold)} од. товару (після повернень)`,
    },
    {
      key: 'avg',
      label: 'Середній чек',
      hint: 'Чистий обсяг продажів, поділений на кількість продажів за період.',
      icon: IconReceipt2,
      kind: 'money',
      now: curAvg,
      before: prevAvg,
      value: formatPrice(curAvg),
      prior: prevAvg != null ? formatPrice(prevAvg) : null,
    },
    {
      key: 'refunds',
      label: 'Сума повернень',
      hint: 'Сума та кількість повернень, оформлених у цей період (за датою повернення, незалежно від дати продажу).',
      icon: IconReceiptRefund,
      kind: 'money',
      now: curRefunds,
      before: prevRefunds,
      value: formatPrice(curRefunds),
      prior: prevRefunds != null ? formatPrice(prevRefunds) : null,
      subtitle: `${numberFormat.format(current.refundCount)} ${plural(current.refundCount, 'повернення', 'повернення', 'повернень')}`,
      inverse: true,
    },
  ]

  const secondary: SecondaryTile[] = [
    {
      key: 'gross',
      label: 'Валовий обсяг продажів',
      hint: 'Загальна сума продажів до вирахування повернень (знижки вже враховано).',
      icon: IconCash,
      kind: 'money',
      now: curGross,
      before: prevGross,
      value: formatPrice(curGross),
      prior: prevGross != null ? formatPrice(prevGross) : null,
    },
    {
      key: 'discounts',
      label: 'Знижки на касі',
      hint: 'Знижки, надані безпосередньо на касі магазину. Знижки сайту та накладних сюди не входять.',
      icon: IconDiscount2,
      kind: 'money',
      now: curDiscounts,
      before: prevDiscounts,
      value: formatPrice(curDiscounts),
      prior: prevDiscounts != null ? formatPrice(prevDiscounts) : null,
      inverse: true,
    },
    {
      key: 'customers',
      label: 'Покупці (оцінка)',
      hint: 'Унікальні телефони сайту + унікальні контрагенти накладних + анонімні чеки каси (кожен анонімний чек рахується окремо).',
      icon: IconUsers,
      kind: 'count',
      now: current.uniqueCustomers,
      before: previous ? previous.uniqueCustomers : null,
      value: numberFormat.format(current.uniqueCustomers),
      prior: previous ? numberFormat.format(previous.uniqueCustomers) : null,
    },
    {
      key: 'cancelled',
      label: 'Скасовано на сайті',
      hint: 'Лише скасовані онлайн-замовлення, створені за обраний період (для каси та накладних — 0).',
      icon: IconBan,
      kind: 'count',
      now: current.cancelledOrders,
      before: previous ? previous.cancelledOrders : null,
      value: numberFormat.format(current.cancelledOrders),
      prior: previous ? numberFormat.format(previous.cancelledOrders) : null,
      inverse: true,
    },
  ]

  return (
    <div className="rep-kpi-section">
      <ul className="rep-kpis" aria-label="Основні показники за період">
        {primary.map((item) => {
          const scale = Math.max(Math.abs(item.now), Math.abs(item.before ?? 0), 1)
          return (
            <MetricTile key={item.key} icon={item.icon} label={item.label} hint={item.hint}>
              <div className="rep-kpi-amount">
                <strong className="rep-kpi-value">{item.value}</strong>
                <ReportDelta
                  current={item.now}
                  previous={item.before}
                  inverse={item.inverse}
                  kind={item.kind}
                  showAbsolute
                />
              </div>
              {item.subtitle ? <span className="rep-kpi-sub">{item.subtitle}</span> : null}
              {item.prior != null ? (
                <span className="rep-kpi-prior">
                  {priorLabel} · {item.prior}
                </span>
              ) : (
                <span className="rep-kpi-prior">Порівняння вимкнено</span>
              )}
              <div className="rep-kpi-lines" aria-hidden="true">
                <MetricTrack value={Math.abs(item.now)} max={scale} />
                {item.before != null ? <MetricTrack value={Math.abs(item.before)} max={scale} muted /> : null}
              </div>
            </MetricTile>
          )
        })}
      </ul>

      <ul className="rep-secondary-kpis" aria-label="Додаткові показники за період">
        {secondary.map((item) => {
          const Glyph = item.icon
          return (
            <li key={item.key} className="rep-secondary-tile">
              <div className="rep-secondary-head">
                <span className="rep-secondary-label">
                  <Glyph size={15} stroke={1.7} aria-hidden="true" />
                  {item.label}
                  <Tooltip label={item.hint} multiline maw={260} withArrow openDelay={120}>
                    <span className="metric-hint" tabIndex={0} aria-label={item.hint}>
                      <IconInfoCircle size={13} stroke={1.8} aria-hidden="true" />
                    </span>
                  </Tooltip>
                </span>
                <ReportDelta
                  current={item.now}
                  previous={item.before}
                  inverse={item.inverse}
                  kind={item.kind}
                  compact
                />
              </div>
              <div className="rep-secondary-body">
                <strong className="rep-secondary-value">{item.value}</strong>
                {item.prior != null ? <span className="rep-secondary-prior">було {item.prior}</span> : null}
              </div>
            </li>
          )
        })}
      </ul>
    </div>
  )
}
