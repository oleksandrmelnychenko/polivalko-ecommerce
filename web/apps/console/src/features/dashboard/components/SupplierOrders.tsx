import { dateLabel } from '@/shared/lib/salesFormat'
import { DocumentLink } from '@/shared/ui/DocumentLink'
import type { SupplierSupply } from '../api/dashboardApi'
import { numberFormat } from '../lib/insights'

const timingText = {
  within: 'Надійде в межах запасу (враховано)',
  later: 'Очікується після вибраного періоду запасу',
  overdue: 'Планова дата минула — уточніть, чи надійде',
  undated: 'Дату поставки не вказано — уточніть',
  review: 'Потребує звірки статусу або приймання',
  units: 'Інші одиниці виміру — звірте із залишком',
  'other-store': 'Інший склад або організація (не враховано)',
}

export function SupplierOrders({ supply, unit, canOpen = true }: { supply: SupplierSupply; unit: string | null; canOpen?: boolean }) {
  if (!supply.orders.length) return null
  // What is still to arrive at this product's warehouse: orders for another warehouse and quantities
  // already received do not belong in the headline.
  const own = supply.orders.filter(order => order.timing !== 'other-store')
  const totals = new Map<string, number>()
  for (const order of own) {
    if (order.remaining != null) totals.set(order.unit, (totals.get(order.unit) ?? 0) + order.remaining)
  }
  const pending = [...totals].map(([u, qty]) => numberFormat.format(qty) + ' ' + u).join(', ')
  const incomplete = own.some(order => order.remaining == null)
  const quantity = !pending ? 'Кількість до отримання потрібно уточнити'
    : incomplete ? `Відомий залишок за замовленнями · ${pending}. Решту потрібно уточнити`
    : `Ще очікуємо за замовленнями · ${pending}`
  const next = own.find(o => o.timing === 'within' || o.timing === 'later')
  return <details className="app-cell-sub">
    <summary>{own.length ? `${quantity}. ${next?.eta ? 'Очікуємо ' + dateLabel(next.eta) : 'Дату надходження слід уточнити'}`
      : 'Є замовлення лише для іншого складу або організації'}</summary>
    <div>Підтверджено до отримання · {numberFormat.format(supply.confirmed)} {unit || 'од.'} · у дорозі {numberFormat.format(supply.inTransit)} {unit || 'од.'}</div>
    {supply.orders.map((o, index) => <div key={o.id + '-' + index}>
      {canOpen ? <DocumentLink id={o.id}>Замовлення №{o.number || '—'} від {dateLabel(o.day)}</DocumentLink>
        : <span>Замовлення №{o.number || '—'} від {dateLabel(o.day)}</span>}
      <div>Замовлено {numberFormat.format(o.ordered)} {o.unit} · прийнято за прибутковими накладними {o.received == null ? '—' : numberFormat.format(o.received) + ' ' + o.unit} · залишилось {o.remaining == null ? '—' : numberFormat.format(o.remaining) + ' ' + o.unit}</div>
      <div>{o.eta ? 'Планове надходження ' + dateLabel(o.eta) : 'Планову дату не вказано'} · {timingText[o.timing]}</div>
    </div>)}
  </details>
}
