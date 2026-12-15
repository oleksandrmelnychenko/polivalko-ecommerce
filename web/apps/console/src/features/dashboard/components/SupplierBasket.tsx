import { ProductCode } from '@/shared/ui/ProductCode'
import { Button } from '@mantine/core'
import { IconChevronDown, IconDownload, IconTrash } from '@tabler/icons-react'
import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { dateLabel, formatPrice } from '@/shared/lib/salesFormat'
import { plural } from '@polivalko/shared/lib/format'
import { PurchaseInvoice } from './PurchaseInvoices'
import { TableChip } from '@/shared/ui/TableChip'
import type { BudgetItem, PurchaseSeason, SupplierGroup } from '../api/dashboardApi'
import { numberFormat } from '../lib/insights'

// The same precision as the unit price on screen, so the downloaded order repeats it exactly.
const priceFormat = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 6 })

type Picked = { id: string; supplier: string | null; name: string; unit: string; quantity: number | null }
type Line = { item: BudgetItem; quantity: number; amount: number | null }

export function SeasonIndicator({ season }: { season?: PurchaseSeason | null }) {
  if (!season) return <span className="dash-season-indicator">
    <TableChip value="Поточний темп" />
    <TableChip tone="warning" value="Недостатньо сезонної історії" />
  </span>
  const product = season.source === 'product'
  return <span className="dash-season-indicator">
    <TableChip tone="success" value={`Сезонний коеф. (${product ? 'товар' : 'категорія'}): ×${numberFormat.format(season.factor)}`} />
    <small>Історія: {numberFormat.format(season.years)} {plural(season.years, 'сезон', 'сезони', 'сезонів')}</small>
  </span>
}

function readCart(key: string): Picked[] {
  const data: unknown = JSON.parse(localStorage.getItem(key) || '[]')
  if (!Array.isArray(data)) return []
  return data.filter(row => row && typeof row.id === 'string' && typeof row.name === 'string'
    && typeof row.unit === 'string' && (row.supplier === null || typeof row.supplier === 'string')
    && (row.quantity === null || (Number.isFinite(row.quantity) && row.quantity > 0)))
}

export function useSupplierBasket(account: string) {
  const key = 'polivalko:supplier-basket:v1:' + account
  const [error, setError] = useState('')
  const [picked, setPicked] = useState<Picked[]>(() => {
    try { return readCart(key) } catch { return [] }
  })
  useEffect(() => {
    function sync(event: StorageEvent) {
      if (event.key === key || event.key === null) {
        try { setPicked(readCart(key)) } catch { setError('Не вдалося прочитати збережений кошик.') }
      }
    }
    window.addEventListener('storage', sync)
    return () => window.removeEventListener('storage', sync)
  }, [key])

  function save(change: (prior: Picked[]) => Picked[]) {
    try {
      const next = change(readCart(key))
      localStorage.setItem(key, JSON.stringify(next))
      setPicked(next)
      setError('')
    } catch { setError('Браузер не зміг зберегти зміни кошика.') }
  }
  function add(groups: SupplierGroup[]) {
    save(prior => {
      const rows = new Map(prior.map(row => [row.id, row]))
      for (const group of groups) for (const item of group.items) {
        const existing = rows.get(item.id)
        if (existing && existing.supplier === group.id && existing.unit === item.unit) continue
        rows.set(item.id, { id: item.id, name: item.name, supplier: group.id, unit: item.unit, quantity: null })
      }
      return [...rows.values()]
    })
  }
  return { picked, error, add,
    remove: (id: string) => save(prior => prior.filter(row => row.id !== id)),
    setQuantity: (id: string, quantity: number | null) => save(prior => prior.map(row => row.id === id ? { ...row, quantity } : row)),
  }
}

export type Basket = ReturnType<typeof useSupplierBasket>

// Pieces, and the placeholder for a unit nobody names, are ordered whole; the plan rounds them the same way.
const wholeUnits = (unit: string) => unit === 'шт' || unit === 'од'

function lineAmount(item: BudgetItem, quantity: number) {
  if (item.quantity === quantity) return item.amount
  if (item.unitPrice === null) return null
  return Number((Math.round(Number((item.unitPrice * quantity * 100).toFixed(8))) / 100).toFixed(2))
}

function subtotal(lines: Line[]) {
  return lines.reduce((cents, line) => cents + Math.round((line.amount ?? 0) * 100), 0) / 100
}

// A line without a price adds nothing to the sum, so the total has to say how many lines it leaves out.
function orderTotal(lines: Line[]) {
  const unpriced = lines.filter(line => line.amount === null).length
  if (unpriced === lines.length) return 'Сума невідома'
  return formatPrice(subtotal(lines)) + (unpriced ? ' + без ціни: ' + unpriced : '')
}

function download(group: SupplierGroup, lines: Line[], through: string, days: number, cover: number, seasonal: boolean) {
  const text = [
    'Чернетка замовлення · ' + group.name, dateLabel(through),
    'Продажі за ' + days + ' днів · запас на ' + cover + ' днів · ' + (seasonal ? 'з урахуванням сезону' : 'за поточним темпом'),
    ...lines.map(({ item, quantity, amount }) => [item.sku, item.name, numberFormat.format(quantity) + ' ' + item.unit,
      item.unitPrice === null ? 'Ціну уточнити' : priceFormat.format(item.unitPrice) + ' грн/' + item.unit,
      item.priceDay && dateLabel(item.priceDay), amount === null ? '' : formatPrice(amount)].filter(Boolean).join(' · ')),
    'Орієнтовна сума: ' + formatPrice(subtotal(lines)) + ' · позицій без ціни: ' + lines.filter(line => line.amount === null).length,
  ].join('\r\n')
  const url = URL.createObjectURL(new Blob(['\uFEFF', text], { type: 'text/plain;charset=utf-8' }))
  const a = document.createElement('a')
  a.href = url
  a.download = ('Замовлення ' + group.name + ' ' + through).replace(/[<>:"/\\|?*]/g, '-') + '.txt'
  a.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}

export function SupplierBasket({ basket, groups, days, cover, through, seasonal }: {
  basket: Basket; groups: SupplierGroup[]; days: number; cover: number; through: string; seasonal: boolean
}) {
  const selected = new Map(basket.picked.map(row => [row.id, row]))
  const matched = new Set<string>()
  const orders = groups.map(group => {
    const lines: Line[] = []
    for (const item of group.items) {
      const row = selected.get(item.id)
      if (!row || row.supplier !== group.id || row.unit !== item.unit || matched.has(item.id)) continue
      matched.add(item.id)
      const quantity = row.quantity ?? item.quantity
      lines.push({ item, quantity, amount: lineAmount(item, quantity) })
    }
    const remaining = group.items.filter(item => !matched.has(item.id))
    return { group, lines, remaining }
  }).filter(order => order.lines.length)
  const lines = orders.flatMap(order => order.lines)
  const missing = lines.filter(line => line.amount === null).length
  const outdated = [...selected.values()].filter(row => !matched.has(row.id))
  // A saved line can fall out of the sum for two reasons: the product left the queue, or it is still
  // there under another supplier or unit. Only the first one is "outside the queue".
  const queued = new Map(groups.flatMap(group => group.items.map(item => [item.id, { group, item }] as const)))
  const changed = outdated.filter(row => queued.has(row.id))
  const gone = outdated.filter(row => !queued.has(row.id))
  const allAdded = groups.every(group => group.items.every(item => matched.has(item.id)))
  const matchesPlan = lines.length > 0 && allAdded && outdated.length === 0
    && lines.every(line => line.quantity === line.item.quantity)
  return <details className="dash-supplier-cart">
    <summary>Кошик закупівель <TableChip tone="document" value={`${numberFormat.format(lines.length)} поз.${matchesPlan ? ' за рекомендацією' : ''}`} />
      {missing > 0 && <TableChip tone="warning" value={`Без ціни · ${missing}`} />}{outdated.length > 0 && <TableChip tone="warning" value={`Потребують перевірки · ${outdated.length}`} />}
      {!matchesPlan && lines.length > 0 && <strong>{lines.length === missing ? 'Сума невідома' : formatPrice(subtotal(lines))}</strong>}
      <IconChevronDown size={16} aria-hidden="true" /></summary>
    {!allAdded && <Button color="var(--brand-ink)" size="compact-xs"
      onClick={() => basket.add(groups)}>Додати всі рекомендовані позиції</Button>}
    {orders.map(({ group, lines: items, remaining }) => <details className="dash-cart-order" key={group.id ?? 'unknown'}>
      <summary><TableChip tone={group.name ? 'document' : 'neutral'} value={group.name || 'Уточнити постачальника'} /><strong>{orderTotal(items)}</strong><IconChevronDown size={15} aria-hidden="true" /></summary>
      <div className="dash-compact-table-wrap">
        <table className="dash-compact-table">
          <thead>
            <tr>
              <th>Товар</th>
              <th className="is-num">Замовити</th>
              <th className="is-num">Сума</th>
              <th className="is-num is-tight">Дії</th>
            </tr>
          </thead>
          <tbody>
            {items.map(({ item, quantity, amount }) => (
              <tr key={item.id}>
                <td>
                  <Link className="dash-budget-product" to={'/catalog/products/' + encodeURIComponent(item.id)}>
                    {item.name}
                  </Link>
                  <div className="dash-compact-meta">
                    <ProductCode id={item.id} />{item.sku && <span>Арт. {item.sku}</span>}
                    <TableChip tone="storage" value={`Рек. ${numberFormat.format(item.quantity)} ${item.unit}`} />
                    <PurchaseInvoice id={item.receiptId} day={item.priceDay} />
                    {seasonal && <SeasonIndicator season={item.season} />}
                  </div>
                </td>
                <td className="is-num is-tight">
                  <div className="dash-compact-actions">
                    <input
                      type="number"
                      className="dash-cart-qty-input"
                      data-basket-item={item.id}
                      aria-label={'Кількість для ' + item.name}
                      key={quantity}
                      min={wholeUnits(item.unit) ? 1 : 0.001}
                      max={1000000000}
                      step={wholeUnits(item.unit) ? 1 : 0.001}
                      defaultValue={quantity}
                      onBlur={event => {
                        const field = event.currentTarget
                        if (field.value && field.validity.valid && field.valueAsNumber !== quantity) basket.setQuantity(item.id, field.valueAsNumber)
                        else field.value = String(quantity)
                      }}
                      onKeyDown={event => { if (event.key === 'Enter') event.currentTarget.blur() }}
                    />
                    <span className="app-cell-sub">{item.unit}</span>
                  </div>
                </td>
                <td className="is-num">
                  <span className="app-money">{amount === null ? 'Ціну уточнити' : formatPrice(amount)}</span>
                </td>
                <td className="is-num is-tight">
                  <div className="dash-compact-actions">
                    {selected.get(item.id)?.quantity != null && (
                      <Button variant="default" radius="xl" size="compact-xs" onClick={() => basket.setQuantity(item.id, null)}>
                        За рек.
                      </Button>
                    )}
                    <Button variant="light" color="red" radius="xl" size="compact-xs" leftSection={<IconTrash size={13} />} onClick={() => basket.remove(item.id)}>
                      Прибрати
                    </Button>
                  </div>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {remaining.length > 0 && <details className="dash-cart-remaining">
        <summary>Ще до закупівлі · {numberFormat.format(remaining.length)} поз.<IconChevronDown size={15} aria-hidden="true" /></summary>
        <div className="dash-compact-table-wrap">
          <table className="dash-compact-table">
            <thead>
              <tr>
                <th>Товар</th>
                <th className="is-num">К-сть</th>
                <th className="is-num">Сума</th>
                <th className="is-num is-tight">Дії</th>
              </tr>
            </thead>
            <tbody>
              {remaining.map(item => (
                <tr key={item.id}>
                  <td>
                    <Link className="dash-budget-product" to={'/catalog/products/' + encodeURIComponent(item.id)}>
                      <ProductCode id={item.id} />{item.name}
                    </Link>
                    <div className="dash-compact-meta">
                      <PurchaseInvoice id={item.receiptId} day={item.priceDay} />
                      {seasonal && <SeasonIndicator season={item.season} />}
                    </div>
                  </td>
                  <td className="is-num">
                    <span className="app-number">{numberFormat.format(item.quantity)} {item.unit}</span>
                  </td>
                  <td className="is-num">
                    <span className="app-money">{item.amount === null ? 'Ціну уточнити' : formatPrice(item.amount)}</span>
                  </td>
                  <td className="is-num is-tight">
                    <Button color="var(--brand-ink)" size="compact-xs" onClick={() => basket.add([{ ...group, items: [item] }])}>
                      У кошик
                    </Button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {remaining.length > 1 && (
          <div className="dash-cart-order-foot">
            <Button color="var(--brand-ink)" size="compact-xs" onClick={() => basket.add([group])}>
              Додати решту товарів постачальника
            </Button>
          </div>
        )}
      </details>}
      {group.id && (
        <div className="dash-cart-order-foot">
          <Button size="xs" radius="xl" variant="default" leftSection={<IconDownload size={15} />} onClick={() => download(group, items, through, days, cover, seasonal)}>
            Завантажити чернетку (.txt)
          </Button>
        </div>
      )}
    </details>)}
    {changed.length > 0 && <section className="dash-cart-order"><h4>Постачальник або одиниця змінилися · виключено із суми</h4>
      {changed.map(row => {
        const now = queued.get(row.id)!
        return <div className="dash-cart-obsolete" key={row.id}>{row.name} <small>Тепер · {now.group.name || 'постачальника слід уточнити'}, {now.item.unit}</small>
          <Button color="var(--brand-ink)" radius="xl" size="compact-xs" onClick={() => basket.add([{ ...now.group, items: [now.item] }])}>Оновити в кошику</Button>
          <Button variant="light" color="red" radius="xl" size="compact-xs" onClick={() => basket.remove(row.id)}>Прибрати</Button></div>
      })}
    </section>}
    {gone.length > 0 && <section className="dash-cart-order"><h4>Більше не в рекомендаціях · виключено із суми</h4>
      {gone.map(row => <div className="dash-cart-obsolete" key={row.id}>{row.name} <Button variant="light" color="red" radius="xl" size="compact-xs" onClick={() => basket.remove(row.id)}>Прибрати</Button></div>)}
    </section>}
  </details>
}
