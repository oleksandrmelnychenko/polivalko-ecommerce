import { ProductCode } from '@/shared/ui/ProductCode'
import { SegmentedControl } from '@mantine/core'
import { IconArrowDown, IconArrowsSort, IconArrowUp, IconBox, IconCalendarStats, IconCoins, IconFileInvoice, IconReceiptRefund } from '@tabler/icons-react'
import { useMemo, useState, type ReactNode } from 'react'
import { compareSortableValues, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { cleanProductName } from '@/shared/lib/cleanProductName'
import { formatUnitLabel } from '@/shared/lib/salesFormat'
import { MetricLabel } from '@/shared/ui/MetricCard'
import type { BusinessReport } from '../api/businessAnalytics'
import { formatValue as fmt } from './BusinessForecast'
import './assortment-report.css'

const months = ['Січ', 'Лют', 'Бер', 'Кві', 'Тра', 'Чер', 'Лип', 'Сер', 'Вер', 'Жов', 'Лис', 'Гру']
type AssortmentSortKey = 'name' | 'sku' | 'unit' | 'sold' | 'returned' | 'price' | 'net' | 'profit' | 'coverage'
// Profit covers only lines whose cost is known, so it is always shown next to the share of the amount it covers.
const columns: { key: AssortmentSortKey; label: string; defaultDir: 'asc' | 'desc' }[] = [
  { key: 'name', label: 'Товар', defaultDir: 'asc' },
  { key: 'sku', label: 'Артикул', defaultDir: 'asc' },
  { key: 'net', label: 'Чистий обсяг продажів, грн', defaultDir: 'desc' },
  { key: 'profit', label: 'Валовий прибуток, грн', defaultDir: 'desc' },
  { key: 'unit', label: 'Одиниця', defaultDir: 'asc' },
  { key: 'sold', label: 'Продано', defaultDir: 'desc' },
  { key: 'returned', label: 'Повернено', defaultDir: 'desc' },
  { key: 'price', label: 'Середня ціна, грн', defaultDir: 'desc' },
  { key: 'coverage', label: 'Із собівартістю, %', defaultDir: 'desc' },
]
const VALID_SORT_KEYS = new Set<string>(columns.map(c => c.key))
const metrics = [
  { field: 'net', label: 'Чистий обсяг продажів', hint: 'Продажі мінус повернення покупців за вибраний період.', icon: IconCoins },
  { field: 'returns', label: 'Сума повернень', hint: 'Сума проведених повернень покупців за вибраний період.', icon: IconReceiptRefund },
  { field: 'documents', label: 'Документів', hint: 'Кількість проведених документів продажу та повернень.', icon: IconFileInvoice },
] as const

type Props = {
  report: BusinessReport
  loading: boolean
  selectedProduct: string | null
  selectProduct: (id: string) => void
  sort: string
  onSort: (sort: string) => void
  search: ReactNode
  pager: ReactNode
}

function parseSort(raw: string): { key: AssortmentSortKey; dir: 'asc' | 'desc' } | null {
  if (!raw) return null
  const idx = raw.lastIndexOf('_')
  if (idx <= 0) return null
  const key = raw.slice(0, idx)
  const dir = raw.slice(idx + 1)
  if (!VALID_SORT_KEYS.has(key) || (dir !== 'asc' && dir !== 'desc')) return null
  return { key: key as AssortmentSortKey, dir }
}

export function AssortmentReport({ report, loading, selectedProduct, selectProduct, sort, onSort, search, pager }: Props) {
  const [mode, setMode] = useState<'months' | 'indices'>('months')
  const categoryNames = new Map(report.options.category.map(c => [c.value, c.label]))
  const rows = report.heatmap
  const hasValues = rows.some(row => row[mode].some(value => value != null))
  const parsedSort = parseSort(sort)

  const sortedProducts = useMemo(() => {
    const items = report.products.rows
    if (!parsedSort) return items
    const { key, dir } = parsedSort
    const factor = dir === 'desc' ? -1 : 1
    return [...items].sort((a, b) => {
      const av = key === 'name' ? cleanProductName(a.name) : key === 'unit' ? formatUnitLabel(a.unit) : a[key]
      const bv = key === 'name' ? cleanProductName(b.name) : key === 'unit' ? formatUnitLabel(b.unit) : b[key]
      const aEmpty = av === null || av === undefined || av === ''
      const bEmpty = bv === null || bv === undefined || bv === ''
      if (aEmpty && bEmpty) return ukCompare(a.name, b.name)
      if (aEmpty) return 1
      if (bEmpty) return -1
      return compareSortableValues(av, bv) * factor || ukCompare(a.name, b.name)
    })
  }, [parsedSort, report.products.rows])

  function toggleSort(key: AssortmentSortKey, defaultDir: 'asc' | 'desc') {
    if (parsedSort?.key === key) {
      const nextDir = parsedSort.dir === 'asc' ? 'desc' : 'asc'
      onSort(`${key}_${nextDir}`)
    } else {
      onSort(`${key}_${defaultDir}`)
    }
  }

  return <div className="assortment-report" aria-busy={loading}>
    {loading && <p className="assortment-updating" role="status">Оновлюємо звіт…</p>}
    <div className="ba-kpis ba-overview-metrics">
      {metrics.map(({ field, label, hint, icon }) => <div key={field} className="pa-card">
        <MetricLabel icon={icon} hint={hint}>{label}</MetricLabel>
        <strong>{fmt(report.summary[field])}{field !== 'documents' && report.summary[field] != null && <small>₴</small>}</strong>
      </div>)}
    </div>

    <section className="pa-card" aria-labelledby="seasonality-title">
      <header className="assortment-header">
        <h2 id="seasonality-title"><MetricLabel icon={IconCalendarStats}>Сезонність за категоріями</MetricLabel></h2>
        <SegmentedControl aria-label="Показник сезонності" value={mode}
          onChange={value => setMode(value === 'indices' ? 'indices' : 'months')}
          data={[{ value: 'months', label: 'Оборот, грн' }, { value: 'indices', label: 'Сезонний індекс' }]} />
      </header>
      {mode === 'months' ? <div className="assortment-legend">
        <span>Якщо період довший за рік — показано середній оборот за відповідний місяць</span>
        <span><i className="assortment-scale" aria-hidden="true"><i /><i /><i /></i>Від меншого до більшого</span>
        <span><i className="assortment-negative" aria-hidden="true" />Від’ємний</span>
        <span>— Немає даних</span>
      </div> : <p className="assortment-caption">Індекс 100 відповідає середньомісячному обороту за рік. Для розрахунку потрібно щонайменше два повні роки з даними за всі 12 місяців.</p>}
      {hasValues ? <div className="assortment-scroll assortment-heat" role="region" tabIndex={0} aria-labelledby="seasonality-title">
        <table><thead><tr><th scope="col">Категорія</th>{months.map(month => <th key={month} scope="col">{month}</th>)}</tr></thead>
          <tbody>{rows.map(row => {
            const peak = Math.max(1, ...row[mode].map(value => Math.abs(value ?? 0)))
            return <tr key={row.category}>
              <th scope="row">{categoryNames.get(row.category) ?? row.category}
                {mode === 'indices' && <small>Повних років · {row.years}</small>}</th>
              {row[mode].map((value, i) => {
                const intensity = mode === 'months' ? Math.abs(value ?? 0) / peak : Math.min(1, Math.abs(value ?? 0) / 200)
                const tone = value == null || value === 0 ? undefined : (value < 0 ? '166 61 73' : '17 144 98')
                return <td key={months[i]}><span data-missing={value == null || undefined}
                  style={tone ? { backgroundColor: 'rgb(' + tone + ' / ' + (0.05 + intensity * 0.32) + ')' } : undefined}>
                  {fmt(value)}</span></td>
              })}
            </tr>
          })}</tbody>
        </table>
      </div> : <p className="assortment-empty">{mode === 'indices' ? 'Недостатньо повних років для сезонного індексу.' : 'За вибраний період немає даних про оборот категорій.'}</p>}
    </section>

    <section className="pa-card" aria-labelledby="assortment-products-title">
      <header className="assortment-header">
        <h2 id="assortment-products-title"><MetricLabel icon={IconBox}>Товари за чистим обсягом продажів</MetricLabel></h2>
        <div className="assortment-header-actions">
          <div className="assortment-search">{search}</div>
          {pager}
        </div>
      </header>
      {sortedProducts.length ? <div className="assortment-scroll assortment-products" tabIndex={0} role="region" aria-labelledby="assortment-products-title">
        <table><thead><tr>{columns.map(column => {
          const active = parsedSort?.key === column.key
          const Icon = active ? (parsedSort.dir === 'asc' ? IconArrowUp : IconArrowDown) : IconArrowsSort
          return <th key={column.key} scope="col" aria-sort={active ? (parsedSort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>
            <button type="button" className="ba-sort-btn" onClick={() => toggleSort(column.key, column.defaultDir)}>
              <span>{column.label}</span>
              <Icon size={13} stroke={1.8} aria-hidden="true" style={{ opacity: active ? 1 : 0.45 }} />
            </button>
          </th>
        })}</tr></thead>
          <tbody>{sortedProducts.map(p => <tr
            key={JSON.stringify([p.id, p.unit])}
            className="app-row-clickable"
            data-selected={p.id === selectedProduct || undefined}
            onClick={(event) => {
              if (event.target instanceof HTMLElement && event.target.closest('a, button, input')) return
              selectProduct(p.id)
            }}
          >
            <th scope="row"><button type="button" onClick={() => selectProduct(p.id)}>{cleanProductName(p.name)}</button></th>
            <td className="assortment-sku"><ProductCode id={p.id} />{p.sku || '—'}</td>
            <td className="assortment-net app-money">{fmt(p.net)}</td>
            <td className="app-money">{fmt(p.profit)}</td>
            <td>{formatUnitLabel(p.unit)}</td>
            <td className="app-number">{fmt(p.sold)}</td>
            <td className="app-number">{fmt(p.returned)}</td>
            <td className="app-money">{fmt(p.price)}</td>
            <td className="app-number">{fmt(p.coverage == null ? null : p.coverage * 100)}</td>
          </tr>)}</tbody>
        </table>
      </div> : <p className="assortment-empty">За цими фільтрами товарів немає.</p>}
      <footer className="assortment-footer app-table-bottom-pager"><span>Позицій у списку · <b>{fmt(report.products.total)}</b></span>{pager}</footer>
    </section>
  </div>
}
