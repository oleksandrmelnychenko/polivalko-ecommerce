import { type ReactNode } from 'react'
import { SupplierFilter } from '@/shared/ui/SupplierFilter'
import { Button, Select } from '@mantine/core'
import { IconChartBar, IconChevronDown, IconFileInvoice, IconPercentage, IconPlant, IconSend, IconTruck, IconWallet } from '@tabler/icons-react'
import { useSearchParams } from 'react-router-dom'
import { useRegister } from '@/shared/api/accounting'
import { formatAmount, formatPrice } from '@/shared/lib/salesFormat'
import { kyivDay } from '@/shared/lib/kyivTime'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { MetricLabel, MetricTile } from '@/shared/ui/MetricCard'
import { readBusiness } from '../api/businessAnalytics'
import { AnalyticsCard } from './AnalyticsCard'
import { OfferLedger, uah, type Offer } from './SalesOffers'

type Cohort = { count: number; ticket: number | null; actual: number | null; known: number; estimate: number | null; estimated: number }
type Shipment = { id: string; number: string | null; day: string; amount: number; profit: number | null; estimated: boolean }
type StatisticalOffers = {
  issued: number; converted: number; shipments: number; turnover: number; profit: number | null
  costed: number; estimated: number; unknownBasis: number
  offers: { id: string; partner: string; day: string; focus: string; invoices: Shipment[] }[]
}
type Week = { start: string; end: string; kit: Cohort; soil: Cohort; statOffers?: StatisticalOffers }
type Season = { weeks: Week[]; through: string; marginThrough: string | null }
const difference = (a: number | null, b: number | null) => a == null || b == null ? '—' : uah(a-b)
const dates = new Intl.DateTimeFormat('uk-UA', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' })
const weekLabel = (week: Week) => dates.formatRange(new Date(week.start), new Date(week.end))

function CohortRow({ name, group }: { name: string; group: Cohort }) {
  return <tr><th scope="row">{name}</th><td>{group.count}</td><td>{uah(group.ticket)}</td>
    <td>{uah(group.actual)} <small className="winter-coverage" title="Чеків із визначеною собівартістю із загальної кількості продажів">{group.known}/{group.count}</small></td>
    <td>{uah(group.estimate)} <small className="winter-coverage" title="Чеків із визначеною собівартістю із загальної кількості продажів">{group.estimated}/{group.count}</small></td></tr>
}

function StatisticalOfferResults({ group }: { group: StatisticalOffers }) {
  const partial = group.costed < group.shipments
  return <AnalyticsCard title={<MetricLabel icon={IconSend}>Пропозиції за статистикою продажів</MetricLabel>}
    description="За тижнем видачі пропозиції. Сума відвантажень і валовий прибуток включають повну суму пов’язаних видаткових накладних (зокрема пізніших тижнів) до вирахування повернень.">
    <ul className="compact-metrics winter-metrics">
      <MetricTile icon={IconSend} label="Видано пропозицій"><strong className="metric-amount">{formatAmount(group.issued)}</strong></MetricTile>
      <MetricTile icon={IconTruck} label="Пропозицій із відвантаженням"><strong className="metric-amount">{formatAmount(group.converted)}</strong></MetricTile>
      <MetricTile icon={IconFileInvoice} label="Сума відвантажень"><strong className="metric-amount">{formatPrice(group.turnover)}</strong></MetricTile>
      <MetricTile icon={IconWallet} label={partial ? 'Прибуток за оціненими накладними' : 'Валовий прибуток'}><strong className="metric-amount">{group.profit == null ? '—' : formatPrice(group.profit)}</strong></MetricTile>
    </ul>
    {group.shipments > 0 && <p>Собівартість визначено для {group.costed} із {group.shipments} накладних.
      {group.estimated > 0 && ' Для ' + group.estimated + ' накладних використано ціни попередніх закупівель.'}</p>}
    {group.unknownBasis > 0 && <p>За цей тиждень є пропозиції без збереженого способу підбору ({group.unknownBasis}) — їх виключено з показників.</p>}
    {group.offers.length ? <div className="ba-table"><table>
      <thead><tr><th>Клієнт і дата видачі</th><th>Відвантаження</th><th>Сума відвантаження</th><th>Валовий прибуток</th></tr></thead>
      <tbody>{group.offers.map(offer => {
        const label = <>{offer.partner}<br /><small>{dates.format(new Date(offer.day))} · {offer.focus === 'irrigation' ? 'Полив' : 'Асортимент'}</small></>
        return offer.invoices.length ? offer.invoices.map((invoice,index) => <tr key={invoice.id}>
          {index === 0 && <th scope="row" rowSpan={offer.invoices.length}>{label}</th>}
          <td>{invoice.number || 'Накладна без номера'} · {dates.format(new Date(invoice.day))}</td>
          <td>{uah(invoice.amount)}</td><td>{uah(invoice.profit)}{invoice.estimated && ' (оцінка)'}</td>
        </tr>) : <tr key={offer.id}><th scope="row">{label}</th><td>Очікує відвантаження</td><td>—</td><td>—</td></tr>
      })}</tbody></table></div> : <p>За цей тиждень немає зареєстрованих пропозицій за статистикою продажів.</p>}
  </AnalyticsCard>
}

export function WinterSales({ sectionSelect }: { sectionSelect?: ReactNode }) {
  const [params,setParams] = useSearchParams()
  const today = kyivDay(new Date())
  const current = Number(today.slice(0,4)) - (Number(today.slice(5,7)) < 11 ? 1 : 0)
  const value = Number(params.get('season'))
  const year = Number.isInteger(value) && value >= 2000 && value <= current ? value : current
  const supplier = params.get('supplier')
  const args = new URLSearchParams({ year: String(year) })
  if (supplier) args.set('supplier', supplier)
  const result = useApiQuery(
    'winter-' + args + today,
    (signal) => readBusiness<Season>('winter', args.toString(), signal),
    { staleTime: 180_000 },
  )
  const weeks = result.data?.weeks ?? []
  const week = weeks.find(w => w.start === params.get('week')) ?? weeks[0]
  function change(field: string, value: string) {
    const next = new URLSearchParams(params)
    if (field === 'season') next.delete('week')
    next.set(field, value)
    setParams(next, { replace: true })
  }
  const offers = useRegister<Offer[]>('offers?' + new URLSearchParams({
    from: week?.start ?? '', to: week?.end ?? '', ...(supplier && { supplier }),
  }), !!week, { keepPrevious: false })
  const rows = (offers.data ?? []).filter(o => o.focus === 'irrigation')
  const shipped = rows.filter(o => o.shipments > 0)
  return <div className="winter-stack winter-sales">
    <div className="ba-toolbar winter-toolbar">
      {sectionSelect}
      <Select
        className="winter-season-select"
        size="xs"
        radius="xl"
        aria-label="Зимовий сезон"
        value={String(year)}
        allowDeselect={false}
        data={Array.from({ length: Math.max(1, current - 2023 + 1) }, (_, i) => ({ value: String(current - i), label: (current - i) + '/' + (current - i + 1) }))}
        onChange={v => v && change('season', v)}
      />
      <SupplierFilter compact through={new Date(Date.UTC(year + 1, 2, 0)).toISOString().slice(0, 10)} />
      <Select
        className="winter-week-select"
        size="xs"
        radius="xl"
        aria-label="Тиждень"
        placeholder="Тиждень"
        disabled={!weeks.length}
        value={week?.start ?? null}
        allowDeselect={false}
        data={weeks.map(w => ({ value: w.start, label: weekLabel(w) }))}
        onChange={v => v && change('week', v)}
      />
    </div>
    {!week ? <p className="pa-card winter-status" role="status">{result.isFetching ? 'Завантажуємо тижні…' : result.problem?.title ?? 'За цей сезон даних немає.'}
      {!result.isFetching && <Button variant="default" onClick={result.reload}>Повторити</Button>}</p> : <>
      <AnalyticsCard title={<MetricLabel icon={IconPlant}>Розсада · середній чек і прибуток із продажу</MetricLabel>}
        description={supplier
          ? 'Враховано лише товари вибраного постачальника. Комплект включає ґрунт разом із горщиком або насінням.'
          : 'Комплект — це продаж ґрунту разом із горщиком або насінням. Порівнюємо повну суму чеків.'}>
        <div className="ba-table"><table><thead><tr><th>Тип продажу</th><th>Продажів</th><th>Середній чек</th>
          <th>Прибуток (факт)</th><th>Оцінка прибутку</th></tr></thead><tbody>
          <CohortRow name="З комплектом" group={week.kit} /><CohortRow name="Без комплекту" group={week.soil} />
          <tr className="winter-difference"><th scope="row">Різниця на продаж</th><td>—</td><td>{difference(week.kit.ticket,week.soil.ticket)}</td>
            <td>{difference(week.kit.actual,week.soil.actual)}</td><td>{difference(week.kit.estimate,week.soil.estimate)}</td></tr>
        </tbody></table></div>
        <details className="winter-method"><summary>Як розраховано показники</summary><p>Дріб біля суми показує кількість повністю оцінених чеків із усіх продажів групи. Суми на момент продажу, до наступних повернень.
          {result.data?.marginThrough && ' Для оцінки відсутньої собівартості використано історичну маржу кожного товару зі звіту до ' + result.data.marginThrough + '.'}
          {' '}Різниця показує склад кошиків покупців, але не доводить прямий ефект акції.</p></details>
      </AnalyticsCard>
      <details className="pa-card winter-history"><summary><MetricLabel icon={IconChartBar}>Динаміка комплектів за тижнями</MetricLabel><IconChevronDown size={16} aria-hidden="true" /></summary>
        <div className="ba-table"><table><thead><tr><th>Період</th><th>Комплекти / продажі ґрунту</th>
          <th>Середній чек усіх продажів ґрунту</th><th>Різниця чека</th><th>Різниця прибутку (факт)</th></tr></thead>
          <tbody>{weeks.map(w => {
            const count = w.kit.count + w.soil.count
            const avg = count ? ((w.kit.ticket ?? 0)*w.kit.count + (w.soil.ticket ?? 0)*w.soil.count)/count : null
            return <tr key={w.start}><th scope="row">{weekLabel(w)}</th><td>{w.kit.count} / {count}</td><td>{uah(avg)}</td>
              <td>{difference(w.kit.ticket,w.soil.ticket)}</td><td>{difference(w.kit.actual,w.soil.actual)}</td></tr>
          })}</tbody>
        </table></div>
      </details>
      {week.statOffers && <StatisticalOfferResults group={week.statOffers} />}
      <AnalyticsCard title={<MetricLabel icon={IconTruck}>Розрахунки поливу й відвантаження</MetricLabel>} description={supplier
        ? 'Показано розрахунки з відвантаженнями товарів постачальника за останнім надходженням на кінець вибраного тижня.'
        : 'За тижнем видачі розрахунку. Враховано також пов’язані накладні наступних тижнів.'}>
        {offers.data ? <>
          <ul className="compact-metrics winter-metrics">
            {!supplier && <MetricTile icon={IconSend} label="Видано розрахунків"><strong className="metric-amount">{formatAmount(rows.length)}</strong></MetricTile>}
            <MetricTile icon={IconFileInvoice} label="З відвантаженням"><strong className="metric-amount">{formatAmount(shipped.length)}</strong></MetricTile>
            {!supplier && <MetricTile icon={IconPercentage} label="Частка з відвантаженням"><strong className="metric-amount">{rows.length ? Math.round(100*shipped.length/rows.length) + '%' : '—'}</strong></MetricTile>}
            <MetricTile icon={IconWallet} label="Сума відвантажень"><strong className="metric-amount">{formatPrice(shipped.reduce((sum,o) => sum+o.shipped,0))}</strong></MetricTile>
          </ul>
          <div className="winter-ledger"><OfferLedger showFocusFilter={false} rows={rows} changed={() => { offers.reload(); result.reload() }} /></div>
        </> : <p className="winter-status" role="status">{offers.isFetching ? 'Завантаження розрахунків…' : 'Не вдалося завантажити розрахунки.'}
          {!offers.isFetching && <Button variant="default" radius="xl" onClick={offers.reload}>Повторити</Button>}</p>}
      </AnalyticsCard>
    </>}
  </div>
}
